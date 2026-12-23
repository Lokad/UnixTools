using System.Buffers;
using System.Text;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Controls which ASCII whitespace differences a line comparison ignores.</summary>
internal enum TextWhitespaceComparison
{
    Exact,
    IgnoreTabExpansion,
    IgnoreTrailing,
    IgnoreChange,
    IgnoreAll
}

/// <summary>Compares text records in place. Case and tab comparisons decode UTF-8.</summary>
internal sealed class DelimitedRecordEqualityComparer(
    TextWhitespaceComparison whitespaceComparison,
    bool stripTrailingCr,
    bool ignoreCase,
    int tabSize) : IEqualityComparer<DelimitedRecord>
{
    public static DelimitedRecordEqualityComparer Instance { get; } =
        new(TextWhitespaceComparison.Exact, stripTrailingCr: false, ignoreCase: false, tabSize: 8);

    public bool Equals(DelimitedRecord left, DelimitedRecord right)
    {
        // GNU diff's whitespace options also ignore a missing final LF when the
        // line contents match. Actual changes still retain newline diagnostics.
        if (whitespaceComparison is TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTabExpansion
            && left.HasTerminator != right.HasTerminator)
            return false;

        var leftContent = GetComparisonContent(left);
        var rightContent = GetComparisonContent(right);
        if (!ignoreCase && whitespaceComparison is TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTrailing)
            return leftContent.SequenceEqual(rightContent);

        var leftIndex = new Cursor();
        var rightIndex = new Cursor();
        while (true)
        {
            var leftValue = ReadComparisonValue(leftContent, ref leftIndex);
            var rightValue = ReadComparisonValue(rightContent, ref rightIndex);
            if (leftValue != rightValue)
                return false;
            if (leftValue < 0)
                return true;
        }
    }

    public int GetHashCode(DelimitedRecord record)
    {
        var hash = new HashCode();
        var content = GetComparisonContent(record);
        if (whitespaceComparison is TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTabExpansion)
            hash.Add(record.HasTerminator);
        if (!ignoreCase && whitespaceComparison is TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTrailing)
        {
            hash.AddBytes(content);
        }
        else
        {
            var index = new Cursor();
            long value;
            while ((value = ReadComparisonValue(content, ref index)) >= 0)
                hash.Add(value);
        }
        return hash.ToHashCode();
    }

    /// <summary>Returns the line as displayed, stripping one CR only before an input LF.</summary>
    public ReadOnlyMemory<byte> GetLineContent(DelimitedRecord record) =>
        stripTrailingCr && record.HasTerminator && !record.Content.IsEmpty
        && record.Content.Span[^1] == (byte)'\r'
            ? record.Content[..^1]
            : record.Content;

    private ReadOnlySpan<byte> GetComparisonContent(DelimitedRecord record)
    {
        var content = GetLineContent(record).Span;
        if (whitespaceComparison is not (TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTabExpansion))
        {
            while (!content.IsEmpty && AsciiByte.IsPosixWhitespace(content[^1]))
                content = content[..^1];
        }
        return content;
    }

    public bool IsBlank(DelimitedRecord record) => GetComparisonContent(record).IsEmpty;

    private struct Cursor
    {
        public int Index;
        public long Column;
    }

    private long ReadComparisonValue(ReadOnlySpan<byte> content, ref Cursor cursor)
    {
        if (whitespaceComparison == TextWhitespaceComparison.IgnoreTabExpansion)
        {
            if (cursor.Index == content.Length)
                return -1;
            var next = content[cursor.Index];
            if (next is (byte)' ' or (byte)'\t')
            {
                // A run compares and hashes as a single width, even for very
                // large tab stops. Keep it outside the range of scalar/byte tokens.
                var start = cursor.Column;
                do
                {
                    cursor.Column += content[cursor.Index++] == '\t' ? tabSize - cursor.Column % tabSize : 1;
                } while (cursor.Index < content.Length && content[cursor.Index] is (byte)' ' or (byte)'\t');
                return 0x110100L + cursor.Column - start;
            }
            if (next >= 0x80)
            {
                if (Rune.DecodeFromUtf8(content[cursor.Index..], out var scalar, out var length) == OperationStatus.Done)
                {
                    cursor.Column += TextDisplayWidth.GetWidth(scalar);
                    cursor.Index += length;
                    return ignoreCase ? Rune.ToLowerInvariant(scalar).Value : scalar.Value;
                }
                cursor.Column++;
                cursor.Index++;
                return 0x110000 + next;
            }
            cursor.Column = next switch
            {
                (byte)'\r' => 0,
                (byte)'\b' => Math.Max(0, cursor.Column - 1),
                _ => cursor.Column + 1
            };
        }
        ref var index = ref cursor.Index;
        while (index < content.Length)
        {
            var value = content[index++];
            if (ignoreCase && value >= 0x80)
            {
                if (Rune.DecodeFromUtf8(content[(index - 1)..], out var rune, out var length) != OperationStatus.Done)
                    return 0x110000 + value; // Malformed bytes are distinct from every scalar.
                index += length - 1;
                return Rune.ToLowerInvariant(rune).Value;
            }
            if (whitespaceComparison is TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTrailing or TextWhitespaceComparison.IgnoreTabExpansion
                || !AsciiByte.IsPosixWhitespace(value))
                return ignoreCase ? AsciiByte.ToLowerAscii(value) : value;
            if (whitespaceComparison == TextWhitespaceComparison.IgnoreAll)
                continue;

            while (index < content.Length && AsciiByte.IsPosixWhitespace(content[index]))
                index++;
            return (byte)' ';
        }
        return -1;
    }
}
