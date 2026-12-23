using System;
using System.Threading;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private bool IsLineMatch(ReadOnlyMemory<byte> content, PatternSet patternSet, CancellationToken cancellationToken)
    {
        var matched = patternSet.IsMatch(content, cancellationToken);
        return _args.InvertMatch ? !matched : matched;
    }

    private enum StopState { Waiting, InvertedGap, Armed }

    // ripgrep's optimized inverted scan selects a run by locating the next
    // excluded record. That record is already consumed when stopping becomes
    // active, unless the run began in an earlier window (the encoding probe).
    // PCRE2 and passthru use the ordinary record-by-record scan.
    private bool ShouldStop(ref StopState state, bool selected, EncodingLineReader input, long consumed)
    {
        if (!_args.StopOnNonmatch)
            return false;
        if (state == StopState.Waiting && selected)
            state = _args.InvertMatch && !_args.UsePcre2 && !_args.Passthru && !input.InEncodingProbe(consumed)
                ? StopState.InvertedGap : StopState.Armed;
        if (selected || state == StopState.Waiting)
            return false;
        if (state == StopState.Armed)
            return true;
        state = StopState.Armed;
        return false;
    }

    private enum LineKind { Matching, Context, OnlyMatching }

    // Retain the original bytes: an added output LF must not change the column threshold.
    private readonly record struct LineInfo(
        int LineNumber, ReadOnlyMemory<byte> Content, LineKind Kind, long ByteOffset, int? Column)
    {
        public MatchCounts? Counts { get; init; }
        public int? HighlightIndex { get; init; }
    }

    private readonly record struct SearchOutcome(bool Matched, bool HadError, DescriptorWriteResult Output);
}
