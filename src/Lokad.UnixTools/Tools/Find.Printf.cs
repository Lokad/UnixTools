using System.Globalization;
using System.Text;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Find
{
    /// <summary>Parse once per action. Expand each distinct field at most once per visit.</summary>
    private sealed class PrintFormat
    {
        private readonly record struct Field(char Code, char Time);
        private readonly record struct Part(int Offset, int Length, int FieldIndex);

        private readonly byte[] _literals;
        private readonly Field[] _fields;
        private readonly List<Part> _parts = [];
        private readonly string? _error;
        private readonly bool _needsMetadata;

        internal bool NeedsSize { get; }

        internal PrintFormat(string format)
        {
            // Escapes shrink in place. In particular \377 encodes one byte, not a Unicode scalar.
            var bytes = _literals = Encoding.UTF8.GetBytes(format);
            var fields = new Dictionary<Field, int>();
            var start = 0;
            var written = 0;
            for (var index = 0; index < bytes.Length;)
            {
                var value = bytes[index++];
                if (value == '\\' && index < bytes.Length)
                {
                    var escape = bytes[index++];
                    if (escape == 'c')
                        break;
                    if (escape is >= (byte)'0' and <= (byte)'7')
                    {
                        var octal = escape - '0';
                        for (var digits = 1; digits < 3 && index < bytes.Length
                             && bytes[index] is >= (byte)'0' and <= (byte)'7'; digits++)
                            octal = octal * 8 + bytes[index++] - '0';
                        bytes[written++] = (byte)octal;
                        continue;
                    }
                    var decoded = (char)escape switch
                    {
                        'a' => '\a',
                        'b' => '\b',
                        'f' => '\f',
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        'v' => '\v',
                        '\\' => '\\',
                        _ => '\0'
                    };
                    if (decoded == 0)
                        bytes[written++] = (byte)'\\';
                    bytes[written++] = decoded == 0 ? escape : (byte)decoded;
                    continue;
                }
                if (value != '%')
                {
                    bytes[written++] = value;
                    continue;
                }
                if (index == bytes.Length)
                {
                    _error = "find: error: % at end of format string";
                    break;
                }
                var code = (char)bytes[index++];
                if (code == '%')
                {
                    bytes[written++] = value;
                    continue;
                }
                if (code == 'T' && index == bytes.Length)
                {
                    bytes[written++] = value;
                    bytes[written++] = (byte)code;
                    continue;
                }
                var field = new Field(code, code == 'T' ? (char)bytes[index++] : '\0');
                NeedsSize |= code is 's' or 'b' or 'k' or 'S';
                _needsMetadata |= NeedsSize || code is 'T' or 't' or 'M' or 'm';
                if (!fields.TryGetValue(field, out var slot))
                    fields.Add(field, slot = fields.Count);
                FlushLiteral();
                _parts.Add(new Part(0, 0, slot));
            }
            FlushLiteral();
            _fields = new Field[fields.Count];
            foreach (var (field, slot) in fields)
                _fields[slot] = field;

            void FlushLiteral()
            {
                if (start == written)
                    return;
                _parts.Add(new Part(start, written - start, -1));
                start = written;
            }
        }

        internal async Task WriteAsync(EvaluationContext context)
        {
            var token = context.CancellationToken;
            token.ThrowIfCancellationRequested();
            if (_error != null)
                throw new FindRuntimeErrorException(_error);

            if (_needsMetadata)
                await EnsureMetadataAsync(context.Host, context.VisitCache,
                    NeedsSize ? FileSizeRequest.Exact : FileSizeRequest.KnownOnly, token).ConfigureAwait(false);
            var metadata = context.VisitCache.Metadata;
            var size = NeedsSize ? metadata.GetRequiredSize() : 0;
            // Do not publish a prefix before all directives have been validated.
            var values = new ReadOnlyMemory<byte>[_fields.Length];
            for (var i = 0; i < _fields.Length; i++)
            {
                var field = _fields[i];
                values[i] = field.Code switch
                {
                    'p' => context.Path,
                    'H' => context.RootPath,
                    'h' => Parent(context.Path),
                    'P' => context.Depth == 0 ? ReadOnlyMemory<byte>.Empty
                        : context.Path[(context.RootPath.Length + (context.RootPath.Span.EndsWith("/"u8) ? 0 : 1))..],
                    'f' => context.Path.Span.EndsWith("/"u8) && !context.Name.Span.SequenceEqual("/"u8)
                        ? context.Path.Slice(context.Path.Span.TrimEnd((byte)'/').Length - context.Name.Length,
                            context.Name.Length + 1) : context.Name,
                    _ => Utf8Text.Encode(Render(field))
                };
            }

            var output = context.Output;
            foreach (var part in _parts)
            {
                if (!output.IsOpen)
                    break;
                token.ThrowIfCancellationRequested();
                ReadOnlyMemory<byte> content = part.FieldIndex >= 0
                    ? values[part.FieldIndex] : _literals.AsMemory(part.Offset, part.Length);
                while (output.IsOpen && !content.IsEmpty)
                {
                    var length = Math.Min(64 * 1024, content.Length);
                    await output.WriteAsync(content[..length]).ConfigureAwait(false);
                    content = content[length..];
                }
            }
            // Flush before the next action can mutate this path or dispatch a command.
            await output.FlushAsync().ConfigureAwait(false);

            string Render(Field field) => field.Code switch
            {
                's' => size.ToString(CultureInfo.InvariantCulture),
                'b' => NumberFormatting.GetBlockCount(size, 512).ToString(CultureInfo.InvariantCulture),
                'k' => NumberFormatting.GetBlockCount(size, 1024).ToString(CultureInfo.InvariantCulture),
                'S' => size == 0 ? "1.0" : ((double)NumberFormatting.GetBlockCount(size, 512) * 512 / size)
                    .ToString("G", CultureInfo.InvariantCulture),
                'd' => context.Depth.ToString(CultureInfo.InvariantCulture),
                'M' => PermissionFormatting.FormatSymbolic(context.Kind, metadata.EffectiveAccess),
                'm' => PermissionFormatting.FormatOctal(metadata.EffectiveAccess),
                't' => GnuDateFormatting.FormatFindTimestamp(metadata.ModifiedAt),
                'T' => GnuDateFormatting.TryFormatFindTimeDirective(metadata.ModifiedAt, field.Time, out var time)
                    ? time : throw new FindRuntimeErrorException($"'%T{field.Time}' is not supported on this system."),
                'y' => context.Kind switch
                {
                    FilePathKind.Directory => "d",
                    FilePathKind.File => "f",
                    FilePathKind.BlockDevice => "b",
                    FilePathKind.CharacterDevice => "c",
                    FilePathKind.Fifo => "p",
                    FilePathKind.Socket => "s",
                    FilePathKind.SymbolicLink => "l",
                    _ => "?"
                },
                _ => throw new FindRuntimeErrorException($"'%{field.Code}' is not supported on this system.")
            };

            static ReadOnlyMemory<byte> Parent(ReadOnlyMemory<byte> path)
            {
                var trimmed = path.Span.TrimEnd((byte)'/');
                if (trimmed.IsEmpty)
                    return path[..^1];
                var slash = trimmed.LastIndexOf((byte)'/');
                return slash < 0 ? Utf8Text.Encode(".") : path[..slash];
            }
        }
    }
}
