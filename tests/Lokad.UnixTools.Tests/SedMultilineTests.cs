using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class SedTests
{
    [Theory]
    [InlineData(@":a;N;$!ba;s/>>>\ntext <<</\n/g", "alpha>>>\ntext <<<beta\n", "alpha\nbeta\n", false)]
    [InlineData(@"N;s/\n/:/", "a\nb\nc\n", "a:b\nc\n", false)]
    [InlineData(@"N;s/\n/:/", "a\r\nb\n", "a\r:b\n", false)]
    [InlineData("N;P;D", "a\nb\nc\n", "a\nb\n", true)]
    [InlineData("n;p", "a\nb\nc\nd\n", "b\nd\n", true)]
    [InlineData("N;D", "a\nb\nc\n", "c\n", false)]
    [InlineData(":again;s/aa/a/;tagain", "aaaa\n", "a\n", false)]
    [InlineData("s/a/a/;t yes;d;:yes;p", "a\nb\n", "a\n", true)]
    [InlineData("s/a/a/;T no;p;:no", "a\nb\n", "a\n", true)]
    [InlineData("s/a/a/;t;d", "a\nb\n", "a\n", false)]
    [InlineData("s/a/a/;T nope;t nope;p;:nope", "a\n", "a\n", true)]
    [InlineData("b inner;/never/{:inner;p}", "a\n", "a\n", true)]
    [InlineData(":x;/a/{s/a/b/;b x;}", "a\n", "b\n", false)]
    [InlineData("N;P", "a\nb", "a\na\nb", false)]
    [InlineData("n", "a", "a", false)]
    [InlineData("N", "a", "a", false)]
    [InlineData("N;s/./X/g", "a\nb\n", "XXX\n", false)]
    [InlineData("N;s/$/X/", "a\n\n", "a\nX\n", false)]
    [InlineData("a\\tail\nN;p", "a\nb\n", "tail\na\nb\n", true)]
    [InlineData("b x;:x;s/x/1/;:x;s/1/2/", "x\n", "x\n", false)]
    [InlineData(":x;/a/,/b/{s/a/b/;b x;}", "a\nc\nb\nd\n", "", true)]
    [InlineData(":x;/a/,/b/{s/a/b/;t x;p;}", "a\nc\nb\nd\n", "b\n", true)]
    [InlineData("P", "a", "a\na", false)]
    [InlineData("P", "a", "a", true)]
    [InlineData("P;P", "a", "a\na", true)]
    [InlineData("P;p", "a", "a\na", true)]
    [InlineData("P;a\\tail", "a", "a\na\ntail\n", false)]
    [InlineData("s/a//;P", "a", "\n", false)]
    [InlineData("1,2{N;p;}", "a\nb\nc\nd\n", "a\nb\n", true)]
    [InlineData("1,2{n;p;}", "a\nb\nc\nd\n", "b\n", true)]
    [InlineData("N;1,2p", "a\nb\nc\nd\n", "a\nb\n", true)]
    [InlineData(":x;1,1{s/a/b/;t x;p;}", "a\nc\n", "", true)]
    [InlineData("p;q", "a", "a\n", true)]
    [InlineData("P;q", "a", "a\n", true)]
    [InlineData("s/a/A/p;q", "a", "A\n", true)]
    [InlineData("p;Q", "a", "a", true)]
    public async Task Sed_MultilineAndBranches(string script, string input, string expected, bool quiet)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", input);
        var arguments = quiet ? new[] { "-n", script, "/input" } : new[] { script, "/input" };
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", arguments)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sed_MultilineFileBoundaries(bool inPlace)
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "a\n");
        host.AddFile("/empty", "");
        host.AddFile("/last", "b\n");
        const string script = @":a;N;$!ba;s/\n/:/g";
        var arguments = inPlace
            ? new[] { "-i", script, "/first", "/empty", "/last", "/empty" }
            : new[] { script, "/first", "/empty", "/last", "/empty" };
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", arguments)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(inPlace ? "" : "a:b\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("a\n", host.ReadFile("/first"));
        Assert.Equal("b\n", host.ReadFile("/last"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Sed_ResolvesLabelsAcrossScriptSources()
    {
        var host = new MockFileSystem();
        host.AddFile("/script", ":done\ns/b/B/\n");
        host.AddFile("/input", "a\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-e", "s/a/b/;t done", "-f", "/script", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("B\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("n;p", false, "a")]
    [InlineData("/never/N;$p", true, "a\nb\nb\n")]
    public async Task Sed_NextPreservesUnterminatedFileBoundaries(string script, bool missingInput, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "a");
        host.AddFile("/empty", "");
        host.AddFile("/last", "b\n");
        var paths = missingInput ? new[] { script, "/first", "/missing", "/last" } : new[] { script, "/first", "/empty" };
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", paths)));

        Assert.Equal(missingInput ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("2,$p", false)]
    [InlineData("/never/,$p", false)]
    [InlineData("2,${p;}", false)]
    [InlineData("1,$p", true)]
    public async Task Sed_LastLineLookaheadRespectsRangeStart(string command, bool readsLaterInput)
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "x\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed", command + ";1q;/never/N", "/first", "/missing")));

        Assert.Equal(readsLaterInput ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(readsLaterInput ? "x\nx\n" : "x\n", host.GetOutput(FileDescriptor.StdOut));
        if (readsLaterInput)
            Assert.Contains("/missing", host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Sed_UndefinedLabelDoesNotEditInput()
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "original\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i", "s/original/changed/;b missing", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("original\n", host.ReadFile("/input"));
        Assert.Contains("undefined label", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_BackwardBranchYieldsAndCanBeCancelled()
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "a\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", ":a;ba", "/input")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var running = tool.ExecuteAsync(host, cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Sed_RefusesAppendedPatternSpaceWithoutInstallingPartialEdits()
    {
        const int LineBytes = 64 * 1024;
        const long MemoryBudgetBytes = 512 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        var input = new string('x', LineBytes) + "\n" + new string('y', LineBytes) + "\n";
        host.AddFile("/input", input);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i", "N", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(input, host.ReadFile("/input"));
        Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Sed_NextReusesScratchAcrossLines()
    {
        const int LineBytes = 64 * 1024;
        const long MemoryBudgetBytes = 512 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        host.AddFile("/input", string.Concat(System.Linq.Enumerable.Repeat(new string('x', LineBytes) + "\n", 32)));
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", ":again;n;bagain", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
