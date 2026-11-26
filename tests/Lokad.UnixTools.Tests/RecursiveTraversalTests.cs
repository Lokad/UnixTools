using Lokad.UnixTools.Files;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tests;

public sealed class RecursiveTraversalTests
{

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecursiveListingsFallBackAfterExpectedReadAheadFailures(bool denied)
    {
        var source = new RecordingRecursiveSource
        {
            ReadAheadFailure = denied ? new PermissionDeniedException("unreadable descendant")
                : new MissingPathException("unavailable descendant")
        };
        var host = new BasicShellHost(source, StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        ShellPath[] paths = [new("/one"), new("/missing"), new("/one/two"), new("/one")];

        var listings = await host.ListDirectoriesAsync(paths.Select(path => new FilePathLookup(path, FileLinkFollowing.Follow)).ToArray(),
            DirectoryMetadataRequest.None, DirectorySnapshotRequest.None, DirectoryAccessPattern.RecursiveTraversal, CancellationToken.None);

        Assert.Equal(new[] { "/one", "/missing", "/one/two" }, Assert.Single(source.RecursiveRequests));
        Assert.Equal("two", Assert.Single(listings[0].Entries).Name);
        Assert.Equal("No such file or directory\n", listings[1].Error?.Message);
        Assert.Equal("three", Assert.Single(listings[2].Entries).Name);
        Assert.Equal(listings[0].Entries, listings[3].Entries);
        Assert.NotEmpty(source.ShallowRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecursiveListingsPropagateUnexpectedFailures(bool canceled)
    {
        Exception failure = canceled ? new OperationCanceledException() : new IOException("provider failure");
        var source = new RecordingRecursiveSource { ReadAheadFailure = failure };
        var host = new BasicShellHost(source, StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        Assert.Same(failure, await Record.ExceptionAsync(() =>
            host.ListDirectoryAsync(new FilePathLookup(ShellPath.Root, FileLinkFollowing.Follow),
                DirectoryMetadataRequest.None, DirectorySnapshotRequest.None, DirectoryAccessPattern.RecursiveTraversal, CancellationToken.None)));

        Assert.Single(source.RecursiveRequests);
        Assert.Empty(source.ShallowRequests);
    }

    private sealed class RecordingRecursiveSource : IFileTreeSource
    {
        public Exception? ReadAheadFailure { get; init; }

        public List<string[]> ShallowRequests { get; } = [];

        public List<string[]> RecursiveRequests { get; } = [];

        public ValueTask<FileTreeSourceResponse> LoadAsync(
            IReadOnlyList<string> paths,
            Lokad.UnixTools.Hosting.Memory.IMemoryBudget responseMemory,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ShallowRequests.Add([.. paths]);
            return ValueTask.FromResult(CompleteTree());
        }

        public ValueTask<FileTreeSourceResponse> PrepareRecursiveTraversalAsync(
            IReadOnlyList<string> paths,
            Lokad.UnixTools.Hosting.Memory.IMemoryBudget responseMemory,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RecursiveRequests.Add([.. paths]);
            if (ReadAheadFailure is { } failure)
                throw failure;
            return ValueTask.FromResult(CompleteTree());
        }

        private static FileTreeSourceResponse CompleteTree() =>
            new(
            [
                new FileTreeSourceTree(
                    "/",
                    Directory(
                        string.Empty,
                        Directory(
                            "one",
                            Directory(
                                "two",
                                Directory(
                                    "three",
                                    Directory(
                                        "four",
                                        new FileTreeSourceFile(
                                            "needle.txt",
                                            DateTimeOffset.UnixEpoch,
                                            DateTimeOffset.UnixEpoch,
                                            new FileTreeContentHandle(7, "needle\n"u8.ToArray(), blob: null))))))))
            ]);

        private static FileTreeSourceDirectory Directory(
            string name,
            params FileTreeSourceNode[] children) =>
            new(name, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, children);
    }
}
