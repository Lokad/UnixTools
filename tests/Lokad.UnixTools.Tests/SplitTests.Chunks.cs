using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class SplitTests
{
    [Theory]
    [InlineData("-l2", "creating file 'xaa'\ncreating file 'xab'\n")]
    [InlineData("-nr/2", "creating file 'xaa'\ncreating file 'xab'\n")]
    [InlineData("-nr/4", "creating file 'xaa'\ncreating file 'xab'\ncreating file 'xac'\ncreating file 'xad'\n")]
    [InlineData("-nr/2/2", "b\n")]
    public async Task Verbose_AnnouncesEachAttemptOnceAndLeavesSelectionAlone(string mode, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a\nb\nc\n");
        var tool = CreateSplit("--verbose", mode, "--verbose");
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-l1", false)]
    [InlineData("-nr/2", false)]
    [InlineData("-nr/2", true)]
    public async Task Verbose_StopsBeforeNextOpenWhenProgressEnds(string mode, bool error)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        var announcements = 0;
        host.BeforeAppend = (descriptor, _) =>
        {
            if (descriptor == FileDescriptor.StdOut && ++announcements == 2)
                host.EnqueueAppendResult(error ? DescriptorWriteResult.Failure(new OperationError("progress failed\n"))
                    : DescriptorWriteResult.Closed);
        };
        host.EnqueueByteReadResult("a\nb\nc"u8.ToArray(), ByteReadResult.Success(5, true));

        Assert.Equal(error ? 1 : 0, await CreateSplit(mode, "--verbose").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(2, announcements);
        Assert.Single(host.WritableOpenRequests);
        Assert.Equal("a\n", files.ReadFile("/xaa"));
        Assert.False(files.FileExists("/xab"));
        Assert.Equal(error ? "split: progress failed\n" : "", files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Fact]
    public async Task Verbose_FailedOpenKeepsEarlierFileAndReportsOnlyAttemptedNames()
    {
        var host = new MockFileSystem();
        host.AddDirectory("/xab");
        host.SetStandardInput("a\nb\nc\n");

        Assert.Equal(1, await CreateSplit("-l1", "--verbose").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("creating file 'xaa'\ncreating file 'xab'\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("xab", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("a\n", host.ReadFile("/xaa"));
        Assert.False(host.FileExists("/xac"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Unbuffered_RoundRobinDeliversBeforeReadingMore()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files, RecordAppends = true };
        host.EnqueueByteReadResult("a\n"u8.ToArray(), ByteReadResult.Success(2, false));
        host.EnqueueByteReadResult("b\n"u8.ToArray(), ByteReadResult.Success(2, true));
        var reads = 0;
        host.BeforeReadBytes = () =>
        {
            if (++reads == 2)
                Assert.Equal("a\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        };

        Assert.Equal(0, await CreateSplit("-unr/2", "--unbuffered").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(2, reads);
        Assert.Equal("b\n", files.ReadFile("/xab"));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab,c", "ab,c")]
    [InlineData("ab,cd", "ab,", "cd")]
    [InlineData("a,b,cd", "a,b,", "cd")]
    [InlineData("abcdefg,h", "abcde", "fg,h")]
    [InlineData("a,12345,6", "a,", "12345", ",6")]
    [InlineData("a,bcde,", "a,", "bcde,")]
    [InlineData("a,\0bb", "a,", "\0bb")]
    [InlineData("a,b,cde,gh,,i", "a,b,", "cde,", "gh,,", "i")]
    public async Task LineBytes_PrefersCompleteRecordsAcrossReadBoundaries(string input, params string[] expected)
    {
        var bytes = Utf8Text.Encode(input);
        for (var stride = 1; stride <= Math.Max(1, bytes.Length); stride++)
        {
            var files = new MockFileSystem();
            var host = new TestOperationVisitor([]) { FileHost = files };
            for (var offset = 0; offset < bytes.Length; offset += stride)
            {
                var chunk = bytes.Slice(offset, Math.Min(bytes.Length - offset, stride));
                host.EnqueueByteReadResult(chunk, ByteReadResult.Success(chunk.Length, reachedEoF: false));
            }
            host.EnqueueByteReadResult(default, ByteReadResult.EndOfFile);

            Assert.Equal(0, await CreateSplit("--line-bytes=5", "-t,").ExecuteAsync(host, CancellationToken.None));
            for (var index = 0; index < expected.Length; index++)
                Assert.Equal(expected[index], files.ReadFile($"/xa{(char)('a' + index)}"));
            Assert.False(files.FileExists($"/xa{(char)('a' + expected.Length)}"));
            Assert.Equal(0, files.OpenFileCount);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LineBytes_ChargesPendingBytesAndReportsPartialReadFailure(bool exhaust)
    {
        var files = new MockFileSystem();
        var budget = new MemoryGovernor(exhaust ? 65536 : 131072);
        var host = new TestOperationVisitor([]) { FileHost = files, MemoryBudget = budget };
        host.EnqueueByteReadResult("a,12"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: false));
        host.EnqueueByteReadResult("34"u8.ToArray(), ByteReadResult.Failure(2, new OperationError("read error\n"), false));

        Assert.Equal(1, await CreateSplit("-C5", "-t,").ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(exhaust ? "budget" : "read error", files.GetOutput(FileDescriptor.StdErr));
        if (!exhaust)
        {
            Assert.Equal("a,", files.ReadFile("/xaa"));
            Assert.Equal("1234", files.ReadFile("/xab"));
        }
        Assert.Equal(0, files.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("r/2", "a\nb\nc\n\nd", "a\nc\nd", "b\n\n")]
    [InlineData("r/3", "a\nb\nc\n\nd", "a\n\n", "b\nd", "c\n")]
    [InlineData("r/4", "a\nb", "a\n", "b", "", "")]
    [InlineData("r/2", "", "", "")]
    [InlineData("5", "ab\ncd\nxy", "ab", "\nc", "d\n", "x", "y")]
    [InlineData("l/5", "ab\ncd\nxy", "ab\n", "cd\n", "", "xy", "")]
    [InlineData("l/4", "abcd\n\n3\n", "abcd\n", "", "\n", "3\n")]
    [InlineData("l/3", "a\nb\nc\n", "a\n", "b\n", "c\n")]
    [InlineData("4", "ab", "a", "b", "", "")]
    [InlineData("l/3", "ab", "ab", "", "")]
    [InlineData("3", "", "", "", "")]
    public async Task Number_PartitionsAndSelectedOutputAgreeWithLinux(string number, string input, params string[] expected)
    {
        foreach (var knownLength in new[] { true, false })
        {
            var host = new MockFileSystem { PreparedReadSizeKnown = knownLength };
            host.AddFile("/input", input);
            Assert.Equal(0, await CreateSplit("--number", number, "input").ExecuteAsync(host, CancellationToken.None));
            Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
            for (var index = 0; index < expected.Length; index++)
            {
                Assert.Equal(expected[index], host.ReadFile($"/xa{(char)('a' + index)}"));

                var source = new MockFileSystem();
                if (knownLength)
                    source.AddFile("/input", input);
                else
                    source.SetStandardInput(input);
                var selection = number.Insert(number.LastIndexOf('/') + 1, $"{index + 1}/");
                var tool = CreateSplit("-n" + selection, knownLength ? "input" : "-", "unused");
                Assert.Equal(0, await tool.ExecuteAsync(source, CancellationToken.None));
                Assert.Equal(expected[index], source.GetOutput(FileDescriptor.StdOut));
                Assert.False(source.FileExists("/unusedaa"));
                Assert.Equal(0, source.OpenFileCount);
            }
            Assert.False(host.FileExists($"/xa{(char)('a' + expected.Length)}"));
            Assert.Equal(0, host.OpenFileCount);
        }
    }

    [Theory]
    [InlineData("-enr/5")]
    [InlineData("-enl/5")]
    [InlineData("-enl/2147483647")]
    public async Task Number_SkipsEmptyPartitionsWithoutGaps(string option)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([0xff, 0, 0x80, 0, 0x21]);
        var width = option.Length > 10 ? 7 : 2;
        var prefix = "/x" + new string('a', width - 1);
        Assert.Equal(0, await CreateSplit("--elide-empty-files", option, "-t", "\\0").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 0xff, 0 }, host.ReadFileBytes(prefix + "a"));
        Assert.Equal(new byte[] { 0x80, 0 }, host.ReadFileBytes(prefix + "b"));
        Assert.Equal("!", host.ReadFile(prefix + "c"));
        Assert.False(host.FileExists(prefix + "d"));
    }

    [Fact]
    public async Task Number_UsesFixedWidthAndProtectsInputEvenFromAnEmptyPartition()
    {
        var host = new MockFileSystem();
        host.AddFile("/x002", "xy");
        Assert.Equal(1, await CreateSplit("-dn101", "x002").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("x", host.ReadFile("/x000"));
        Assert.Equal("y", host.ReadFile("/x001"));
        Assert.Equal("xy", host.ReadFile("/x002"));
        Assert.Contains("would overwrite input", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Number_OnlyReplaysWhenLengthIsUnknown(bool known)
    {
        var budget = new MemoryGovernor(65536);
        var host = new MockFileSystem { PreparedReadSizeKnown = known, MemoryBudget = budget };
        var bytes = Enumerable.Repeat((byte)0x80, 200000).Append((byte)'\n').ToArray();
        host.AddFile("/input", bytes);
        Assert.Equal(known ? 0 : 1, await CreateSplit("-nl/3", "input").ExecuteAsync(host, CancellationToken.None));
        if (known)
        {
            Assert.Equal(bytes, host.ReadFileBytes("/xaa"));
            Assert.Empty(host.ReadFileBytes("/xab"));
            Assert.Empty(host.ReadFileBytes("/xac"));
        }
        else
        {
            Assert.Contains("budget", host.GetOutput(FileDescriptor.StdErr));
            Assert.False(host.FileExists("/xaa"));
        }
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task Rounds_StreamSelectedRecordsAndStopImmediatelyOnOutputClosure()
    {
        var budget = new MemoryGovernor(65536);
        var host = new TestOperationVisitor([]) { RecordAppends = true, MemoryBudget = budget };
        host.EnqueueByteReadResult("abc\ndef"u8.ToArray(), ByteReadResult.Success(7, false));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);

        Assert.Equal(0, await CreateSplit("-nr/2/9999").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("def"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Empty(host.WritableOpenRequests);
        Assert.Empty(host.ClosedDescriptors);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Rounds_CloseEveryOutputPreservingEarlierFailures(bool cancel, bool writeError)
    {
        using var cts = new CancellationTokenSource();
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("a\nb\n"u8.ToArray(), ByteReadResult.Success(4, true));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(writeError ? DescriptorWriteResult.Failure(new OperationError("write failed\n")) : DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorResult(new OperationError("close failed\n"));
        host.EnqueueCloseDescriptorException(new IOException("secondary close failure"));

        var tool = CreateSplit("-nr/2");
        if (cancel)
        {
            host.BeforeAppend = (descriptor, _) =>
            {
                if (descriptor == new FileDescriptor(4))
                    cts.Cancel();
            };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cts.Token));
        }
        else
        {
            Assert.Equal(1, await tool.ExecuteAsync(host, cts.Token));
            Assert.Equal(writeError ? "split: xab: write failed\n"u8.ToArray() : "split: xaa: close failed\n"u8.ToArray(),
                host.Appends[^1].Content);
        }
        Assert.Equal([new FileDescriptor(3), new FileDescriptor(4)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Rounds_KeepLongRecordsTogetherAndSkipPaddingAfterReadFailure()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        var firstPart = new string('x', 65536);
        host.EnqueueByteReadResult(Utf8Text.Encode(firstPart), ByteReadResult.Success(65536, false));
        host.EnqueueByteReadResult("z,b"u8.ToArray(), ByteReadResult.Failure(3, new OperationError("read error\n"), false));
        Assert.Equal(1, await CreateSplit("-nr/3", "-t,").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(firstPart + "z,", files.ReadFile("/xaa"));
        Assert.Equal("b", files.ReadFile("/xab"));
        Assert.False(files.FileExists("/xac"));
        Assert.Equal("split: read error\n", files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Fact]
    public async Task Number_RequiresSuccessfulMeasurementBeforeCreatingFiles()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("abc"u8.ToArray(), ByteReadResult.Failure(3, new OperationError("read error\n"), false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(1, await CreateSplit("-n2").ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.WritableOpenRequests);
        Assert.Equal("split: read error\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Number_StopsOnTerminalStandardOutput(bool fails)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("abc"u8.ToArray(), ByteReadResult.Success(3, true));
        host.EnqueueAppendResult(fails ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        if (fails)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(fails ? 1 : 0, await CreateSplit("-n1/2").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("ab"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(fails ? 2 : 1, host.Appends.Count);
        Assert.Empty(host.WritableOpenRequests);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("-nr/3/2")]
    [InlineData("-nr/")]
    [InlineData("-n0")]
    [InlineData("-n-2")]
    [InlineData("-n0/2")]
    [InlineData("-n3/2")]
    [InlineData("-nl/2/0")]
    [InlineData("-nx/2")]
    [InlineData("-n1/2/3")]
    [InlineData("-n3", "-b4")]
    [InlineData("-n3", "--number=3")]
    [InlineData("-n2", "-C5")]
    [InlineData("-n11", "-da1")]
    [InlineData("-n1/27", "-a1")]
    [InlineData("-C0")]
    [InlineData("-Cbogus")]
    [InlineData("-C3", "-b4")]
    [InlineData("-l3", "-C4")]
    [InlineData("-C3", "--line-bytes=3")]
    public void RejectsInvalidOrConflictingChunkLimits(params string[] args) =>
        Assert.IsType<Error>(Split.TryParse(BuildInvocation("split", args)));
}
