using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

// GNU grep 3.12. With -L the status still reports whether any selected line exists.
public sealed class GrepSelectionTests
{
    [Theory]
    [InlineData(0, "", "-L", "with")]
    [InlineData(1, "without\n", "-L", "without")]
    [InlineData(0, "without\0", "-LlLZ", "with", "without")]
    [InlineData(0, "with\n", "-L", "--files-with-matches", "with", "without")]
    [InlineData(0, "without\n", "-lc", "--files-without-match", "with", "without")]
    [InlineData(0, "", "-qL", "with", "without")]
    [InlineData(1, "", "--silent", "-L", "without")]
    [InlineData(1, "with\nwithout\n", "-Lm0", "with", "without")]
    public async Task FileListsAndMatchStatus(int status, string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/with", "red\nred\n");
        host.AddFile("/without", "blue\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", ["-Fered", .. arguments])));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        if (arguments[0] == "-Lm0")
            Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData(0, true, "--silent", "missing", "with")]
    [InlineData(0, false, "-qq", "with", "missing")]
    [InlineData(2, true, "-q", "missing", "without")]
    [InlineData(2, true, "-l", "missing", "with")]
    public async Task QuietMatchOverridesEarlierFileError(int status, bool diagnostic, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/with", "red\n");
        host.AddFile("/without", "blue\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", ["-Fered", .. arguments])));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(diagnostic ? "grep: missing: No such file or directory\n" : "", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(arguments[0] == "-l" ? "with\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task StdinOperandsShareTheBorrowedDescriptorInOrder()
    {
        var host = new MockFileSystem();
        host.AddFile("/file", "red file\n");
        host.SetStandardInput("red one\nred two\n");
        host.AfterDescriptorClose = descriptor =>
        {
            Assert.NotEqual(FileDescriptor.StdIn, descriptor);
            return null;
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep",
            "-Fm1", "--label=first", "--label", "src", "red", "-", "file", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("src:red one\nfile:red file\nsrc:red two\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(0, "-GG", "--basic-regexp", "-i")]
    [InlineData(2, "-GF")]
    [InlineData(2, "-EG")]
    [InlineData(0, "-y")]
    [InlineData(0, "-y", "-y")]
    [InlineData(0, "-Fyy")]
    [InlineData(1, "-y", "--no-ignore-case")]
    [InlineData(0, "--no-ignore-case", "-y")]
    [InlineData(0, "-y", "--no-ignore-case", "-y")]
    [InlineData(0, "-i", "--no-ignore-case", "-y")]
    [InlineData(1, "-i", "--no-ignore-case")]
    [InlineData(0, "-i", "--no-ignore-case", "-i")]
    public async Task MatcherSelection(int expected, params string[] options)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("Red\n");
        var tool = SearchTestTools.ParseGrep(BuildInvocation("grep", [.. options, "red"]));
        Assert.NotNull(tool);

        Assert.Equal(expected, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected == 0 ? "Red\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(expected == 2 ? "grep: conflicting matchers specified\n" : "", host.GetOutput(FileDescriptor.StdErr));
    }
}
