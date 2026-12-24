using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    // A count literal cannot contain LF. Resume after the matching line, even with multiple hits.
    private static int CountMatchingLines(ReadOnlySpan<byte> remaining, ReadOnlySpan<byte> literal, CancellationToken token)
    {
        var count = 0;
        while (!remaining.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            var hit = remaining.IndexOf(literal);
            if (hit < 0) break;
            count++;
            remaining = remaining[(hit + literal.Length)..];
            var end = remaining.IndexOf((byte)'\n');
            if (end < 0) break;
            remaining = remaining[(end + 1)..];
        }
        return count;
    }

    private async Task<SearchOutcome> SearchCountOrMultilineAsync(
        IShellHost host,
        ShellDiagnosticWriter diagnostics,
        SearchRecords reader,
        EncodingLineReader input,
        InputName path,
        PatternSet patterns,
        SearchBudget budget,
        SearchOutput groups,
        bool searchAsBinary,
        CancellationToken cancellationToken)
    {
        // These modes own one input at a time; nothing survives its search.
        using var inputMemory = budget.BeginTemporaryAllocation();
        if (_args.Multiline)
        {
            var content = await reader.ReadToEndAsync().ConfigureAwait(false);
            // Whole-input matching must not mistake a failed prefix for a complete file.
            if (input.ReadError is { } multilineError)
            {
                var output = await ReportReadErrorAsync(diagnostics, path.Display, multilineError, cancellationToken).ConfigureAwait(false);
                return new SearchOutcome(false, true, output);
            }
            if (SkipBinary(path, input.NulOffset))
                return new SearchOutcome(_args.ListFilesWithoutMatch, false, DescriptorWriteResult.Open);
            if (input.NulOffset.HasValue)
            {
                searchAsBinary |= !_args.JsonOutput;
                if (input.Streaming)
                {
                    budget.Charge(content.Length);
                    var framed = content.ToArray();
                    framed.AsSpan().Replace((byte)0, (byte)'\n');
                    content = framed;
                }
            }
            return await SearchMultilineAsync(content).ConfigureAwait(false);
        }

        var literal = _args.Count && !_args.OnlyMatching && !_args.InvertMatch && !QuietSearch &&
            !ListsFilesByMatch && !_args.StopOnNonmatch && _maxMatches == 0 && groups.Stats == null
            ? patterns.CountLiteral : default;
        var stop = StopState.Waiting;
        var matchingLines = 0;
        var complete = false;
        if (!literal.IsEmpty && !input.Streaming && !_args.JsonOutput)
            (matchingLines, complete) = await input.CountFilePrefixAsync(literal, cancellationToken).ConfigureAwait(false);
        var count = matchingLines;
        while (!complete && !await reader.ReachedEof().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (SkipBinary(path, input.NulOffset))
                break;
            if (!literal.IsEmpty && reader.TakeTextBatch() is { IsEmpty: false } batch)
            {
                var matches = CountMatchingLines(batch.Span, literal.Span, cancellationToken);
                matchingLines += matches;
                count += matches;
                continue;
            }
            using var lineMemory = budget.BeginTemporaryAllocation();
            var line = reader.ReadRecord();
            budget.AddLine(line.Length);
            var occurrences = !_args.InvertMatch && (groups.Stats != null
                || _args.OnlyMatching && !QuietSearch && !ListsFilesByMatch)
                ? patterns.CountMatches(line, cancellationToken)
                : IsLineMatch(line, patterns, cancellationToken) ? 1 : 0;
            if (ShouldStop(ref stop, occurrences != 0, input, reader.BytesSearched))
                break;
            if (occurrences == 0)
                continue;
            matchingLines++;
            groups.Stats?.Add(1, occurrences);
            if (groups.Stats == null && (QuietSearch || ListsFilesByMatch))
                break;
            count += _args.OnlyMatching ? occurrences : 1;
            if (_maxMatches > 0 && matchingLines >= _maxMatches)
                break;
        }
        if (input.ReadError is { } error)
        {
            var output = await ReportReadErrorAsync(diagnostics, path.Display, error, cancellationToken).ConfigureAwait(false);
            if (!output.CanAcceptMore || matchingLines == 0)
                return new SearchOutcome(matchingLines > 0, true, output);
        }
        if (SkipBinary(path, input.NulOffset))
            return new SearchOutcome(_args.ListFilesWithoutMatch, input.HadReadError, DescriptorWriteResult.Open);
        var result = await FinishSummaryAsync(matchingLines > 0, count).ConfigureAwait(false);
        return result with { HadError = input.HadReadError };

        async Task<SearchOutcome> FinishSummaryAsync(bool matched, int matchCount)
        {
            if (_args.ListFilesWithoutMatch)
                matched = !matched;
            if (QuietSearch || _args.JsonOutput || !matched && !(_args.Count && _args.IncludeZero))
                return new SearchOutcome(matched, false, DescriptorWriteResult.Open);
            DescriptorWriteResult output;
            if (ListsFilesByMatch)
                output = await WriteFileNameAsync(host, path.Display, budget, cancellationToken).ConfigureAwait(false);
            else if (searchAsBinary && !_args.Count)
                output = await WriteBinaryMatchAsync(host, path, input.NulOffset, false, budget, cancellationToken).ConfigureAwait(false);
            else
            {
                using var outputMemory = budget.BeginTemporaryAllocation();

                var writer = budget.GetOutput(host, _stdOut, cancellationToken);
                if (path.ShowPrefix)
                {
                    await WritePathAsync(writer, path.Display).ConfigureAwait(false);
                    await writer.WriteByteAsync(_args.Null ? (byte)0 : (byte)':').ConfigureAwait(false);
                }
                await writer.WriteIntegerAsync(matchCount).ConfigureAwait(false);
                await writer.WriteAsync(RecordEnd).ConfigureAwait(false);
                await writer.FlushAsync().ConfigureAwait(false);
                output = writer.Result;
            }
            return new SearchOutcome(matched, false, output);
        }

        async Task<SearchOutcome> SearchMultilineAsync(ReadOnlyMemory<byte> content)
        {
            if (groups.Stats == null && !_args.InvertMatch && (QuietSearch || ListsFilesByMatch || searchAsBinary && !_args.Count))
            {
                var matched = false;
                patterns.VisitMatches(content, MatchTraversal.Occurrences, cancellationToken, MatchStartLimit.Unbounded, span =>
                {
                    matched = !content.IsEmpty && (span.Start < content.Length || content.Span[^1] != Terminator);
                    return matched ? MatchStartLimit.Stop : MatchStartLimit.Unbounded;
                });
                return await FinishSummaryAsync(matched, 0).ConfigureAwait(false);
            }
            // Match spans arrive in order. Count crossed delimiters instead of retaining
            // metadata for every input line, including lines before a late match.
            var summary = QuietSearch || ListsFilesByMatch || _args.Count || searchAsBinary;
            var onlyMatching = _args.OnlyMatching && !_args.InvertMatch && !_args.JsonOutput;
            var selectMultilineMatches = !_args.InvertMatch && patterns.UsesMultilineRegexSearch;
            var useSpans = _args.JsonOutput || _replacement != null || PrintEachMatch;
            var highlight = Color && !onlyMatching && !useSpans && !summary;
            var recountMatches = selectMultilineMatches && (summary || onlyMatching || useSpans || groups.Stats != null);
            var traversal = selectMultilineMatches ? MatchTraversal.MultilineSelection
                : _args.InvertMatch && patterns.UsesMultilineRegexSearch ? MatchTraversal.InvertedLineSelection
                : MatchTraversal.Occurrences;
            var retainSelectedLines = !summary && (!onlyMatching || HasContext || _args.Passthru || useSpans);
            var selected = new List<(int Line, int? Column)>();
            var accepted = new List<MatchSpan>();
            var pendingMatchLines = new MatchSpan(0, 0);
            var selectionMatchCount = 0;
            var currentByte = 0;
            var currentLine = 0;
            var previousStartLine = -1;
            var lastMatchedLine = -1;
            var startLineCount = 0;
            var acceptedCount = 0;
            var matchedLineCount = 0;
            var limitLineCount = 0;
            var limitLineEnd = 0;
            var positiveLimitReached = false;
            var selectedLimit = groups.Stats == null && (QuietSearch || ListsFilesByMatch) ? 1 : _maxMatches;
            var matchStartLimit = _args.InvertMatch && selectedLimit > 0
                ? LimitToFirstLines(selectedLimit)
                : MatchStartLimit.Unbounded;
            patterns.VisitMatches(content, traversal, cancellationToken, matchStartLimit, span =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                // A trailing delimiter does not create another searchable line.
                if (content.IsEmpty || span.Start == content.Length && content.Span[^1] == Terminator)
                    return matchStartLimit;
                if (span.Length == 0 && span.Start == content.Length && acceptedCount > 0
                    && !selectMultilineMatches && !_args.InvertMatch && (_args.Count || _args.OnlyMatching))
                    return matchStartLimit;
                var startLine = currentLine + content.Span[currentByte..span.Start].Count(Terminator);
                if (startLine != previousStartLine)
                {
                    previousStartLine = startLine;
                    startLineCount++;
                }
                // Count every occurrence starting within the selected lines, but
                // a later match cannot extend output past their frozen end.
                if (positiveLimitReached)
                    span = span with { Length = Math.Min(span.Length, limitLineEnd - span.Start) };
                if (!selectMultilineMatches || highlight && !recountMatches)
                    AcceptOccurrence(span);
                var lastByte = span.Length == 0 ? span.Start : span.Start + span.Length - 1;
                var lastLine = startLine + content.Span[span.Start..lastByte].Count(Terminator);
                if (recountMatches)
                    IncludeMatchingLines(span.Start, lastByte);
                var firstNewLine = Math.Max(startLine, lastMatchedLine + 1);
                matchedLineCount += Math.Max(0, lastLine - firstNewLine + 1);
                if (_args.InvertMatch)
                    AddSelectedLines(lastMatchedLine + 1, startLine - 1, null);
                else if (firstNewLine <= lastLine)
                {
                    // A match spanning several records reports its initial column on every line.
                    int? column = _args.Column && retainSelectedLines && !onlyMatching
                        ? span.Start - content.Span[..span.Start].LastIndexOf(Terminator) : null;
                    AddSelectedLines(firstNewLine, lastLine, column);
                }
                lastMatchedLine = Math.Max(lastMatchedLine, lastLine);
                currentByte = lastByte;
                currentLine = lastLine;
                if (selectMultilineMatches)
                {
                    selectionMatchCount++;
                    // Selection stops at the limit. Counting and -o subsequently
                    // rediscover occurrences within the selected lines, in full context.
                    if (_maxMatches > 0 && selectionMatchCount >= _maxMatches)
                        return MatchStartLimit.Stop;
                }
                else if (_args.InvertMatch && selectedLimit > 0)
                    // Extend the prefix for each excluded line until it can contain
                    // enough selected lines. A failed bounded search proves that gap.
                    matchStartLimit = LimitToFirstLines((long)selectedLimit + matchedLineCount);
                else if (!_args.InvertMatch && !positiveLimitReached && _maxMatches > 0
                    && (patterns.MultilineCountsOccurrences ? acceptedCount : startLineCount) >= _maxMatches)
                {
                    // Multiline matching limits occurrences; line-optimized matching
                    // limits matching lines. Both retain the final match's full lines.
                    positiveLimitReached = true;
                    matchStartLimit = LimitToFirstLines(lastLine + 1L);
                }
                return matchStartLimit;
            });
            if (recountMatches)
                FlushMatchingLines();

            void AcceptOccurrence(MatchSpan span)
            {
                acceptedCount++;
                if ((onlyMatching || useSpans || highlight) && !summary)
                {
                    budget.Charge(32);
                    accepted.Add(span);
                }
            }

            void IncludeMatchingLines(int firstByte, int lastByte)
            {
                // Merge adjacent selected lines into one range. Summaries retain
                // only this pending range, even for inputs with millions of lines.
                var end = pendingMatchLines.Start + pendingMatchLines.Length;
                if (firstByte >= end)
                {
                    var lineStart = end + content.Span[end..firstByte].LastIndexOf(Terminator) + 1;
                    if (lineStart > end)
                        FlushMatchingLines();
                    if (pendingMatchLines.Length == 0)
                        pendingMatchLines = new MatchSpan(lineStart, 0);
                }
                if (lastByte >= pendingMatchLines.Start + pendingMatchLines.Length)
                {
                    var newline = content.Span[lastByte..].IndexOf(Terminator);
                    var lineEnd = newline < 0 ? content.Length : lastByte + newline + 1;
                    pendingMatchLines = pendingMatchLines with { Length = lineEnd - pendingMatchLines.Start };
                }
            }

            void FlushMatchingLines()
            {
                if (pendingMatchLines.Length == 0)
                    return;
                var previousCount = acceptedCount;
                var end = pendingMatchLines.Start + pendingMatchLines.Length;
                var limit = new MatchStartLimit(end - 1);
                patterns.VisitRegexMatches(content, pendingMatchLines.Start, MatchTraversal.Occurrences,
                    cancellationToken, limit, span =>
                    {
                        AcceptOccurrence(span with { Length = Math.Min(span.Length, end - span.Start) });
                        return limit;
                    });
                // Selection may depend on the suffix boundary (for example $ at
                // EOF). Like ripgrep, retain the selected range when rematching fails.
                if (acceptedCount == previousCount)
                    AcceptOccurrence(pendingMatchLines);
                pendingMatchLines = new MatchSpan(0, 0);
            }

            MatchStartLimit LimitToFirstLines(long lineCount)
            {
                // Requested prefixes only grow. Keep their end, not a line-start array.
                while (limitLineCount < lineCount && limitLineEnd < content.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var newline = content.Span[limitLineEnd..].IndexOf(Terminator);
                    limitLineEnd = newline < 0 ? content.Length : limitLineEnd + newline + 1;
                    limitLineCount++;
                }
                return new MatchStartLimit(limitLineEnd < content.Length ? limitLineEnd - 1 : content.Length);
            }

            var totalLines = content.Span.Count(Terminator)
                + (!content.IsEmpty && content.Span[^1] != Terminator ? 1 : 0);
            var selectedCount = _args.InvertMatch ? totalLines - matchedLineCount : matchedLineCount;
            // Deliberate difference from ripgrep's multiline PCRE path: -v -m
            // limits selected lines, rather than stopping exclusions and emitting
            // the remaining input, which can exceed -m and include matching lines.
            if (_args.InvertMatch && selectedLimit > 0)
                selectedCount = Math.Min(selectedCount, selectedLimit);
            var hasMatch = selectedCount > 0;
            groups.Stats?.Add(selectedCount, _args.InvertMatch ? (summary ? selectedCount : 0) : acceptedCount);
            if (summary)
            {
                // Inverted summaries count selected lines, without rematching those
                // lines to count occurrences as ripgrep's multiline printer does.
                var matchCount = _args.InvertMatch ? selectedCount
                    : _args.OnlyMatching || patterns.MultilineCountsOccurrences ? acceptedCount : startLineCount;
                return await FinishSummaryAsync(hasMatch, matchCount).ConfigureAwait(false);
            }
            if (!hasMatch && !_args.Passthru)
                return new SearchOutcome(false, false, DescriptorWriteResult.Open);
            if (_args.InvertMatch)
                AddSelectedLines(lastMatchedLine + 1, totalLines - 1, null);

            void AddSelectedLines(int first, int last, int? column)
            {
                if (!retainSelectedLines)
                    return;
                for (var line = first; line <= last; line++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_args.InvertMatch && selectedLimit > 0 && selected.Count >= selectedLimit)
                        break;
                    budget.AddLine(0);
                    selected.Add((line, column));
                }
            }

            var output = DescriptorWriteResult.Open;
            var lastSelectedLine = _args.Passthru ? totalLines - 1 : onlyMatching ? lastMatchedLine : selected[^1].Line;
            var outputLineCount = (int)Math.Min(totalLines, (long)lastSelectedLine + _afterContext + 1);
            var start = 0;
            var selectedIndex = 0;
            var occurrenceIndex = 0;
            var colorIndex = 0;
            var occurrenceColumn = 0;
            for (var line = 0; line < outputLineCount && output.CanAcceptMore; line++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var newline = content.Span[start..].IndexOf(Terminator);
                var end = newline < 0 ? content.Length : start + newline + 1;
                var isSelected = selectedIndex < selected.Count && selected[selectedIndex].Line == line;
                if (isSelected)
                    selectedIndex++;

                // Combine lines joined by a match so an event or replacement
                // sees the whole span, including any delimiters consumed.
                if (useSpans)
                {
                    var first = occurrenceIndex;
                    var firstLine = line;
                    while (occurrenceIndex < accepted.Count)
                    {
                        var span = accepted[occurrenceIndex];
                        if (span.Start >= end && !(span.Start == content.Length && end == content.Length))
                            break;
                        cancellationToken.ThrowIfCancellationRequested();
                        occurrenceIndex++;
                        var matchEnd = span.Start + span.Length;
                        if (matchEnd < end || matchEnd == end && (_replacement == null || groups.Events != null ||
                            end == content.Length || occurrenceIndex == accepted.Count))
                            continue;
                        if (matchEnd == end)
                        {
                            // A consumed delimiter can join this match to the next
                            // selected line. Keep the two in one replacement buffer.
                            var nextLine = content.Span[end..].IndexOf(Terminator);
                            var nextEnd = nextLine < 0 ? content.Length : end + nextLine + 1;
                            if (accepted[occurrenceIndex].Start < nextEnd)
                            {
                                end = nextEnd;
                                line++;
                            }
                            continue;
                        }
                        var lastByte = matchEnd - 1;
                        line += 1 + content.Span[end..lastByte].Count(Terminator);
                        var next = content.Span[lastByte..].IndexOf(Terminator);
                        end = next < 0 ? content.Length : lastByte + next + 1;
                    }
                    var before = selectedIndex < selected.Count && selected[selectedIndex].Line - firstLine <= _beforeContext;
                    var after = selectedIndex > 0 && firstLine - selected[selectedIndex - 1].Line <= _afterContext;
                    while (selectedIndex < selected.Count && selected[selectedIndex].Line <= line)
                        selectedIndex++;
                    if (isSelected || before || after || _args.Passthru)
                    {
                        var kind = isSelected ? LineKind.Matching : LineKind.Context;
                        int? column = _args.Column && isSelected && first < occurrenceIndex
                            ? accepted[first].Start - start + 1 : null;
                        var record = new LineInfo(firstLine + 1, content[start..end], kind, start, column);
                        using var cursor = RelativeMatches(first, occurrenceIndex, start).GetEnumerator();
                        var positioned = cursor.MoveNext() ? cursor : null;
                        if (groups.Events is { } events)
                            output = await events.WriteRecordAsync(record, positioned, line - firstLine + 1).ConfigureAwait(false);
                        else if (_replacement is { } replacement && positioned != null)
                            output = await WriteReplacementsAsync(host, path, record, groups, budget,
                                replacement, positioned, onlyMatching, patterns.MultilineCountsOccurrences, cancellationToken).ConfigureAwait(false);
                        else if (PrintEachMatch && positioned != null)
                            output = await WriteVimMatchesAsync(host, path, record, groups, budget,
                                positioned, patterns.MultilineCountsOccurrences, cancellationToken).ConfigureAwait(false);
                        else
                            output = await WriteOutputLineAsync(host, path, record, groups, budget, cancellationToken)
                                .ConfigureAwait(false);
                    }
                }
                // Without context, -o needs only the occurrences, not a second list of line numbers.
                else if (onlyMatching && (isSelected || !retainSelectedLines))
                {
                    if (occurrenceIndex < accepted.Count && accepted[occurrenceIndex].Start <= end)
                        await WriteOccurrencesAsync(line + 1, start, end).ConfigureAwait(false);
                }
                else if (isSelected)
                    await WriteLineAsync(line + 1, content[start..end], LineKind.Matching,
                        start, selected[selectedIndex - 1].Column).ConfigureAwait(false);
                else
                {
                    // A line shared by overlapping context groups is emitted just once.
                    var before = selectedIndex < selected.Count && selected[selectedIndex].Line - line <= _beforeContext;
                    var after = selectedIndex > 0 && line - selected[selectedIndex - 1].Line <= _afterContext;
                    if (before || after || _args.Passthru)
                        await WriteLineAsync(line + 1, content[start..end], LineKind.Context, start, null).ConfigureAwait(false);
                }
                start = end;
            }
            return new SearchOutcome(hasMatch, false, output);

            IEnumerable<MatchSpan> RelativeMatches(int first, int end, int offset)
            {
                for (var index = first; index < end; index++)
                {
                    var span = accepted[index];
                    yield return span with { Start = span.Start - offset };
                }
            }

            async ValueTask WriteOccurrencesAsync(int lineNumber, int start, int end)
            {
                var bodyEnd = content.Span[end - 1] == Terminator ? end - 1 : end;
                while (occurrenceIndex < accepted.Count && output.CanAcceptMore)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var span = accepted[occurrenceIndex];
                    if (span.Start > bodyEnd)
                        break;
                    if (span.Start >= start)
                        occurrenceColumn = span.Start - start + 1;
                    if (span.Length == 0)
                    {
                        if (patterns.PrintEmptyMultilineMatches)
                            await WriteLineAsync(lineNumber, ReadOnlyMemory<byte>.Empty, LineKind.OnlyMatching,
                                span.Start, occurrenceColumn).ConfigureAwait(false);
                        else if (span.Start == content.Length && accepted.Count == 1)
                            await WriteLineAsync(lineNumber, content[start..end], LineKind.OnlyMatching,
                                span.Start, occurrenceColumn).ConfigureAwait(false);
                    }
                    else
                    {
                        var first = Math.Max(start, span.Start);
                        var last = Math.Min(bodyEnd, span.Start + span.Length);
                        if (first < last)
                            await WriteLineAsync(lineNumber, content[first..last], LineKind.OnlyMatching,
                                span.Start, occurrenceColumn).ConfigureAwait(false);
                        // A match spanning several lines will contribute again on the next line.
                        if (span.Start + span.Length > end)
                            break;
                    }
                    occurrenceIndex++;
                }
            }

            async Task WriteLineAsync(int lineNumber, ReadOnlyMemory<byte> line, LineKind kind, long offset, int? column)
            {
                using var temporary = budget.BeginTemporaryAllocation();
                var record = new LineInfo(lineNumber, line, kind, offset, column);
                if (highlight && colorIndex < accepted.Count)
                {
                    var first = (int)offset;
                    var end = first + line.Length;
                    MatchCounts? ranges = null;
                    while (colorIndex < accepted.Count && accepted[colorIndex].Start < end)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var span = accepted[colorIndex];
                        var left = Math.Max(first, span.Start);
                        var right = Math.Min(end, span.Start + span.Length);
                        if (right > left)
                        {
                            ranges ??= new MatchCounts(true, budget);
                            ranges.Add(new MatchSpan(left - first, right - left));
                        }
                        if (span.Start + span.Length > end)
                            break;
                        colorIndex++;
                    }
                    ranges?.BeginPart(0, line.Length);
                    record = record with { Counts = ranges };
                }
                output = await WriteOutputLineAsync(host, path, record, groups, budget, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }
}
