using System.Text;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    // One compiled template per invocation. Insertions index the compacted literal
    // bytes, so each match can be expanded directly into the caller's budgeted buffer.
    private sealed class Replacement(ReadOnlyMemory<byte> literals, IReadOnlyList<int> insertions)
    {
        public static bool TryCompile(string value, out Replacement? replacement)
        {
            replacement = null;
            var bytes = Encoding.UTF8.GetBytes(value);
            var positions = new List<int>();
            var length = 0;
            for (var index = 0; index < bytes.Length; index++)
            {
                if (bytes[index] == '$' && index + 1 < bytes.Length)
                {
                    if (bytes[index + 1] == '$')
                    {
                        bytes[length++] = (byte)'$';
                        index++;
                        continue;
                    }
                    var braced = bytes[index + 1] == '{';
                    var start = index + (braced ? 2 : 1);
                    var end = start;
                    if (braced)
                    {
                        var close = bytes.AsSpan(start).IndexOf((byte)'}');
                        if (close >= 0)
                            end += close;
                    }
                    else
                    {
                        while (end < bytes.Length && (bytes[end] == '_' || char.IsAsciiLetterOrDigit((char)bytes[end])))
                            end++;
                    }
                    if (end > start)
                    {
                        if (bytes.AsSpan(start, end - start).ContainsAnyExcept((byte)'0'))
                            return false;
                        positions.Add(length);
                        index = braced ? end : end - 1;
                        continue;
                    }
                }
                bytes[length++] = bytes[index];
            }
            replacement = new Replacement(bytes.AsMemory(0, length), positions);
            return true;
        }

        public void Append(ByteMemoryBuilder buffer, ReadOnlyMemory<byte> match, CancellationToken token)
        {
            var start = 0;
            foreach (var position in insertions)
            {
                token.ThrowIfCancellationRequested();
                buffer.Append(literals[start..position]).Append(match);
                start = position;
            }
            buffer.Append(literals[start..]);
        }
    }

    private async ValueTask<DescriptorWriteResult> WriteReplacementsAsync(
        IShellHost host, InputName path, LineInfo line, SearchOutput groups, SearchBudget budget,
        Replacement replacement, IEnumerator<MatchSpan> positioned, bool onlyMatching, CancellationToken token)
    {
        using var buffer = new ByteMemoryBuilder(0, budget.MemoryBudget);
        var previousEnd = 0;
        var delta = 0L;
        var lineNumber = line.LineNumber;
        var result = DescriptorWriteResult.Open;
        do
        {
            token.ThrowIfCancellationRequested();
            var span = positioned.Current;
            if (span.Start == line.Content.Length)
            {
                if (previousEnd == 0)
                    return await WriteOutputLineAsync(host, path, line, groups, budget, token).ConfigureAwait(false);
                break;
            }
            if (onlyMatching && _args.Multiline)
                lineNumber += line.Content.Span[previousEnd..span.Start].Count(Terminator);
            if (!onlyMatching)
                buffer.Append(line.Content[previousEnd..span.Start]);
            replacement.Append(buffer, line.Content.Slice(span.Start, span.Length), token);
            previousEnd = span.Start + span.Length;
            if (onlyMatching)
            {
                var column = span.Start + delta;
                if (column >= int.MaxValue)
                    throw new ByteMemoryBuilder.LimitExceededException();
                var part = new LineInfo(lineNumber, buffer.ToMemory(), LineKind.OnlyMatching,
                    line.ByteOffset + column, (int)column + 1);
                result = await WritePartsAsync(part).ConfigureAwait(false);
                if (_args.Multiline)
                    lineNumber += part.Content.Span.Count(Terminator);
                delta += buffer.Length - span.Length;
                buffer.Truncate(0);
            }
        } while (result.CanAcceptMore && positioned.MoveNext());

        if (onlyMatching)
            return result;
        buffer.Append(line.Content[previousEnd..]);
        return await WritePartsAsync(line with { Content = buffer.ToMemory() }).ConfigureAwait(false);

        async ValueTask<DescriptorWriteResult> WritePartsAsync(LineInfo record)
        {
            while (_args.Multiline)
            {
                var next = record.Content.Span.IndexOf(Terminator) + 1;
                if (next == 0 || next == record.Content.Length)
                    break;
                var first = record with { Content = record.Content[..next] };
                var written = await WriteOutputLineAsync(host, path, first, groups, budget, token).ConfigureAwait(false);
                if (!written.CanAcceptMore)
                    return written;
                record = record with
                {
                    LineNumber = record.LineNumber + 1,
                    Content = record.Content[next..],
                    ByteOffset = onlyMatching ? record.ByteOffset : record.ByteOffset + next
                };
            }
            return await WriteOutputLineAsync(host, path, record, groups, budget, token).ConfigureAwait(false);
        }
    }
}
