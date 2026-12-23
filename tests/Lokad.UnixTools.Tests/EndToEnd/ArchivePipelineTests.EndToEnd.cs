using System.IO.Compression;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr.Memory;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class ArchivePipelineTestsEndToEnd
{
    [Theory]
    [InlineData("gzip -c /input.bin", "\u001f")]
    [InlineData("gzip -dc /input.gz", "x")]
    [InlineData("unzip -p /input.zip", "x")]
    [InlineData("tar -cf - /input.bin", "i")]
    [InlineData("tar --posix -cf - /input.bin", ".")]
    [InlineData("zip - /input.bin", "P")]
    [InlineData("zip -j - /input.bin", "P")]
    public async Task Head_stops_archive_output_without_failing_the_pipeline(string command, string firstByte)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"{command} | head -c 1 && echo done", CreateInputTree());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(firstByte + "done\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("gzip -c /missing.bin /input.bin", "\u001f", "gzip: /missing.bin: No such file or directory\n")]
    [InlineData("gzip -dc /missing.gz /input.gz", "x", "gzip: /missing.gz: No such file or directory\n")]
    [InlineData("gzip -dc /input.bin /input.gz", "x", "gzip: invalid compressed data -- format violated\n")]
    public async Task Head_preserves_earlier_gzip_failure(string command, string firstByte, string error)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"{command} | head -c 1 && echo done", CreateInputTree());

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(firstByte, result.StdOut);
        Assert.Equal(error, result.StdErr);
    }

    [Fact]
    public async Task Closed_stdout_does_not_hide_unmatched_zip_operands()
    {
        var host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var pipe = Assert.IsType<PipeDescriptors>((await host.CreatePipeAsync(lifetimeToken: CancellationToken.None, CancellationToken.None)).Descriptors);
        await host.CloseDescriptorAsync(pipe.Read);
        var invocation = new CommandInvocation("zip", [ShellValue.FromText("-"), ShellValue.FromText("/missing.bin")], currentDirectory: ShellPath.Root, [], stdOut: pipe.Write, stdIn: null, stdErr: null);

        var result = await host.RunCommandAsync(invocation, CommandLaunchFailureReporting.Host, CancellationToken.None);

        Assert.Equal(12, result.ShellExitCode);
        Assert.Empty(host.StandardOutput.TextContent);
        Assert.Equal("zip: Nothing to do\n", host.StandardError.TextContent);
    }

    private static IFileTreeSource CreateInputTree()
    {
        // Incompressible data keeps even compressed output larger than the pipe's capacity.
        var input = new byte[1024 * 1024];
        new Random(42).NextBytes(input);
        input[0] = (byte)'x';
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(input);
        using var zipped = new MemoryStream();
        using (var zip = new ZipArchive(zipped, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("input.bin").Open())
            entry.Write(input);

        return TreeSource.Source(
            TreeSource.File("input.bin", input, DateTimeOffset.UnixEpoch),
            TreeSource.File("input.gz", compressed.ToArray(), DateTimeOffset.UnixEpoch),
            TreeSource.File("input.zip", zipped.ToArray(), DateTimeOffset.UnixEpoch));
    }
}
