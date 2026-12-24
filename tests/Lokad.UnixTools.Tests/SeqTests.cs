using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr.Memory;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class SeqTests
{
    [Theory]
    [InlineData("%a", "-0.1", "-0.3", "-1.9", 6, "-0xc.ccccccccccccccdp-3")]
    [InlineData("%.2f", "-0.1", "-0.3", "-1.9", 7, "-1.90")]
    [InlineData("%.2f", "1.23", "0.321", "2.835", 6, "2.84")]
    [InlineData("%#.3g", "98", "1", "100", 3, "100.")]
    [InlineData("%08.2f", "1.00", "1.00", "2.00", 2, "00002.00")]
    [InlineData("%.2g", "99", "1", "100", 2, "1e+02")]
    public async Task FractionalStepsAndIntegerFormatsKeepGnuRounding(
        string format, string first, string step, string last, int count, string final)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Seq>(Seq.TryParse(BuildInvocation("seq", "-f", format, first, step, last)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var lines = host.GetOutput(FileDescriptor.StdOut).Split('\n');
        Assert.Equal(count + 1, lines.Length);
        Assert.Equal(final, lines[^2]);
    }

    [Theory]
    [InlineData("-2", "0.3", "2", 7, "0xc.cccccccccccccep-7", 14)]
    [InlineData("1", "0.1", "2.45", 13, "0x9.333333333333334p-2", 15)]
    [InlineData("0.3", "-0.1", "-0.2", 3, "0x0p+0", 6)]
    [InlineData("-0", "0.1", "0.3", 0, "-0x0p+0", 4)]
    public async Task HexadecimalStepsRoundTheProductBeforeAddingTheStart(
        string first, string step, string last, int index, string expected, int count)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Seq>(Seq.TryParse(BuildInvocation("seq", "-f", "%a", first, step, last)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var lines = host.GetOutput(FileDescriptor.StdOut).Split('\n');
        Assert.Equal(count + 1, lines.Length);
        Assert.Equal(expected, lines[index]);
        Assert.Empty(lines[^1]);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("%+06.0f", "-00001\n+00000\n+00001\n")]
    [InlineData("%-#6.0f", "-1.   \n0.    \n1.    \n")]
    [InlineData("%a", "-0x8p-3\n0x0p+0\n0x8p-3\n")]
    [InlineData("%%%05.1f%%", "%-01.0%\n%000.0%\n%001.0%\n")]
    [InlineData("%+8.1e", "-1.0e+00\n+0.0e+00\n+1.0e+00\n")]
    public async Task ReusedFieldsPreserveNumericLayout(string format, string expected)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Seq>(Seq.TryParse(BuildInvocation("seq", "-f", format, "-1", "1")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("%1048577f")]
    [InlineData("%.1048577f")]
    public void ExcessiveFieldSizesFailDuringParsing(string format) =>
        Assert.IsType<Error>(Seq.TryParse(BuildInvocation("seq", "-f", format, "1")));

    [Fact]
    public async Task RefusedFieldBufferStopsBeforePublishingItsPrefix()
    {
        var budget = new Hosting.Memory.MemoryGovernor(128 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        var tool = Assert.IsType<Seq>(Seq.TryParse(BuildInvocation("seq", "-f", "prefix%1048576.0f", "1")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Contains("formatting failed", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task NumericFormatReusesStorageAcrossRows()
    {
        var budget = new Hosting.Memory.MemoryGovernor(128 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        var tool = Assert.IsType<Seq>(Seq.TryParse(new CommandInvocation(
            "seq", [ShellValue.FromText("-f%08g"), ShellValue.FromText("10000")],
            ShellPath.Root, [], null, FileDescriptor.DevNull, null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.True(host.AppendCallCount > 1);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task StreamsBoundedOutputAndStopsOnClosureOrFailure(bool appendFailed, bool formatted)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(!appendFailed
            ? DescriptorWriteResult.Closed
            : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (appendFailed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Seq>(Seq.TryParse(new CommandInvocation(
            "seq", formatted
                ? [ShellValue.FromText("-f%08.0f"), ShellValue.FromText("9223372036854775807")]
                : [ShellValue.FromText("9223372036854775807")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(appendFailed ? 1 : 0, exitCode);
        var output = Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdOut);
        Assert.InRange(output.Content.Length, 1, 64 * 1024);
        Assert.Equal(!appendFailed ? "" : "seq: Write failed\n",
            System.Text.Encoding.UTF8.GetString(host.Appends
                .Where(append => append.Descriptor == FileDescriptor.StdErr)
                .SelectMany(append => append.Content).ToArray()));
    }

    [Fact]
    public async Task CancellationStopsGenerationWhileThePipeIsFull()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new BasicShellHost(TreeSource.Source(), StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var pipe = Assert.IsType<PipeDescriptors>((await host.CreatePipeAsync(lifetimeToken: CancellationToken.None, CancellationToken.None)).Descriptors);
        var tool = Assert.IsType<Seq>(Seq.TryParse(new CommandInvocation(
            "seq", [ShellValue.FromText("9223372036854775807")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: pipe.Write, stdErr: null)));

        try
        {
            var execution = tool.ExecuteAsync(host, cancellation.Token);
            Assert.False(execution.IsCompleted);
            await cancellation.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        }
        finally
        {
            await host.CloseDescriptorAsync(pipe.Read);
            await host.CloseDescriptorAsync(pipe.Write);
        }
    }
}
