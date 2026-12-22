using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Tree;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ZipArchiveNameTests
{
    [Theory]
    [InlineData("out", "/out.zip")]
    [InlineData("d.x/out", "/d.x/out.zip")]
    [InlineData("out.data", "/out.data")]
    [InlineData(".hidden", "/.hidden")]
    [InlineData("out.", "/out.")]
    public async Task CreationAndUpdateUseTheLastComponent(string operand, string destination)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "first");
        host.AddFile("/b", "second");
        host.AddFile("/out", "sentinel");
        host.AddDirectory("/d.x");
        foreach (var name in new[] { "a", "b" })
        {
            var create = Assert.IsType<Zip>(Zip.TryParse(BuildInvocation("zip", "-q", operand, name)));
            Assert.Equal(0, await create.ExecuteAsync(host, CancellationToken.None));
        }
        Assert.Equal("sentinel", host.ReadFile("/out"));
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes(destination)));
        Assert.Equal(["a", "b"], archive.Entries.Select(e => e.FullName));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("t", "/t.zip")]
    [InlineData("t", "/t.ZIP")]
    [InlineData("t.dat", "/t.dat.zip")]
    [InlineData("d/../t", "/t.zip")]
    public async Task ReadingUsesTheFirstPresentNameAndReportsItsSpelling(string operand, string actual)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/d");
        host.AddFile(actual, Archive("a"));
        var pipe = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", "-p", operand, "a")));
        var names = Assert.IsType<Zipinfo>(Zipinfo.TryParse(BuildInvocation("zipinfo", "-1", operand)));
        var test = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", "-tq", operand)));
        foreach (var tool in new IShellTool[] { pipe, names, test })
            Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal($"Aa\nNo errors detected in compressed data of {operand}{actual[^4..]}.\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("literal")]
    [InlineData("denied")]
    [InlineData("unavailable")]
    [InlineData("invalid")]
    public async Task ExistingLiteralNeverFallsThroughToAnotherArchive(string scenario)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", Archive("suffixed"));
        host.AddFile("/t", scenario == "invalid" ? "bad"u8.ToArray() : Archive("literal"));
        if (scenario == "denied")
            host.BeforeGetPathInfo = _ => throw new PermissionDeniedException("denied");
        if (scenario == "unavailable")
            host.AddReadOpenError("/t", "snapshot unavailable\n");

        var tool = Assert.IsType<Zipinfo>(Zipinfo.TryParse(BuildInvocation("zipinfo", "-1", "t")));
        Assert.Equal(scenario == "literal" ? 0 : 1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(scenario == "literal" ? "literal\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("/t", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("absent/../t")]
    [InlineData("t/")]
    [InlineData("t/.")]
    public async Task SuffixLookupPreservesRequiredDirectoryTraversal(string operand)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", Archive("a"));
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", "-p", operand)));
        Assert.NotEqual(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static byte[] Archive(string name)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        using (var member = zip.CreateEntry(name).Open())
            member.Write("A"u8);
        return data.ToArray();
    }
}
