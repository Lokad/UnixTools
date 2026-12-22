using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class FindRegexTests
{
    [Theory]
    [InlineData("-regex", "a.txt", "")]
    [InlineData("-regex", "d/a", "")]
    [InlineData("-regex", "d/a|d/a.txt", "d/a.txt\n")]
    [InlineData("-iregex", ".*[.]TXT", "d/a.txt\n")]
    [InlineData("-regex", "d/x.y", "d/xÉy\n")]
    public async Task ExtendedRegexMatchesWholeDisplayPath(string option, string pattern, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/a.txt", "");
        host.AddFile("/d/xÉy", "");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
            "d", "-regextype", "posix-extended", option, pattern), Examples.PcreNetUnixRegexEngine.Instance, UnixRegexTextMode.Utf8));
        var status = await tool.ExecuteAsync(host, CancellationToken.None);
        Assert.True(status == 0, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-regex .* -regextype posix-extended", true)]
    [InlineData("-regextype emacs -regex .*", true)]
    [InlineData("-regextype posix-extended -regex .*", false)]
    [InlineData("-regextype posix-extended -regex .* -o -regex [", true)]
    public async Task RejectsMissingCapabilitiesOrInvalidPatternsBeforeActions(string args, bool enabled)
    {
        var budget = new MemoryGovernor(8 * 1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/a", "keep");
        var invocation = BuildInvocation("find", ["a", "-delete", .. args.Split(' ')]);
        var tool = enabled ? Find.TryParse(invocation, Examples.PcreNetUnixRegexEngine.Instance, UnixRegexTextMode.Utf8)
            : Find.TryParse(invocation);
        Assert.NotNull(tool);
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Empty(host.ResolutionBatches);
        Assert.Equal("keep", host.ReadFile("/a"));
        Assert.Equal(0, budget.ReservedBytes);
    }
}
