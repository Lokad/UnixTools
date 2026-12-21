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

    private enum LineKind { Matching, Context, OnlyMatching }

    // Retain the original bytes: an added output LF must not change the column threshold.
    private readonly struct LineInfo(int lineNumber, ReadOnlyMemory<byte> content, LineKind kind)
    {
        public int LineNumber { get; } = lineNumber;
        public LineKind Kind { get; } = kind;

        public ReadOnlyMemory<byte> Content { get; } = content;
    }

    private readonly record struct SearchOutcome(bool Matched, bool HadError, DescriptorWriteResult Output);
}
