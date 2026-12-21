using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class DateTests
{
    [Theory]
    [InlineData(new string[] { }, "Tue Sep 22 13:12:34 UTC 2026\n")]
    [InlineData(new[] { "-u" }, "Tue Sep 22 13:12:34 UTC 2026\n")]
    [InlineData(new[] { "--utc" }, "Tue Sep 22 13:12:34 UTC 2026\n")]
    [InlineData(new[] { "-u", "+%Y-%m-%d %H:%M:%S UTC" }, "2026-09-22 13:12:34 UTC\n")]
    [InlineData(new[] { "+%Y-%m-%d %H:%M:%S %Z", "--utc" }, "2026-09-22 13:12:34 UTC\n")]
    [InlineData(new[] { "+%F|%T|%z|%:z|%%|%s" }, "2026-09-22|13:12:34|+0000|+00:00|%|1790082754\n")]
    [InlineData(new[] { "+" }, "\n")]
    [InlineData(new[] { "+é😀\r%n%Y" }, "é😀\r\n2026\n")]
    [InlineData(new[] { "-I" }, "2026-09-22\n")]
    [InlineData(new[] { "--iso-8601" }, "2026-09-22\n")]
    [InlineData(new[] { "-Idate" }, "2026-09-22\n")]
    [InlineData(new[] { "--iso-8601=d" }, "2026-09-22\n")]
    [InlineData(new[] { "-Ih" }, "2026-09-22T13+00:00\n")]
    [InlineData(new[] { "--iso-8601=hours" }, "2026-09-22T13+00:00\n")]
    [InlineData(new[] { "-Imin" }, "2026-09-22T13:12+00:00\n")]
    [InlineData(new[] { "--iso-8601=minutes" }, "2026-09-22T13:12+00:00\n")]
    [InlineData(new[] { "-Is" }, "2026-09-22T13:12:34+00:00\n")]
    [InlineData(new[] { "-Iseconds" }, "2026-09-22T13:12:34+00:00\n")]
    [InlineData(new[] { "--iso-8601=sec" }, "2026-09-22T13:12:34+00:00\n")]
    [InlineData(new[] { "--iso-8601=seconds" }, "2026-09-22T13:12:34+00:00\n")]
    [InlineData(new[] { "-In" }, "2026-09-22T13:12:34,000000000+00:00\n")]
    [InlineData(new[] { "-uIs" }, "2026-09-22T13:12:34+00:00\n")]
    [InlineData(new[] { "-uI" }, "2026-09-22\n")]
    [InlineData(new[] { "-I", "-u" }, "2026-09-22\n")]
    [InlineData(new[] { "--utc", "--iso-8601=seconds" }, "2026-09-22T13:12:34+00:00\n")]
    [InlineData(new[] { "-I", "--" }, "2026-09-22\n")]
    public async Task DisplaysCurrentTimeInUtc(string[] arguments, string expected)
    {
        var clock = new DateTestClock();
        var host = new MockFileSystem();
        var tool = Parse(clock, arguments);
        Assert.Equal(0, clock.Reads);
        clock.Now = new DateTimeOffset(2026, 9, 22, 13, 12, 34, TimeSpan.Zero);

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, clock.Reads);
    }

    [Theory]
    [InlineData("+prefix%Q")]
    [InlineData("+%2147483647Y")]
    [InlineData("+%999999999999Y")]
    [InlineData("+%40000Y%40000Y")]
    [InlineData("+%2147483647N")]
    [InlineData("+%_2147483647N")]
    [InlineData("+%40000N%40000N")]
    public async Task InvalidOrOversizedFormat_ReportsErrorWithoutPartialOutput(string format)
    {
        const long MemoryBudgetBytes = 64 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };

        Assert.Equal(1, await Parse(new DateTestClock(), format).ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.StartsWith("date: ", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(1234567, "+%s%3N", "1790082754123\n")]
    [InlineData(1234567, "+%3N|%6N|%N|%12N", "123|123456|123456700|123456700000\n")]
    [InlineData(12000, "+%3N|%6N|%N", "001|001200|001200000\n")]
    [InlineData(12000, "+%-6N|%_6N|%_12N", "0012|0012  |0012        \n")]
    [InlineData(0, "+%3N|%-3N|%_3N", "000|0|0  \n")]
    [InlineData(1234567, "+%-012N|%0-12N", "123456700000|1234567\n")]
    [InlineData(1234567, "+%-2147483647N", "1234567\n")]
    [InlineData(1234567, "-Ins", "2026-09-22T13:12:34,123456700+00:00\n")]
    [InlineData(12000, "--iso-8601=ns", "2026-09-22T13:12:34,001200000+00:00\n")]
    public async Task FractionalSeconds_UseRequestedPrecisionAndRightPadding(int ticks, string format, string expected)
    {
        var clock = new DateTestClock
        {
            Now = new DateTimeOffset(2026, 9, 22, 13, 12, 34, TimeSpan.Zero).AddTicks(ticks)
        };
        var host = new MockFileSystem();

        Assert.Equal(0, await Parse(clock, format).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task EachExecutionReadsTheClockAgain()
    {
        var clock = new DateTestClock();
        var host = new MockFileSystem();
        var tool = Parse(clock, "+%s");

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        clock.Now = clock.Now.AddSeconds(60);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("0\n60\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(2, clock.Reads);
    }

    [Theory]
    [InlineData("-Ibad")]
    [InlineData("-Iu")]
    [InlineData("-I=seconds")]
    [InlineData("--iso-8601=")]
    [InlineData("--iso-8601=Seconds")]
    [InlineData("--iso-8601=seconds-more")]
    [InlineData("-I", "seconds")]
    [InlineData("--iso-8601", "seconds")]
    [InlineData("-iso-8601", "seconds")]
    [InlineData("-iso-8601=seconds")]
    [InlineData("-iso-8601", "--", "seconds")]
    [InlineData("-I", "+%Y")]
    [InlineData("+%Y", "-I")]
    [InlineData("--iso-8601=seconds", "--", "+%Y")]
    [InlineData("-Ibad", "-R")]
    [InlineData("--iso-8601=bad", "-I")]
    [InlineData("--", "-I")]
    [InlineData("--", "--iso-8601")]
    public async Task InvalidIsoArguments_DoNotReadClockOrProduceOutput(params string[] arguments)
    {
        var clock = new DateTestClock();
        var host = new MockFileSystem();
        var tool = Date.TryParse(new CommandInvocation("date", arguments.Select(ShellValue.FromText).ToArray(),
            currentDirectory: ShellPath.Root, [], null, null, null), clock);

        Assert.Equal(1, await Assert.IsType<Error>(tool).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(0, clock.Reads);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.StartsWith("date: ", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-I=seconds", "--help")]
    [InlineData("--help", "-I=seconds")]
    [InlineData("-uI=seconds", "--help")]
    [InlineData("-I=bad", "--help")]
    public async Task Help_PrecedesIsoPrecisionValidation(params string[] arguments)
    {
        var clock = new DateTestClock();
        var host = new MockFileSystem
        {
            BeforeGetPathInfo = _ => throw new InvalidOperationException("Help must not inspect paths.")
        };
        var invocation = new CommandInvocation("date", arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);

        var tool = Assert.IsAssignableFrom<IShellTool>(Date.TryParse(invocation, clock));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.StartsWith("Usage: date", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, clock.Reads);
    }

    [Theory]
    [InlineData("é")]
    [InlineData("😀")]
    public async Task UnknownUnicodeShortOption_ProducesACompleteDiagnostic(string character)
    {
        var invocation = new CommandInvocation("date", [ShellValue.FromText("-" + character)], ShellPath.Root, [], null, null, null);
        var host = new MockFileSystem();
        var clock = new DateTestClock();

        Assert.Equal(1, await Assert.IsType<Error>(Date.TryParse(invocation, clock)).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("-" + character, host.GetOutput(FileDescriptor.StdErr), StringComparison.Ordinal);
        Assert.Equal(0, clock.Reads);
    }

    [Fact]
    public async Task ArgumentDecoding_RespectsArgumentCopyBudget()
    {
        var invocation = new CommandInvocation("date", [ShellValue.FromText("-uIs")], currentDirectory: ShellPath.Root, [], null, null, null);
        Assert.True(invocation.TryChargeArgumentCopies(16 * 1024 * 1024 - 3, out _));
        var clock = new DateTestClock();
        var host = new MockFileSystem();

        var tool = Assert.IsType<Error>(Date.TryParse(invocation, clock));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.True(invocation.ArgumentCopyLimitExceeded);
        Assert.Equal(0, clock.Reads);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("shell: word expansion exceeds its word or character limit\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutputClosureAndFailure_RespectRedirectedDescriptors(bool appendFailed)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(!appendFailed
            ? DescriptorWriteResult.Closed
            : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (appendFailed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var output = new FileDescriptor(8);
        var error = new FileDescriptor(9);
        var tool = Assert.IsType<Date>(Date.TryParse(
            new CommandInvocation("date", [ShellValue.FromText("+%s")], currentDirectory: ShellPath.Root, [], null, output, error), new DateTestClock()));

        Assert.Equal(appendFailed ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(output, host.Appends[0].Descriptor);
        Assert.Equal("0\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(!appendFailed ? 1 : 2, host.Appends.Count);
        if (appendFailed)
        {
            Assert.Equal(error, host.Appends[1].Descriptor);
            Assert.Equal("date: Write failed\n"u8.ToArray(), host.Appends[1].Content);
        }
    }

    [Fact]
    public async Task Cancellation_DoesNotReadTheClockOrWriteOutput()
    {
        var clock = new DateTestClock();
        var host = new MockFileSystem();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Parse(clock).ExecuteAsync(host, cancellation.Token));

        Assert.Equal(0, clock.Reads);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    private static Date Parse(TimeProvider clock, params string[] arguments) =>
        Assert.IsType<Date>(Date.TryParse(new CommandInvocation("date", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], null, null, null), clock));

    private sealed class DateTestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public int Reads { get; private set; }

        public override DateTimeOffset GetUtcNow()
        {
            Reads++;
            return Now;
        }
    }
}
