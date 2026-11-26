using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class DirectoryMemoryTests
{
    private const int EntryCount = 10_000;
    private const long AllowanceBytes = 16 * 1024 * 1024;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecursiveListingAdmitsPendingPathsInBatchesAndReleasesThem(bool limited)
    {
        const int Directories = 1_000;
        const int ParentCharacters = 1_000;
        const long SmallAllowanceBytes = 2 * 1024 * 1024;
        var parent = new string('d', ParentCharacters);
        var children = Enumerable.Range(0, Directories)
            .Select(i => (FileTreeSourceNode)TreeSource.Directory($"d{i:D4}")).ToArray();
        var governor = new MemoryGovernor(limited ? SmallAllowanceBytes : AllowanceBytes);
        var counted = new CountingMemoryBudget(governor);
        await using var host = new BasicShellHost(TreeSource.Source(TreeSource.Directory(parent, children)),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, counted);
        await host.FileTree.ListDirectoryAsync("/" + parent, CancellationToken.None);
        var baseline = governor.ReservedBytes;
        var before = counted.AdmissionCalls;

        var result = await host.RunAsync($"ls -R /{parent} >/dev/null", CancellationToken.None);

        Assert.Equal(limited ? 1 : 0, result.ExitCode);
        if (limited)
            Assert.Contains("shared memory budget exhausted", host.StandardError.TextContent);
        else
            Assert.Empty(host.StandardError.TextContent);
        Assert.InRange(counted.AdmissionCalls - before, 1, Directories / 2);
        Assert.Equal(baseline, governor.ReservedBytes);
        Assert.Equal(0, (await host.RunAsync("true", CancellationToken.None)).ExitCode);
    }

    [Fact]
    public async Task RecursiveListingReusesAllowanceFromVisitedDirectories()
    {
        const int ParentCharacters = 1_000;
        const int Branches = 8;
        const int ChildrenPerBranch = 128;
        const long MemoryBudgetBytes = 2 * 1024 * 1024;
        var parent = new string('d', ParentCharacters);
        var branches = Enumerable.Range(0, Branches).Select(branch => (FileTreeSourceNode)TreeSource.Directory(
            $"b{branch}", Enumerable.Range(0, ChildrenPerBranch)
                .Select(child => (FileTreeSourceNode)TreeSource.Directory($"d{child:D4}")).ToArray())).ToArray();
        var governor = new MemoryGovernor(MemoryBudgetBytes);
        await using var host = new BasicShellHost(TreeSource.Source(TreeSource.Directory(parent, branches)),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor);
        await host.FileTree.ListDirectoryAsync("/" + parent, CancellationToken.None);
        for (var branch = 0; branch < Branches; branch++)
            await host.FileTree.ListDirectoryAsync($"/{parent}/b{branch}", CancellationToken.None);
        var baseline = governor.ReservedBytes;

        Assert.Equal(0, (await host.RunAsync($"ls -R /{parent} >/dev/null", CancellationToken.None)).ExitCode);

        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(baseline, governor.ReservedBytes);
    }

    [Theory]
    [InlineData("ls /dir")]
    [InlineData("ls -l /dir")]
    [InlineData("find /dir -type f")]
    public async Task LargeDirectoryCannotBypassSmallAllowance(string command)
    {
        const long SmallAllowanceBytes = 128 * 1024;
        var governor = new MemoryGovernor(SmallAllowanceBytes);
        await using (var host = new BasicShellHost(CreateSource(), StandardShellTools.Registry,
            new MemoryStore(), ShellCaptureLimits.Standard, governor))
        {
            Assert.NotEqual(0, (await host.RunAsync(command + " >/dev/null", CancellationToken.None)).ExitCode);
            Assert.Contains("shared memory budget exhausted", host.StandardError.TextContent);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CachedDirectoryAdmitsBatchesAndReusesAllowance(bool hints)
    {
        var governor = new MemoryGovernor(AllowanceBytes);
        var counted = new CountingMemoryBudget(governor);
        using (var tree = new FileTree(CreateSource(), new MemoryStore(), counted))
        {
            if (hints)
                for (var i = 0; i < EntryCount; i++)
                    tree.AddPathHint($"/dir/f{i:D5}");
            var listing = await tree.ListDirectoryAsync("/dir", CancellationToken.None);
            Assert.Equal(EntryCount, listing.Entries.Count);
            Assert.InRange(governor.ReservedBytes, EntryCount * 128, AllowanceBytes);
            Assert.InRange(counted.AdmissionCalls, 1, EntryCount / 16);
            var before = counted.AdmissionCalls;
            var retained = governor.ReservedBytes;
            // Traversal can re-advertise the source even when its nodes are already cached.
            for (var i = 0; i < 10; i++)
            {
                await tree.PrepareRecursiveTraversalAsync(["/dir"], CancellationToken.None);
                Assert.Equal(EntryCount, (await tree.ListDirectoryAsync("/dir", CancellationToken.None)).Entries.Count);
            }
            Assert.Equal(before, counted.AdmissionCalls);
            Assert.Equal(retained, governor.ReservedBytes);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task RefusedSourceLoadCanBeRetriedWithoutPublishingAPartialListing()
    {
        var governor = new MemoryGovernor(AllowanceBytes);
        using var tree = new FileTree(CreateSource(), new MemoryStore(), governor);
        using (var pressure = governor.Reserve(AllowanceBytes))
        {
            await Assert.ThrowsAsync<MemoryBudgetExceededException>(async () =>
                await tree.ListDirectoryAsync("/dir", CancellationToken.None));
            Assert.Equal(AllowanceBytes, governor.ReservedBytes);
        }
        Assert.Equal(EntryCount, (await tree.ListDirectoryAsync("/dir", CancellationToken.None)).Entries.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverlayEntriesAdmitBatchesAndReturnDeletedCapacity(bool files)
    {
        const int CreatedEntries = 1_000;
        const int MaximumIdleCreditBytes = 256 * 1024;
        var governor = new MemoryGovernor(AllowanceBytes);
        var counted = new CountingMemoryBudget(governor);
        using (var tree = new FileTree(TreeSource.Empty(), new MemoryStore(), counted))
        {
            for (var pass = 0; pass < 3; pass++)
            {
                var before = counted.AdmissionCalls;
                for (var i = 0; i < CreatedEntries; i++)
                {
                    var path = $"/entry{i:D4}";
                    Assert.True(files
                        ? await tree.SetFileContentAsync(path, FileContentSource.FromInline(ReadOnlyMemory<byte>.Empty),
                            null, CancellationToken.None)
                        : await tree.CreateDirectoryAsync(path, CancellationToken.None));
                }
                Assert.InRange(governor.ReservedBytes, CreatedEntries * 128, AllowanceBytes);
                for (var i = 0; i < CreatedEntries; i++)
                {
                    var path = $"/entry{i:D4}";
                    if (files)
                        Assert.Null(await tree.DeleteFileAsync(path, CancellationToken.None));
                    else
                        Assert.True(await tree.DeleteDirectoryAsync(path, CancellationToken.None));
                }
                Assert.Empty((await tree.ListDirectoryAsync("/", CancellationToken.None)).Entries);
                Assert.InRange(counted.AdmissionCalls - before, 1, CreatedEntries / 16);
                Assert.InRange(governor.ReservedBytes, 0, MaximumIdleCreditBytes);
                // Deleted metadata must make room for a different consumer, not only new entries.
                using var nextCommand = governor.Reserve(AllowanceBytes - MaximumIdleCreditBytes);
            }
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task RefusedOverlayCreationLeavesNoEntryAndCanBeRetried()
    {
        var governor = new MemoryGovernor(AllowanceBytes);
        using var tree = new FileTree(TreeSource.Empty(), new MemoryStore(), governor);
        using (var pressure = governor.Reserve(AllowanceBytes))
        {
            await Assert.ThrowsAsync<MemoryBudgetExceededException>(async () =>
                await tree.CreateDirectoryAsync("/new", CancellationToken.None));
            Assert.Empty((await tree.ListDirectoryAsync("/", CancellationToken.None)).Entries);
        }
        Assert.True(await tree.CreateDirectoryAsync("/new", CancellationToken.None));
        Assert.True(await tree.CreateDirectoryAsync("/new/child", CancellationToken.None));
        var retained = governor.ReservedBytes;
        // Overlapping restore roots must release each subtree only once.
        Assert.True(tree.RestorePaths(["/new/child", "/new"]));
        Assert.True(await tree.CreateDirectoryAsync("/new", CancellationToken.None));
        Assert.True(await tree.CreateDirectoryAsync("/new/child", CancellationToken.None));
        Assert.Equal(retained, governor.ReservedBytes);
    }

    private static IFileTreeSource CreateSource() => TreeSource.Source(TreeSource.Directory("dir",
        Enumerable.Range(0, EntryCount).Select(i => (FileTreeSourceNode)TreeSource.File($"f{i:D5}", "")).ToArray()));
}
