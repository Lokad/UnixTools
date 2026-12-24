using System.Text;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class IconvTests
{
    // Expected bytes were checked with GNU/Linux iconv (glibc 2.39, C.UTF-8).
    [Theory]
    [InlineData("UTF-16", "UTF-8", "FFFE4100090042000A00", "4109420A")]
    [InlineData("UTF-16", "UTF-8", "FEFF0041000D000A", "410D0A")]
    [InlineData("UTF-32", "UTF-8", "0000FEFF00000041", "41")]
    [InlineData("UTF-32", "UTF-8", "FFFE000041000000", "41")]
    [InlineData("UTF-16", "UTF-8", "4100", "41")]
    [InlineData("UTF-16LE", "UTF-8", "FFFE4100", "EFBBBF41")]
    [InlineData("UTF-8", "UTF-16", "41", "FFFE4100")]
    [InlineData("UTF-8", "UTF-16BE", "41", "0041")]
    [InlineData("UTF-8", "UTF-32", "41", "FFFE000041000000")]
    [InlineData("UTF-8", "UTF-32BE", "41", "00000041")]
    [InlineData("UTF-8", "UTF-16LE", "EFBBBF41", "FFFE4100")]
    [InlineData("UTF-8", "UTF-16", "", "")]
    [InlineData("UTF-16", "UTF-8", "FFFE", "")]
    [InlineData("CP1252", "UTF8", "E980", "C3A9E282AC")]
    [InlineData("ISO-8859-15", "UTF-8", "A4", "E282AC")]
    [InlineData("latin9", "UTF-8", "A4", "E282AC")]
    [InlineData("UTF-8", "LATIN9", "E282AC", "A4")]
    [InlineData("LATIN1", "UTF-8", "E9", "C3A9")]
    [InlineData("SHIFT_JIS", "UTF-8", "82A0", "E38182")]
    [InlineData("ms_kanji", "UTF-8", "82A0", "E38182")]
    [InlineData("UTF-8", "ms_kanji", "E38182", "82A0")]
    [InlineData("GB18030", "UTF-8", "D6D0", "E4B8AD")]
    [InlineData("BIG5", "UTF-8", "A4A4", "E4B8AD")]
    [InlineData("EUC-KR", "UTF-8", "B0A1", "EAB080")]
    [InlineData("EUC-JP", "UTF-8", "A4A2", "E38182")]
    [InlineData("ISO-2022-JP", "UTF-8", "1B244224221B2842", "E38182")]
    [InlineData("UTF-8", "ISO-2022-JP", "E38182", "1B244224221B2842")]
    public async Task ConvertsSupportedEncodings(string from, string to, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(Convert.FromHexString(input));

        var code = await Tool("-f", from, "-t", to).ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Equal(Convert.FromHexString(expected), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-fUTF-16 -tUTF-8")]
    [InlineData("--from-code=UTF-16 --to-code=UTF-8")]
    [InlineData("--from-code UTF-16 --to-code UTF-8")]
    public async Task ObservedHeaderPipelineWorks(string options)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"head -c 16000 | iconv {options} | head -n 1",
            EndToEndHarness.BuildTree([]),
            Convert.FromHexString("FFFE4100090042000A003100090032000A00"));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("A\tB\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-o=out", "/=out")]
    [InlineData("-so=out", "/=out")]
    [InlineData("-o =out", "/=out")]
    [InlineData("-o out -o=out", "/=out")]
    [InlineData("-o=out -o out", "/out")]
    [InlineData("--output=out", "/out")]
    [InlineData("-f=UTF-8 -t=UTF-8 -o=out", "/=out")]
    [InlineData("-o -o=out", "/-o=out")]
    public async Task OutputPathPreservesAttachedEquals(string flags, string changed)
    {
        var host = new MockFileSystem();
        string[] paths = ["/out", "/=out", "/-o=out"];
        foreach (var path in paths)
            host.AddFile(path, "keep");
        host.AddFile("/-o=source", "new");
        var tool = Tool([.. flags.Split(' '), "--", "-o=source"]);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        foreach (var path in paths)
            Assert.Equal(path == changed ? "new" : "keep", host.ReadFile(path));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ResetsByteOrderAndWritesEachFilesPreamble()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", Convert.FromHexString("FFFE4100"));
        host.AddFile("/b", Convert.FromHexString("FEFF0042"));

        var code = await Tool("-fUTF-16", "-tUTF-16", "-o/out", "/a", "/b")
            .ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Equal(Convert.FromHexString("FFFE4100FFFE4200"), host.ReadFileBytes("/out"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-s -s", "")]
    [InlineData("-s --silent", "")]
    [InlineData("--verbose --verbose", "a:\nb:\n")]
    public async Task RepeatedFlagsProcessEachInputOnce(string options, string diagnostics)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A");
        host.AddFile("/b", "B");
        var command = Tool([..options.Split(' '), "a", "b"]);
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("AB", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(diagnostics, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task RepeatedListPrintsOnce()
    {
        var single = new MockFileSystem();
        var repeated = new MockFileSystem();
        Assert.Equal(0, await Tool("-l").ExecuteAsync(single, CancellationToken.None));
        Assert.Equal(0, await Tool("-ll").ExecuteAsync(repeated, CancellationToken.None));
        Assert.Equal(single.GetOutput(FileDescriptor.StdOut), repeated.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(repeated.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, repeated.ReadCallCount);
    }

    [Fact]
    public async Task SupportsStdinAmongFilesAndDashPrefixedPaths()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("stdin\r\n");
        host.AddFile("/-a", "file\n");

        var code = await Tool("--verbose", "--", "-a", "-", "-").ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Equal("file\nstdin\r\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("-a:", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-c", "UTF-8", "61FF62", 1, "6162", false)]
    [InlineData("-cc", "ASCII", "C3A90A", 1, "0A", false)]
    [InlineData("-c", "ASCII", "61C3A962", 1, "6162", false)]
    [InlineData("-c", "ASCII", "61F09F988062", 1, "6162", false)]
    [InlineData("-s", "ASCII//IGNORE", "61C3A962", 1, "6162", true)]
    [InlineData("-s", "UTF-8//IGNORE", "61FF62", 1, "6162", true)]
    [InlineData("-c", "ASCII//IGNORE", "61C3A962", 1, "6162", false)]
    [InlineData("-c", "ASCII//IGNORE", "C3A9", 1, "", false)]
    [InlineData("-c", "ASCII", "C3A9", 1, "", false)]
    [InlineData("-c", "UTF-8", "FF", 1, "", false)]
    [InlineData("-c", "UTF-8", "61C3", 1, "61", true)]
    [InlineData("-s", "UTF-8//IGNORE", "61C3", 1, "61", true)]
    [InlineData("-s", "ASCII//IGNORE", "6162", 0, "6162", false)]
    public async Task DiscardOptionsKeepTheirExitStatus(
        string option, string to, string input, int expectedCode, string expected, bool diagnostic)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(Convert.FromHexString(input));

        var code = await Tool(option, "-t", to).ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(expectedCode, code);
        Assert.Equal(Convert.FromHexString(expected), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(diagnostic, host.GetOutput(FileDescriptor.StdErr).Length > 0);
    }

    [Theory]
    [InlineData("-s", "UTF-8//IGNORE", "61FF62", 1, "ab")]
    [InlineData("-s", "ASCII//IGNORE", "61C3A962", 1, "ab")]
    [InlineData("-c", "UTF-8//IGNORE", "61FF62", 1, "abnext")]
    [InlineData("-c", "ASCII//IGNORE", "61C3A962", 1, "abnext")]
    [InlineData("-c", "ASCII//IGNORE", "C3A9", 1, "next")]
    [InlineData("-s", "UTF-8//IGNORE", "6162", 0, "abnext")]
    public async Task DiscardOptionsControlWhetherLaterFilesAreRead(
        string option, string to, string input, int expectedCode, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/first", Convert.FromHexString(input));
        host.AddFile("/next", "next");

        Assert.Equal(expectedCode, await Tool(option, "-t", to, "/first", "/next")
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(expected.EndsWith("next", StringComparison.Ordinal) ? 2 : 1, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
        if (option == "-s" && expectedCode != 0)
            Assert.Contains("discarded", host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("UTF-8", "4F4BFF0A", "4F4B")]
    [InlineData("ASCII", "4F4BC3A962", "4F4B")]
    [InlineData("ASCII", "4F4BF09F988062", "4F4B")]
    [InlineData("ASCII", "C3A9", "")]
    [InlineData("UTF-16LE", "61FF62", "6100")]
    public async Task StrictConversionWritesOnlyTheValidPrefix(string to, string input, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/in", Convert.FromHexString(input));

        var code = await Tool("-t", to, "/in").ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, code);
        Assert.Equal(Convert.FromHexString(expected), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Contains("iconv: /in:", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("4F4BC3", "280A", "4F4B")]
    [InlineData("4F4BC3", "A921FF0A", "4F4BC3A921")]
    [InlineData("4F4BF09F", "988021FF0A", "4F4BF09F988021")]
    [InlineData("4F4BF09F", "9880C3", "4F4BF09F9880")]
    public async Task PrefixSurvivesACharacterSplitAcrossChunks(string first, string last, string expected)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(Convert.FromHexString(first), ByteReadResult.Success(first.Length / 2, false));
        host.EnqueueByteReadResult(Convert.FromHexString(last), ByteReadResult.Success(last.Length / 2, true));
        for (var index = 0; index < 3; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Tool("-f", "UTF-8").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(expected), host.Appends.Where(a => a.Descriptor == FileDescriptor.StdOut)
            .SelectMany(a => a.Content).ToArray());
        Assert.Equal(FileDescriptor.StdErr, host.Appends[^1].Descriptor);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("UTF-16", "FFFE410000DC4200")]
    [InlineData("UTF-32", "0000FEFF000000410011000000000042")]
    public async Task InvalidInputAfterBomReportsOnlyTheDecodedPrefix(string encoding, string input)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(Convert.FromHexString(input));

        Assert.Equal(1, await Tool("-f", encoding).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("A", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("invalid or incomplete", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task ConversionFailureKeepsEarlierOutputAndReleasesUnconsumedFiles()
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "good");
        host.AddFile("/second", [.. "bad"u8, 0xff]);
        host.AddFile("/last", "unread");
        host.AddFile("/out", "original");

        Assert.Equal(1, await Tool("-o", "out", "first", "second", "last").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("goodbad", host.ReadFile("/out"));
        Assert.Equal(2, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Contains("second", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--unknown", 64)]
    [InlineData("-f", 64)]
    [InlineData("-fimaginary", 1)]
    [InlineData("-tASCII//TRANSLIT", 1)]
    [InlineData("-tUTF-8//UNKNOWN", 1)]
    [InlineData("/../in", 1)]
    public async Task RejectsUnsupportedArgumentsBeforeReading(string argument, int status)
    {
        var host = new MockFileSystem();

        Assert.Equal(status, await Tool(argument).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("iconv:", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("--help", "from-code")]
    [InlineData("-?", "from-code")]
    [InlineData("--usage", "iconv")]
    [InlineData("--version", "Lokad.UnixTools")]
    [InlineData("-V", "Lokad.UnixTools")]
    [InlineData("--list", "windows-1252")]
    [InlineData("-l", "UTF-16LE")]
    public async Task InformationalOptionsDoNotRead(string option, string expected)
    {
        var host = new MockFileSystem();

        Assert.Equal(0, await Tool(option).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.DoesNotContain('\r', host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("UTF-16", "FFFE41003DD800DE0D000A00", "A😀\r\n")]
    [InlineData("UTF-32", "0000FEFF000000410001F600", "A😀")]
    [InlineData("UTF-8", "41F09F98800D0A", "A😀\r\n")]
    [InlineData("SHIFT_JIS", "4182A0", "Aあ")]
    [InlineData("ISO-2022-JP", "411B244224221B2842", "Aあ")]
    public async Task HandlesByteOrderMarksAndCharactersSplitAcrossReads(string from, string input, string expected)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        foreach (var value in Convert.FromHexString(input))
            host.EnqueueByteReadResult(new byte[] { value }, ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        for (var index = 0; index < input.Length; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(0, await Tool("-f", from).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, Encoding.UTF8.GetString(host.Appends.SelectMany(append => append.Content).ToArray()));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task StreamsLargeConversionToOutputFile()
    {
        var input = string.Concat(Enumerable.Repeat("A😀\r\n", 100_000));
        var host = new MockFileSystem();
        host.AddFile("/in", input);

        Assert.Equal(0, await Tool("-tUTF-16LE", "--output=/out", "/in").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Encoding.Unicode.GetBytes(input), host.ReadFileBytes("/out"));
        Assert.InRange(host.MaximumOpenFileAppendLength, 1, 64 * 1024);
        Assert.True(host.ReadCallCount > 2);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutputClosureOrFailureStopsReadingAndClosesInput(bool failure)
    {
        var host = new MockFileSystem
        {
            AppendRemainsOpen = false,
            AppendError = failure ? new OperationError("Write failed\n") : null
        };
        host.AddFile("/in", new string('a', 1024 * 1024));

        Assert.Equal(failure ? 1 : 0, await Tool("/in").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(1, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ReadFailureIsNotTreatedAsEndOfFile()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("ok"u8.ToArray(), ByteReadResult.Failure(2, new OperationError("read failed\n"), true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Tool().ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("read failed", Encoding.UTF8.GetString(host.Appends.Last().Content));
    }

    [Fact]
    public async Task CancellationClosesInput()
    {
        using var cancel = new CancellationTokenSource();
        var host = new MockFileSystem { BeforeRead = cancel.Cancel };
        host.AddFile("/in", "text");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Tool("/in").ExecuteAsync(host, cancel.Token));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task MissingInputDoesNotHideLaterOutputOrProduceDiscardDiagnostic()
    {
        var host = new MockFileSystem();
        host.AddFile("/ok", "text");

        Assert.Equal(1, await Tool("-tUTF-8//IGNORE", "/missing", "/ok").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("text", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("/missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.DoesNotContain("discarded", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("bad", "")]
    [InlineData("bad a", "a\n")]
    [InlineData("a bad b", "a\nb\n")]
    public async Task NewOutputIncludesInputsAroundAFailedOpen(string operands, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\n");
        host.AddFile("/b", "b\n");
        var tool = Tool(["-o", "out", .. operands.Split(' ')]);
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.ReadFile("/out"));
        Assert.Contains("bad", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManyOperandsAreOpenedOneAtATime(bool existing)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a");
        if (existing)
            host.AddFile("/out", "original");
        host.AfterReadOpen = _ =>
        {
            Assert.InRange(host.OpenFileCount, 1, 2);
            return Task.CompletedTask;
        };
        var tool = Tool(["-o", "out", .. Enumerable.Repeat("a", 100)]);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new string('a', 100), host.ReadFile("/out"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NamedOutputWaitsForRegularInputsToOpen(bool middle, bool denied)
    {
        var host = new MockFileSystem
        {
            BeforeWritableOpen = _ => throw new InvalidOperationException("Unexpected file creation")
        };
        host.AddFile("/a", "A");
        host.AddFile("/b", "B");
        host.AddFile("/out", "original");
        if (denied)
            host.AddReadOpenError("/bad", "Permission denied\n");
        var tool = middle ? Tool("-o", "out", "a", "bad", "b") : Tool("-o", "out", "bad");

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("original", host.ReadFile("/out"));
        Assert.Contains("bad", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Single(host.ResolutionBatches);
    }

    [Fact]
    public async Task CancellationDuringPreparationLeavesDestinationAndClosesOpenedInputs()
    {
        using var cancellation = new CancellationTokenSource();
        var governor = new Hosting.Memory.MemoryGovernor(256 * 1024);
        var host = new MockFileSystem
        {
            MemoryBudget = governor,
            AfterReadOpen = path =>
            {
                if (path.Path == "/b")
                    cancellation.Cancel();
                return Task.CompletedTask;
            }
        };
        host.AddFile("/a", "A");
        host.AddFile("/b", "B");
        host.AddFile("/out", "original");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Tool("-o", "out", "a", "b").ExecuteAsync(host, cancellation.Token));
        Assert.Equal("original", host.ReadFile("/out"));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedIdentityDefersTruncationUntilInputCloses(bool closeFails)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var file = new FilePathInfo(FilePathKind.File, new FileMetadata(4, DateTimeOffset.UnixEpoch,
            FileAccessRights.Read | FileAccessRights.Write, null, null, null, null, new FileIdentity(host, 1)));
        host.EnqueuePathInfo(file);
        host.EnqueuePathInfo(file);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("data"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: true));
        if (closeFails)
            host.EnqueueCloseDescriptorResult(new OperationError("close failed\n"));
        else
        {
            host.EnqueueCloseDescriptor();
            host.EnqueueOpenFileDescriptor(4);
            host.EnqueueCloseDescriptor();
        }
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(closeFails ? 1 : 0, await Tool("-o", "out", "input").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(["/out", "/input"], host.PathInfoRequests.Select(r => r.Path));
        Assert.Equal<FileDescriptor>(closeFails ? [new(3)] : [new(3), new(4)], host.ClosedDescriptors);
        if (closeFails)
        {
            Assert.Empty(host.WritableOpenRequests);
            Assert.Equal("iconv: input: close failed\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        }
        else
        {
            Assert.Equal(FileCreationMode.OpenExisting, Assert.Single(host.WritableOpenRequests).CreationMode);
            Assert.Equal("data"u8.ToArray(), Assert.Single(host.Appends).Content);
        }
    }

    [Fact]
    public async Task NamedOutputDoesNotOpenAnEarlierFifoWhenAnotherInputIsMissing()
    {
        var fifo = FilePathResolutionResult.Success(FilePathInfo.FromKind(FilePathKind.Fifo))
            with { File = FileSnapshotResult.NotFile(FilePathKind.Fifo) };
        var missing = FilePathResolutionResult.Success(FilePathInfo.FromKind(FilePathKind.Missing))
            with { File = FileSnapshotResult.NotFile(FilePathKind.Missing) };
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            PathResolutions = [fifo, missing],
            OpenFifoOverride = (_, _) => throw new InvalidOperationException("Unexpected FIFO open")
        };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Tool("-o", "out", "fifo", "missing").ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.WritableOpenRequests);
        Assert.Empty(host.ClosedDescriptors);
        Assert.Equal("iconv: missing: No such file or directory\n"u8.ToArray(), Assert.Single(host.Appends).Content);
    }

    [Fact]
    public async Task DeferredFifoOpensAtItsTurnAfterStandardInput()
    {
        var fifo = FilePathResolutionResult.Success(FilePathInfo.FromKind(FilePathKind.Fifo))
            with { File = FileSnapshotResult.NotFile(FilePathKind.Fifo) };
        var inputRead = false;
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            PathResolutions = [fifo],
            BeforeDescriptorRead = descriptor => inputRead |= descriptor == FileDescriptor.StdIn,
            OpenFifoOverride = (_, _) =>
            {
                Assert.True(inputRead);
                return Task.FromResult(FileOpenResult.Opened(new FileDescriptor(4), null));
            }
        };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("A"u8.ToArray(), ByteReadResult.Success(1, true));
        host.EnqueueByteReadResult("B"u8.ToArray(), ByteReadResult.Success(1, true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();

        Assert.Equal(0, await Tool("-o", "out", "-", "fifo").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("AB"u8.ToArray(), host.Appends.SelectMany(a => a.Content).ToArray());
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task OutputOpenFailureClosesAllPreparedRegularInputs()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A");
        host.AddFile("/b", "B");
        host.AddDirectory("/out");

        Assert.Equal(1, await Tool("-o", "out", "a", "-", "b").ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("in", false)]
    [InlineData("./in", true)]
    public async Task OutputAliasReadsAllVersionsBeforePublishing(string output, bool identities)
    {
        var host = new MockFileSystem { SupplyFileIdentities = identities, MaximumReadWindowBytes = 1 };
        host.AddFile("/in", "é");
        host.AddFile("/two", "x");
        Assert.Equal(0, await Tool("-t", "UTF-16LE", "-o", output, "in", "two", "in")
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Encoding.Unicode.GetBytes("éxé"), host.ReadFileBytes("/in"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("FF", false)]
    [InlineData("61FF", true)]
    public async Task ConversionErrorLeavesAliasedInputIntact(string hex, bool ignore)
    {
        var host = new MockFileSystem { BeforeWritableOpen = _ => Assert.Fail("Unexpected truncation") };
        var bytes = Convert.FromHexString(hex);
        host.AddFile("/in", bytes);
        Assert.Equal(1, await Tool("-t", ignore ? "UTF-8//IGNORE" : "UTF-8", "-o", "in", "./in")
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(bytes, host.ReadFileBytes("/in"));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task AliasedOutputRefusesUnbudgetedStorageBeforeTruncation()
    {
        var budget = new Hosting.Memory.MemoryGovernor(1024);
        var host = new MockFileSystem { MemoryBudget = budget, BeforeWritableOpen = _ => Assert.Fail("Unexpected truncation") };
        var data = new string('x', 2048);
        host.AddFile("/in", data);
        Assert.Equal(1, await Tool("-o", "in", "./in").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(data, host.ReadFile("/in"));
        Assert.Contains("memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("out", "aa")]
    [InlineData("in", "a")]
    [InlineData("-", "aa")]
    public async Task DirectoryStopsConversionAfterEarlierFiles(string output, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/in", "a");
        host.AddDirectory("/dir");
        host.AddFile("/other", "b");
        host.AddFile("/out", "old");
        var tool = output == "-" ? Tool("in", "in", "dir", "other") : Tool("-o", output, "in", "in", "dir", "other");
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, output == "-" ? host.GetOutput(FileDescriptor.StdOut) : host.ReadFile("/" + output));
        Assert.Equal("iconv: error while reading the input: Is a directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task DiscardPublishesSuccessfulCharactersEvenToAnAlias()
    {
        var host = new MockFileSystem();
        host.AddFile("/in", [97, 255, 98]);
        Assert.Equal(1, await Tool("-c", "-o", "in", "in").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("ab", host.ReadFile("/in"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task MissingOperandPrecedesDirectoryReadForNamedOutput()
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dir");
        host.AddFile("/out", "old");
        Assert.Equal(1, await Tool("-o", "out", "dir", "missing").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("old", host.ReadFile("/out"));
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task OutputFailureClosesBothFiles()
    {
        var host = new MockFileSystem { FailOpenFileAppends = true };
        host.AddFile("/in", "text");

        Assert.Equal(1, await Tool("-o/out", "/in").ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task EarlyFileOutputClosureReportsFailure()
    {
        var host = new MockFileSystem { AppendRemainsOpen = false };
        host.AddFile("/in", new string('a', 1_000_000));

        Assert.Equal(1, await Tool("-o/out", "/in").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("iconv: write error\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.InRange(host.ReadFileBytes("/out").Length, 1, 64 * 1024);
        Assert.Equal(1, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CleanupFailureIsPreservedUnlessOutputAlreadyFailed(bool earlyClosure, bool outputFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("data"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: !earlyClosure));
        host.EnqueueAppendResult(outputFailure ? DescriptorWriteResult.Failure(new OperationError("Write failed\n"))
            : earlyClosure ? DescriptorWriteResult.Closed : DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorException(new IOException("input close failed"));

        // Cleanup failure also stops the tool before it opens /unread.
        Assert.Equal(1, await Tool("/in", "/unread").ExecuteAsync(host, CancellationToken.None));
        var error = Encoding.UTF8.GetString(host.Appends.Where(append => append.Descriptor == FileDescriptor.StdErr)
            .SelectMany(append => append.Content).ToArray());
        if (outputFailure)
        {
            Assert.Equal("iconv: Write failed\n", error);
            Assert.DoesNotContain("input close failed", error);
        }
        else
            Assert.Equal("iconv: input close failed\n", error);
        Assert.Equal(new[] { new FileDescriptor(3) }, host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanupCannotReplaceConversionFailureOrCancellation(bool cancelRead)
    {
        using var cancellation = new CancellationTokenSource();
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(new byte[] { 0xff }, ByteReadResult.Success(1, reachedEoF: true));
        host.EnqueueCloseDescriptorException(new IOException("input close failed"));
        if (cancelRead)
        {
            host.BeforeReadBytes = cancellation.Cancel;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Tool("/in").ExecuteAsync(host, cancellation.Token));
            Assert.Empty(host.Appends);
        }
        else
        {
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            Assert.Equal(1, await Tool("/in").ExecuteAsync(host, cancellation.Token));
            var error = Encoding.UTF8.GetString(Assert.Single(host.Appends).Content);
            Assert.Contains("invalid or incomplete input sequence", error);
            Assert.DoesNotContain("input close failed", error);
        }
        Assert.Equal(new[] { new FileDescriptor(3) }, host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("/out/", "Not a directory")]
    [InlineData("/out/.", "Not a directory")]
    [InlineData("/missing/../out", "Cannot safely modify")]
    [InlineData("/notdir/../out", "Not a directory")]
    [InlineData("/notdir/child/../../out", "Not a directory")]
    public async Task InvalidOutputTraversalDoesNotTruncateTheResolvedFile(string output, string error)
    {
        var host = new MockFileSystem();
        host.AddFile("/in", "new");
        host.AddFile("/out", "original");
        host.AddFile("/notdir", "file");

        Assert.Equal(1, await Tool("-o", output, "/in").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("original", host.ReadFile("/out"));
        Assert.Contains(error, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("/in/", "Not a directory")]
    [InlineData("/in/.", "Not a directory")]
    [InlineData("/missing/../in", "No such file or directory")]
    [InlineData("/notdir/../in", "Not a directory")]
    public async Task InvalidInputTraversalIsRejectedBeforeReading(string input, string error)
    {
        var host = new MockFileSystem();
        host.AddFile("/in", "data");
        host.AddFile("/notdir", "file");

        Assert.Equal(1, await Tool(input).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(error, host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("/dir/../out", false)]
    [InlineData("/dir/../out", true)]
    [InlineData("/../out", false)]
    [InlineData("/../out", true)]
    public async Task StdinOutputTraversalDoesNotRequireDirectoryIdentity(string output, bool explicitStdin)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dir");
        host.AddFile("/out", "original");
        host.SetStandardInput("data");
        var tool = explicitStdin ? Tool("-o", output, "-") : Tool("-o", output);

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("data", host.ReadFile("/out"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ExistingDirectoriesCanBeTraversedBeforeDotDot()
    {
        var host = new BasicShellHost(TreeSource.Source(TreeSource.Directory("dir"), TreeSource.File("in", "data")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        Assert.Equal(0, await Tool("-o/dir/../out", "/dir/../in").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("data", await host.ReadFileAsync(
            new FilePathLookup(new ShellPath("/out"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Empty(host.StandardError.TextContent);
    }

    [Fact]
    public async Task NullDeviceRemainsAvailableWithoutDirectoryEntries()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("data");

        Assert.Equal(0, await Tool("-o/dev/null").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, await Tool("/dev/null").ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task RegisteredCommandSupportsPipelinesAndExplicitOutput()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "printf 'café\\r\\n' | /usr/bin/iconv -tUTF-16 -o/out; iconv -fUTF-16 /out",
            EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("café\r\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    private static IShellTool Tool(params string[] arguments) => Assert.IsAssignableFrom<IShellTool>(Iconv.TryParse(
        new CommandInvocation("iconv", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [],
            stdIn: null, stdOut: null, stdErr: null)));
}
