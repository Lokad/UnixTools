using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class FileSnapshotLookupTests
{
    [Theory]
    [InlineData("rg", true, "-F")]
    [InlineData("rg", true, "-q")]
    [InlineData("rg", true, "--no-messages")]
    [InlineData("grep", true, "-F")]
    [InlineData("grep", true, "-q")]
    [InlineData("grep", true, "-s")]
    [InlineData("grep", false, "-F")]
    [InlineData("grep", false, "-q")]
    [InlineData("grep", false, "-s")]
    public async Task SearchToolsPreserveReadOpenDetails(string command, bool patternFile, string option)
    {
        const string detail = "provider refused \r\n\n";
        var host = new MockFileSystem();
        host.AddFile("/input", "match\n");
        host.AddFile("/good", "match\n");
        host.AddReadOpenError("/input", detail);
        string[] arguments = patternFile ? [option, "-f", "./input", "./good"] : [option, "match", "./input"];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(command == "rg" ? SearchTestTools.ParseRg(invocation) : SearchTestTools.ParseGrep(invocation));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(option is "-s" or "--no-messages" ? "" : $"{command}: ./input: {detail}", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("grep", "alias/../input")]
    [InlineData("rg", "alias/../input")]
    [InlineData("rg", "alias/../../../input")]
    public async Task SearchToolsLeaveSymbolicTraversalToTheHost(string command, string operand)
    {
        var files = new MockFileSystem();
        files.AddFile("/physical/input", "match\n");
        var selected = await files.ResolveFileAsync(
            new FilePathLookup(new ShellPath("/physical/input"), FileLinkFollowing.Follow), CancellationToken.None);
        // The host selects through a directory link. Neither /work/input nor /input exists.
        var host = new TestOperationVisitor([]) { FileHost = files, PathResolutions = [selected], RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        for (var i = 0; i < 8; i++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var invocation = new CommandInvocation(command, [ShellValue.FromText("match"), ShellValue.FromText(operand)],
            new ShellPath("/work"), [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(command switch
        {
            "grep" => SearchTestTools.ParseGrep(invocation),
            "rg" => SearchTestTools.ParseRg(invocation),
            _ => throw new InvalidOperationException()
        });

        Assert.Equal(0, await tool.ExecuteAsync(new LoggingShellHost(host), CancellationToken.None));

        var lookup = new FilePathLookup(RawShellPath.Parse(operand), new ShellPath("/work"), FileLinkFollowing.Follow);
        Assert.Equal(lookup, Assert.Single(Assert.Single(host.ResolutionBatches)));
        Assert.All(host.PathInfoRequests, path => Assert.Equal(lookup, path));
        var output = host.Appends.Where(append => append.Descriptor == FileDescriptor.StdOut).SelectMany(append => append.Content).ToArray();
        Assert.Equal(command == "rg" ? operand + ":match\n" : "match\n", Encoding.UTF8.GetString(output));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Fact]
    public async Task GrepPatternFilesPreserveTraversalAndSelectedVersion()
    {
        var files = new MockFileSystem();
        files.AddFile("/physical/patterns", "match\n");
        files.SetStandardInput("match\n");
        var selected = await files.ResolveFileAsync(
            new FilePathLookup(new ShellPath("/physical/patterns"), FileLinkFollowing.Follow), CancellationToken.None);
        files.AddFile("/physical/patterns", "replacement\n");
        var host = new TestOperationVisitor([]) { FileHost = files, PathResolutions = [selected], RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var invocation = new CommandInvocation("grep",
            new[] { "-F", "-f", "alias/../patterns" }.Select(ShellValue.FromText).ToArray(),
            new ShellPath("/work"), [], null, null, null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new FilePathLookup(RawShellPath.Parse("alias/../patterns"), new ShellPath("/work"), FileLinkFollowing.Follow),
            Assert.Single(Assert.Single(host.ResolutionBatches)));
        Assert.Empty(host.PathInfoRequests);
        var output = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
        Assert.Equal("match\n"u8.ToArray(), output.Content);
        Assert.Single(host.ClosedDescriptors);
        Assert.Equal(0, files.OpenFileCount);
    }
}
