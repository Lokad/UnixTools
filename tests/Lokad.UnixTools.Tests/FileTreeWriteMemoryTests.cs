using System.Text;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests;

public sealed class FileTreeWriteMemoryTests
{
    private static readonly CancellationToken Token = CancellationToken.None;

    [Fact]
    public async Task SecondWriterRequiresCreditForBothMapsAsWellAsScratch()
    {
        var governor = new MemoryGovernor(128 * 1024);
        using (var tree = new FileTree(TreeSource.Empty(), new MemoryStore(), governor))
        {
            var first = await OpenAsync(tree, FileOpenMode.WriteAppend);
            await WriteAsync(first, "one");
            var before = governor.ReservedBytes;
            using (governor.Reserve(governor.LimitBytes - before - DescriptorReader.BufferSize))
            {
                await Assert.ThrowsAsync<MemoryBudgetExceededException>(() => OpenAsync(tree, FileOpenMode.WriteAppend));
            }
            Assert.Equal(before, governor.ReservedBytes);
            Assert.True(await first.CloseAsync(Token));
            Assert.Equal("one", await ReadAsync(tree));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterleavedAppendsRejectUnfundedGrowthBeforeCopying(bool reverseClose)
    {
        var governor = new MemoryGovernor(256 * 1024);
        using (var tree = new FileTree(TreeSource.Empty(), new MemoryStore(), governor))
        {
            var a = await OpenAsync(tree, FileOpenMode.WriteAppend);
            var b = await OpenAsync(tree, FileOpenMode.WriteAppend);
            for (var index = 0; index < 4; index++)
            {
                await WriteAsync(a, "a");
                await WriteAsync(b, "b");
            }

            // Credit would cover a doubled private journal alone (8 four-long entries).
            var before = governor.ReservedBytes;
            using (governor.Reserve(governor.LimitBytes - before - 8 * 4 * sizeof(long)))
                await Assert.ThrowsAsync<MemoryBudgetExceededException>(() => WriteAsync(a, "x"));
            Assert.Equal(before, governor.ReservedBytes);
            Assert.True(await (reverseClose ? b : a).CloseAsync(Token));
            Assert.True(await (reverseClose ? a : b).CloseAsync(Token));
            Assert.True(governor.ReservedBytes < before - DescriptorReader.BufferSize);
            Assert.Equal("abababab", await ReadAsync(tree));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OverlaysUseWriteOrderAndKeepTheEarlierSnapshot(bool reverseClose)
    {
        var governor = new MemoryGovernor(256 * 1024);
        using (var tree = new FileTree(TreeSource.Empty(), new MemoryStore(), governor))
        {
            var content = FileContentSource.FromInline("1234"u8.ToArray());
            Assert.True(await tree.SetFileContentAsync("/x", content, null, Token));
            var snapshot = await OpenAsync(tree, FileOpenMode.Read);
            var a = await OpenAsync(tree, FileOpenMode.ReadWrite);
            var b = await OpenAsync(tree, FileOpenMode.ReadWrite);
            await WriteAsync(a, "abcde");
            await WriteAsync(b, "XY");
            await WriteAsync(a, "!");
            Assert.True(await (reverseClose ? b : a).CloseAsync(Token));
            Assert.True(await (reverseClose ? a : b).CloseAsync(Token));
            Assert.Equal("1234", await ReadAndCloseAsync(snapshot));
            Assert.Equal("XYcde!", await ReadAsync(tree));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task ReplacingContentRetiresOldJournalsAndPreservesOpenSnapshots()
    {
        var governor = new MemoryGovernor(256 * 1024);
        using (var tree = new FileTree(TreeSource.Empty(), new MemoryStore(), governor))
        {
            var a = await OpenAsync(tree, FileOpenMode.WriteAppend);
            var b = await OpenAsync(tree, FileOpenMode.WriteAppend);
            await WriteAsync(a, "old");
            await WriteAsync(b, "discard");
            Assert.True(await a.CloseAsync(Token));
            var snapshot = await OpenAsync(tree, FileOpenMode.Read);
            Assert.True(await tree.SetFileContentAsync("/x", FileContentSource.FromInline("new"u8.ToArray()), null, Token));
            await WriteAsync(b, "!");
            Assert.True(await b.CloseAsync(Token));
            Assert.Equal("old", await ReadAndCloseAsync(snapshot));
            Assert.Equal("new!", await ReadAsync(tree));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovingAnOpenFileReturnsItsEntryCreditAfterClose(bool rename)
    {
        var governor = new MemoryGovernor(192 * 1024);
        using (var tree = new FileTree(TreeSource.Empty(), new MemoryStore(), governor))
        {
            // Leaking one removed entry per pass would exceed the whole allowance.
            for (var index = 0; index < 512; index++)
            {
                var writer = await OpenAsync(tree, FileOpenMode.WriteAppend);
                if (rename)
                {
                    Assert.Null(await tree.RenameEntryAsync(new FileEntryPath(new ShellPath("/x")),
                        new FileEntryPath(new ShellPath("/renamed")), FileOverwriteMode.ReplaceExisting, Token));
                }
                Assert.Null(await tree.DeleteFileAsync(rename ? "/renamed" : "/x", Token));
                Assert.True(await writer.CloseAsync(Token));
            }
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task RemovingASubtreeKeepsWritersIndependentOfTheNewEntry()
    {
        var governor = new MemoryGovernor(256 * 1024);
        using (var tree = new FileTree(TreeSource.Empty(), new MemoryStore(), governor))
        {
            Assert.True(await tree.CreateDirectoryAsync("/d", Token));
            var writer = Assert.IsAssignableFrom<IFileDescriptor>(await tree.OpenFileAsync("/d/x", FileOpenMode.WriteAppend, Token));
            Assert.Null(await tree.RenameEntryAsync(new FileEntryPath(new ShellPath("/d")),
                new FileEntryPath(new ShellPath("/moved")), FileOverwriteMode.ReplaceExisting, Token));
            await WriteAsync(writer, "old");
            Assert.True(tree.RestorePaths(["/moved", "/moved/x"]));
            Assert.True(await tree.SetFileContentAsync("/moved/x", FileContentSource.FromInline("new"u8.ToArray()), null, Token));
            Assert.True(await writer.CloseAsync(Token));
            var current = await tree.GetFileContentAsync("/moved/x", Token);
            Assert.Equal("new"u8.ToArray(), current.InlineContent.ToArray());
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    private static async Task<IFileDescriptor> OpenAsync(FileTree tree, FileOpenMode mode) =>
        Assert.IsAssignableFrom<IFileDescriptor>(await tree.OpenFileAsync("/x", mode, Token));

    private static async Task WriteAsync(IFileDescriptor writer, string text) =>
        Assert.Equal(DescriptorWriteResult.Open, await writer.WriteAsync(Encoding.UTF8.GetBytes(text), Token));

    private static async Task<string> ReadAsync(FileTree tree) =>
        await ReadAndCloseAsync(await OpenAsync(tree, FileOpenMode.Read));

    private static async Task<string> ReadAndCloseAsync(IFileDescriptor reader)
    {
        try
        {
            using var read = await reader.ReadAsync(new DescriptorReadRequest(32, 32), Token);
            return Encoding.UTF8.GetString(read.Content.Span);
        }
        finally
        {
            await reader.CloseAsync(Token);
        }
    }
}
