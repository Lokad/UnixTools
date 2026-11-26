using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

internal static class SedTestTool
{
    internal static IShellTool? TryParse(CommandInvocation invocation) =>
        Sed.TryParse(invocation, PcreNetUnixRegexEngine.Instance);
}
