using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class DateTests
{
    [Theory]
    [InlineData("2021-01-31 +1 month", "2021-03-03")]
    [InlineData("2020-02-29 +1 year", "2021-03-01")]
    [InlineData("2021-01-31 1 month 1 month", "2021-03-31")]
    [InlineData("2021-01-31 1 day 1 month", "2021-03-04")]
    [InlineData("2024-03-31 last month", "2024-03-02")]
    [InlineData("2024-01-01 1 year 1 month ago", "2024-12-01")]
    [InlineData("2021-02-01T01:00:00+02:00 1 month", "2021-02-28")]
    public async Task CalendarShiftsNormalizeAfterSummingMonths(string input, string expected)
    {
        var host = new MockFileSystem();
        Assert.Equal(0, await Parse(new DateTestClock(), "-d", input, "+%F").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("2026-01-05", "2026-01-05T00:00:00.000000000")]
    [InlineData("Feb 28 2021", "2021-02-28T00:00:00.000000000")]
    [InlineData("february 29, 2024 UTC", "2024-02-29T00:00:00.000000000")]
    [InlineData("1 Jan 1970 UTC", "1970-01-01T00:00:00.000000000")]
    [InlineData("1\tJanuary  1970Z", "1970-01-01T00:00:00.000000000")]
    [InlineData("12/31/2023", "2023-12-31T00:00:00.000000000")]
    [InlineData("1/2/2020", "2020-01-02T00:00:00.000000000")]
    [InlineData("2024/2/29 UTC", "2024-02-29T00:00:00.000000000")]
    [InlineData("Feb 28 2021 +1 day", "2021-03-01T00:00:00.000000000")]
    [InlineData("20260105", "2026-01-05T00:00:00.000000000")]
    [InlineData("2026-01-05T13+00:00", "2026-01-05T13:00:00.000000000")]
    [InlineData("2026-01-05T13:12+00:00", "2026-01-05T13:12:00.000000000")]
    [InlineData("2026-01-05T13:12:34Z", "2026-01-05T13:12:34.000000000")]
    [InlineData("2026-01-05 13:12:34 UTC", "2026-01-05T13:12:34.000000000")]
    [InlineData("2026-01-05T01:12:34+02:30", "2026-01-04T22:42:34.000000000")]
    [InlineData("2026-01-05 13:12:34 -0530", "2026-01-05T18:42:34.000000000")]
    [InlineData("2026-01-05T13:12:34,123456789+00:00", "2026-01-05T13:12:34.123456789")]
    [InlineData("2026-01-05 13:12:34.123456789+00:00", "2026-01-05T13:12:34.123456789")]
    [InlineData("Mon Jan  5 13:12:34 UTC 2026", "2026-01-05T13:12:34.000000000")]
    [InlineData("Mon, 05 Jan 2026 13:12:34 +0000", "2026-01-05T13:12:34.000000000")]
    [InlineData("@0", "1970-01-01T00:00:00.000000000")]
    [InlineData("@+1.5", "1970-01-01T00:00:01.500000000")]
    [InlineData("@-0.123456789", "1969-12-31T23:59:59.876543211")]
    [InlineData("@-0.000000001", "1969-12-31T23:59:59.999999999")]
    [InlineData("2026-01-05T13:12:34.12345678Z 1 day", "2026-01-06T13:12:34.123456780")]
    [InlineData("2026-01-05 13:12:34.000000001+02:00", "2026-01-05T11:12:34.000000001")]
    [InlineData("@-1", "1969-12-31T23:59:59.000000000")]
    [InlineData("@0,123456789", "1970-01-01T00:00:00.123456789")]
    [InlineData("@-62135596800", "0001-01-01T00:00:00.000000000")]
    [InlineData("@253402300799.999999999", "9999-12-31T23:59:59.999999999")]
    [InlineData("", "2026-09-22T00:00:00.000000000")]
    [InlineData("13:00", "2026-09-22T13:00:00.000000000")]
    [InlineData("01:02:03", "2026-09-22T01:02:03.000000000")]
    [InlineData("1:2:3", "2026-09-22T01:02:03.000000000")]
    [InlineData("1970-01-01 7am", "1970-01-01T07:00:00.000000000")]
    [InlineData("Monday", "2026-09-28T00:00:00.000000000")]
    [InlineData("Tue", "2026-09-22T00:00:00.000000000")]
    [InlineData("8am", "2026-09-22T08:00:00.000000000")]
    [InlineData("12:31 PM", "2026-09-22T12:31:00.000000000")]
    [InlineData("8pm UTC", "2026-09-22T20:00:00.000000000")]
    [InlineData("13:00 UTC", "2026-09-22T13:00:00.000000000")]
    [InlineData("UTC 10:00", "2026-09-22T10:00:00.000000000")]
    [InlineData("13:00Z", "2026-09-22T13:00:00.000000000")]
    [InlineData("13:00 yesterday", "2026-09-21T13:00:00.000000000")]
    [InlineData("01:02:03.987654321 +0530", "2026-09-21T19:32:03.987654321")]
    [InlineData("UTC", "2026-09-22T00:00:00.000000000")]
    [InlineData("EST", "2026-09-22T05:00:00.000000000")]
    [InlineData("A", "2026-09-21T23:00:00.000000000")]
    [InlineData("now", "2026-09-22T13:12:34.000000000")]
    [InlineData("today", "2026-09-22T13:12:34.000000000")]
    [InlineData("yesterday", "2026-09-21T13:12:34.000000000")]
    [InlineData("tomorrow", "2026-09-23T13:12:34.000000000")]
    [InlineData("next Monday", "2026-09-28T00:00:00.000000000")]
    [InlineData("last mon", "2026-09-21T00:00:00.000000000")]
    [InlineData("next Tuesday", "2026-09-29T00:00:00.000000000")]
    [InlineData("last TUE", "2026-09-15T00:00:00.000000000")]
    [InlineData("1 month", "2026-10-22T13:12:34.000000000")]
    [InlineData("1 year", "2027-09-22T13:12:34.000000000")]
    [InlineData("next month", "2026-10-22T13:12:34.000000000")]
    [InlineData("+2 weeks", "2026-10-06T13:12:34.000000000")]
    [InlineData("-2 days", "2026-09-20T13:12:34.000000000")]
    [InlineData("3 hours ago", "2026-09-22T10:12:34.000000000")]
    [InlineData("2 days 3 hours ago", "2026-09-24T10:12:34.000000000")]
    [InlineData("2026-09-22 +2 days -3 hours", "2026-09-23T21:00:00.000000000")]
    [InlineData("2026-01-05T13:12:34Z 2 days", "2026-01-07T13:12:34.000000000")]
    [InlineData("2026-01-05 +0000 days", "2026-01-05T00:00:00.000000000")]
    [InlineData("2026-01-05 +0100 days", "2026-04-15T00:00:00.000000000")]
    [InlineData("2026-01-05 +1000 days", "2028-10-01T00:00:00.000000000")]
    [InlineData("2026-01-05 -1200 hours", "2025-11-16T00:00:00.000000000")]
    [InlineData("2024-01-02 03:00 -2 days", "2024-01-03T05:00:00.000000000")]
    [InlineData("2024-01-02 03:00 -2 days ago", "2024-01-01T05:00:00.000000000")]
    [InlineData("2024-01-02 03:00 +1 hour", "2024-01-02T03:00:00.000000000")]
    [InlineData("2024-01-02 03:00 -1 hour", "2024-01-02T05:00:00.000000000")]
    [InlineData("2024-01-02 03:00 +1 month", "2024-02-02T02:00:00.000000000")]
    [InlineData("2024-01-02 03:00 UTC +1 month", "2024-02-02T03:00:00.000000000")]
    [InlineData("2024-01-02 03:00 1 month", "2024-02-02T03:00:00.000000000")]
    [InlineData("2024-01-02 03:00 +02", "2024-01-02T01:00:00.000000000")]
    [InlineData("2024-01-02T03:00:00.123456789-230", "2024-01-02T05:30:00.123456789")]
    [InlineData("2024-01-02 03:00 GMT", "2024-01-02T03:00:00.000000000")]
    [InlineData("2026-01-05 13:12:34 EST", "2026-01-05T18:12:34.000000000")]
    [InlineData("2024-01-02 03:00 pst", "2024-01-02T11:00:00.000000000")]
    [InlineData("2024-01-02 03:00 B", "2024-01-02T01:00:00.000000000")]
    [InlineData("2024-01-02 03:00 Y", "2024-01-02T15:00:00.000000000")]
    [InlineData("2026-01-05T13:12:34 +0200 days", "2026-01-06T11:12:34.000000000")]
    [InlineData("2026-01-05 minute 2 secs", "2026-01-05T00:01:02.000000000")]
    public async Task DateExpressions_ConvertToUtc(string expression, string expected)
    {
        var clock = new DateTestClock { Now = new DateTimeOffset(2026, 9, 22, 13, 12, 34, TimeSpan.Zero) };
        var host = new MockFileSystem();

        Assert.Equal(0, await Parse(clock, "-d", expression, "+%FT%T.%N").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("2024-01-02 03:00 +35 days")]
    [InlineData("2024-01-02 03:00 XXX")]
    [InlineData("2026-02-29")]
    [InlineData("Feb 29 2021")]
    [InlineData("Feb282021")]
    [InlineData("1 Jan 1970 EST")]
    [InlineData("31/12/2023")]
    [InlineData("2/29/2023 UTC")]
    [InlineData("2026-01-05T24:00:00Z")]
    [InlineData("2026-01-05 24")]
    [InlineData("2026-01-05T23:59:60Z")]
    [InlineData("2026-01-05T00:00:00+14:01")]
    [InlineData("0001-01-01T00:00:00+01:00")]
    [InlineData("@-62135596800.000000001")]
    [InlineData("@253402300800")]
    [InlineData("@99999999999999999999999999999")]
    [InlineData("@.5")]
    [InlineData("@1.")]
    [InlineData("@1e3")]
    [InlineData("2026-01-05T13:12:34.1234567890Z")]
    [InlineData("2026-01-05\r")]
    [InlineData("2026-01-05\n")]
    [InlineData("2026-01-05\0")]
    [InlineData("9223372036854775807 years")]
    [InlineData("-9223372036854775808 months")]
    [InlineData("0001-01-01 last month")]
    [InlineData("9999-12-01 next month")]
    [InlineData("9223372036854775807 weeks")]
    [InlineData("0001-01-01 -1 day")]
    [InlineData("9999-12-31 1 day")]
    [InlineData("24:00")]
    [InlineData("2020-01-01 +01:30")]
    [InlineData("0am")]
    [InlineData("13:00 pm")]
    [InlineData("garbage")]
    public async Task InvalidExpressions_FailWithoutOutput(string expression)
    {
        var host = new MockFileSystem();

        Assert.Equal(1, await Parse(new DateTestClock(), "--date=" + expression).ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.StartsWith("date: invalid date", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(new[] { "-R" }, "Mon, 05 Jan 2026 13:12:34 +0000\n")]
    [InlineData(new[] { "--rfc-email" }, "Mon, 05 Jan 2026 13:12:34 +0000\n")]
    [InlineData(new[] { "--rfc-822" }, "Mon, 05 Jan 2026 13:12:34 +0000\n")]
    [InlineData(new[] { "--rfc-2822" }, "Mon, 05 Jan 2026 13:12:34 +0000\n")]
    [InlineData(new[] { "--rfc-3339=date" }, "2026-01-05\n")]
    [InlineData(new[] { "--rfc-3339", "seconds" }, "2026-01-05 13:12:34+00:00\n")]
    [InlineData(new[] { "-Ins" }, "2026-01-05T13:12:34,123456789+00:00\n")]
    [InlineData(new[] { "--rfc-3339=ns" }, "2026-01-05 13:12:34.123456789+00:00\n")]
    [InlineData(new[] { "--universal", "+%Z" }, "UTC\n")]
    public async Task OutputOptions_ReuseDateFormatting(string[] options, string expected)
    {
        var host = new MockFileSystem();
        var arguments = new[] { "-ud2026-01-05T13:12:34.123456789Z" }.Concat(options).ToArray();

        Assert.Equal(0, await Parse(new DateTestClock(), arguments).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-d", "invalid", "--date=@1", "1\n")]
    [InlineData("-d", "invalid", "--date=1 Jan 1970 UTC", "0\n")]
    [InlineData("-f", "/missing", "--file=/dates", "2\n")]
    [InlineData("-r", "/missing", "--reference=/dates", "3\n")]
    public async Task OnlyTheLastSourceInOneFamilyIsEvaluated(string option, string first, string last, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/dates", "@2\n", DateTimeOffset.UnixEpoch.AddSeconds(3));
        var tool = Parse(new DateTestClock(), option, first, last, "+%s");
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-R", "-I", "1970-01-01")]
    [InlineData("-I", "-uR", "Thu, 01 Jan 1970 00:00:00 +0000")]
    [InlineData("-Is", "-I", "1970-01-01")]
    [InlineData("-I", "--iso-8601=hours", "1970-01-01T00+00:00")]
    [InlineData("--rfc-3339=date", "--rfc-3339=ns", "1970-01-01 00:00:00.000000000+00:00")]
    [InlineData("--rfc-3339=ns", "--rfc-822", "Thu, 01 Jan 1970 00:00:00 +0000")]
    [InlineData("--rfc-email", "-RI", "1970-01-01")]
    public async Task LastOutputOptionSelectsFormat(string first, string last, string expected)
    {
        var host = new MockFileSystem();
        var tool = Parse(new DateTestClock(), "-d", "@0", first, last);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-d")]
    [InlineData("-f")]
    [InlineData("--reference")]
    [InlineData("--rfc-3339")]
    [InlineData("--rfc-3339=hours")]
    [InlineData("-R", "-I", "+%F")]
    [InlineData("-R", "+%F")]
    [InlineData("--rfc-3339=bad", "--rfc-3339=ns")]
    [InlineData("-d", "now", "-f", "-")]
    [InlineData("-d", "now", "-r", "/file")]
    [InlineData("-f", "-", "-r", "/file")]
    [InlineData("--", "-d", "now")]
    public async Task InvalidOptionCombinations_FailBeforeExecution(params string[] arguments)
    {
        var clock = new DateTestClock();
        var host = new MockFileSystem();
        var invocation = new CommandInvocation("date", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], null, null, null);

        Assert.Equal(1, await Assert.IsType<Error>(Date.TryParse(invocation, clock)).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(0, clock.Reads);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-f", "--iso-8601")]
    [InlineData("--file=--iso-8601")]
    [InlineData("-f--iso-8601")]
    public async Task BatchFile_ContinuesAfterInvalidLinesAndClosesInput(params string[] arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/--iso-8601", "2026-01-05\ninvalid\n2026-01-06\r\n2026-01-07");

        Assert.Equal(1, await Parse(new DateTestClock(), arguments.Concat(["+%F"]).ToArray()).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("2026-01-05\n2026-01-07\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("invalid date 'invalid'", host.GetOutput(FileDescriptor.StdErr));
        Assert.Contains("2026-01-06\r", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task BatchStdin_RejectsOversizedAndMalformedLinesWithoutLosingLaterDates()
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([.. System.Text.Encoding.UTF8.GetBytes(new string('x', 4097) + "\n"), 0xff, 10,
            .. "2026-01-05\n"u8.ToArray()]);

        Assert.Equal(1, await Parse(new DateTestClock(), "-f-", "+%u").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("1\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("exceeds 4096 bytes", host.GetOutput(FileDescriptor.StdErr));
        Assert.Contains("invalid UTF-8", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task BatchStdin_DiscardsAStreamedLineBeyondTheDescriptorBufferLimit()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var chunk = new byte[64 * 1024];
        Array.Fill(chunk, (byte)'x');
        for (var index = 0; index < 1100; index++)
            host.EnqueueByteReadResult(chunk, ByteReadResult.Success(chunk.Length, reachedEoF: false));
        host.EnqueueByteReadResult("\n2026-01-05\n"u8.ToArray(), ByteReadResult.Success(12, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Parse(new DateTestClock(), "-f-", "+%u").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("date: input line exceeds 4096 bytes\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal("1\n"u8.ToArray(), host.Appends[1].Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("/dev/null", 0)]
    [InlineData("/dev/null/", 1)]
    [InlineData("/missing/../dev/null", 1)]
    public async Task BatchEmptyDevice_PreservesOtherDirectoryRequirements(string path, int expectedExitCode)
    {
        var host = new MockFileSystem();

        Assert.Equal(expectedExitCode, await Parse(new DateTestClock(), "-f", path).ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(expectedExitCode != 0, host.GetOutput(FileDescriptor.StdErr).Length > 0);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Reference_UsesVfsTimeAndRetainsPathTraversalRequirements()
    {
        var clock = new DateTestClock();
        var host = new MockFileSystem();
        host.AddFile("/file", "", new DateTimeOffset(2026, 1, 5, 13, 12, 34, TimeSpan.FromHours(2)));

        Assert.Equal(0, await Parse(clock, "-r/file", "+%FT%T").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("2026-01-05T11:12:34\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, clock.Reads);

        Assert.Equal(1, await Parse(clock, "--reference=/file/../file").ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("Not a directory", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-f")]
    [InlineData("-r")]
    public async Task MissingInputPath_IsReported(string option)
    {
        var host = new MockFileSystem();

        Assert.Equal(1, await Parse(new DateTestClock(), option, "/missing").ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task BatchCancellation_ClosesOwnedInput()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { BeforeRead = cancellation.Cancel };
        host.AddFile("/dates", "2026-01-05\n");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Parse(new DateTestClock(), "-f", "/dates").ExecuteAsync(host, cancellation.Token));

        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task BatchOutputClosure_StopsReadingAndPreservesBorrowedStdin()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("2026-01-05\n"u8.ToArray(), ByteReadResult.Success(11, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);

        Assert.Equal(0, await Parse(new DateTestClock(), "-f-", "+%u").ExecuteAsync(host, CancellationToken.None));

        Assert.Single(host.Appends);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchReadAndCleanupFailures_PreserveTheEarlierFailure(bool readFailed)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var descriptor = new FileDescriptor(8);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueFileOpenResult(FileOpenResult.Opened(descriptor, readSize: null));
        host.EnqueueByteReadResult("2026-01-05\n"u8.ToArray(), ByteReadResult.Success(11, reachedEoF: false));
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, !readFailed
            ? ByteReadResult.EndOfFile : ByteReadResult.Failure(0, error: new OperationError("read error\n"), reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var cleanupFailure = new IOException("cleanup failed");
        host.EnqueueCloseDescriptorException(cleanupFailure);
        var tool = Parse(new DateTestClock(), "-f", "/dates", "+%u");

        if (!readFailed)
            Assert.Same(cleanupFailure, await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None)));
        else
        {
            Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal("date: /dates: read error\n"u8.ToArray(), host.Appends[1].Content);
        }

        Assert.Equal("1\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(descriptor, Assert.Single(host.ClosedDescriptors));
    }

    [Fact]
    public async Task LastClockOptionWins()
    {
        var host = new MockFileSystem();
        var tool = Parse(new DateTestClock(), "-d", "12:00", "-d", "13:00", "+%T");
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("13:00:00\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task BatchClocksUseOneUtcDayAcrossMidnightAndInvalidLines()
    {
        var clock = new DateTestClock { Now = DateTimeOffset.UnixEpoch.AddSeconds(-1) };
        var host = new MockFileSystem { BeforeRead = () => clock.Now = clock.Now.AddHours(1) };
        host.SetStandardInput("UTC\n24:00\n8am\n23:00 EST\n");
        Assert.Equal(1, await Parse(clock, "-f", "-", "+%F %T").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("1969-12-31 00:00:00\n1969-12-31 08:00:00\n1970-01-01 04:00:00\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("24:00", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, clock.Reads);
    }

    [Fact]
    public async Task BatchRelativeDates_ShareOneExecutionTime()
    {
        var clock = new DateTestClock();
        var host = new MockFileSystem { BeforeRead = () => clock.Now = clock.Now.AddHours(1) };
        host.SetStandardInput("now\ntoday\ntomorrow\n");

        Assert.Equal(0, await Parse(clock, "--file=-", "+%s").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("0\n0\n86400\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(1, clock.Reads);
    }

    [Fact]
    public async Task OversizedExpression_IsRejectedBeforeDiagnosticCopies()
    {
        var host = new MockFileSystem();

        Assert.Equal(1, await Parse(new DateTestClock(), "--date=" + new string('x', 4097)).ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("date: expression exceeds 4096 characters\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task EarlyYears_KeepIsoWeekYearPaddingAndFlags()
    {
        var host = new MockFileSystem();

        Assert.Equal(0, await Parse(new DateTestClock(), "-d", "0001-01-01", "+%G|%-G|%_G|%6G")
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("0001|1|   1|000001\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }
}
