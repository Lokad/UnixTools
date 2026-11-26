using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class FileTreeWalkerTests
{
    [Fact]
    public async Task EmitsDirectoriesBeforeFiles()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/nested/file.txt", "content");
        var entries = new List<string>();

        var walked = await FileTreeWalker.WalkAsync(
            fs,
            [PathResolution.ResolveArgument("/input", ShellPath.Root)],
            (_, entry) =>
            {
                entries.Add((entry.IsDirectory ? "d:" : "f:") + entry.Path.Path);
                return Task.FromResult(true);
            },
            (_, _) => Task.CompletedTask,
            FileSizeRequest.KnownOnly,
            CancellationToken.None);

        Assert.True(walked);
        Assert.Equal(["d:/input", "d:/input/nested", "f:/input/nested/file.txt"], entries);
        Assert.Equal("/input", Assert.Single(Assert.Single(fs.ResolutionBatches)).Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReusedListingsRespectConsumerStopAndCancellation(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var fs = new MockFileSystem();
        fs.AddFile("/input/first", "first");
        fs.AddFile("/input/second", "second");
        var entries = new List<string>();

        var walk = FileTreeWalker.WalkAsync(fs, [PathResolution.ResolveArgument("/input", ShellPath.Root)],
            (_, entry) =>
            {
                entries.Add(entry.Path.Path);
                if (entry.IsDirectory)
                    return Task.FromResult(true);
                if (cancel)
                    cancellation.Cancel();
                return Task.FromResult(cancel);
            }, (_, error) => throw new InvalidOperationException(error.Message), FileSizeRequest.KnownOnly, cancellation.Token);

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => walk);
        else
            Assert.False(await walk);
        Assert.Equal(new[] { "/input", "/input/first" }, entries);
        Assert.Equal("/input", Assert.Single(Assert.Single(fs.ResolutionBatches)).Path);
        Assert.Empty(fs.ReadDescriptors);
    }
}
