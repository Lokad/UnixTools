using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class XargsSourceTests
{
    [Theory]
    [InlineData("-a /missing --arg-file=/items")]
    [InlineData("-a/items")]
    public async Task ArgumentFileLeavesStandardInputForTheChild(string options)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "printf payload | xargs " + options + " cat", EndToEndHarness.BuildTree([("/items", "-\n")]));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("payload", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OwnedInputFailuresPreventLaunchAndCloseOnce(bool readFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(7);
        host.EnqueueByteReadResult("word"u8.ToArray(), readFailure
            ? ByteReadResult.Failure(4, new OperationError("read failed\n"), reachedEoF: true)
            : ByteReadResult.Success(4, reachedEoF: true));
        host.EnqueueCloseDescriptorResult(new OperationError("close failed\n"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Parse("-a", "alias/../items", "echo");
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("/alias/../items", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.Equal(new FileDescriptor(7), Assert.Single(host.ClosedDescriptors));
        Assert.Empty(host.CommandNames);
        var diagnostic = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, diagnostic.Descriptor);
        Assert.Contains(readFailure ? "read failed" : "close failed", System.Text.Encoding.UTF8.GetString(diagnostic.Content));
    }

    [Theory]
    [InlineData("-E stop", "a 'stop' b 'unclosed\n", "a\n")]
    [InlineData("-Eold --eof=stop", "old stop c\n", "old\n")]
    [InlineData("-E stop --eof", "a stop b\n", "a stop b\n")]
    [InlineData("-E stop -E ''", "a stop b\n", "a stop b\n")]
    [InlineData("-E stop -r", "stop\nb", "")]
    [InlineData("-E stop -I@ echo @", "a stop\nstop\nignored\n", "a stop\n")]
    public async Task EndMarkerMatchesACompleteParsedItem(string options, string input, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "xargs " + options, EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task LiteralDelimitersDisableTheMarkerWithAWarning()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("stop\0b");
        Assert.Equal(0, await Parse("-0", "-Estop").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(["stop", "b"], Assert.Single(host.CommandInvocations).Arguments.Select(a => a.ToUtf8String()));
        Assert.Contains("-E option has no effect", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("echo", "a\0b c\0d\n", true)]
    [InlineData("-d,", "a\0b,c\0d", false)]
    [InlineData("-0", "a\0c\0", false)]
    public async Task NulBytesNeverEnterAChildArgument(string option, string input, bool warning)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        Assert.Equal(0, await Parse(option).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(["a", "c"], Assert.Single(host.CommandInvocations).Arguments.Select(a => a.ToUtf8String()));
        Assert.Equal(warning ? "xargs: WARNING: a NUL character occurred in the input.  It cannot be passed through in the argument list.  Did you mean to use the --null option?\n" : "",
            host.GetOutput(FileDescriptor.StdErr));
    }

    private static Xargs Parse(params string[] args) =>
        Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs",
            args.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [], null, null, null)));
}
