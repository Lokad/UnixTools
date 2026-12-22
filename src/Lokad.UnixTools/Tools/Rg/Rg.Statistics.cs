using System.Diagnostics;
using System.Globalization;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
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

    // Input processing is serialized even when file loads overlap. Read the byte
    // counter on each input's own output buffer before releasing its budget.
    private sealed class TextStatistics
    {
        private readonly long _started = Stopwatch.GetTimestamp();
        private readonly Statistics _total = new();
        private long _fileStarted;
        private long _initialBytes;
        private long _initialLines;

        public void BeginSearch(long printed)
        {
            _fileStarted = Stopwatch.GetTimestamp();
            _initialBytes = printed;
            _initialLines = _total.MatchedLines;
        }

        public void EndSearch(long searched, long printed)
        {
            _total.Elapsed += Stopwatch.GetElapsedTime(_fileStarted);
            _total.Searches++;
            if (_initialLines != _total.MatchedLines)
                _total.SearchesWithMatch++;
            _total.BytesSearched += searched;
            _total.BytesPrinted += printed - _initialBytes;
        }

        public void Add(int lines, int occurrences)
        {
            _total.MatchedLines += lines;
            _total.Matches += occurrences;
        }

        public IEnumerable<MatchSpan> Count(IEnumerable<MatchSpan> matches, int length)
        {
            foreach (var span in matches)
            {
                if (span.Start < length)
                    _total.Matches++;
                yield return span;
            }
        }

        public async ValueTask<DescriptorWriteResult> WriteAsync(ShellOutputBuffer output)
        {
            var elapsed = Stopwatch.GetElapsedTime(_started);
            var text = string.Create(CultureInfo.InvariantCulture,
                $"\n{_total.Matches} matches\n{_total.MatchedLines} matched lines\n" +
                $"{_total.SearchesWithMatch} files contained matches\n{_total.Searches} files searched\n" +
                $"{_total.BytesPrinted} bytes printed\n{_total.BytesSearched} bytes searched\n" +
                $"{_total.Elapsed.TotalSeconds:F6} seconds spent searching\n{elapsed.TotalSeconds:F6} seconds total\n");
            await output.WriteUtf8Async(text.AsMemory()).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            return output.Result;
        }
    }
}
