using System.Runtime.InteropServices;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr.Memory;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class TextRelationToolsTests
{
    [Fact]
    public async Task Paste_PreservesSharedStdinColumnsWhileReusingFileRows()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("one\ntwo\nthree\n");
        host.AddFile("/a", "a\nb\nc");
        var tool = Assert.IsType<Paste>(Paste.TryParse(BuildInvocation("paste", "-", "/a", "-")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("one\ta\ttwo\nthree\tb\t\n\tc\t\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(64)]
    public async Task Comm_CheckedTransitionWithinAndAcrossBorrowedWindows(int window)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = window };
        host.AddFile("/a", "a\nc\nb\nd\ne\nf\n");
        host.AddFile("/b", "a\nc\nd\ne\nf\n");
        var tool = Assert.IsType<Comm>(Comm.TryParse(BuildInvocation("comm", "--check-order", "/a", "/b")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("\t\ta\n\t\tc\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("comm: file 1 is not in sorted order\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Comm_SuppressedEqualPairsCrossAReadWindowBeforeFinalDifference()
    {
        var host = new MockFileSystem();
        var prefix = new string('\n', 65_540);
        host.AddFile("/a", prefix + "a\nb\n");
        host.AddFile("/b", prefix + "a\nc");
        var tool = Assert.IsType<Comm>(Comm.TryParse(BuildInvocation("comm", "-13", "/a", "/b")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("c\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true, "aa\tbbb\nc\td\n")]
    [InlineData(false, "")]
    public async Task Paste_MissingMiddleInputOnlyAllowsPartialOutputInSerialMode(bool serial, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "aa\nbbb");
        host.AddFile("/b", "c\nd\n");
        if (serial)
        {
            host.BeforeGetPathInfo = _ => Assert.Equal(0, host.OpenFileCount);
            host.BeforeRead = () => Assert.Equal(1, host.OpenFileCount);
        }
        var arguments = serial ? new[] { "-s", "a", "missing", "b" } : ["a", "missing", "b"];
        var tool = Assert.IsType<Paste>(Paste.TryParse(new CommandInvocation("paste",
            arguments.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [], null, null, null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("paste: missing: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Paste_SerialStopsBeforeOpeningNextInputWhenOutputStops(bool error)
    {
        var host = new MockFileSystem { AppendRemainsOpen = false };
        if (error)
            host.AppendError = OperationError.BadFileDescriptor;
        host.AddFile("/a", "a\nb\n");
        host.BeforeGetPathInfo = path => Assert.NotEqual("/later", path.Path);
        var tool = Assert.IsType<Paste>(Paste.TryParse(new CommandInvocation("paste",
            new[] { "--serial", "a", "later" }.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [], null, null, null)));

        Assert.Equal(error ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true, "a\nb,c\0d\0")]
    [InlineData(false, "a\nb,d\0c,\0")]
    public async Task Paste_NulRecordsSupportLfDataAndAnUnterminatedLastRecord(bool serial, string expected)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.AddFile("/a", "a\nb\0c");
        host.AddFile("/b", "d\0");
        var arguments = new[] { serial ? "-sz" : "-z", "--zero-terminated", "-d:", "--delimiters=,", "a", "b" };
        var tool = Assert.IsType<Paste>(Paste.TryParse(new CommandInvocation("paste",
            arguments.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [], null, null, null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("😀", "a😀b😀c😀d😀e\n")]
    [InlineData("é:", "aéb:céd:e\n")]
    [InlineData("\\0é", "abécdée\n")]
    [InlineData("\\é\\t", "aéb\tcéd\te\n")]
    public async Task Paste_CyclesWholeDelimiters(string list, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "a\nb\nc\nd\ne\n");
        var tool = Assert.IsType<Paste>(Paste.TryParse(BuildInvocation("paste", "-s", "-d,", "-d", list, "input")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Utf8Text.Encode(expected).ToArray(), host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Paste_ParallelDelimiterCycleRestartsAtNulRecords()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A\0X\0Z\0");
        host.AddFile("/b", "B\0Y\0");
        var tool = Assert.IsType<Paste>(Paste.TryParse(BuildInvocation("paste", "-z", "-dé:", "a", "b", "a", "b")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("AéB:AéB\0XéY:XéY\0Zé:Zé\0"u8.ToArray(), host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Paste_EmptyDelimiterListOmitsSeparators()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/input", "a\nb\nc\n");
        var invocation = new CommandInvocation("paste", [ShellValue.FromText("-s"), ShellValue.FromText("-d"), ShellValue.FromText(""), ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Paste>(Paste.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("abc\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Paste_RejectsDelimiterListEndingInUnescapedBackslash()
    {
        var fileSystem = new MockFileSystem();
        var invocation = new CommandInvocation("paste", [ShellValue.FromText("-d"), ShellValue.FromText("\\")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Paste.TryParse(invocation);
        Assert.NotNull(tool);

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            "paste: delimiter list ends with an unescaped backslash\n",
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task ShellOutputBuffer_PreservesFailedCapacityFlushStatus()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        using var output = new ShellOutputBuffer(host, FileDescriptor.StdOut, CancellationToken.None);

        await output.WriteAsync(new byte[64 * 1024 - 1]);
        await output.WriteAsync("xx"u8.ToArray());

        Assert.False(output.IsOpen);
        Assert.True(output.Result.IsError);
    }

    [Theory]
    [InlineData("FF78")]
    [InlineData("E282")]
    [InlineData("EDA080")]
    [InlineData("F0808080")]
    [InlineData("C2C2A9")]
    [InlineData("F09F98800009220D0A3C265C")]
    public async Task ShellOutputBuffer_JsonEscapingMatchesTheSerializerAcrossFlushes(string hex)
    {
        byte[] bytes = [.. System.Text.Encoding.UTF8.GetBytes(new string('<', 12_000)), .. Convert.FromHexString(hex)];
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        using var output = new ShellOutputBuffer(host, FileDescriptor.StdOut, CancellationToken.None);

        await output.WriteByteAsync((byte)'"');
        await output.WriteJsonStringContentAsync(bytes);
        await output.WriteByteAsync((byte)'"');
        await output.FlushAsync();

        Assert.Equal(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(System.Text.Encoding.UTF8.GetString(bytes)),
            host.Appends.SelectMany(append => append.Content).ToArray());
        Assert.All(host.Appends, append => Assert.InRange(append.Content.Length, 1, ShellOutputBuffer.TargetBufferSize));
        Assert.Equal(DescriptorWriteResult.Open, output.Result);
    }

    [Fact]
    public async Task ShellOutputBuffer_RetainsTheKnownFailureDuringJsonOutput()
    {
        var failure = DescriptorWriteResult.Failure(OperationError.BadFileDescriptor);
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(failure);
        using var output = new ShellOutputBuffer(host, FileDescriptor.StdOut, CancellationToken.None);

        await output.WriteJsonStringContentAsync(System.Text.Encoding.UTF8.GetBytes(new string('<', 12_000)));
        await output.WriteByteAsync((byte)'"');
        await output.FlushAsync();

        Assert.Single(host.Appends);
        Assert.Equal(failure, output.Result);
    }

    [Fact]
    public async Task ShellOutputBuffer_StopsAfterPipelineReaderCloses()
    {
        var host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var pipe = Assert.IsType<PipeDescriptors>((await host.CreatePipeAsync(lifetimeToken: CancellationToken.None, CancellationToken.None)).Descriptors);
        await host.CloseDescriptorAsync(pipe.Read);
        using var output = new ShellOutputBuffer(host, pipe.Write, CancellationToken.None);

        await output.WriteAsync(new byte[64 * 1024]);

        Assert.False(output.IsOpen);
        Assert.False(output.Result.IsError);
    }

    [Fact]
    public async Task Paste_PropagatesOutputFailure()
    {
        var fileSystem = new MockFileSystem { AppendError = new OperationError("Write failed\n") };
        fileSystem.AddFile("/input", "a\n");
        var invocation = new CommandInvocation("paste", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Paste>(Paste.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
    }

    [Theory]
    [InlineData("cmp", "")]
    [InlineData("diff", "")]
    [InlineData("diff", "-b")]
    [InlineData("diff", "--strip-trailing-cr")]
    [InlineData("sdiff", "")]
    public async Task ComparisonTools_ReturnTroubleOnOutputFailure(string command, string comparisonOption)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueOpenFileDescriptor(5);
        host.EnqueueByteReadResult("left\n"u8.ToArray(), ByteReadResult.Success(5, reachedEoF: true));
        host.EnqueueByteReadResult("right\n"u8.ToArray(), ByteReadResult.Success(6, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        var arguments = command == "diff"
            ? new[] { "-q", "/left", "/right" }
            : ["/left", "/right"];
        if (comparisonOption.Length > 0)
            arguments = [comparisonOption, .. arguments];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        IShellTool tool = command switch
        {
            "cmp" => Assert.IsType<Cmp>(Cmp.TryParse(invocation)),
            "diff" => Assert.IsType<Diff>(Diff.TryParse(invocation)),
            _ => Assert.IsType<Sdiff>(Sdiff.TryParse(invocation))
        };

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(2, exitCode);
    }

    [Theory]
    [InlineData("cmp", 2)]
    [InlineData("diff", 2)]
    [InlineData("sdiff", 2)]
    [InlineData("comm", 1)]
    public async Task TextToolHelp_UsesTheCommandFailureStatus(string command, int expected)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        var invocation = new CommandInvocation(command, [ShellValue.FromText("--help")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<TextToolHelp>(command switch
        {
            "cmp" => Cmp.TryParse(invocation),
            "diff" => Diff.TryParse(invocation),
            "sdiff" => Sdiff.TryParse(invocation),
            _ => Comm.TryParse(invocation)
        });

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(expected, exitCode);
    }

    [Fact]
    public async Task ShellOutputBuffer_WritesDecimalIntegers()
    {
        var fileSystem = new MockFileSystem();
        using var output = new ShellOutputBuffer(
            fileSystem,
            FileDescriptor.StdOut,
            CancellationToken.None);

        await output.WriteIntegerAsync(long.MinValue);
        await output.WriteByteAsync((byte)',');
        await output.WriteIntegerAsync(long.MaxValue);
        await output.FlushAsync();

        Assert.Equal("-9223372036854775808,9223372036854775807", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task TestOperationVisitor_ReadBytesCopiesQueuedContent()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueByteReadResult("data"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: true));
        var buffer = Enumerable.Repeat((byte)0xCC, 8).ToArray();

        var result = await host.ReadBytesAsync(
            new FileDescriptor(4),
            buffer,
            CancellationToken.None);

        Assert.Equal(ByteReadResult.Success(4, reachedEoF: true), result);
        Assert.Equal("data"u8.ToArray(), buffer[..4]);
        Assert.All(buffer[4..], static value => Assert.Equal(0xCC, value));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ByteComparison_PreservesReadFailure(bool failRight, bool reachedEof)
    {
        var host = new TestOperationVisitor([]);
        var error = new OperationError("read error\r \n") { Kind = OperationErrorKind.PermissionDenied };
        if (failRight)
            host.EnqueueByteReadResult("left"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: false));
        host.EnqueueByteReadResult(
            "partial"u8.ToArray(),
            ByteReadResult.Failure("partial"u8.Length, error, reachedEof));
        using var left = new TextInput(
            new FileDescriptor(4),
            "left"u8.ToArray(),
            ownsDescriptor: false,
            host,
            static _ => { },
            (byte)'\n', keepBorrow: true, CancellationToken.None);
        using var right = new TextInput(
            new FileDescriptor(5),
            "right"u8.ToArray(),
            ownsDescriptor: false,
            host,
            static _ => { },
            (byte)'\n', keepBorrow: true, CancellationToken.None);

        var result = await TextToolIO.CompareByteEqualityAsync(left, right, host.MemoryBudget);

        Assert.Equal(ByteComparisonKind.Incomplete, result.Kind);
        var failure = Assert.IsType<TextInputFailure>(result.ReadError);
        Assert.Same(failRight ? right : left, failure.Input);
        Assert.Equal(error, failure.Error);
        Assert.Equal(DescriptorWriteResult.Open, result.Output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ByteComparison_PreservesOutputStopWithoutReadError(bool outputFails)
    {
        var host = new TestOperationVisitor([]);
        // No further reads are queued: either output result must stop comparison.
        host.EnqueueByteReadResult("a"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueByteReadResult("b"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: false));
        using var left = new TextInput(new FileDescriptor(4), "left"u8.ToArray(),
            ownsDescriptor: false, host, static _ => { }, (byte)'\n', keepBorrow: true, CancellationToken.None);
        using var right = new TextInput(new FileDescriptor(5), "right"u8.ToArray(),
            ownsDescriptor: false, host, static _ => { }, (byte)'\n', keepBorrow: true, CancellationToken.None);
        var output = outputFails
            ? DescriptorWriteResult.Failure(new OperationError("output error\n"))
            : DescriptorWriteResult.Closed;

        var result = await TextToolIO.CompareAllBytesAsync(left, right, host.MemoryBudget, ByteComparisonRange.Entire, (_, _, _) => ValueTask.FromResult(output));

        Assert.Equal(ByteComparisonKind.Different, result.Kind);
        Assert.Null(result.ReadError);
        Assert.Equal(output, result.Output);
    }

    [Theory]
    [InlineData("cmp", "", false, "./left")]
    [InlineData("cmp", "", true, "./right")]
    [InlineData("cmp", "-l", false, "./left")]
    [InlineData("cmp", "-l", true, "./right")]
    [InlineData("cmp", "-s", false, "./left")]
    [InlineData("cmp", "-s", true, "./right")]
    [InlineData("diff", "-q", false, "./left")]
    [InlineData("diff", "-q", true, "./right")]
    [InlineData("cmp", "", false, "-")]
    [InlineData("diff", "-q", true, "-")]
    public async Task RawComparisonTools_ReportAttributedReadFailure(
        string command, string option, bool failRight, string failedOperand)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueCloseDescriptor();
        if (failedOperand != "-")
        {
            host.EnqueueOpenFileDescriptor(5);
            host.EnqueueCloseDescriptor();
        }
        if (failRight)
            host.EnqueueByteReadResult("left"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: false));
        host.EnqueueByteReadResult("partial"u8.ToArray(),
            ByteReadResult.Failure(7, new OperationError("provider detail\r \n"), reachedEoF: true));
        if (option != "-s")
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        string[] arguments = [failRight ? "./left" : failedOperand, failRight ? failedOperand : "./right"];
        if (option.Length > 0)
            arguments = [option, .. arguments];
        if (command == "diff")
            arguments = ["-Lbefore", "-Lafter", .. arguments];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        IShellTool tool = command == "diff"
            ? Assert.IsType<Diff>(Diff.TryParse(invocation))
            : Assert.IsType<Cmp>(Cmp.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(2, exitCode);
        if (option == "-s")
            Assert.Empty(host.Appends);
        else
        {
            var diagnostic = Assert.Single(host.Appends);
            Assert.Equal(FileDescriptor.StdErr, diagnostic.Descriptor);
            Assert.Equal($"{command}: {failedOperand}: provider detail\r \n", Utf8Text.Decode(diagnostic.Content));
        }
        Assert.Equal(failedOperand == "-" ? [new FileDescriptor(4)] : new[] { new FileDescriptor(4), new FileDescriptor(5) },
            host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(int.MaxValue)]
    public void CompleteLineOffsetsAcrossScratchBoundary(int limit)
    {
        var input = Utf8Text.Encode(string.Concat(Enumerable.Repeat("x\n", 300)) + "last");
        var length = ByteLines.FindCompleteLines(input.Span, limit, new MockFileSystem().MemoryBudget,
            out var offsets, out var reservation);
        using (reservation)
        {
            Assert.Equal(2 * Math.Min(limit, 300), length);
            Assert.Equal(Enumerable.Range(1, length / 2 - 1).Select(i => 2 * i), offsets);
        }
    }

    [Fact]
    public async Task DelimitedRecordReader_StreamsNulRecordsAcrossRawReadBatches()
    {
        const int firstRecordLength = 64 * 1024 + 1;
        var input = new byte[firstRecordLength + 3];
        input.AsSpan(0, firstRecordLength).Fill((byte)'x');
        input[firstRecordLength] = 0;
        input[firstRecordLength + 1] = (byte)'y';
        input[firstRecordLength + 2] = 0;
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInputBytes(input);
        using var reader = new DelimitedRecordReader(
            fileSystem,
            FileDescriptor.StdIn,
            terminator: 0,
            DelimitedRecordStorage.Retained,
            static _ => { },
            keepBorrow: true, CancellationToken.None);

        var first = await reader.ReadNextAsync();
        Assert.True(first.HasValue);
        Assert.True(MemoryMarshal.TryGetArray(first.Value.Content, out var firstStorage));
        var second = await reader.ReadNextAsync();
        Assert.True(second.HasValue);
        Assert.True(MemoryMarshal.TryGetArray(second.Value.Content, out var secondStorage));
        var end = await reader.ReadNextAsync();

        Assert.True(first.HasValue);
        Assert.Equal(firstRecordLength, first.Value.Content.Length);
        Assert.True(first.Value.HasTerminator);
        Assert.All(first.Value.Content.ToArray(), static value => Assert.Equal((byte)'x', value));
        Assert.True(second.HasValue);
        Assert.Equal("y"u8.ToArray(), second.Value.Content.ToArray());
        Assert.True(second.Value.HasTerminator);
        Assert.False(end.HasValue);
        Assert.True(fileSystem.ReadBytesConsumed > 0);
    }

    [Fact]
    public async Task DelimitedRecordReader_PreservesFailureAfterPartialRawRead()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueByteReadResult(
            "first\0tail"u8.ToArray(),
            ByteReadResult.Failure("first\0tail"u8.Length, error: new OperationError("read error\n"), reachedEoF: false));
        using var reader = new DelimitedRecordReader(
            host,
            FileDescriptor.StdIn,
            terminator: 0,
            DelimitedRecordStorage.Retained,
            static _ => { },
            keepBorrow: true, CancellationToken.None);

        var first = await reader.ReadNextAsync();
        var tail = await reader.ReadNextAsync();
        var end = await reader.ReadNextAsync();

        Assert.True(first.HasValue);
        Assert.Equal("first"u8.ToArray(), first.Value.Content.ToArray());
        Assert.True(first.Value.HasTerminator);
        Assert.True(tail.HasValue);
        Assert.Equal("tail"u8.ToArray(), tail.Value.Content.ToArray());
        Assert.False(tail.Value.HasTerminator);
        Assert.False(end.HasValue);
        Assert.True(reader.ReadFailure.IsError);
    }

    [Fact]
    public async Task DelimitedRecordReader_PreservesFailureForLfRecords()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueByteReadResult(
            "first\ntail"u8.ToArray(),
            ByteReadResult.Failure("first\ntail"u8.Length, error: new OperationError("read error\n"), reachedEoF: false));
        using var reader = new DelimitedRecordReader(
            host,
            FileDescriptor.StdIn,
            terminator: (byte)'\n',
            DelimitedRecordStorage.Retained,
            static _ => { },
            keepBorrow: true, CancellationToken.None);

        var first = await reader.ReadNextAsync();
        var tail = await reader.ReadNextAsync();
        var end = await reader.ReadNextAsync();

        Assert.True(first.HasValue);
        Assert.Equal("first"u8.ToArray(), first.Value.Content.ToArray());
        Assert.True(first.Value.HasTerminator);
        Assert.True(tail.HasValue);
        Assert.Equal("tail"u8.ToArray(), tail.Value.Content.ToArray());
        Assert.False(tail.Value.HasTerminator);
        Assert.False(end.HasValue);
        Assert.True(reader.ReadFailure.IsError);
    }

    [Theory]
    [InlineData("comm", 1, "")]
    [InlineData("diff", 2, "")]
    [InlineData("diff", 2, "-b")]
    [InlineData("diff", 2, "-qw")]
    [InlineData("diff", 2, "--strip-trailing-cr")]
    [InlineData("join", 1, "")]
    [InlineData("sdiff", 2, "")]
    public async Task TwoInputRecordTools_ReturnFailureOnLfReadError(
        string command, int expectedExitCode, string comparisonOption)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueOpenFileDescriptor(5);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        string[] arguments = comparisonOption.Length > 0
            ? [comparisonOption, "/left", "/right"]
            : ["/left", "/right"];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        IShellTool tool = command switch
        {
            "comm" => Assert.IsType<Comm>(Comm.TryParse(invocation)),
            "diff" => Assert.IsType<Diff>(Diff.TryParse(invocation)),
            "join" => Assert.IsType<Join>(Join.TryParse(invocation)),
            _ => Assert.IsType<Sdiff>(Sdiff.TryParse(invocation))
        };

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(expectedExitCode, exitCode);
    }

    [Theory]
    [InlineData("cut", false)]
    [InlineData("cut", true)]
    [InlineData("paste", false)]
    public async Task SingleInputRecordTools_ReturnFailureOnReadError(string command, bool zeroTerminated)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        string[] arguments = command == "paste" ? [] : zeroTerminated ? ["-z", "-b", "1"] : ["-b", "1"];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        IShellTool tool = command == "cut"
            ? Assert.IsType<Cut>(Cut.TryParse(invocation))
            : Assert.IsType<Paste>(Paste.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
    }

    [Fact]
    public async Task DelimitedRecordReader_ReusableStorageReusesRawReadBuffer()
    {
        const int batchSize = 64 * 1024;
        var input = new byte[2 * batchSize];
        input.AsSpan().Fill((byte)'x');
        input[batchSize - 1] = 0;
        input[^1] = 0;
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInputBytes(input);
        using var reader = new DelimitedRecordReader(
            fileSystem,
            FileDescriptor.StdIn,
            terminator: 0,
            DelimitedRecordStorage.Reusable,
            static _ => { },
            keepBorrow: true, CancellationToken.None);

        var first = await reader.ReadNextAsync();
        Assert.True(first.HasValue);
        Assert.True(MemoryMarshal.TryGetArray(first.Value.Content, out var firstStorage));
        var second = await reader.ReadNextAsync();
        Assert.True(second.HasValue);
        Assert.True(MemoryMarshal.TryGetArray(second.Value.Content, out var secondStorage));
        var end = await reader.ReadNextAsync();

        Assert.True(first.HasValue);
        Assert.True(second.HasValue);
        Assert.False(end.HasValue);
        Assert.Equal(batchSize - 1, first.Value.Content.Length);
        Assert.Equal(batchSize - 1, second.Value.Content.Length);
        Assert.Same(firstStorage.Array, secondStorage.Array);
    }

    [Theory]
    [InlineData(1024, 0)]
    [InlineData(128 * 1024, 1)]
    public async Task DelimitedRecordReader_ReservesMemoryBeforeReadingOrAssemblingRecords(
        long remainingMemory, int expectedReadCount)
    {
        var input = new byte[128 * 1024];
        input.AsSpan().Fill((byte)'x');
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInputBytes(input);
        using var reader = new DelimitedRecordReader(
            fileSystem,
            FileDescriptor.StdIn,
            (byte)'\n',
            DelimitedRecordStorage.Retained,
            bytes =>
            {
                if (bytes > remainingMemory)
                    throw new InvalidOperationException("Budget exhausted");
                remainingMemory -= bytes;
            },
            keepBorrow: true, CancellationToken.None);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadNextAsync().AsTask());
        Assert.Equal("Budget exhausted", exception.Message);
        Assert.Equal(expectedReadCount, fileSystem.ReadCallCount);
    }

    [Fact]
    public async Task DelimitedRecordReader_PacksShortReadsWithoutOverwritingRetainedRecords()
    {
        const int bufferSize = 64 * 1024;
        var middle = new byte[bufferSize - "first\n"u8.Length];
        middle.AsSpan().Fill((byte)'x');
        middle[^1] = (byte)'\n';
        var host = new TestOperationVisitor([]);
        host.EnqueueByteReadResult("first\n"u8.ToArray(), ByteReadResult.Success("first\n"u8.Length, reachedEoF: false));
        host.EnqueueByteReadResult(middle, ByteReadResult.Success(middle.Length, reachedEoF: false));
        host.EnqueueByteReadResult("last"u8.ToArray(), ByteReadResult.Success("last"u8.Length, reachedEoF: true));
        var remainingMemory = 192L * 1024;
        using var reader = new DelimitedRecordReader(
            host,
            FileDescriptor.StdIn,
            (byte)'\n',
            DelimitedRecordStorage.Retained,
            bytes =>
            {
                remainingMemory -= bytes;
                Assert.True(remainingMemory >= 0, "Short reads must share retained buffers.");
            },
            keepBorrow: true, CancellationToken.None);

        var first = await reader.ReadNextAsync();
        var second = await reader.ReadNextAsync();
        var last = await reader.ReadNextAsync();
        Assert.Null(await reader.ReadNextAsync());
        reader.Dispose();

        Assert.True(first.HasValue);
        Assert.Equal("first"u8.ToArray(), first.Value.Content.ToArray());
        Assert.True(second.HasValue);
        Assert.Equal(middle.AsMemory(0, middle.Length - 1).ToArray(), second.Value.Content.ToArray());
        Assert.True(last.HasValue);
        Assert.Equal("last"u8.ToArray(), last.Value.Content.ToArray());
    }

    [Fact]
    public async Task Diff_StreamsLargeFormattedOutputInBoundedBatches()
    {
        const int lineCount = 5_000;
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/left", string.Concat(Enumerable.Repeat("left-value\n", lineCount)));
        fileSystem.AddFile("/right", string.Concat(Enumerable.Repeat("right-value\n", lineCount)));
        var invocation = new CommandInvocation("diff", [ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Diff>(Diff.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.True(fileSystem.GetOutputBytes(FileDescriptor.StdOut).Length > 64 * 1024);
        Assert.True(fileSystem.AppendCallCount > 1);
    }

    [Fact]
    public async Task Diff_ReadsLargeEqualInputsInLockstep()
    {
        var fileSystem = new MockFileSystem();
        var content = string.Concat(Enumerable.Repeat("same\n", 20_000));
        fileSystem.AddFile("/left", content);
        fileSystem.AddFile("/right", content);
        var firstReads = new List<FileDescriptor>();
        fileSystem.BeforeDescriptorRead = descriptor =>
        {
            if (firstReads.Count < 4)
                firstReads.Add(descriptor);
        };
        var invocation = new CommandInvocation("diff", [ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Diff>(Diff.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(4, firstReads.Count);
        Assert.NotEqual(firstReads[0], firstReads[1]);
        Assert.Equal(firstReads[0], firstReads[2]);
        Assert.Equal(firstReads[1], firstReads[3]);
    }

    [Fact]
    public async Task Join_ReusesRepeatedOutputProjection()
    {
        const int projectionCount = 65_537;
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/left", "k,a\n");
        fileSystem.AddFile("/right", "k,x\nk,y\n");
        var outputFields = string.Join(',', Enumerable.Repeat("1.2", projectionCount)) + ",2.2";
        var invocation = new CommandInvocation(
            "join",
            [ShellValue.FromText("-t,"), ShellValue.FromText("-o"), ShellValue.FromText(outputFields), ShellValue.FromText("/left"), ShellValue.FromText("/right")],
            currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Join>(Join.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        var output = fileSystem.GetOutputBytes(FileDescriptor.StdOut);
        var lineLength = projectionCount * 2 + 2;
        Assert.Equal(0, exitCode);
        Assert.Equal(lineLength * 2, output.Length);
        Assert.Equal((byte)'a', output[0]);
        Assert.Equal((byte)'a', output[lineLength - 4]);
        Assert.Equal((byte)'x', output[lineLength - 2]);
        Assert.Equal((byte)'\n', output[lineLength - 1]);
        Assert.Equal((byte)'a', output[lineLength]);
        Assert.Equal((byte)'y', output[^2]);
        Assert.Equal((byte)'\n', output[^1]);
    }

    [Fact]
    public async Task Join_StreamsTheFirstMatchBeforeReadingTheEntireRightGroup()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/left", "k," + new string('l', 64) + "\n");
        var rightLine = "k," + new string('x', 1_024) + "\n";
        fileSystem.AddFile("/right", string.Concat(Enumerable.Repeat(rightLine, 129)));
        var observedSecondRightRead = false;
        fileSystem.BeforeReadBuffer = _ =>
        {
            if (fileSystem.ReadBytesConsumed < 64 * 1024)
                return;

            observedSecondRightRead = true;
            Assert.True(fileSystem.AppendCallCount > 0);
        };
        var invocation = new CommandInvocation("join", [ShellValue.FromText("-t,"), ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Join>(Join.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(observedSecondRightRead);
        Assert.Equal(129, fileSystem.GetOutput(FileDescriptor.StdOut).Count(character => character == '\n'));
    }

    [Fact]
    public async Task Sdiff_StreamsEqualFilePrefixesBeforeReadingThemEntirely()
    {
        var fileSystem = new MockFileSystem();
        var inputLine = new string('x', 80) + "\n";
        var content = string.Concat(Enumerable.Repeat(inputLine, 2_000));
        fileSystem.AddFile("/left", content);
        fileSystem.AddFile("/right", content);
        var observedThirdRead = false;
        fileSystem.BeforeReadBuffer = _ =>
        {
            if (fileSystem.ReadBytesConsumed < 128 * 1024)
                return;

            observedThirdRead = true;
            Assert.True(fileSystem.AppendCallCount > 0);
        };
        var invocation = new CommandInvocation("sdiff", [ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Sdiff>(Sdiff.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(observedThirdRead);
        Assert.True(fileSystem.AppendCallCount > 1);
    }

    [Fact]
    public async Task Sdiff_StopsReadingWhenOutputClosesBeforeLaterDifference()
    {
        var fileSystem = new MockFileSystem { AppendRemainsOpen = false };
        var commonLine = new string('x', 80) + "\n";
        var common = string.Concat(Enumerable.Repeat(commonLine, 600));
        var tail = string.Concat(Enumerable.Repeat("tail\n", 1_000));
        fileSystem.AddFile("/left", common + "left\n" + tail);
        fileSystem.AddFile("/right", common + "right\n" + tail);
        var invocation = new CommandInvocation("sdiff", [ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Sdiff>(Sdiff.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.InRange(fileSystem.ReadBytesConsumed, 1, 2 * common.Length - 1);
        Assert.Equal(1, fileSystem.AppendCallCount);
    }

    [Fact]
    public async Task Sdiff_StopsReadingEqualTailWhenOutputCloses()
    {
        var fileSystem = new MockFileSystem { AppendRemainsOpen = false };
        var commonLine = new string('x', 80) + "\n";
        var content = string.Concat(Enumerable.Repeat(commonLine, 2_000));
        fileSystem.AddFile("/left", content);
        fileSystem.AddFile("/right", content);
        var invocation = new CommandInvocation("sdiff", [ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Sdiff>(Sdiff.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.InRange(fileSystem.ReadBytesConsumed, 1, 2 * content.Length - 1);
        Assert.Equal(1, fileSystem.AppendCallCount);
    }

    [Fact]
    public async Task Sdiff_StreamsRepeatedStandardInputWithoutMaterializingIt()
    {
        var fileSystem = new MockFileSystem();
        var inputLine = new string('x', 80) + "\n";
        fileSystem.SetStandardInput(string.Concat(Enumerable.Repeat(inputLine, 2_000)));
        var observedSecondRead = false;
        fileSystem.BeforeReadBuffer = _ =>
        {
            if (fileSystem.ReadBytesConsumed < 64 * 1024)
                return;

            observedSecondRead = true;
            Assert.True(fileSystem.AppendCallCount > 0);
        };
        var invocation = new CommandInvocation("sdiff", [ShellValue.FromText("-"), ShellValue.FromText("-")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Sdiff>(Sdiff.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(observedSecondRead);
        Assert.True(fileSystem.AppendCallCount > 1);
    }

    [Fact]
    public async Task Diff_BriefComparesRawBytesWithoutLineReads()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/left", "same\ncontent\n");
        fileSystem.AddFile("/right", "same\ncontent\n");
        var invocation = new CommandInvocation("diff", [ShellValue.FromText("-q"), ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Diff>(Diff.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(fileSystem.ReadCallCount > 0);
    }

    [Fact]
    public async Task Diff_PreservesHostOpenError()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/left", "content\n");
        fileSystem.AddReadOpenError("/restricted", "Permission denied\n");
        var invocation = new CommandInvocation("diff", [ShellValue.FromText("/left"), ShellValue.FromText("/restricted")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Diff>(Diff.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(
            "diff: /restricted: Permission denied\n",
            fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task Diff_CancellationClosesOwnedInputs()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/left", "a\n");
        fileSystem.AddFile("/right", "a\n");
        using var cancellation = new CancellationTokenSource();
        fileSystem.BeforeRead = cancellation.Cancel;
        var invocation = new CommandInvocation("diff", [ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Diff>(Diff.TryParse(invocation));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => tool.ExecuteAsync(fileSystem, cancellation.Token));

        Assert.Equal(0, fileSystem.OpenFileCount);
    }
}
