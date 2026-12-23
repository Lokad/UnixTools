using System.Formats.Tar;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Fact]
    public async Task DirectoryChanges_AffectFollowingNamesButNotTheArchiveOrListSource()
    {
        var host = new MockFileSystem();
        host.AddFile("/work/left/a", "L");
        host.AddFile("/work/right/a", "R");
        host.AddFile("/work/list", "a\n");
        var tool = Assert.IsType<Tar>(Tar.TryParse(InvocationAt("tar",
            ["cfC", "t", "left", "a", "--directory=../right", "-Tlist"], "/work")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(host.ResolutionBatches.SelectMany(batch => batch), p => p.Path == "/work/left/../right/a");
        using var buffer = new MemoryStream(host.ReadFileBytes("/work/t"));
        using var reader = new TarReader(buffer);
        foreach (var value in new[] { "L", "R" })
        {
            var entry = reader.GetNextEntry();
            Assert.NotNull(entry);
            Assert.Equal("a", entry.Name);
            using var content = new StreamReader(Assert.IsAssignableFrom<Stream>(entry.DataStream));
            Assert.Equal(value, await content.ReadToEndAsync());
        }
        Assert.Null(reader.GetNextEntry());
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("--recursion", "d")]
    [InlineData("--no-recursion", "d/b")]
    public async Task DirectoryChanges_RouteSelectedMembersThroughTheirOriginalLookups(string recursion, string second)
    {
        var files = new MockFileSystem();
        files.AddFile("/t", await SelectionArchiveAsync());
        files.AddDirectory("/left");
        files.AddDirectory("/right");
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar",
            "-xf", "t", recursion, "-Cleft", "a", "-C", "../right///", second)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new[] { "/left/a", "/left/../right/d/b" }, host.WritableOpenRequests.Select(w => w.Path.Path));
        Assert.Equal("A", files.ReadFile("/left/a"));
        Assert.Equal("B", files.ReadFile("/right/d/b"));
        Assert.False(files.FileExists("/a"));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Fact]
    public async Task DirectoryChanges_ApplyToAllEntriesWithoutMemberFilters()
    {
        var host = new MockFileSystem();
        host.AddDirectory("/out/sub");
        host.AddFile("/t", await SelectionArchiveAsync());
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar",
            "-xf", "t", "-Cout", "-Csub", "--strip-components=1")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("B", host.ReadFile("/out/sub/b"));
        Assert.False(host.FileExists("/out/sub/a"));
        Assert.False(host.FileExists("/b"));
    }

    [Fact]
    public async Task DirectoryChanges_BoundTheAccumulatedTraversalBeforeCreatingTheArchive()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A");
        host.AddFile("/t", "original");
        var args = new List<string> { "-cf", "t" };
        args.AddRange(Enumerable.Repeat("-C.", 65));
        args.Add("a");
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", args.ToArray())));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("64-component", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("original", host.ReadFile("/t"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-cf t -C missing a")]
    [InlineData("-xf t -C left -C missing/..")]
    [InlineData("-tf t -C a")]
    public async Task DirectoryChanges_RejectInvalidTraversalBeforeEffects(string args)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/left");
        host.AddFile("/a", "file");
        host.AddFile("/t", "original");
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", args.Split(' '))));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("Cannot open", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("original", host.ReadFile("/t"));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }
}
