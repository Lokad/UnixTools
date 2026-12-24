using System.Text;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Files;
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
