using System.Diagnostics.CodeAnalysis;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools;

/// <summary>Compiles search patterns for grep and rg. Fixed strings bypass this provider.</summary>
/// <remarks>Providers must support concurrent compilation. Compiled handles belong to one command.
/// The command lends its memory budget until the handle is disposed. Return single-line
/// compilation errors without a command prefix. Throw
/// <see cref="UnixSearchRegexException"/> on matching failures and honor the operation token.</remarks>
public interface IUnixSearchRegexEngine
{
    /// <summary>Compiles grep expressions in the selected syntax.</summary>
    bool TryCompileGrep(IReadOnlyList<ReadOnlyMemory<byte>> patterns, GrepRegexOptions options,
        IMemoryBudget memoryBudget, CancellationToken cancellationToken,
        [NotNullWhen(true)] out IGrepRegex? compiled, out string error);

    /// <summary>Compiles rg expressions with the resolved case and multiline settings.</summary>
    bool TryCompileRg(IReadOnlyList<ReadOnlyMemory<byte>> patterns, RgRegexOptions options,
        IMemoryBudget memoryBudget, CancellationToken cancellationToken,
        [NotNullWhen(true)] out IRgRegex? compiled, out string error);
}

/// <summary>Expression syntax selected by grep.</summary>
public enum GrepRegexSyntax
{
    Basic,
    Extended,
    Perl
}

/// <summary>Matching requirements, including whether grep -o needs individual matches.</summary>
public readonly record struct GrepRegexOptions(
    GrepRegexSyntax Syntax, bool IgnoreCase, bool WordMatch, bool WholeLine, bool ExtractMatches);

/// <summary>Compiled expressions evaluated one record at a time.</summary>
public interface IGrepRegex : IDisposable
{
    bool IsMatch(ReadOnlyMemory<byte> record, CancellationToken cancellationToken);

    /// <summary>The record is borrowed until the returned cursor is disposed.
    /// Finish and dispose one cursor before searching another record.</summary>
    IGrepMatches FindMatches(ReadOnlyMemory<byte> record, CancellationToken cancellationToken);
}

/// <summary>Optional acceleration for compiled grep expressions that can count a window without per-record failures.</summary>
/// <remarks>Each record ends with the supplied byte. The window ends at a record boundary and is
/// borrowed only for this call. Count each matching record once, excluding the terminator from its
/// subject. Return false without side effects to request normal record processing, including when
/// matching can fail. Honor cancellation.</remarks>
public interface IGrepRecordCounter
{
    bool TryCountMatchingRecords(ReadOnlySpan<byte> window, byte terminator,
        CancellationToken cancellationToken, out int matches);
}

/// <summary>Non-overlapping grep -o results in input order.</summary>
public interface IGrepMatches : IDisposable
{
    /// <summary>True even if the only matches are empty.</summary>
    bool IsMatch { get; }

    /// <summary>Returns the next nonempty match. Its bytes remain valid until the next call or disposal.</summary>
    /// <remarks>Return slices of the borrowed input record to support grep -bo. A copied
    /// match does not identify an unambiguous offset and causes that mode to report an error.</remarks>
    bool TryGetNext(out ReadOnlyMemory<byte> match);
}

/// <summary>Matching requirements for rg, after resolving smart case.</summary>
public readonly record struct RgRegexOptions(
    bool UsePcre2, bool Multiline, bool CountOnlyMatching, bool IgnoreCase, bool WordMatch)
{
    /// <summary>When multiline search is active, let dot match newlines by default. Inline
    /// modifiers can override this. Providers lacking this mode should return a compilation error.</summary>
    public bool MultilineDotall { get; init; }

    /// <summary>Recognize CR, LF and CRLF boundaries for anchors and dots without changing byte offsets.</summary>
    public bool Crlf { get; init; }

    /// <summary>Records end at NUL. A literal LF can occur within a single record.</summary>
    public bool NullData { get; init; }
}

/// <summary>How rg advances through matches, including empty matches at line boundaries.</summary>
public enum MatchTraversal
{
    Occurrences,
    MultilineSelection,
    InvertedLineSelection
}

/// <summary>A byte range in the original subject.</summary>
public readonly record struct MatchSpan(int Start, int Length);

/// <summary>Bounds where a match may start, while retaining the full subject for lookaround
/// and word boundaries. A caller may extend the limit after each returned match.</summary>
public readonly record struct MatchStartLimit(int InclusiveOffset)
{
    public static MatchStartLimit Unbounded => new(int.MaxValue);
    public static MatchStartLimit Stop => new(-1);
}

/// <summary>Compiled expressions for line and multiline searches.</summary>
public interface IRgRegex : IDisposable
{
    bool MultilineCountsOccurrences { get; }
    bool PrintEmptyMultilineMatches { get; }

    /// <summary>Enumerates byte ranges from searchStart. Read the inclusive start limit after each match.</summary>
    /// <remarks>The full subject remains available for lookaround. A multiline selection can
    /// start a nested occurrence search on the same handle. Release borrowed input when iteration ends.</remarks>
    IEnumerable<MatchSpan> EnumerateMatches(ReadOnlyMemory<byte> content, int searchStart,
        MatchTraversal traversal, CancellationToken cancellationToken, Func<MatchStartLimit> getLimit);
}

/// <summary>A provider failure while searching a subject.</summary>
public sealed class UnixSearchRegexException : Exception
{
    public UnixSearchRegexException(string message) : base(message) { }
    public UnixSearchRegexException(string message, Exception innerException) : base(message, innerException) { }
}
