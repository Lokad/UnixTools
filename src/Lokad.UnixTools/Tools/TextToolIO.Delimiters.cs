using System.Buffers;
using System.Text;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal static partial class TextToolIO
{
    public static bool TryDecodeDelimiterList(
        string delimiters,
        out ReadOnlyMemory<byte> decoded)
    {
        var encoded = ByteMemoryBuilder.CreateUnaccounted(delimiters.Length);
        var index = 0;
        while (index < delimiters.Length)
        {
            var value = delimiters[index];
            if (value != '\\')
            {
                index += AppendScalar(delimiters, index, encoded);
                continue;
            }

            if (index + 1 >= delimiters.Length)
            {
                decoded = ReadOnlyMemory<byte>.Empty;
                return false;
            }

            switch (delimiters[index + 1])
            {
                case '0':
                    encoded.Append(EmptyDelimiterSentinel);
                    index += 2;
                    break;
                case 'b':
                    encoded.Append((byte)'\b');
                    index += 2;
                    break;
                case 'v':
                    encoded.Append((byte)'\v');
                    index += 2;
                    break;
                case 'r':
                    encoded.Append((byte)'\r');
                    index += 2;
                    break;
                case 'f':
                    encoded.Append((byte)'\f');
                    index += 2;
                    break;
                case 'n':
                    encoded.Append((byte)'\n');
                    index += 2;
                    break;
                case 't':
                    encoded.Append((byte)'\t');
                    index += 2;
                    break;
                case '\\':
                    encoded.Append((byte)'\\');
                    index += 2;
                    break;
                default:
                    index++;
                    index += AppendScalar(delimiters, index, encoded);
                    break;
            }
        }

        decoded = encoded.ToMemory();
        return true;

        static int AppendScalar(string value, int scalarIndex, ByteMemoryBuilder destination)
        {
            var status = Rune.DecodeFromUtf16(
                value.AsSpan(scalarIndex),
                out var rune,
                out var charactersConsumed);
            if (status != OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                charactersConsumed = 1;
            }

            rune.EncodeToUtf8(destination.AppendSpan(rune.Utf8SequenceLength));
            return charactersConsumed;
        }
    }

    public static bool IsEmptyDelimiter(byte value) => value == EmptyDelimiterSentinel;

    private const byte EmptyDelimiterSentinel = byte.MaxValue;
}
