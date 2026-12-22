using System.Diagnostics;
using System.Globalization;
using System.Text.Unicode;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    // One writer per invocation. Searches may prefetch concurrently but publish in
    // input order. Borrow each record and its match cursor only until the write completes.
    private sealed class JsonEvents(
        RgArgs args, Replacement? replacement, IShellHost host, FileDescriptor descriptor, SearchBudget budget, CancellationToken token)
    {
        private readonly long _started = Stopwatch.GetTimestamp();
        private readonly Statistics _total = new();
        private readonly Statistics _file = new();
        private InputName _name;
        private long _fileStarted;
        private long _initialBytes;
        private bool _began;
        private ShellOutputBuffer Output => budget.GetOutput(host, descriptor, token);

        internal void BeginSearch(InputName name)
        {
            _name = name;
            _began = false;
            _fileStarted = Stopwatch.GetTimestamp();
            _file.MatchedLines = 0;
            _file.Matches = 0;
        }

        // A non-null cursor is already positioned on the first submatch. Consuming it
        // here avoids rescanning lines or retaining a list proportional to match density.
        internal async ValueTask<DescriptorWriteResult> WriteRecordAsync(
            LineInfo line, IEnumerator<MatchSpan>? positioned, int lineCount)
        {
            var context = line.Kind == LineKind.Context;
            if (positioned?.Current.Start == line.Content.Length)
                positioned = null;
            if (!context)
                _file.MatchedLines += lineCount;
            if (args.Quiet)
            {
                if (!context && positioned != null)
                {
                    do
                    {
                        token.ThrowIfCancellationRequested();
                        _file.Matches++;
                    } while (positioned.MoveNext());
                }
                return DescriptorWriteResult.Open;
            }
            if (!_began)
                await WriteBeginAsync().ConfigureAwait(false);
            await WriteHeaderAsync(context ? "context" : "match").ConfigureAwait(false);
            await WriteAsync(",\"lines\":").ConfigureAwait(false);
            await WriteDataAsync(line.Content).ConfigureAwait(false);
            await WriteAsync(",\"line_number\":").ConfigureAwait(false);
            if (args.NoLineNumber)
                await WriteAsync("null").ConfigureAwait(false);
            else
                await Output.WriteIntegerAsync(line.LineNumber).ConfigureAwait(false);
            await WriteAsync(",\"absolute_offset\":").ConfigureAwait(false);
            await Output.WriteIntegerAsync(line.ByteOffset).ConfigureAwait(false);
            await WriteAsync(",\"submatches\":[").ConfigureAwait(false);
            if (positioned != null && Output.IsOpen)
            {
                using var buffer = replacement == null ? null : new ByteMemoryBuilder(0, budget.MemoryBudget);
                var first = true;
                do
                {
                    token.ThrowIfCancellationRequested();
                    var span = positioned.Current;
                    if (span.Start == line.Content.Length)
                        break;
                    if (!context)
                        _file.Matches++;
                    await WriteAsync(first ? "{\"match\":" : ",{\"match\":").ConfigureAwait(false);
                    first = false;
                    var match = line.Content.Slice(span.Start, span.Length);
                    await WriteDataAsync(match).ConfigureAwait(false);
                    if (replacement != null && buffer != null)
                    {
                        buffer.Truncate(0);
                        replacement.Append(buffer, match, token);
                        await WriteAsync(",\"replacement\":").ConfigureAwait(false);
                        await WriteDataAsync(buffer.ToMemory()).ConfigureAwait(false);
                    }
                    await WriteAsync(",\"start\":").ConfigureAwait(false);
                    await Output.WriteIntegerAsync(span.Start).ConfigureAwait(false);
                    await WriteAsync(",\"end\":").ConfigureAwait(false);
                    await Output.WriteIntegerAsync(span.Start + span.Length).ConfigureAwait(false);
                    await WriteAsync("}").ConfigureAwait(false);
                } while (Output.IsOpen && positioned.MoveNext());
            }
            await WriteAsync("]}}\n").ConfigureAwait(false);
            await Output.FlushAsync().ConfigureAwait(false);
            return Output.Result;
        }

        internal async ValueTask<DescriptorWriteResult> EndSearchAsync(long bytes, long? binaryOffset, bool matched)
        {
            if (matched && !_began && !args.Quiet)
            {
                // A policy-classified binary input must never expose its payload.
                await WriteBeginAsync().ConfigureAwait(false);
                await Output.FlushAsync().ConfigureAwait(false);
            }
            _file.Elapsed = Stopwatch.GetElapsedTime(_fileStarted);
            _file.Searches = 1;
            _file.SearchesWithMatch = matched ? 1 : 0;
            _file.BytesSearched = bytes;
            _file.BytesPrinted = _began ? Output.BytesWritten - _initialBytes : 0;
            _total.Add(_file);
            if (!_began)
                return DescriptorWriteResult.Open;
            await WriteHeaderAsync("end").ConfigureAwait(false);
            await WriteAsync(",\"binary_offset\":").ConfigureAwait(false);
            if (binaryOffset is { } offset)
                await Output.WriteIntegerAsync(offset).ConfigureAwait(false);
            else
                await WriteAsync("null").ConfigureAwait(false);
            return await WriteStatsAsync(_file).ConfigureAwait(false);
        }

        internal async ValueTask<DescriptorWriteResult> WriteSummaryAsync()
        {
            await WriteAsync("{\"type\":\"summary\",\"data\":{\"elapsed_total\":").ConfigureAwait(false);
            await WriteElapsedAsync(Stopwatch.GetElapsedTime(_started)).ConfigureAwait(false);
            return await WriteStatsAsync(_total).ConfigureAwait(false);
        }

        private async ValueTask WriteBeginAsync()
        {
            _began = true;
            _initialBytes = Output.BytesWritten;
            await WriteHeaderAsync("begin").ConfigureAwait(false);
            await WriteAsync("}}\n").ConfigureAwait(false);
        }

        private async ValueTask WriteHeaderAsync(string kind)
        {
            await WriteAsync("{\"type\":\"").ConfigureAwait(false);
            await WriteAsync(kind).ConfigureAwait(false);
            await WriteAsync("\",\"data\":{\"path\":").ConfigureAwait(false);
            await WriteDataAsync(_name.Display).ConfigureAwait(false);
        }

        private async ValueTask WriteDataAsync(ReadOnlyMemory<byte> data)
        {
            if (Utf8.IsValid(data.Span))
            {
                await WriteAsync("{\"text\":\"").ConfigureAwait(false);
                await Output.WriteJsonStringContentAsync(data).ConfigureAwait(false);
            }
            else
            {
                await WriteAsync("{\"bytes\":\"").ConfigureAwait(false);
                await Output.WriteBase64Async(data).ConfigureAwait(false);
            }
            await WriteAsync("\"}").ConfigureAwait(false);
        }

        private async ValueTask<DescriptorWriteResult> WriteStatsAsync(Statistics stats)
        {
            await WriteAsync(",\"stats\":{\"elapsed\":").ConfigureAwait(false);
            await WriteElapsedAsync(stats.Elapsed).ConfigureAwait(false);
            await WriteAsync(string.Create(CultureInfo.InvariantCulture,
                $",\"searches\":{stats.Searches},\"searches_with_match\":{stats.SearchesWithMatch}," +
                $"\"bytes_searched\":{stats.BytesSearched},\"bytes_printed\":{stats.BytesPrinted}," +
                $"\"matched_lines\":{stats.MatchedLines},\"matches\":{stats.Matches}")).ConfigureAwait(false);
            await WriteAsync("}}}\n").ConfigureAwait(false);
            await Output.FlushAsync().ConfigureAwait(false);
            return Output.Result;
        }

        private ValueTask WriteElapsedAsync(TimeSpan elapsed) =>
            WriteAsync(string.Create(CultureInfo.InvariantCulture,
                $"{{\"secs\":{elapsed.Ticks / TimeSpan.TicksPerSecond},\"nanos\":{elapsed.Ticks % TimeSpan.TicksPerSecond * 100},\"human\":\"{elapsed.TotalSeconds:F6}s\"}}"));

        private ValueTask WriteAsync(string value) => Output.WriteUtf8Async(value.AsMemory());

        private sealed class Statistics
        {
            public TimeSpan Elapsed;
            public long Searches;
            public long SearchesWithMatch;
            public long BytesSearched;
            public long BytesPrinted;
            public long MatchedLines;
            public long Matches;

            public void Add(Statistics file)
            {
                Elapsed += file.Elapsed;
                Searches += file.Searches;
                SearchesWithMatch += file.SearchesWithMatch;
                BytesSearched += file.BytesSearched;
                BytesPrinted += file.BytesPrinted;
                MatchedLines += file.MatchedLines;
                Matches += file.Matches;
            }
        }
    }
}
