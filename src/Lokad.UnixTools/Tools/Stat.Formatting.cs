using System;
using System.Globalization;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Stat
{
    [Flags]
    private enum Flags { None = 0, Left = 1, Zero = 2, Plus = 4, Space = 8, Alternate = 16 }

    private readonly record struct FormatPart(
        ReadOnlyMemory<char> Literal, char Specifier, Flags Options, int Width, int? Precision)
    {
        public FormatPart(ReadOnlyMemory<char> literal) : this(literal, default, Flags.None, 0, null) { }

        public static bool TryReadDirective(string format, ref int position, out FormatPart part, out string error)
        {
            part = default;
            error = "";
            var flags = Flags.None;
            var start = position;
            while (position < format.Length && format[position] is '-' or '0' or '+' or ' ' or '#' or '\'')
            {
                flags |= format[position++] switch
                {
                    '-' => Flags.Left,
                    '0' => Flags.Zero,
                    '+' => Flags.Plus,
                    ' ' => Flags.Space,
                    '#' => Flags.Alternate,
                    _ => Flags.None
                };
            }

            var width = ReadNumber(format, ref position);
            int? precision = null;
            var implicitPrecision = false;
            if (position < format.Length && format[position] == '.')
            {
                position++;
                implicitPrecision = position == format.Length || !char.IsAsciiDigit(format[position]);
                precision = ReadNumber(format, ref position);
            }

            if (width < 0 || precision < 0)
                error = "stat: field width or precision exceeds 1048576";
            else if (position == format.Length)
                error = "dangling '%' in format";
            else
            {
                var specifier = format[position++];
                if (specifier == '%' && position != start + 1)
                    error = "stat: invalid '%' directive";
                else if ("bBCdDfghimorRtTuwW".Contains(specifier) ||
                    specifier is 'H' or 'L' && position < format.Length && format[position] is 'd' or 'r')
                    error = $"'%{specifier}' is not supported on this system.";
                else
                {
                    // GNU substitutes a single question mark for unknown directives,
                    // regardless of field width. Known but unavailable metadata fails above.
                    if (!"%AaFGnNsUXxYyZz".Contains(specifier))
                    {
                        part = new FormatPart("?".AsMemory());
                        return true;
                    }
                    if (implicitPrecision && specifier is 'X' or 'Y' or 'Z')
                        precision = 9;
                    part = new FormatPart(default, specifier, flags, width, precision);
                    return true;
                }
            }
            return false;

            static int ReadNumber(string format, ref int position)
            {
                var result = 0;
                while (position < format.Length && char.IsAsciiDigit(format[position]))
                {
                    result = result * 10 + (format[position++] - '0');
                    if (result > 1 << 20)
                        return -1;
                }
                return result;
            }
        }

        public ValueTask WriteAsync(ShellOutputBuffer output, StatEntry entry)
        {
            var metadata = entry.Metadata;
            switch (Specifier)
            {
                case '\0': return output.WriteUtf8Async(Literal);
                case '%': return output.WriteByteAsync((byte)'%');
                case 's': return WriteNumberAsync(output,
                    metadata.GetRequiredSize().ToString(CultureInfo.InvariantCulture), null, false);
                case 'a': return WriteNumberAsync(output, entry.OctalPermission.TrimStart('0') is { Length: > 0 } digits
                    ? digits : "0", null, false);
                case 'X' or 'Y' or 'Z':
                    var timestamp = Specifier switch
                    {
                        'X' => metadata.AccessedAt,
                        'Z' => metadata.StatusChangedAt,
                        _ => metadata.ModifiedAt
                    };
                    if (timestamp is not { } time)
                        return WriteTextAsync(output, "-", null);

                    // Whole seconds round down. Fractions use the sign of the original instant,
                    // including negative timestamps between -1 and 0.
                    var ticks = time.UtcTicks - DateTimeOffset.UnixEpoch.Ticks;
                    var seconds = Precision > 0 ? ticks / TimeSpan.TicksPerSecond : time.ToUnixTimeSeconds();
                    return WriteNumberAsync(output, Math.Abs(seconds).ToString(CultureInfo.InvariantCulture),
                        Math.Abs(ticks % TimeSpan.TicksPerSecond), ticks < 0);
            }

            return WriteTextAsync(output, Specifier switch
            {
                'A' => entry.SymbolicPermission,
                'F' => entry.FileType,
                'G' => UnixMetadataFormatting.GroupName,
                'n' => entry.Path,
                'N' => UnixPathFormatting.QuotePath(entry.Path),
                'U' => UnixMetadataFormatting.OwnerName,
                'x' => metadata.AccessedAt is { } access ? UnixMetadataFormatting.FormatStatTimestamp(access) : "-",
                'y' => UnixMetadataFormatting.FormatStatTimestamp(metadata.ModifiedAt),
                'z' => metadata.StatusChangedAt is { } change ? UnixMetadataFormatting.FormatStatTimestamp(change) : "-",
                _ => throw new InvalidOperationException()
            }, Precision);
        }

        private async ValueTask WriteTextAsync(ShellOutputBuffer output, string text, int? precision)
        {
            if (Width == 0 && precision == null)
            {
                await output.WriteUtf8Async(text.AsMemory()).ConfigureAwait(false);
                return;
            }

            var bytes = Utf8Text.Encode(text);
            if (precision is { } count && count < bytes.Length)
                bytes = bytes[..count];
            var padding = Math.Max(0, Width - bytes.Length);
            if (!Options.HasFlag(Flags.Left))
                await output.WriteRepeatedByteAsync((byte)' ', padding).ConfigureAwait(false);
            await output.WriteAsync(bytes).ConfigureAwait(false);
            if (Options.HasFlag(Flags.Left))
                await output.WriteRepeatedByteAsync((byte)' ', padding).ConfigureAwait(false);
        }

        private async ValueTask WriteNumberAsync(ShellOutputBuffer output, string digits, long? ticks, bool negative)
        {
            var sign = negative ? '-' : ticks == null ? '\0'
                : Options.HasFlag(Flags.Plus) ? '+' : Options.HasFlag(Flags.Space) ? ' ' : '\0';
            var decimals = ticks == null ? 0 : Precision.GetValueOrDefault();
            var zeros = 0;
            if (ticks == null)
            {
                if (Precision == 0 && digits == "0")
                    digits = "";
                zeros = Math.Max(0, Precision.GetValueOrDefault() - digits.Length);
                if (Specifier == 'a' && Options.HasFlag(Flags.Alternate) && digits != "0")
                    zeros = Math.Max(1, zeros);
            }

            var length = (sign == '\0' ? 0 : 1) + zeros + digits.Length + (decimals > 0 ? decimals + 1 : 0);
            var padding = Math.Max(0, Width - length);
            var left = Options.HasFlag(Flags.Left);
            if (!left && Options.HasFlag(Flags.Zero) && (ticks != null || Precision == null))
            {
                zeros += padding;
                padding = 0;
            }
            if (!left)
                await output.WriteRepeatedByteAsync((byte)' ', padding).ConfigureAwait(false);
            if (sign != '\0')
                await output.WriteByteAsync((byte)sign).ConfigureAwait(false);
            await output.WriteRepeatedByteAsync((byte)'0', zeros).ConfigureAwait(false);
            await output.WriteUtf8Async(digits.AsMemory()).ConfigureAwait(false);
            if (decimals > 0)
            {
                await output.WriteByteAsync((byte)'.').ConfigureAwait(false);
                var fraction = ticks.GetValueOrDefault().ToString("D7", CultureInfo.InvariantCulture);
                var count = Math.Min(decimals, fraction.Length);
                await output.WriteUtf8Async(fraction.AsMemory(0, count)).ConfigureAwait(false);
                await output.WriteRepeatedByteAsync((byte)'0', decimals - count).ConfigureAwait(false);
            }
            if (left)
                await output.WriteRepeatedByteAsync((byte)' ', padding).ConfigureAwait(false);
        }
    }
}
