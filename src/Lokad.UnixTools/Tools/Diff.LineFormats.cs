using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Diff
{
    private enum Field { Literal, Line, Content, Number }
    private readonly record struct FormatPart(Field Field, ReadOnlyMemory<byte> Literal, int Width, byte Padding);

    private sealed record LineFormats(IReadOnlyList<FormatPart> Old, IReadOnlyList<FormatPart> New,
        IReadOnlyList<FormatPart> Common)
    {
        internal static bool TryCreate(DiffArgs args, CommandInvocation invocation,
            out LineFormats? formats, out ReadOnlyMemory<byte> error)
        {
            formats = null;
            error = default;
            if (args.LineFormats.Length + args.OldLineFormats.Length + args.NewLineFormats.Length +
                args.CommonLineFormats.Length == 0)
                return true;

            var all = args.LineFormats.FirstOrDefault();
            var parsed = new Dictionary<string, IReadOnlyList<FormatPart>>(3, StringComparer.Ordinal);
            if (args.LineFormats.Any(value => value != all))
            {
                error = "diff: conflicting line formats\n"u8.ToArray();
                return false;
            }
            if (!TryFormat(args.OldLineFormats, out var old, out error) ||
                !TryFormat(args.NewLineFormats, out var added, out error) ||
                !TryFormat(args.CommonLineFormats, out var common, out error))
                return false;

            formats = new LineFormats(old, added, common);
            return true;

            bool TryFormat(string[] values, out IReadOnlyList<FormatPart> result, out ReadOnlyMemory<byte> failure)
            {
                var value = all ?? values.FirstOrDefault() ?? "%L";
                result = [];
                failure = default;
                if (values.Any(item => item != value))
                {
                    failure = "diff: conflicting line formats\n"u8.ToArray();
                    return false;
                }
                if (parsed.TryGetValue(value, out var prior))
                {
                    result = prior;
                    return true;
                }
                if (value.Length > 4096)
                {
                    failure = "diff: line format exceeds 4096 characters\n"u8.ToArray();
                    return false;
                }
                if (!invocation.TryChargeArgumentCopies(64L + value.Length * 32L, out failure))
                    return false;
                var parts = new List<FormatPart>();
                if (!TryCompile(value, parts))
                {
                    failure = "diff: unsupported line format directive\n"u8.ToArray();
                    return false;
                }
                result = parts;
                parsed.Add(value, parts);
                return true;
            }
        }

        private static bool TryCompile(string value, List<FormatPart> parts)
        {
            var bytes = Utf8Text.Encode(value);
            while (!bytes.IsEmpty)
            {
                var marker = bytes.Span.IndexOf((byte)'%');
                if (marker != 0)
                {
                    var length = marker < 0 ? bytes.Length : marker;
                    parts.Add(new FormatPart(Field.Literal, bytes[..length], 0, 0));
                    bytes = bytes[length..];
                    continue;
                }
                if (bytes.Length < 2)
                    return false;
                var field = (char)bytes.Span[1];
                if (field == '%')
                    parts.Add(new FormatPart(Field.Literal, bytes[..1], 0, 0));
                else if (field is 'L' or 'l')
                    parts.Add(new FormatPart(field == 'L' ? Field.Line : Field.Content, default, 0, 0));
                else
                {
                    var width = 0;
                    bytes = bytes[1..];
                    while (!bytes.IsEmpty && char.IsAsciiDigit((char)bytes.Span[0]))
                    {
                        width = width * 10 + bytes.Span[0] - '0';
                        if (width > 1024)
                            return false;
                        bytes = bytes[1..];
                    }
                    if (!bytes.Span.StartsWith("dn"u8))
                        return false;
                    parts.Add(new FormatPart(Field.Number, default, width, (byte)(field == '0' ? '0' : ' ')));
                }
                bytes = bytes[2..];
            }
            return true;
        }

        internal async ValueTask WriteAsync(ShellOutputBuffer output, DiffTextWriter? writer,
            ReadOnlyMemory<byte> content, bool terminated, SequenceDiffKind kind, int number, CancellationToken token)
        {
            var parts = kind == SequenceDiffKind.Delete ? Old : kind == SequenceDiffKind.Insert ? New : Common;
            for (var index = 0; index < parts.Count && output.IsOpen; index++)
            {
                token.ThrowIfCancellationRequested();
                var part = parts[index];
                switch (part.Field)
                {
                    case Field.Literal:
                        await output.WriteAsync(part.Literal).ConfigureAwait(false);
                        break;
                    case Field.Number:
                        var width = 1;
                        for (var rest = number; rest >= 10; rest /= 10)
                            width++;
                        if (part.Width > width)
                            await output.WriteRepeatedByteAsync(part.Padding, part.Width - width).ConfigureAwait(false);
                        await output.WriteIntegerAsync(number).ConfigureAwait(false);
                        break;
                    case Field.Line:
                    case Field.Content:
                        if (writer == null)
                            await output.WriteAsync(content).ConfigureAwait(false);
                        else
                            await writer.WriteColumnAsync(content, 0).ConfigureAwait(false);
                        if (terminated && part.Field == Field.Line)
                            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                        break;
                }
            }
        }
    }
}
