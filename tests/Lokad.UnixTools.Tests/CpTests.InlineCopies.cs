using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class CpTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cp_RepeatedCopiesShareInlineContent(bool editExisting)
    {
        var store = new TestContentStore(failCommit: true, failDispose: true);
        var root = editExisting
            ? TreeSource.Source(TreeSource.File("source", "original"), TreeSource.File("copy-0", "old copy"))
            : TreeSource.Empty();
        var host = new BasicShellHost(root, StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var source = new ShellPath("/source");
        var expected = new string('x', 512 * 1024);
        Assert.True(await host.WriteFileAsync(new FilePathLookup(source, FileLinkFollowing.Follow), expected, CancellationToken.None));
        var info = await host.GetPathInfoAsync(new FilePathLookup(source, FileLinkFollowing.Follow), FilePathInfoRequest.MetadataWithExactSize, CancellationToken.None);
        Assert.Equal(FilePathKind.File, info.Kind);
        var snapshot = await host.FileTree.GetFileContentAsync(source.Path, CancellationToken.None);

        const int copies = 32;
        for (var index = 0; index < copies; index++)
        {
            // Include copies of copies as well as repeated copies of the original.
            var from = index % 2 == 0 ? "/source" : $"/copy-{index - 1}";
            var tool = Assert.IsType<Cp>(Cp.TryParse(BuildInvocation("cp", from, $"/copy-{index}")));
            Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
            var copy = await host.FileTree.GetFileContentAsync($"/copy-{index}", CancellationToken.None);
            Assert.Equal(FileContentSourceKind.Inline, copy.Kind);
            // ReadOnlyMemory equality checks the backing storage, offset and length.
            Assert.True(snapshot.InlineContent.Equals(copy.InlineContent));
        }

        Assert.Equal(info, await host.GetPathInfoAsync(new FilePathLookup(source, FileLinkFollowing.Follow), FilePathInfoRequest.MetadataWithExactSize, CancellationToken.None));
        Assert.Equal(expected, await host.ReadFileAsync(new FilePathLookup(new ShellPath("/copy-0"), FileLinkFollowing.Follow), CancellationToken.None));
        var diff = host.FileTree.GetDiff();
        Assert.Equal(copies + 1, diff.Changes.Count);
        Assert.Equal(editExisting ? TreeChangeKind.FileModified : TreeChangeKind.FileCreated,
            Assert.Single(diff.Changes, change => change.Path.Path == source.Path).Kind);
        Assert.All(diff.Changes, change => Assert.True(snapshot.InlineContent.Equals(change.ContentSource.InlineContent)));
        Assert.Empty(store.Writers);
        Assert.Empty(host.StandardError.TextContent);
    }

    [Theory]
    [InlineData("/source")]
    [InlineData("/copy")]
    public async Task Cp_LaterWritesAndDeletionRemainIndependent(string editedPath)
    {
        var store = new TestContentStore(failCommit: true, failDispose: true);
        var host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        Assert.True(await host.WriteFileAsync(new FilePathLookup(new ShellPath("/source"), FileLinkFollowing.Follow), "original", CancellationToken.None));
        Assert.Null(await host.CopyFileAsync(new FilePathLookup(new ShellPath("/source"), FileLinkFollowing.Follow), new FilePathLookup(new ShellPath("/copy"), FileLinkFollowing.Follow), FileOverwriteMode.ReplaceExisting, CancellationToken.None));
        var untouched = new ShellPath(editedPath == "/source" ? "/copy" : "/source");
        var edited = new ShellPath(editedPath);
        var opened = await host.OpenWritableFileAsync(new FilePathLookup(edited, FileLinkFollowing.Follow), WritableFileOpenMode.WriteAppend, FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, CancellationToken.None);
        var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
        Assert.False((await host.WriteAsync(descriptor, "+append", CancellationToken.None)).IsError);
        await host.CloseDescriptorAsync(descriptor);
        Assert.Equal("original+append", await host.ReadFileAsync(new FilePathLookup(edited, FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal("original", await host.ReadFileAsync(new FilePathLookup(untouched, FileLinkFollowing.Follow), CancellationToken.None));

        Assert.Null(await host.CopyFileAsync(new FilePathLookup(edited, FileLinkFollowing.Follow), new FilePathLookup(new ShellPath("/edited-copy"), FileLinkFollowing.Follow), FileOverwriteMode.ReplaceExisting, CancellationToken.None));
        Assert.True(await host.WriteFileAsync(new FilePathLookup(edited, FileLinkFollowing.Follow), "replacement", CancellationToken.None));
        Assert.Equal("original+append", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/edited-copy"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Null(await host.DeleteFileAsync(new FileEntryPath(edited), CancellationToken.None));
        Assert.Equal("original", await host.ReadFileAsync(new FilePathLookup(untouched, FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Empty(store.Writers);
    }

    [Fact]
    public async Task Cp_SharesOwnedContentWithoutRetainingCallerBuffers()
    {
        var content = "prefix:original:suffix"u8.ToArray();
        var host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        Assert.True(await host.FileTree.SetFileContentAsync("/source",
            FileContentSource.FromInline(content.AsMemory(7, 8)), DateTimeOffset.UnixEpoch, CancellationToken.None));
        Assert.Null(await host.CopyFileAsync(new FilePathLookup(new ShellPath("/source"), FileLinkFollowing.Follow), new FilePathLookup(new ShellPath("/copy"), FileLinkFollowing.Follow), FileOverwriteMode.ReplaceExisting, CancellationToken.None));

        Array.Fill(content, (byte)'!');

        Assert.Equal("original", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/source"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal("original", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/copy"), FileLinkFollowing.Follow), CancellationToken.None));
    }

    [Theory]
    [InlineData("mv /file /moved; mv /moved /file")]
    [InlineData("mv /dir /moved-dir; mv /moved-dir /dir")]
    public async Task MovesDoNotUploadInlineFiles(string command)
    {
        var store = new TestContentStore(failCommit: true, failDispose: true);
        var script = "echo original > /file; mkdir /dir; echo original > /dir/file; "
            + "for n in {1..20}; do " + command + "; done";

        await using var result = await EndToEndHarness.RunScriptAsync(script, TreeSource.Empty(), store);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Empty(store.Writers);
        Assert.Equal("original\n",
            await result.Host.ReadFileAsync(new FilePathLookup(new ShellPath("/file"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal("original\n", await result.Host.ReadFileAsync(new FilePathLookup(new ShellPath("/dir/file"), FileLinkFollowing.Follow), CancellationToken.None));
    }

    [Fact]
    public async Task Cp_ExistingBlobReferencesRequireNoContentReadsOrUploads()
    {
        var store = new TestContentStore(failCommit: true, failDispose: true);
        // The blob is deliberately absent: trying to read its content would fail.
        var blob = store[new Hash("0123456789ABCDEF0123456789ABCDEF")];
        var host = new BasicShellHost(TreeSource.Source(TreeSource.BlobFile("source", 100, blob)), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        Assert.Null(await host.CopyFileAsync(new FilePathLookup(new ShellPath("/source"), FileLinkFollowing.Follow), new FilePathLookup(new ShellPath("/copy"), FileLinkFollowing.Follow), FileOverwriteMode.ReplaceExisting, CancellationToken.None));
        Assert.Null(await host.CopyFileAsync(new FilePathLookup(new ShellPath("/copy"), FileLinkFollowing.Follow), new FilePathLookup(new ShellPath("/copy-2"), FileLinkFollowing.Follow), FileOverwriteMode.ReplaceExisting, CancellationToken.None));

        Assert.Empty(store.Writers);
        Assert.False(host.FileTree.TryGetDiffForPath("/source", out _));
        Assert.All(host.FileTree.GetDiff().Changes, change =>
        {
            Assert.Equal(DiffContentSourceKind.InitialPath, change.ContentSource.Kind);
            Assert.Equal("/source", change.ContentSource.InitialPath);
            Assert.Same(blob, change.ContentSource.Blob);
        });
    }
}
