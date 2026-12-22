using System.Globalization;
using System.Text;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

public sealed partial class Find
{
    /// <summary>Parse once per action. Expand each distinct field at most once per visit.</summary>
    private sealed class PrintFormat
    {
        private readonly record struct Field(char Code, char Time, int? SignificantDigits);
        private readonly record struct Part(int Offset, int Length, int FieldIndex, Layout Layout);
        [Flags]
        private enum Flags { None = 0, Left = 1, Plus = 2, Space = 4, Alternate = 8, Zero = 16 }
        private readonly record struct Layout(Flags Flags, int Width, int? Precision);

        private readonly byte[] _literals;
        private readonly Field[] _fields;
        private readonly List<Part> _parts = [];
        internal string? Error { get; }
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
                    Error = "find: error: % at end of format string";
                    break;
                }
                var code = (char)bytes[index++];
                if (code == '%')
                {
                    bytes[written++] = value;
                    continue;
                }
                index--;
                var flags = Flags.None;
                while (index < bytes.Length)
                {
                    var flag = (char)bytes[index] switch
                    {
                        '-' => Flags.Left,
                        '+' => Flags.Plus,
                        ' ' => Flags.Space,
                        '#' => Flags.Alternate,
                        '0' => Flags.Zero,
                        _ => Flags.None
                    };
                    if (flag == Flags.None)
                        break;
                    flags |= flag;
                    index++;
                }
                var width = Number(ref index);
                int? precision = null;
                if (index < bytes.Length && bytes[index] == '.')
                {
                    index++;
                    precision = Number(ref index);
                }
                if (width < 0 || precision < 0 || index == bytes.Length)
                {
                    Error = "find: invalid format width or precision";
                    break;
                }
                code = (char)bytes[index++];
                var timed = code is 'T' or 'A' or 'C';
                if (timed && index == bytes.Length)
                {
                    bytes[written++] = value;
                    bytes[written++] = (byte)code;
                    continue;
                }
                var field = new Field(code, timed ? (char)bytes[index++] : '\0',
                    code == 'S' ? Math.Clamp(precision ?? 6, 1, 99) : null);
                NeedsSize |= code is 's' or 'b' or 'k' or 'S';
                _needsMetadata |= NeedsSize || timed || code is 't' or 'a' or 'c' or 'M' or 'm';
                if (!fields.TryGetValue(field, out var slot))
                    fields.Add(field, slot = fields.Count);
                FlushLiteral();
                _parts.Add(new Part(0, 0, slot, new(flags, width, precision)));
            }
            FlushLiteral();
            _fields = new Field[fields.Count];
            foreach (var (field, slot) in fields)
                _fields[slot] = field;

            int Number(ref int index)
            {
                var value = 0;
                while (index < bytes.Length && bytes[index] is >= (byte)'0' and <= (byte)'9')
                {
                    var digit = bytes[index++] - '0';
                    if (value > (int.MaxValue - digit) / 10)
                        return -1;
                    value = value * 10 + digit;
                }
                return value;
            }

            void FlushLiteral()
            {
                if (start == written)
                    return;
                _parts.Add(new Part(start, written - start, -1, default));
                start = written;
            }
        }

        internal async Task WriteAsync(EvaluationContext context, ShellOutputBuffer output)
        {
            var token = context.CancellationToken;
            token.ThrowIfCancellationRequested();
            if (Error != null)
                throw new FindRuntimeErrorException(Error);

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
                    'Y' when context.Kind == FilePathKind.SymbolicLink =>
                        Utf8Text.Encode(await TargetKindAsync().ConfigureAwait(false)),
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

            foreach (var part in _parts)
            {
                if (!output.IsOpen)
                    break;
                token.ThrowIfCancellationRequested();
                ReadOnlyMemory<byte> content = part.FieldIndex >= 0
                    ? values[part.FieldIndex] : _literals.AsMemory(part.Offset, part.Length);
                var (flags, width, precision) = part.Layout;
                var left = (flags & Flags.Left) != 0;
                var sign = (byte)0;
                var zeros = 0;
                var code = part.FieldIndex >= 0 ? _fields[part.FieldIndex].Code : '\0';
                if (code is 'd' or 'm' or 'S')
                {
                    if (code != 'm')
                        sign = (byte)((flags & Flags.Plus) != 0 ? '+' : (flags & Flags.Space) != 0 ? ' ' : 0);
                    if (code != 'S')
                    {
                        if (precision == 0 && content.Span.SequenceEqual("0"u8))
                            content = default;
                        zeros = Math.Max(0, precision.GetValueOrDefault() - content.Length);
                        if (code == 'm' && (flags & Flags.Alternate) != 0 && !content.Span.StartsWith("0"u8))
                            zeros = Math.Max(1, zeros);
                    }
                    if ((flags & Flags.Zero) != 0 && !left && (precision == null || code == 'S'))
                        zeros = Math.Max(0, width - content.Length - (sign != 0 ? 1 : 0));
                }
                else if (precision is { } maximum && content.Length > maximum)
                    content = content[..maximum];
                var padding = (int)Math.Max(0, (long)width - content.Length - zeros - (sign != 0 ? 1 : 0));
                if (!left && padding > 0)
                    await output.WriteRepeatedByteAsync((byte)' ', padding).ConfigureAwait(false);
                if (sign != 0)
                    await output.WriteByteAsync(sign).ConfigureAwait(false);
                if (zeros > 0)
                    await output.WriteRepeatedByteAsync((byte)'0', zeros).ConfigureAwait(false);
                while (output.IsOpen && !content.IsEmpty)
                {
                    var length = Math.Min(64 * 1024, content.Length);
                    await output.WriteAsync(content[..length]).ConfigureAwait(false);
                    content = content[length..];
                }
                if (left && padding > 0)
                    await output.WriteRepeatedByteAsync((byte)' ', padding).ConfigureAwait(false);
            }
            // Flush before the next action can mutate this path or dispatch a command.
            await output.FlushAsync().ConfigureAwait(false);

            static string FormatTime(DateTimeOffset? stamp, Field field)
            {
                if (stamp is not { } value)
                    return "-";
                if (char.IsAsciiLetterLower(field.Code))
                    return GnuDateFormatting.FormatFindTimestamp(value);
                return GnuDateFormatting.TryFormatFindTimeDirective(value, field.Time, out var time)
                    ? time : throw new FindRuntimeErrorException($"'%{field.Code}{field.Time}' is not supported on this system.");
            }

            string Render(Field field) => field.Code switch
            {
                's' => size.ToString(CultureInfo.InvariantCulture),
                'b' => NumberFormatting.GetBlockCount(size, 512).ToString(CultureInfo.InvariantCulture),
                'k' => NumberFormatting.GetBlockCount(size, 1024).ToString(CultureInfo.InvariantCulture),
                'S' => (size == 0 ? 1d : (double)NumberFormatting.GetBlockCount(size, 512) * 512 / size)
                    .ToString($"g{field.SignificantDigits}", CultureInfo.InvariantCulture),
                'd' => context.Depth.ToString(CultureInfo.InvariantCulture),
                'M' => PermissionFormatting.FormatSymbolic(context.Kind, metadata.EffectiveAccess),
                'm' => PermissionFormatting.FormatOctal(metadata.EffectiveAccess),
                'a' or 'A' => FormatTime(metadata.AccessedAt, field),
                'c' or 'C' => FormatTime(metadata.StatusChangedAt, field),
                't' or 'T' => FormatTime(metadata.ModifiedAt, field),
                'y' or 'Y' => Kind(context.Kind),
                _ => throw new FindRuntimeErrorException($"'%{field.Code}' is not supported on this system.")
            };

            async ValueTask<string> TargetKindAsync()
            {
                var target = await context.ResolveTargetAsync().ConfigureAwait(false);
                if (target.Error is not { } error)
                    return target.Info.Kind == FilePathKind.Missing ? "N" : Kind(target.Info.Kind);
                if (error.Kind is OperationErrorKind.NotFound or OperationErrorKind.NotDirectory)
                    return "N";
                // The host has no separate ELOOP classification. Never infer it
                // from diagnostic text. A failed %Y is a warning, not a failed walk.
                await context.Diagnostics.WriteAsync(ShellToolErrors.FormatPathError("find", context.Path, error),
                    context.Output, token).ConfigureAwait(false);
                return "?";
            }

            static string Kind(FilePathKind kind) => kind switch
            {
                FilePathKind.Directory => "d",
                FilePathKind.File => "f",
                FilePathKind.BlockDevice => "b",
                FilePathKind.CharacterDevice => "c",
                FilePathKind.Fifo => "p",
                FilePathKind.Socket => "s",
                FilePathKind.SymbolicLink => "l",
                _ => "?"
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
