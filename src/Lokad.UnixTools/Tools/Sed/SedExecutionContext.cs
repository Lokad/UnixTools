namespace Lokad.UnixTools.Tools;

internal sealed class SedExecutionContext(SedFiles files)
{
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
