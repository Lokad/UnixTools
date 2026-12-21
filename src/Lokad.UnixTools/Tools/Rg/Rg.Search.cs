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
    private readonly record struct LineInfo(
        int LineNumber, ReadOnlyMemory<byte> Content, LineKind Kind, long ByteOffset, int? Column);

    private readonly record struct SearchOutcome(bool Matched, bool HadError, DescriptorWriteResult Output);
}
