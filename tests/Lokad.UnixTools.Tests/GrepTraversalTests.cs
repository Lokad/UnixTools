using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class GrepTraversalTests
{
    [Theory]
    [InlineData("a:hit\n", "-r")]
    [InlineData("./a:hit\n", "-r", ".")]
    [InlineData("a:hit\n", "-r", "-dskip", "-r")]
    [InlineData("hit\n", "-r", "a")]
    [InlineData("hit\n", "-rh", ".")]
    [InlineData("a:hit\n", "-rH", "a")]
    [InlineData("./a:hit\n", "--directories=recurse", ".")]
    [InlineData("hit\n", "--directories=skip", "-")]
    public async Task DirectoryModeAndFileNameDefaults(string output, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "hit\n");
        host.SetStandardInput("hit\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", ["-Fehit", .. arguments])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(arguments.Contains("-"), host.ReadDescriptors.Contains(FileDescriptor.StdIn));
    }

    [Theory]
    [InlineData(1, "-r", "-d", "skip")]
    [InlineData(2, "-r", "-dread")]
    [InlineData(2, "-dinvalid", "-dskip")]
    [InlineData(2, "-A-1", "-A1")]
    [InlineData(2, "--before-context=no", "-B1")]
    [InlineData(2, "-mno", "-m1")]
    public async Task InvalidOrSkippedInputsNeverListOrRead(int expected, params string[] options)
    {
        var host = new MockFileSystem { BeforeListDirectory = _ => Assert.Fail("Unexpected listing") };
        host.AddFile("/a", "hit\n");
        var tool = SearchTestTools.ParseGrep(BuildInvocation("grep", ["-F", .. options, "hit", "."]));
        Assert.NotNull(tool);

        Assert.Equal(expected, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected == 2, host.GetOutputBytes(FileDescriptor.StdErr).Length > 0);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("./b.txt\n./c.bin\n", "--exclude=*.txt", "--include=b.txt")]
    [InlineData("", "--include=b.txt", "--exclude=*.txt")]
    [InlineData("./b.txt\n", "--include=a.txt", "--exclude-from=/rules", "--include=b.txt")]
    [InlineData("./b.txt\n./c.bin\n", "--exclude-from=/rules", "--include=b.txt")]
    [InlineData("./a.txt\n./b.txt\n", "--include=*.txt", "--exclude=*.bin")]
    public async Task RuleOrderAndFirstRuleDefault(string expected, params string[] options)
    {
        var governor = new MemoryGovernor(TestMemoryBudget.EvaluationBytes);
        var host = new MockFileSystem { MemoryBudget = governor };
        host.AddFile("/a.txt", "hit\n");
        host.AddFile("/b.txt", "hit\n");
        host.AddFile("/c.bin", "hit\n");
        host.AddFile("/rules", "a.*\nb.*");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep", ["-Frl", .. options, "hit", "."])));

        Assert.Equal(expected.Length == 0 ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, governor.ReservedBytes);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task FailedRuleFileCloseStopsBeforeSearch()
    {
        var host = new MockFileSystem
        {
            AfterDescriptorClose = _ => new OperationError("close failure\n")
        };
        host.AddFile("/rules", "*.txt\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep",
            "-F", "--exclude-from", "/rules", "x")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("grep: /rules: close failure\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.DoesNotContain(FileDescriptor.StdIn, host.ReadDescriptors);
        Assert.Equal(0, host.OpenFileCount);
    }
}
