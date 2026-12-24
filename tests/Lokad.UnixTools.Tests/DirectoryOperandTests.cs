using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class DirectoryOperandTests
{
    // A directory can be opened on Linux. Reading its first byte fails.
    [Theory]
    [InlineData("paste a d b", "a\t\tb\nx\t\t\n", "paste: d: Is a directory\n", 1)]
    [InlineData("paste -s a d b", "a\tx\n\nb\n", "paste: d: Is a directory\n", 1)]
    [InlineData("paste -sz d b", "\0b\n\0", "paste: d: Is a directory\n", 1)]
    [InlineData("paste d d", "", "paste: d: Is a directory\npaste: d: Is a directory\n", 1)]
    [InlineData("paste d missing", "", "paste: missing: No such file or directory\n", 1)]
    [InlineData("head -n1 a d", "==> a <==\na\n\n==> d <==\n", "head: error reading 'd': Is a directory\n", 1)]
    [InlineData("tail -n1 a d", "==> a <==\nx\n\n==> d <==\n", "tail: error reading 'd': Is a directory\n", 1)]
    [InlineData("head -q d a", "a\nx\n", "head: error reading 'd': Is a directory\n", 1)]
    [InlineData("head -n0 a d", "==> a <==\n\n==> d <==\n", "", 0)]
    [InlineData("tail -n0 a d", "", "", 0)]
    [InlineData("wc -l a d", "      2 a\n      0 d\n      2 total\n", "wc: d: Is a directory\n", 1)]
    [InlineData("wc -l d", "0 d\n", "wc: d: Is a directory\n", 1)]
    [InlineData("wc -lc d", "      0       0 d\n", "wc: d: Is a directory\n", 1)]
    [InlineData("wc -l --total=only d", "0\n", "wc: d: Is a directory\n", 1)]
    [InlineData("cmp d d", "", "", 0)]
    [InlineData("cmp d ./d", "", "", 0)]
    [InlineData("cmp d d/", "", "", 0)]
    [InlineData("cmp -i 1:0 d d", "", "cmp: d: Is a directory\n", 2)]
    [InlineData("cmp d e", "", "cmp: d: Is a directory\n", 2)]
    [InlineData("cmp a d", "", "cmp: d: Is a directory\n", 2)]
    [InlineData("cmp d missing", "", "cmp: missing: No such file or directory\n", 2)]
    [InlineData("cmp missing missing", "", "cmp: missing: No such file or directory\n", 2)]
    public async Task DirectoryReadIsDistinctFromMissingInput(string command, string output, string error, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\nx\n");
        host.AddFile("/b", "b\n");
        host.AddDirectory("/d");
        host.AddDirectory("/e");
        var args = command.Split(' ');
        var tool = UnixToolRegistry.All.Factories[args[0]](BuildInvocation(args[0], args[1..]));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(error, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("sort -m -o out a d b", 2, "", "sort: read failed: d: Is a directory\n")]
    [InlineData("sort -m -o out a d missing", 2, "old", "sort: cannot read: missing: No such file or directory\n")]
    [InlineData("sort -o out a d b", 2, "old", "sort: read failed: d: Is a directory\n")]
    [InlineData("uniq d out", 1, "", "uniq: error reading 'd': Is a directory\n")]
    [InlineData("uniq missing out", 1, "old", "uniq: missing: No such file or directory\n")]
    public async Task NamedOutputFollowsEachCommandsOpenOrder(string command, int status, string expected, string error)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\n");
        host.AddFile("/b", "b\n");
        host.AddDirectory("/d");
        host.AddFile("/out", "old");
        var args = command.Split(' ');
        var tool = UnixToolRegistry.All.Factories[args[0]](BuildInvocation(args[0], args[1..]));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.ReadFile("/out"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(error, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("d", true)]
    [InlineData("a d a", true)]
    [InlineData("missing", false)]
    [InlineData("d missing", false)]
    [InlineData("missing d", false)]
    public async Task SortCreatesNewOutputAfterAllInputOpens(string operands, bool created)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\n");
        host.AddDirectory("/d");
        var tool = UnixToolRegistry.All.Factories["sort"](BuildInvocation("sort", ["-o", "out", .. operands.Split(' ')]));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(created, host.FileExists("/out"));
        if (created)
            Assert.Empty(host.ReadFile("/out"));
        Assert.Equal(created ? "sort: read failed: d: Is a directory\n" : "sort: cannot read: missing: No such file or directory\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
