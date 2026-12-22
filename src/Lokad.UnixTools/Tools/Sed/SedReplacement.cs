using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Compiled byte operations for the right side of a substitution.</summary>
internal sealed class SedReplacement
{
    // One opcode and one operand per source byte at most. Keep literal runs
    // contiguous for bulk copies and for multibyte characters such as \xc3\xa9.
    private enum Op : byte { Literal, Capture, Upper, Lower, UpperNext, LowerNext, End }
    private enum Conversion { None, Upper, Lower }

    private readonly Op[] _ops;
    private readonly byte[] _values;
    private readonly int _length;
    private readonly bool _literalOnly;
    private readonly UnixRegexTextMode _mode;

    private SedReplacement(Op[] ops, byte[] values, int length, UnixRegexTextMode mode)
    {
        _ops = ops;
        _values = values;
        _length = length;
        _mode = mode;
        _literalOnly = !Array.Exists(ops, op => op != Op.Literal);
    }

    internal static bool TryParse(string source, int maxCapture, UnixRegexTextMode mode,
        [NotNullWhen(true)] out SedReplacement? replacement)
    {
        var ops = new Op[source.Length];
        var values = new byte[source.Length];
        var count = 0;
        for (var index = 0; index < source.Length; index++, count++)
        {
            var c = source[index];
            if (c == '&')
            {
                ops[count] = Op.Capture;
                continue;
            }
            if (c != '\\' || index + 1 == source.Length)
            {
                values[count] = (byte)c;
                continue;
            }

            c = source[++index];
            if (char.IsAsciiDigit(c))
            {
                var group = c - '0';
                if (group > maxCapture)
                {
                    replacement = null;
                    return false;
                }
                ops[count] = Op.Capture;
                values[count] = (byte)group;
                continue;
            }

            ops[count] = c switch
            {
                'U' => Op.Upper, 'L' => Op.Lower,
                'u' => Op.UpperNext, 'l' => Op.LowerNext, 'E' => Op.End,
                _ => Op.Literal
            };
            if (ops[count] != Op.Literal)
                continue;

            // Escape results never become new instructions, even for & and \.
            values[count] = (byte)(c switch
            {
                'a' => '\a', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', 'v' => '\v',
                'c' => index + 1 < source.Length ? Control(source[++index]) : '\\',
                'x' => Number(ref index, 16, 2),
                'd' => Number(ref index, 10, 3),
                'o' => Number(ref index, 8, 3),
                _ => c
            });
        }
        replacement = new SedReplacement(ops, values, count, mode);
        return true;

        static int Control(char c) => (c is >= 'a' and <= 'z' ? c - 32 : c) ^ 64;

        int Number(ref int index, int radix, int maxDigits)
        {
            var start = index;
            var value = 0;
            while (index - start < maxDigits && index + 1 < source.Length
                   && ShellEscapeDecoder.TryDigitValue(source[index + 1], radix, out var digit))
            {
                value = value * radix + digit;
                index++;
            }
            return index == start ? source[start] : value & 255;
        }
    }

    internal void Append(ByteMemoryBuilder output, ReadOnlySpan<byte> subject,
        ReadOnlySpan<UnixRegexCapture> captures, CancellationToken token)
    {
        if (_literalOnly)
        {
            output.Append(_values.AsSpan(0, _length));
            return;
        }
        // Both forms of case conversion expire at the end of each match.
        var ongoing = Conversion.None;
        var next = Conversion.None;
        for (var index = 0; index < _length;)
        {
            var start = index++;
            switch (_ops[start])
            {
                case Op.Literal:
                    while (index < _length && _ops[index] == Op.Literal)
                        index++;
                    Emit(_values.AsSpan(start, index - start));
                    break;
                case Op.Capture:
                    var capture = captures[_values[start]];
                    if (capture.Success)
                        Emit(subject.Slice(capture.ByteIndex, capture.ByteLength));
                    break;
                case Op.Upper: ongoing = Conversion.Upper; next = Conversion.None; break;
                case Op.Lower: ongoing = Conversion.Lower; next = Conversion.None; break;
                case Op.UpperNext: next = Conversion.Upper; break;
                case Op.LowerNext: next = Conversion.Lower; break;
                case Op.End: next = ongoing = Conversion.None; break;
            }
        }

        void Emit(ReadOnlySpan<byte> bytes)
        {
            if (next == Conversion.None && ongoing == Conversion.None)
            {
                output.Append(bytes);
                return;
            }
            Span<byte> encoded = stackalloc byte[4];
            var remaining = 0;
            while (!bytes.IsEmpty)
            {
                var conversion = next == Conversion.None ? ongoing : next;
                if (conversion == Conversion.None)
                {
                    output.Append(bytes);
                    return;
                }
                if (--remaining <= 0)
                {
                    token.ThrowIfCancellationRequested();
                    remaining = 4096;
                }
                next = Conversion.None;
                if (bytes[0] < 128 || _mode == UnixRegexTextMode.Bytes)
                {
                    var value = bytes[0];
                    if (conversion == Conversion.Upper ? char.IsAsciiLetterLower((char)value) : char.IsAsciiLetterUpper((char)value))
                        value ^= 32;
                    output.Append(value);
                    bytes = bytes[1..];
                }
                else if (Rune.DecodeFromUtf8(bytes, out var rune, out var size) == OperationStatus.Done)
                {
                    var converted = conversion == Conversion.Upper ? Rune.ToUpperInvariant(rune) : Rune.ToLowerInvariant(rune);
                    output.Append(encoded[..converted.EncodeToUtf8(encoded)]);
                    bytes = bytes[size..];
                }
                else
                {
                    output.Append(bytes[0]);
                    bytes = bytes[1..];
                }
            }
        }
    }
}
