using System.Diagnostics.CodeAnalysis;

namespace Lokad.UnixTools.Tools;

/// <summary>Empty patterns reuse the last expression evaluated, even across a branch or file boundary.</summary>
internal sealed class SedRegexHistory
{
    private IUnixCompiledRegex? _last;
    private int _available;
    internal ReadOnlyMemory<byte> Error { get; private set; }

    internal bool TrySelect(SedRegex? expression, SedReplacement? replacement,
        [NotNullWhen(true)] out IUnixCompiledRegex? compiled)
    {
        if (expression != null)
        {
            _last = expression.Compiled;
            // GNU sed validates captures when an address is reused by a
            // substitution. A prior substitution already has all nine slots.
            _available = replacement == null ? expression.Captures : 9;
        }
        compiled = _last;
        if (compiled == null)
        {
            Error = "sed: no previous regular expression\n"u8.ToArray();
            return false;
        }
        if (replacement != null && replacement.HighestReference > _available)
        {
            Error = SedMessages.ErrorInvalidBackreference;
            return false;
        }
        return true;
    }
}

internal sealed class SedExecutionContext(SedFiles files, SedRegexHistory regexes)
{
    internal SedRegexHistory Regexes { get; } = regexes;

    internal SedFiles Files { get; } = files;

    internal ReadOnlyMemory<byte> InputName { get; set; } = "-"u8.ToArray();

    internal long LineNumber { get; private set; }

    internal bool IsLastLine { get; private set; }

    internal bool ShouldPrint { get; private set; }

    internal bool IsDeleted { get; private set; }

    internal bool ShouldQuit { get; private set; }

    internal int QuitExitCode { get; private set; }

    internal bool Substituted { get; set; }

    internal void SetLastLine(bool isLastLine) => IsLastLine = isLastLine;

    internal void StartLine(bool suppressAutoPrint, bool isLastLine)
    {
        LineNumber++;
        IsLastLine = isLastLine;
        ShouldPrint = !suppressAutoPrint;
        IsDeleted = false;
        Substituted = false;
    }

    internal void Delete()
    {
        ShouldPrint = false;
        IsDeleted = true;
    }

    internal void Quit(bool printCurrentLine, int exitCode)
    {
        ShouldPrint = printCurrentLine && ShouldPrint;
        ShouldQuit = true;
        QuitExitCode = exitCode;
    }
}
