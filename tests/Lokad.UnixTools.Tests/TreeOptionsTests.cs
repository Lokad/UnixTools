using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using ShellTreeTool = Lokad.UnixTools.Tools.Tree;

namespace Lokad.UnixTools.Tests;

public sealed class TreeOptionsTests
{
    [Theory]
    [InlineData("--ignore-case -P *.TXT", "d\nB.txt\nm\nin.txt\n")]
    [InlineData("--ignore-case -I *.TXT", "d\nA.cs\nc.log\nm\n")]
    [InlineData("--filesfirst --dirsfirst", "d\nm\nin.txt\nA.cs\nB.txt\nc.log\n")]
    [InlineData("--dirsfirst --filesfirst", "d\nA.cs\nB.txt\nc.log\nm\nin.txt\n")]
    [InlineData("--dirsfirst --filesfirst -r", "d\nc.log\nB.txt\nA.cs\nm\nin.txt\n")]
    [InlineData("-FQ", "\"d\"/\n\"A.cs\"*\n\"B.txt\"*\n\"c.log\"*\n\"m\"/\n\"in.txt\"*\n")]
    public async Task FiltersGroupingAndDecorationsApplyAtEveryLevel(string options, string output)
    {
        var host = new MockFileSystem();
        foreach (var name in new[] { "A.cs", "B.txt", "c.log", "m/in.txt" })
            host.AddFile("/d/" + name, "", DateTimeOffset.UnixEpoch);
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", ["-i", "--noreport", .. options.Split(' '), "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--charset=ASCII", "d\n|-- a\n|   `-- f\n`-- b\n")]
    [InlineData("--charset UTF-8 --charset ascii", "d\n|-- a\n|   `-- f\n`-- b\n")]
    [InlineData("--charset=ascii --charset=UTF8", "d\n├── a\n│\u00a0\u00a0 └── f\n└── b\n")]
    public async Task CharsetSelectsBranches(string options, string output)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/a/f", "");
        host.AddFile("/d/b", "");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", ["--noreport", .. options.Split(' '), "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-t", "d\nz\na\n")]
    [InlineData("-Ut", "d\nz\na\n")]
    [InlineData("-tU", "d\na\nz\n")]
    [InlineData("-Ur", "d\na\nz\n")]
    [InlineData("-tr", "d\na\nz\n")]
    [InlineData("-vt", "d\nz\na\n")]
    [InlineData("-tv", "d\na\nz\n")]
    [InlineData("--sort=mtime", "d\nz\na\n")]
    [InlineData("-D --timefmt=%Y --timefmt %s", "[0]  d\n[2]  a\n[1]  z\n")]
    [InlineData("--timefmt=%255Y", "[]  d\n[]  a\n[]  z\n")]
    public async Task TimeUsesOnlyMetadataForVisibleChildren(string flags, string expected)
    {
        var host = new MockFileSystem { IncludeListingMetadata = false };
        host.AddDirectory("/d", DateTimeOffset.UnixEpoch);
        host.AddFile("/d/a", "a", DateTimeOffset.UnixEpoch.AddSeconds(2));
        host.AddFile("/d/z", "z", DateTimeOffset.UnixEpoch.AddSeconds(1));
        host.AddFile("/d/suppressed", "");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", ["-i", "--noreport", "-I", "suppressed", .. flags.Split(' '), "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        if (flags is "-tv" or "-tU" or "-Ur")
            Assert.Single(host.PathInfoBatches);
        else
        {
            var batch = Assert.Single(host.PathInfoBatches.Skip(1));
            Assert.Equal(2, batch.Paths.Count);
            Assert.Equal(FilePathInfoRequest.Metadata, batch.Request);
        }
    }

    [Theory]
    [InlineData("--filelimit 10 --filelimit 2", "d  [4 entries exceeds filelimit, not opening dir]\n", 1)]
    [InlineData("--filelimit=2 --filelimit=10", "d\na\nb\nc\nz\nf\n", 2)]
    [InlineData("--filelimit=2 --filelimit=0", "d\na\nb\nc\nz\nf\n", 2)]
    [InlineData("--filelimit=2 -P a", "d\na\nz\n", 2)]
    [InlineData("--filelimit=2 -I z", "d  [3 entries exceeds filelimit, not opening dir]\n", 1)]
    [InlineData("--filelimit=4 -a", "d  [5 entries exceeds filelimit, not opening dir]\n", 1)]
    public async Task LimitCountsVisibleEntriesBeforeMetadataOrDescent(string flags, string expected, int listings)
    {
        var host = new MockFileSystem { IncludeListingMetadata = false };
        host.AddDirectory("/d/z", DateTimeOffset.UnixEpoch);
        foreach (var name in new[] { "a", "b", "c", "z/f", ".hidden" })
            host.AddFile("/d/" + name, "", DateTimeOffset.UnixEpoch);
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", ["-i", "--sort=mtime", "--noreport", .. flags.Split(' '), "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(listings, host.DirectoryMetadataRequests.Count);
        if (listings == 1)
            Assert.Single(host.PathInfoBatches);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-i", 2, "d\na\nb  [3 entries exceeds filelimit, not opening dir]\n\n2 directories, 1 file\n")]
    [InlineData("-i --prune", 0, "d\na\n\n1 directory, 1 file\n")]
    [InlineData("-iJ --noreport", 2, "[{\"type\":\"directory\",\"name\":\"d\",\"contents\":[{\"type\":\"file\",\"name\":\"a\"},{\"type\":\"directory\",\"name\":\"b\",\"contents\":[{\"error\": \"3 entries exceeds filelimit, not opening dir\"}]}]}]\n")]
    public async Task LimitInDescendantReportsAtTheChild(string flags, int status, string output)
    {
        var host = new MockFileSystem();
        foreach (var name in new[] { "a", "b/f", "b/g", "b/h" })
            host.AddFile("/d/" + name, "", DateTimeOffset.UnixEpoch);
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", ["--filelimit", "2", .. flags.Split(' '), "d"])));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task JsonTimeAndSizeUseOneSnapshotAndKeepPlainNames()
    {
        var host = new MockFileSystem();
        host.AddDirectory("/d", DateTimeOffset.UnixEpoch);
        host.AddFile("/d/file", "xyz", DateTimeOffset.UnixEpoch.AddSeconds(1));
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", "-iJQFs", "--timefmt=%s", "--noreport", "d")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("[{\"type\":\"directory\",\"name\":\"d\",\"size\":0,\"time\":\"0\",\"contents\":[{\"type\":\"file\",\"name\":\"file\",\"size\":3,\"time\":\"1\"}]}]\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Single(host.PathInfoBatches);
    }
}
