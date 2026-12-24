using System.Formats.Tar;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Fact]
    public async Task NamedArchiveBatchesShortMembersAndFlushesTheTail()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        var names = Enumerable.Range(0, 27).Select(n => $"file{n}").ToArray();
        foreach (var name in names)
            files.AddFile("/" + name, name, DateTimeOffset.UnixEpoch);
        var writes = 0;
        host.BeforeAppend = (_, _) => writes++;
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", ["-cf", "t", ..names])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.InRange(writes, 2, names.Length - 1);
        using var buffer = new MemoryStream(files.ReadFileBytes("/t"));
        using var reader = new TarReader(buffer);
        foreach (var name in names)
        {
            var entry = Assert.IsAssignableFrom<TarEntry>(reader.GetNextEntry());
            Assert.Equal(name, entry.Name);
            using var contents = new StreamReader(Assert.IsAssignableFrom<Stream>(entry.DataStream));
            Assert.Equal(name, await contents.ReadToEndAsync());
        }
        Assert.Null(reader.GetNextEntry());
        Assert.Equal(0, files.OpenFileCount);
    }

    [Fact]
    public async Task NamedArchiveReservesItsBufferBeforeTruncating()
    {
        var budget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/a", "data");
        host.AddFile("/t", "original");
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-cf", "t", "a")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("tar: shared memory budget exhausted\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("original", host.ReadFile("/t"));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("--mtime=@2", TarEntryFormat.Ustar, 2)]
    [InlineData("--mtime=@-1", TarEntryFormat.Pax, -1)]
    [InlineData("--posix --mtime=@2", TarEntryFormat.Pax, 2)]
    [InlineData("--format=posix --format=ustar --mtime=@1 --mtime=@2", TarEntryFormat.Ustar, 2)]
    [InlineData("--format=ustar --format=posix --mtime=@0", TarEntryFormat.Pax, 0)]
    [InlineData("-Hustar --posix --mtime=@-1", TarEntryFormat.Pax, -1)]
    [InlineData("--posix -H ustar --mtime=@8589934591", TarEntryFormat.Ustar, 8589934591)]
    [InlineData("--format=pax --mtime=2001-01-01", TarEntryFormat.Pax, 978307200)]
    [InlineData("--format=ustar", TarEntryFormat.Ustar, 5)]
    public async Task CreationWritesTheSelectedHeaderAndTime(string options, TarEntryFormat format, long seconds)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data", DateTimeOffset.FromUnixTimeSeconds(5));
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", ["-cf", "t", ..options.Split(' '), "a"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var archive = host.ReadFileBytes("/t");
        Assert.Equal(format == TarEntryFormat.Pax ? (byte)'x' : (byte)'0', archive[156]);
        using var buffer = new MemoryStream(archive);
        using var reader = new TarReader(buffer);
        var entry = Assert.IsAssignableFrom<TarEntry>(reader.GetNextEntry());
        Assert.Equal(format, entry.Format);
        Assert.Equal(seconds, entry.ModificationTime.ToUnixTimeSeconds());
        Assert.Equal(4, entry.Length);
        Assert.Null(reader.GetNextEntry());
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("--mtime=oops --mtime=@2")]
    [InlineData("--mtime=@8589934592 -Hustar")]
    [InlineData("-Hustar --mtime=@-1")]
    [InlineData("-Hbad --posix")]
    public void InvalidCreationControlsFailBeforeOpeningTheDestination(string options) =>
        Assert.IsType<Error>(Tar.TryParse(BuildInvocation("tar", ["-cf", "t", ..options.Split(' '), "a"])));

    [Theory]
    [InlineData(0, 100, true)]
    [InlineData(0, 101, false)]
    [InlineData(155, 100, true)]
    [InlineData(156, 100, false)]
    [InlineData(130, 101, false)]
    public async Task UstarRequiresASplitAtAComponentBoundaryInBytes(int prefix, int bytes, bool fits)
    {
        var name = (prefix == 0 ? "" : new string('p', prefix) + "/") + new string('é', bytes / 2) +
            (bytes % 2 == 0 ? "" : "a");
        var host = new MockFileSystem();
        host.AddFile("/" + name, "data", DateTimeOffset.UnixEpoch);
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar",
            "cfH", "t", "ustar", "--ignore-failed-read", name)));
        Assert.Equal(fits ? 0 : 2, await tool.ExecuteAsync(host, CancellationToken.None));
        using var buffer = new MemoryStream(host.ReadFileBytes("/t"));
        using var reader = new TarReader(buffer);
        Assert.Equal(fits ? name : null, reader.GetNextEntry()?.Name);
        Assert.Equal(fits, host.GetOutput(FileDescriptor.StdErr).Length == 0);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("missing", 0)]
    [InlineData("write", 1)]
    [InlineData("close", 1)]
    public async Task IgnoreFailedReadStillDiagnosesTheSourceAndPreservesOutputErrors(string failure, int status)
    {
        var host = new MockFileSystem { FailOpenFileAppends = failure == "write" };
        if (failure == "close")
            host.AfterDescriptorClose = _ => new OperationError("close failed\n");
        host.AddFile("/a", "data");
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-cf", "t",
            "--ignore-failed-read", "--ignore-failed-read", "missing", "a")));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
        if (status == 0)
        {
            using var buffer = new MemoryStream(host.ReadFileBytes("/t"));
            using var reader = new TarReader(buffer);
            Assert.Equal("a", reader.GetNextEntry()?.Name);
            Assert.Null(reader.GetNextEntry());
        }
        Assert.Equal(0, host.OpenFileCount);
    }
}
