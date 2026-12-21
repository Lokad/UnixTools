using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
namespace Lokad.UnixTools.Tests;

public sealed partial class RmTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RmRecursive_ReportsLookupFailuresAndContinuesLaterOperands(bool force)
    {
        var host = new MockFileSystem
        {
            BeforeGetPathInfo = path =>
            {
                if (path.Path == "/bad")
                    throw new global::Lokad.UnixTools.Hosting.Tree.PermissionDeniedException("Permission denied");
            }
        };
        host.AddFile("/bad/keep", "keep");
        host.AddFile("/later", "remove");
        host.BeforeListDirectory = _ => Assert.Fail("A failed lookup must not be traversed.");
        host.BeforeDeleteDirectory = _ => Assert.Fail("A failed lookup must not be deleted.");
        host.BeforeDeleteFile = path => Assert.Equal("/later", path.Path);
        var tool = Assert.IsType<Tools.Rm>(Tools.Rm.TryParse(BuildInvocation("rm", force ? "-rf" : "-r", "bad", "later")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("rm: bad: Permission denied\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.True(host.FileExists("/bad/keep"));
        Assert.False(host.FileExists("/later"));
        Assert.All(host.PathInfoBatches, batch => Assert.Equal(FilePathInfoRequest.KindOnly, batch.Request));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RmRecursive_OnlyForceIgnoresClassifiedLookupAbsence(bool force, bool parentValidation)
    {
        foreach (var kind in new[] { OperationErrorKind.NotFound, OperationErrorKind.PermissionDenied, OperationErrorKind.Unknown })
        {
            var host = new TestOperationVisitor([]) { RecordAppends = true };
            if (parentValidation)
                host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
            host.EnqueuePathInfoError(new OperationError("No such file or directory\n") { Kind = kind });
            if (parentValidation)
                host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            var path = parentValidation ? "gone/../bad" : "bad";
            var tool = Assert.IsType<Tools.Rm>(Tools.Rm.TryParse(BuildInvocation("rm", force ? "-rf" : "-r", path)));
            var ignored = force && kind is OperationErrorKind.NotFound or OperationErrorKind.NotDirectory;

            Assert.Equal(ignored ? 0 : 1, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Empty(host.DirectoryListingRequests);
            Assert.Empty(host.DeleteFileRequests);

            if (ignored)
                Assert.Empty(host.Appends);
            else
            {
                var diagnostic = Assert.Single(host.Appends);
                Assert.Equal(FileDescriptor.StdErr, diagnostic.Descriptor);
                Assert.Equal(System.Text.Encoding.UTF8.GetBytes($"rm: {path}: No such file or directory\n"), diagnostic.Content);
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RmRecursive_ContinuesAfterFailedListingOrDirectoryDeletion(bool force, bool beforeListing)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dir/failed");
        host.AddFile("/dir/good", "remove");
        host.AddFile("/later", "remove");
        if (beforeListing)
            host.BeforeListDirectory = path =>
            {
                if (path.Path == "/dir/failed")
                    host.AddFile(path.Path, "replacement");
            };
        host.BeforeDeleteDirectory = path =>
        {
            Assert.Equal("/dir/failed", path.Path);
            host.AddFile("/dir/failed/new", "keep");
        };
        var tool = Assert.IsType<Tools.Rm>(Tools.Rm.TryParse(BuildInvocation("rm", force ? "-rf" : "-r", "./dir", "/later")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.True(host.FileExists(beforeListing ? "/dir/failed" : "/dir/failed/new"));
        Assert.False(host.FileExists("/dir/good"));
        Assert.False(host.FileExists("/later"));
        Assert.Equal(beforeListing ? "rm: ./dir/failed: Not a directory\n" : "rm: ./dir/failed: Directory not empty\n",
            host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RmRecursive_ContinuesAfterFailedChildrenWithoutDeletingTheirParents(bool force, bool nested)
    {
        var host = new MockFileSystem();
        var failed = nested ? "/dir/a-locked/file" : "/dir/a-locked";
        host.AddFile(failed, "keep", permission: Tree.FileTreePermission.ReadOnly);
        host.AddFile("/dir/z-good", "remove");
        host.AddFile("/later", "remove");
        var deletions = new List<string>();
        host.BeforeDeleteFile = path => deletions.Add(path.Path);
        host.BeforeDeleteDirectory = path => Assert.Fail($"Unexpected parent deletion: {path}");
        var tool = Assert.IsType<Tools.Rm>(Tools.Rm.TryParse(BuildInvocation("rm", force ? "-rf" : "-r", "./dir", "/later")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal([failed, "/dir/z-good", "/later"], deletions);
        Assert.True(host.FileExists(failed));
        Assert.False(host.FileExists("/dir/z-good"));
        Assert.False(host.FileExists("/later"));
        Assert.Equal($"rm: .{failed}: Permission denied\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("//")]
    [InlineData("/dir/..")]
    [InlineData("/dir/.")]
    [InlineData("/dir/.///")]
    [InlineData("/dir/sub/..//")]
    public async Task RmRecursive_RejectsProtectedOperandsWithoutListingOrDeletion(string operand)
    {
        var host = new MockFileSystem();
        host.AddFile("/dir/sub/file", "keep");
        host.BeforeListDirectory = _ => Assert.Fail("Protected operand must not be traversed.");
        host.BeforeDeleteFile = _ => Assert.Fail("Protected operand must not delete files.");
        host.BeforeDeleteDirectory = _ => Assert.Fail("Protected operand must not delete directories.");
        var tool = Assert.IsType<Tools.Rm>(Tools.Rm.TryParse(BuildInvocation("rm", "-rf", operand)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.True(host.FileExists("/dir/sub/file"));
        Assert.Contains("refusing to remove", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rm_UsesFailureKindInsteadOfDiagnosticText(bool recursive, bool force)
    {
        foreach (var kind in new[] { OperationErrorKind.NotFound, OperationErrorKind.NotDirectory,
            OperationErrorKind.IsDirectory, OperationErrorKind.PermissionDenied, OperationErrorKind.Unknown })
        {
            var host = new MockFileSystem
            {
                DeleteFileError = new OperationError("provider says: No such file or directory\n") { Kind = kind }
            };
            host.AddFile("/file", "keep");
            var flags = recursive ? force ? "-rf" : "-r" : force ? "-f" : "--";
            var tool = Assert.IsType<Tools.Rm>(Tools.Rm.TryParse(BuildInvocation("rm", flags, "./file")));

            var ignored = force && kind is OperationErrorKind.NotFound or OperationErrorKind.NotDirectory;
            Assert.Equal(ignored ? 0 : 1, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal(ignored ? "" : "rm: ./file: provider says: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rm_HandlesFilesDisappearingAfterLookupOrListing(bool force, bool descendant)
    {
        var host = new MockFileSystem();
        var target = descendant ? "/dir/file" : "/file";
        host.AddFile(target, "gone");
        if (descendant)
            host.AddFile("/dir/next", "remove too");
        host.BeforeDeleteFile = path =>
        {
            host.BeforeDeleteFile = null;
            Assert.Equal(target, path.Path);
            Assert.Null(host.DeleteFileAsync(new FileEntryPath(path), CancellationToken.None).GetAwaiter().GetResult());
        };
        var tool = Assert.IsType<Tools.Rm>(Tools.Rm.TryParse(BuildInvocation("rm", force ? "-rf" : "-r", descendant ? "/dir" : target)));

        Assert.Equal(force ? 0 : 1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(force, string.IsNullOrEmpty(host.GetOutput(FileDescriptor.StdErr)));
        if (descendant)
            Assert.False(host.FileExists("/dir/next"));
        if (descendant && force)
            Assert.False(await DirectoryExistsAsync(host, "/dir"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rm_HandlesDirectoriesDisappearingBeforeListingOrDeletion(bool force, bool beforeListing)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dir");
        if (beforeListing)
            host.BeforeListDirectory = RemoveDirectory;
        else
            host.BeforeDeleteDirectory = RemoveDirectory;
        var tool = Assert.IsType<Tools.Rm>(Tools.Rm.TryParse(BuildInvocation("rm", force ? "-rf" : "-r", "/dir")));

        Assert.Equal(force ? 0 : 1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(force, string.IsNullOrEmpty(host.GetOutput(FileDescriptor.StdErr)));

        void RemoveDirectory(ShellPath path)
        {
            host.BeforeListDirectory = null;
            host.BeforeDeleteDirectory = null;
            Assert.Null(host.DeleteDirectoryAsync(new FileEntryPath(path), CancellationToken.None).GetAwaiter().GetResult());
        }
    }

    [Fact]
    public async Task RmForce_ReportsADirectoryThatGainsEntriesBeforeDeletion()
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dir");
        host.BeforeDeleteDirectory = path => host.AddFile(path.Child("new").Path, "keep");
        var tool = Assert.IsType<Tools.Rm>(Tools.Rm.TryParse(BuildInvocation("rm", "-rf", "/dir")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("Directory not empty", host.GetOutput(FileDescriptor.StdErr));
        Assert.True(host.FileExists("/dir/new"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RmForce_PropagatesCancellationAndUnexpectedFailures(bool canceled, bool metadata)
    {
        Exception failure = canceled ? new OperationCanceledException() : new IOException("storage failure");
        var host = new MockFileSystem();
        if (metadata)
            host.BeforeGetPathInfo = _ => throw failure;
        else
            host.BeforeDeleteFile = _ => throw failure;
        host.AddFile("/file", "keep");
        host.AddFile("/later", "keep");
        var tool = Assert.IsType<Tools.Rm>(Tools.Rm.TryParse(BuildInvocation("rm", metadata ? "-rf" : "-f", "/file", "/later")));

        Assert.Same(failure, await Record.ExceptionAsync(() => tool.ExecuteAsync(host, CancellationToken.None)));
        Assert.True(host.FileExists("/file"));
        Assert.True(host.FileExists("/later"));
    }
}
