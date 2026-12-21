using System.Text.Json;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(OutputInputKind.Inline)]
    [InlineData(OutputInputKind.SmallBlob)]
    [InlineData(OutputInputKind.LargeBlob)]
    public async Task Rg_StreamsEscapedJsonWithinAFixedOutputAllowance(OutputInputKind kind)
    {
        var line = new string('<', 32 * 1024) + "é😀\t\r\n";
        await using var fileSystem = await OutputInputAsync(kind, line + "second\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--json", ".", "/input")));
        using var budget = new Rg.SearchBudget(new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(2 * 1024 * 1024));
        // Enough for input and the fixed output buffer, not a whole escaped record
        // plus the former serializer's worst-case copies.

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, budget, CancellationToken.None));

        var expected = JsonSerializer.Serialize(new { type = "match", path = "/input", line_number = 1, line }) + "\n"
            + JsonSerializer.Serialize(new { type = "match", path = "/input", line_number = 2, line = "second\n" }) + "\n";
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(OutputInputKind.Inline, false, false)]
    [InlineData(OutputInputKind.LargeBlob, false, true)]
    [InlineData(OutputInputKind.Inline, true, true)]
    [InlineData(OutputInputKind.LargeBlob, true, false)]
    public async Task Rg_StopsPartwayThroughAnOversizedRecord(OutputInputKind kind, bool json, bool appendFailed)
    {
        await using var fileSystem = await OutputInputAsync(kind, new string('<', 128 * 1024) + "\n");
        var host = OutputHost(fileSystem.Host, appendFailed);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", json ? "--json" : "-n", "<", "/input")));

        Assert.Equal(appendFailed ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        var append = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, append.Descriptor);
        Assert.InRange(append.Content.Length, 1, ShellOutputBuffer.TargetBufferSize);
    }

    [Fact]
    public async Task Rg_CancellationInterruptsJsonEscaping()
    {
        using var cancellation = new CancellationTokenSource();
        await using var fileSystem = await OutputInputAsync(OutputInputKind.Inline, new string('<', 32 * 1024) + "\n");
        var host = new TestOperationVisitor([])
        {
            FileHost = fileSystem.Host, RecordAppends = true,
            BeforeAppend = (_, _) => cancellation.Cancel()
        };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--json", "<", "/input")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));

        Assert.Single(host.Appends);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_LongFilenameRecordsAreNotMaterialized(bool json)
    {
        var path = "/" + new string('<', 32 * 1024);
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync(path, "hit\n");
        using var budget = new Rg.SearchBudget(new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(2 * 1024 * 1024));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", json ? "--json" : "-0", path)));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, budget, CancellationToken.None));

        var expected = json ? JsonSerializer.Serialize(new { type = "file", path }) + "\n" : path + "\0";
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }
}
