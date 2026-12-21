using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tests;

public sealed class CopyMoveFailureTests
{
    [Theory]
    [InlineData("-r")]
    [InlineData("-rn")]
    public async Task RecursiveCopyReportsChildFailuresAndContinuesSiblingsAndOperands(string option)
    {
        var host = new MockFileSystem();
        host.AddFile("/src/bad", "source");
        host.AddFile("/src/good", "copied");
        host.AddFile("/src/nested/bad", "nested source");
        host.AddFile("/src/nested/good", "nested copy");
        host.AddFile("/later", "later copy");
        // Directory collisions fail even with cp -n, unlike existing files which are skipped.
        host.AddDirectory("/dest/src/bad");
        host.AddDirectory("/dest/src/nested/bad");
        var deleted = new List<ShellPath>();
        host.BeforeDeleteFile = deleted.Add;
        host.BeforeDeleteDirectory = deleted.Add;

        var tool = CreateTool("cp", option, "/src", "/later", "/dest");
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("cp: /dest/src/bad: Is a directory\ncp: /dest/src/nested/bad: Is a directory\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("copied", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/dest/src/good"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal("nested copy", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/dest/src/nested/good"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal("later copy", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/dest/later"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.True(host.FileExists("/src/bad"));
        Assert.True(host.FileExists("/src/good"));
        Assert.True(host.FileExists("/src/nested/bad"));
        Assert.True(host.FileExists("/src/nested/good"));
        Assert.DoesNotContain(deleted, path => new ShellPath("/src").IsEqualToOrParentOf(path));
        Assert.True(host.FileExists("/later"));
    }

    [Fact]
    public async Task RecursiveCopyReportsListingFailure()
    {
        var host = new MockFileSystem();
        host.AddFile("/src/bad/hidden", "unavailable");
        host.AddFile("/src/good", "copy");
        host.BeforeListDirectory = path =>
        {
            if (path.Path == "/src/bad")
                host.AddFile(path.Path, "replacement");
        };
        var tool = CreateTool("cp", "-r", "/src", "/dest");

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("cp: /src/bad: Not a directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.True(host.FileExists("/src/good"));
        Assert.Equal("copy", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/dest/good"), FileLinkFollowing.Follow), CancellationToken.None));
    }

    [Fact]
    public async Task RecursiveCopyReportsCreationFailureWithoutCopyingOrDeleting()
    {
        var host = new MockFileSystem
        {
            CreateDirectoryOverride = _ => new DirectoryCreationResult.Failed(new OperationError("creation denied\n"))
        };
        host.AddFile("/src/file", "keep");
        var tool = CreateTool("cp", "-r", "/src", "/dest");

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("cp: /dest: creation denied\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.True(host.FileExists("/src/file"));
        Assert.False(host.FileExists("/dest/file"));
    }

    [Theory]
    [InlineData("cp", false)]
    [InlineData("cp", true)]
    [InlineData("mv", false)]
    [InlineData("mv", true)]
    public async Task SourceLookupFailureDoesNotAbortLaterOperands(string command, bool noClobber)
    {
        var host = new MockFileSystem();
        host.AddFile("/bad", "keep");
        host.AddFile("/also-bad", "keep too");
        host.AddFile("/good", "copy");
        host.AddDirectory("/dest");
        host.BeforeGetPathInfo = path =>
        {
            if (path.Path is "/bad" or "/also-bad")
                throw new PermissionDeniedException("Permission denied");
        };
        var tool = CreateTool(command, noClobber ? "-n" : "--", "/bad", "/also-bad", "/good", "/dest");

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal($"{command}: /bad: Permission denied\n{command}: /also-bad: Permission denied\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.True(host.FileExists("/bad"));
        Assert.True(host.FileExists("/also-bad"));
        Assert.False(host.FileExists("/dest/bad"));
        Assert.False(host.FileExists("/dest/also-bad"));
        Assert.Equal("copy", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/dest/good"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal(command == "cp", host.FileExists("/good"));
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task DestinationLookupFailureStopsBeforeMutatingFiles(string command)
    {
        var host = new MockFileSystem();
        host.AddFile("/src", "keep");
        host.AddFile("/dest", "old");
        host.BeforeGetPathInfo = path =>
        {
            if (path.Path == "/dest")
                throw new PermissionDeniedException("destination denied\n");
        };
        var tool = CreateTool(command, "/src", "/dest");

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal($"{command}: /dest: destination denied\n", host.GetOutput(FileDescriptor.StdErr));
        host.BeforeGetPathInfo = null;
        Assert.Equal("keep", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/src"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal("old", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/dest"), FileLinkFollowing.Follow), CancellationToken.None));
    }

    [Theory]
    [InlineData("cp", false)]
    [InlineData("cp", true)]
    [InlineData("mv", false)]
    public async Task NoClobberLookupFailureIsNotASkipAndDoesNotAbortIndependentCopies(string command, bool recursive)
    {
        var host = new MockFileSystem();
        host.AddFile("/src/bad", "keep");
        host.AddFile("/src/good", "copy");
        host.AddDirectory("/dest");
        var failedPath = recursive ? "/dest/src/bad" : "/dest/bad";
        host.BeforeGetPathInfo = path =>
        {
            if (path.Path == failedPath)
                throw new PermissionDeniedException("no-clobber lookup denied");
        };
        var tool = recursive
            ? CreateTool(command, "-rn", "/src", "/dest")
            : CreateTool(command, "-n", "/src/bad", "/src/good", "/dest");

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal($"{command}: {failedPath}: no-clobber lookup denied\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.True(host.FileExists("/src/bad"));
        Assert.False(host.FileExists(failedPath));
        Assert.True(host.FileExists(recursive ? "/dest/src/good" : "/dest/good"));
    }

    [Theory]
    [InlineData("/src/bad")]
    [InlineData("/dest/src")]
    public async Task ParentsLookupFailureDoesNotAbortLaterOperands(string failedPath)
    {
        var host = new MockFileSystem
        {
            CreateDirectoryOverride = path => path.Path == failedPath
                ? new DirectoryCreationResult.Failed(new OperationError("parent lookup denied\n")) : null
        };
        host.AddFile("/src/bad", "keep");
        host.AddFile("/good", "copy");
        host.AddDirectory("/dest");
        host.BeforeGetPathInfo = path =>
        {
            if (path.Path == failedPath)
                throw new PermissionDeniedException("parent lookup denied");
        };
        var tool = CreateTool("cp", "--parents", "/src/bad", "/good", "/dest");

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal($"cp: {failedPath}: parent lookup denied\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.True(host.FileExists("/src/bad"));
        Assert.False(host.FileExists("/dest/src/bad"));
        Assert.Equal("copy", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/dest/good"), FileLinkFollowing.Follow), CancellationToken.None));
    }

    [Theory]
    [InlineData(FilePathKind.File)]
    [InlineData(FilePathKind.Directory)]
    public async Task ParentsRejectsDivergentDestinationBeforeCreatingParents(FilePathKind sourceKind)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory)); // /link/../dest
        host.EnqueuePathInfo(FilePathInfo.FromKind(sourceKind));
        // /link points into /physical/sub, so /link/../dest and /dest differ.
        foreach (var key in new[] { "physical-destination", "canonical-destination" })
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory,
                new FileMetadata(null, DateTimeOffset.UnixEpoch, FileAccessRights.Read, null, null, null, null,
                    new FileIdentity(host, key))));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = CreateTool("cp", "-r", "--parents", "/src/child", "/link/../dest");

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Contains("Cannot safely modify", System.Text.Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
        Assert.Empty(host.DirectoryCreationRequests);
        Assert.Equal(new[] { "/link/../dest", "/dest" }, host.PathInfoBatches[^1].Select(path => path.Path));
    }

    [Theory]
    [InlineData("link/../file")]
    [InlineData("link/./../file")]
    [InlineData("link//../file")]
    public async Task ParentsRejectsDivergentAppendedTraversalBeforeCreatingParents(string source)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory)); // /out
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File)); // /file
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink)); // /out/link
        foreach (var key in new[] { "physical-parent", "canonical-parent" })
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory,
                new FileMetadata(null, DateTimeOffset.UnixEpoch, FileAccessRights.Read, null, null, null, null,
                    new FileIdentity(host, key))));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = CreateTool("cp", "--parents", source, "/out");

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Contains("Cannot safely modify", System.Text.Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
        Assert.Empty(host.DirectoryCreationRequests);
        Assert.Contains(host.PathInfoRequests, path => path.Path == "/out/link" && path.LinkFollowing == FileLinkFollowing.NoFollow);
        Assert.Equal(new[] { "/out/link/..", "/out" }, host.PathInfoBatches[^1].Select(path => path.Path));
    }

    [Fact]
    public async Task ParentsAllowsMatchingLinkTraversalAfterMissingParents()
    {
        var host = new TestOperationVisitor([])
        {
            DirectoryCreationOverride = path => path.Path == "/out/missing"
                ? new DirectoryCreationResult.Created() : new DirectoryCreationResult.AlreadyExistsAsDirectory()
        };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory)); // /out
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File)); // /file
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing)); // /out/missing
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink)); // /out/link -> /out/physical
        var destinationInfo = new FilePathInfo(FilePathKind.Directory,
            new FileMetadata(null, DateTimeOffset.UnixEpoch, FileAccessRights.Read, null, null, null, null,
                new FileIdentity(host, "destination")));
        // Compare the link's parent before creation; the host resolves the later copy itself.
        host.EnqueuePathInfo(destinationInfo);
        host.EnqueuePathInfo(destinationInfo);
        host.EnqueueCopyResult(null);
        var tool = CreateTool("cp", "--parents", "missing/../link/../file", "/out");

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Contains(host.DirectoryCreationRequests, path => path.Path == "/out/missing");
        Assert.Equal("/out/missing/../link/../file", Assert.Single(host.CopyRequests).Destination.Path);
    }

    [Theory]
    [InlineData("cp", false)]
    [InlineData("cp", true)]
    [InlineData("mv", false)]
    [InlineData("mv", true)]
    public async Task CancellationAndUnexpectedLookupFailuresPropagate(string command, bool canceled)
    {
        Exception failure = canceled ? new OperationCanceledException() : new InvalidOperationException("host bug");
        var host = new MockFileSystem();
        host.AddFile("/src", "keep");
        host.BeforeGetPathInfo = path =>
        {
            if (path.Path == "/src")
                throw failure;
        };
        var tool = CreateTool(command, "/src", "/dest");

        Assert.Same(failure, await Record.ExceptionAsync(() => tool.ExecuteAsync(host, CancellationToken.None)));

        Assert.True(host.FileExists("/src"));
        Assert.False(host.FileExists("/dest"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp", "-t dest a")]
    [InlineData("mv", "a --target-directory=dest")]
    [InlineData("cp", "-tdest -- a")]
    [InlineData("mv", "-ntdest a")]
    public async Task SingleSourceWithExplicitDirectoryIsTransferredOnce(string command, string operands)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "source");
        host.AddDirectory("/dest");
        var tool = CreateTool(command, operands.Split(' '));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("source", host.ReadFile("/dest/a"));
        Assert.Equal(command == "cp", host.FileExists("/a"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp", "-T a dest", 1)]
    [InlineData("mv", "--no-target-directory a dest", 1)]
    [InlineData("cp", "-TnT a dest", 0)]
    [InlineData("mv", "-Tn a dest", 0)]
    public async Task ExactTargetNeverAppendsBasename(string command, string operands, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "source");
        host.AddDirectory("/dest");
        var tool = CreateTool(command, operands.Split(' '));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.False(host.FileExists("/dest/a"));
        Assert.Equal("source", host.ReadFile("/a"));
        Assert.Equal(status == 0, host.GetOutput(FileDescriptor.StdErr).Length == 0);
    }

    [Theory]
    [InlineData("cp", "-t dest -tdest a")]
    [InlineData("mv", "--target-directory=dest -t dest a")]
    [InlineData("cp", "-T -t dest a")]
    [InlineData("mv", "-t dest --no-target-directory a")]
    [InlineData("cp", "--parents -T a dest")]
    [InlineData("mv", "-T a b dest")]
    [InlineData("cp", "-T a b dest")]
    [InlineData("mv", "-t missing a")]
    [InlineData("cp", "-t b a")]
    public async Task InvalidTargetFormDoesNotMutateSourcesOrDestination(string command, string operands)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "first");
        host.AddFile("/b", "second");
        host.AddDirectory("/dest");
        var tool = CreateTool(command, operands.Split(' '));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("first", host.ReadFile("/a"));
        Assert.Equal("second", host.ReadFile("/b"));
        Assert.False(host.FileExists("/dest/a"));
        Assert.False(host.FileExists("/dest/b"));
        Assert.False(host.FileExists("/missing"));
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task ExplicitTargetRetainsEarlierOperandWhenBasenamesCollide(string command)
    {
        var host = new MockFileSystem();
        host.AddFile("/x/a", "first");
        host.AddFile("/y/a", "second");
        host.AddDirectory("/dest");
        var tool = CreateTool(command, "-t", "dest", "x/a", "y/a");
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("first", host.ReadFile("/dest/a"));
        Assert.Equal("second", host.ReadFile("/y/a"));
    }

    [Fact]
    public async Task RecursiveExactTargetMergesAtSelectedDirectory()
    {
        var host = new MockFileSystem();
        host.AddFile("/src/a", "source");
        host.AddFile("/dest/b", "existing");
        var tool = CreateTool("cp", "-rT", "src", "dest");
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("source", host.ReadFile("/dest/a"));
        Assert.Equal("existing", host.ReadFile("/dest/b"));
        Assert.False(host.FileExists("/dest/src/a"));
    }

    private static IShellTool CreateTool(string command, params string[] arguments)
    {
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        return Assert.IsAssignableFrom<IShellTool>(command == "cp" ? Cp.TryParse(invocation) : Mv.TryParse(invocation));
    }
}
