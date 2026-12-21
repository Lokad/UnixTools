using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

internal static class SearchTestTools
{
    // Exercise multiple discovery batches without limiting the large streaming fixtures.
    internal const int FileLimit = 1024;

    internal static readonly UnixToolOptions Options = UnixToolOptions.Default
        .WithRegexEngine(PcreNetUnixRegexEngine.Instance)
        .WithSearchRegexEngine(PcreNetSearchRegexEngine.Instance)
        .WithSearchBinaryExtensions([".docx", ".gz", ".ref", ".jpeg", ".jpg", ".idx", ".pdf", ".png", ".pptx", ".xlsx", ".zip"])
        .WithRgMaxSearchFiles(FileLimit);

    internal static IShellTool? ParseGrep(CommandInvocation invocation) => Grep.TryParse(invocation, Options);
    internal static IShellTool? ParseRg(CommandInvocation invocation) => Rg.TryParse(invocation, Options);
}
