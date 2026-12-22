using System.Diagnostics.CodeAnalysis;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools;

/// <summary>The regular expression syntax requested by the utility.</summary>
public enum UnixRegexSyntax
{
    Basic,
    Extended
}

/// <summary>The interpretation of the original pattern and subject bytes.</summary>
public enum UnixRegexTextMode
{
    /// <summary>Matches Unicode scalars in UTF-8. Malformed subject bytes remain unchanged outside matches.</summary>
    Utf8,
    /// <summary>Matches individual bytes, following the C locale's character interpretation.</summary>
    Bytes
}

/// <summary>Compiles regular expressions for Unix utilities. The application owns the engine.</summary>
/// <remarks>Implementations must support concurrent compilation and account for retained regex
/// storage and match workspace through the borrowed budget. Use LF as the only line terminator.
/// Commands prepare their own argument escapes before compilation. Borrowed byte input remains valid
/// for the call only. Providers own any retained copy of a pattern or compiled program.</remarks>
public interface IUnixRegexEngine
{
    /// <summary>Compiles a BRE or ERE. Returns false and a null handle for invalid or unsupported syntax.</summary>
    /// <remarks>When dotMatchesNewline is true, dot includes embedded LF and the end anchor
    /// matches the end of the entire subject. Otherwise the caller supplies individual LF-free records.</remarks>
    bool TryCompile(ReadOnlySpan<byte> pattern, UnixRegexSyntax syntax, UnixRegexTextMode textMode,
        bool dotMatchesNewline, IMemoryBudget memoryBudget,
        CancellationToken cancellationToken, [NotNullWhen(true)] out IUnixCompiledRegex? compiledPattern);
}

/// <summary>Optional support for case-insensitive matching in the selected BRE or ERE dialect.</summary>
public interface IUnixCaseInsensitiveRegexEngine : IUnixRegexEngine
{
    /// <summary>Compiles with case folding while retaining the original subject and capture byte ranges.</summary>
    /// <remarks>Use the same ownership, syntax, cancellation and limit rules as
    /// <see cref="IUnixRegexEngine.TryCompile"/>. Do not rewrite the subject to change its case.</remarks>
    bool TryCompileIgnoreCase(ReadOnlySpan<byte> pattern, UnixRegexSyntax syntax, UnixRegexTextMode textMode,
        bool dotMatchesNewline, IMemoryBudget memoryBudget,
        CancellationToken cancellationToken, [NotNullWhen(true)] out IUnixCompiledRegex? compiledPattern);
}

/// <summary>A whole match or capture as a byte range. Absent groups have Success false.</summary>
public readonly record struct UnixRegexCapture(bool Success, int ByteIndex, int ByteLength);

/// <summary>Consumes borrowed capture ranges. Return false to stop scanning.</summary>
public delegate bool UnixRegexMatchVisitor<TState>(ReadOnlySpan<UnixRegexCapture> captures, ref TState state);

/// <summary>A compiled pattern owned by one command execution.</summary>
/// <remarks>Use the operation token for cancellation. Signal match limits with
/// <see cref="UnixRegexMatchLimitException"/>. Disposal releases provider-owned storage.</remarks>
public interface IUnixCompiledRegex : IDisposable
{
    /// <summary>Tests whether the expression matches the subject.</summary>
    bool IsMatch(ReadOnlySpan<byte> subject, CancellationToken cancellationToken);

    /// <summary>Visits non-overlapping matches in scan order, including empty matches.</summary>
    /// <remarks>Each visit supplies ten ranges. Slot zero is the whole match and slots one through nine
    /// are numbered captures. Absent or undefined captures have Success false. Ranges are relative to
    /// the complete subject. A zero-width match participates with length zero. Respect early termination,
    /// and advance after an empty match according to the selected text mode. In UTF-8 mode, match and
    /// capture boundaries must preserve complete scalars. A provider that requires valid UTF-8 must
    /// check its precondition before matching and handle malformed input explicitly.</remarks>
    void VisitMatches<TState>(ReadOnlyMemory<byte> subject, ref TState state,
        UnixRegexMatchVisitor<TState> visitor, CancellationToken cancellationToken);
}

/// <summary>Signals a provider limit during regex matching.</summary>
public sealed class UnixRegexMatchLimitException : Exception
{
    /// <summary>Creates a limit signal without provider-specific details.</summary>
    public UnixRegexMatchLimitException() : base("Regular expression match limit exceeded.") { }
}
