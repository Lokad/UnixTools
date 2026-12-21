using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class FindVisitTests
{
    [Theory]
    [InlineData("a\n", "a", "-print")]
    [InlineData("./a\0", ".", "-path", "./a", "-print0")]
    [InlineData("./a\n", "-path", "*/a")]
    [InlineData("./.dot\n", ".", "-name", "*dot")]
    [InlineData("d/../a\n", "d/../a", "-ipath", "D/../A")]
    public async Task PredicatesAndOutputKeepOperandSpelling(string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data");
        host.AddFile("/.dot", "");
        host.AddDirectory("/d");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", arguments)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("d/a\nd/b\nd\n", "-depth", "-depth", "-type", "d,f")]
    [InlineData("d\nd/a\nd/b\n", "-true", "-type", "f,d")]
    [InlineData("d/a\n", "-false", "-o", "-wholename", "d/a")]
    [InlineData("d/a\n", "-iwholename", "D/A")]
    [InlineData("d/b\n", "!", "(", "-name", "a", "-o", "-type", "d", ")")]
    [InlineData("d/b\n", "-not", "(", "-type", "d", "-o", "!", "-name", "b", ")")]
    [InlineData("d\nd/a\nd/b\n", "!", "!", "-true")]
    [InlineData("d\n", "-name", "d", "-prune", "-o", "-false")]
    [InlineData("d/a\nd/b\n", "-depth", "-name", "d", "-prune", "-o", "-print")]
    public async Task PredicatesOperateInTheRequestedTraversalOrder(string expected, params string[] expression)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/a", "a");
        host.AddFile("/d/b", "b");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", ["d", .. expression])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-delete=1")]
    [InlineData("-true=x", "-delete")]
    [InlineData("-type", "f,f", "-delete")]
    [InlineData("-type", "f,", "-delete")]
    [InlineData("-type", ",f", "-delete")]
    [InlineData("-type", "df", "-delete")]
    [InlineData("-delete", "!")]
    [InlineData("-delete", "(", ")")]
    [InlineData("!", "-o", "-delete")]
    public async Task InvalidExpressionsCannotTriggerDeletion(params string[] expression)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Find.TryParse(BuildInvocation("find", ["d", .. expression]));
        Assert.NotNull(tool);

        Assert.NotEqual(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.PathInfoRequests);
        Assert.Empty(host.DirectoryListingRequests);
        Assert.Empty(host.DeleteFileRequests);
    }

    [Theory]
    [InlineData("-name", "[[:alpha:]]", "x", true)]
    [InlineData("-name", "[[:alpha:]]", "é", true)]
    [InlineData("-name", "[![:digit:]]", "4", false)]
    [InlineData("-name", "[a-c[:digit:]]", "4", true)]
    [InlineData("-name", "[[:space:]]", " ", true)]
    [InlineData("-name", "[[:punct:]]", ".", true)]
    [InlineData("-name", "[a", "[a", true)]
    [InlineData("-name", "[[]", "[", true)]
    [InlineData("-name", "[a-c]", "[", false)]
    [InlineData("-name", @"\*", "*", true)]
    [InlineData("-name", @"\?", "a", false)]
    [InlineData("-name", @"[a\-c]", "b", false)]
    [InlineData("-name", "?", "é", true)]
    [InlineData("-iname", "[A-Z]", "x", true)]
    [InlineData("-iname", "[[:upper:]]", "x", false)]
    [InlineData("-iname", "é", "É", true)]
    [InlineData("-path", "*/?", "é", true)]
    [InlineData("-path", "d*b", "ab", true)]
    public async Task FileNameGlobsUseUtf8AndRespectQuotedMetacharacters(
        string option, string pattern, string name, bool match)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/d");
        if (name != ".")
            host.AddFile("/d/" + name, "");
        var path = "d/" + name;
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", path, "-maxdepth", "0", option, pattern)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(match ? path + "\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-empty")]
    [InlineData("-empty", "-o", "-empty")]
    [InlineData("-empty", "-o", "-type", "d")]
    public async Task PredicatesAndTraversalShareOneListing(params string[] expression)
    {
        var host = new MockFileSystem();
        host.AddFile("/dir/child", "content");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", ["/dir", .. expression])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Single(host.DirectoryListingBatches);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task ExecInvalidatesTheProbeBeforeDescending()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([]);
        host.EnqueueCommandExitCode(0);
        host.EnqueueDirectoryEntries([new DirectoryEntry("created", FilePathKind.File)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
            "/dir", "-type", "d", "-empty", "-exec", "create", "{}", ";", "-o", "-print")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(2, host.DirectoryListingRequests.Count);
        Assert.Equal(["create"], host.CommandNames);
        Assert.Equal("/dir/created\n"u8.ToArray(), Assert.Single(host.Appends).Content);
    }

    [Fact]
    public async Task PostorderEmptyChecksSeeTheEffectsOfDeletingChildren()
    {
        var host = new MockFileSystem();
        host.AddFile("/dir/child", "");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/dir", "-empty", "-delete", "-print")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("/dir/child\n/dir\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(2, host.DirectoryListingBatches.Count);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task BelowMinimumDepthNeverEvaluatesMetadataPredicates()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
            "/dir", "-mindepth", "1", "-maxdepth", "0", "-empty")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.DirectoryListingRequests);
    }
}
