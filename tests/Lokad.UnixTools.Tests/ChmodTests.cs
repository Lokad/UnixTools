using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class ChmodTests
{
    [Theory]
    [InlineData("-ff +x a", 0)]
    [InlineData("-f +x missing", 1)]
    [InlineData("--quiet --silent +x a missing", 1)]
    public async Task QuietSuppressesFileDiagnosticsOnly(string args, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data");
        var tool = Assert.IsType<Chmod>(Chmod.TryParse(BuildInvocation("chmod", args.Split(' '))));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("data", host.ReadFile("/a"));
    }

    [Theory]
    [InlineData("/../file")]
    [InlineData("a/../../file")]
    public async Task TryParse_RejectsRootEscapeBeforeFileTests(string raw)
    {
        var tool = Assert.IsType<Error>(Chmod.TryParse(new CommandInvocation("chmod", [ShellValue.FromText("+x"), ShellValue.FromText(raw)], currentDirectory: ShellPath.Root, [], null, null, null)));
        // This host rejects unexpected file tests; only diagnostic output is allowed.
        var host = new TestOperationVisitor([]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
    }

    [Fact]
    public async Task CanonicalAliasesKeepTheirTraversalRequirements()
    {
        var host = new MockFileSystem();
        host.AddFile("/x", "content");
        var invocation = new CommandInvocation("chmod",
            new[] { "+x", "x", "x/", "missing/../x", "x" }.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Chmod>(Chmod.TryParse(invocation));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new[] { "/x", "/x/", "/missing/../x" },
            Assert.Single(host.PathInfoBatches).Paths.Select(path => path.Path));
        Assert.Contains("'x/': Not a directory", host.GetOutput(FileDescriptor.StdErr));
        Assert.Contains("'missing/../x': No such file", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("content", host.ReadFile("/x"));
    }

    [Fact]
    public async Task ExecuteAsync_BatchesDistinctPathsAndPreservesLookupErrors()
    {
        var invocation = new CommandInvocation("chmod",
            new[] { "+x", "/file", "/denied", "/file", "/missing" }.Select(ShellValue.FromText).ToArray(),
            currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Chmod>(Chmod.TryParse(invocation));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfoError(new OperationError("Permission denied\n"));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new[] { "/file", "/denied", "/missing" },
            Assert.Single(host.PathInfoBatches).Select(path => path.Path));
        Assert.Equal("chmod: cannot access '/denied': Permission denied\n", Utf8Text.Decode(host.Appends[0].Content));
        Assert.Equal("chmod: cannot access '/missing': No such file or directory\n", Utf8Text.Decode(host.Appends[1].Content));
    }

    [Fact]
    public async Task ExecuteAsync_PreservesDiagnosticWriteFailure()
    {
        var tool = Assert.IsType<Chmod>(Chmod.TryParse(new CommandInvocation("chmod", [ShellValue.FromText("+x"), ShellValue.FromText("/file")], currentDirectory: ShellPath.Root, [], null, null, null)));
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_PropagatesCancellation()
    {
        var tool = Assert.IsType<Chmod>(Chmod.TryParse(new CommandInvocation("chmod", [ShellValue.FromText("+x"), ShellValue.FromText("/file")], currentDirectory: ShellPath.Root, [], null, null, null)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            tool.ExecuteAsync(new TestOperationVisitor([]), cancellation.Token));
    }
}
