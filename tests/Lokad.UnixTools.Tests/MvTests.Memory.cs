using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class MvTests
{
    [Fact]
    public async Task Mv_RefusedPreparationPreservesSourceAndReleasesScratch()
    {
        const int FileCount = 500;
        const long AllowanceBytes = 4 * 1024 * 1024;
        const long PreparationBytes = 128 * 1024;
        var governor = new MemoryGovernor(AllowanceBytes);
        using var tree = new FileTree(TreeSource.Source(TreeSource.Directory("source",
                Enumerable.Range(0, FileCount).Select(index => TreeSource.File($"f{index:D4}", "content")).ToArray())),
            new MemoryStore(), governor);
        await tree.ListDirectoryAsync("/source", CancellationToken.None);
        var baseline = governor.ReservedBytes;
        using (var pressure = governor.Reserve(AllowanceBytes - baseline - PreparationBytes))
        {
            var before = governor.ReservedBytes;
            await Assert.ThrowsAsync<MemoryBudgetExceededException>(() => tree.RenameEntryAsync(
                new FileEntryPath(new ShellPath("/source")),
                new FileEntryPath(new ShellPath("/destination")),
                FileOverwriteMode.ReplaceExisting, CancellationToken.None).AsTask());
            Assert.Equal(before, governor.ReservedBytes);
        }
        Assert.Equal(FileCount, (await tree.ListDirectoryAsync("/source", CancellationToken.None)).Entries.Count);
        Assert.Equal(FilePathKind.Missing, await tree.GetPathKindAsync("/destination", CancellationToken.None));
    }

    [Fact]
    public async Task Mv_PreparationAdmissionsAreBatched()
    {
        const int FileCount = 1000;
        const long AllowanceBytes = 8 * 1024 * 1024;
        var governor = new MemoryGovernor(AllowanceBytes);
        var counted = new CountingMemoryBudget(governor);
        using var tree = new FileTree(TreeSource.Source(TreeSource.Directory("source",
                Enumerable.Range(0, FileCount).Select(index => TreeSource.File($"f{index:D4}", "content")).ToArray())),
            new MemoryStore(), counted);
        await tree.ListDirectoryAsync("/source", CancellationToken.None);
        var before = counted.AdmissionCalls;

        Assert.Null(await tree.RenameEntryAsync(
            new FileEntryPath(new ShellPath("/source")),
            new FileEntryPath(new ShellPath("/destination")),
            FileOverwriteMode.ReplaceExisting, CancellationToken.None));

        Assert.InRange(counted.AdmissionCalls - before, 1, FileCount / 16);
        Assert.Equal(FileCount, (await tree.ListDirectoryAsync("/destination", CancellationToken.None)).Entries.Count);
        Assert.True(governor.PeakBytes > governor.ReservedBytes);
        tree.Dispose();
        Assert.Equal(0, governor.ReservedBytes);
    }
}
