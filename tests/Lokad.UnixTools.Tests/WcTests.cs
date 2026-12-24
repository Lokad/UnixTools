using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class WcTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wc_ByteCountUsesOpenedContentAfterPathChanges(bool delete)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "abc");
        host.AfterReadOpen = async path =>
        {
            if (delete)
                Assert.Null(await host.DeleteFileAsync(new FileEntryPath(path), CancellationToken.None));
            else
                host.AddFile(path.Path, "replacement");
        };
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-c", "/input")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("3 /input\n", host.GetOutput(FileDescriptor.StdOut));
        var info = await host.GetPathInfoAsync(new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow), FilePathInfoRequest.MetadataWithExactSize, CancellationToken.None);
        Assert.Equal(delete ? FilePathKind.Missing : FilePathKind.File, info.Kind);
        if (!delete)
            Assert.Equal(11, info.Metadata.Size);
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Wc_ByteCountStreamsFilesWithUnknownReadSize()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueFileOpenResult(FileOpenResult.Opened(3, readSize: null));
        host.EnqueueByteReadResult("abc"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: true));
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-c", "/input")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("3 /input\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Wc_ByteCountsUseMetadataAndPreserveTotals()
    {
        var host = new MockFileSystem();
        host.AddFile("/first", new byte[] { 0, 0xFF, 0xC3, 0xA9 });
        host.AddFile("/empty", Array.Empty<byte>());
        host.AddFile("/last", "x\n");
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-c", "/first", "/empty", "/last")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("4 /first\n0 /empty\n2 /last\n6 total\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Wc_ByteCountPreservesOpenFailuresAndContinues()
    {
        var host = new MockFileSystem();
        host.AddDirectory("/directory");
        host.AddFile("/denied", "secret");
        host.AddReadOpenError("/denied", "Permission denied\n");
        host.AddFile("/good", "abc");
        var tool = Assert.IsType<Wc>(Wc.TryParse(
            BuildInvocation("wc", "-c", "/missing", "/directory", "/denied", "/good")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("      0 /directory\n      3 /good\n      3 total\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("wc: /missing: No such file or directory\n"
            + "wc: /directory: Is a directory\n"
            + "wc: /denied: Permission denied\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Wc_ByteCountStreamsStandardInput()
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([0, 0xFF, 0xC3, 0xA9]);
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-c")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("4\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.True(host.ReadCallCount > 0);
    }

    [Theory]
    [InlineData("-l", "1 5 /input\n")]
    [InlineData("-w", "2 5 /input\n")]
    [InlineData("-m", "4 5 /input\n")]
    public async Task Wc_MixedByteCountsStillReadContent(string option, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "é x\n");
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-c", option, "/input")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.True(host.ReadCallCount > 0);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Wc_DefaultCounts()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "one two\nthree\n");

        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal(" 2  3 14 /file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Wc_CountsLinesOnly()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb\n");

        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-l", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("2 /file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Wc_CountsLfTerminatorsRatherThanLogicalChunks()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb");

        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-l", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("1 /file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Wc_CountsChars()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "ab\n");

        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-m", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("3 /file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(5, false)]
    [InlineData(5, true)]
    public async Task Wc_PreservesCountsAcrossByteReads(int chunkSize, bool finalDataHasEof)
    {
        // Include split UTF-8, a supplementary character, and invalid/incomplete trailing bytes.
        byte[] input = [.. "ab é界😀\tcd\r\nz"u8, 0xFF, 0xE2, 0x82];
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        for (var offset = 0; offset < input.Length; offset += chunkSize)
        {
            var chunk = input.AsMemory(offset, Math.Min(chunkSize, input.Length - offset));
            host.EnqueueByteReadResult(chunk,
                ByteReadResult.Success(chunk.Length, finalDataHasEof && offset + chunk.Length == input.Length));
        }
        if (!finalDataHasEof)
            host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-l", "-w", "-c", "-m", "-L")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        var output = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
        Assert.Equal("      1       4      12      21      18\n"u8.ToArray(), output.Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task Wc_ResetsWordAndDecoderStateBetweenFiles()
    {
        var host = new MockFileSystem();
        host.AddFile("/first", new byte[] { 0xE2 });
        host.AddFile("/empty", Array.Empty<byte>());
        host.AddFile("/last", new byte[] { 0x82, 0xAC, (byte)'x' });
        var tool = Assert.IsType<Wc>(Wc.TryParse(
            BuildInvocation("wc", "-l", "-w", "-c", "-m", "/first", "/empty", "/last")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("0 1 0 1 /first\n0 0 0 0 /empty\n0 1 1 3 /last\n0 2 1 4 total\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Wc_BoundsReadsAndPreservesWordsAcrossBuffers()
    {
        var host = new MockFileSystem();
        host.AddFile("/input", new string('x', 200_000));
        host.BeforeReadBuffer = buffer => Assert.InRange(buffer, 1, 64 * 1024);
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "/input")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("     0      1 200000 /input\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.True(host.ReadCallCount > 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wc_PreservesReadFailuresAndDescriptorOwnership(bool fromFile)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        if (fromFile)
        {
            host.EnqueueOpenFileDescriptor(3);
            host.EnqueueCloseDescriptor();
        }
        host.EnqueueByteReadResult("a"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueByteReadResult("b"u8.ToArray(),
            ByteReadResult.Failure(1, OperationError.BadFileDescriptor, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", fromFile ? ["/input"] : [])));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Utf8Text.Encode(fromFile ? "      0       1       2 /input\n" : "      0       1       2\n"), host.Appends[0].Content);
        Assert.Equal(Utf8Text.Encode(fromFile ? "wc: /input: Bad file descriptor\n" : "wc: Bad file descriptor\n"), host.Appends[1].Content);
        Assert.Equal(fromFile ? [new FileDescriptor(3)] : [], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Wc_PreservesCancellationAndClosesOwnedInput()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new TestOperationVisitor([]) { BeforeReadBytes = cancellation.Cancel };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "/input")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("a\u2007b\u202fc\u2060d\u0085e\u00a0f", "0 5 11 19 9\n")]
    [InlineData("\t界e\u0301\fhello\vv\rABCDEFGHIJ", "0 4 23 26 11\n")]
    [InlineData("a\vb\f\t\rc", "0 3 7 7 8\n")]
    [InlineData("😀", "0 1 1 4 2\n")]
    public async Task Wc_DistinguishesWordBoundariesScalarsAndDisplayColumns(string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "--total=only", "-lwmcLL", "--max-line-length")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("--total=always", " 5  4 /first\n 6  1 /last\n11  4 total\n")]
    [InlineData("--total=only", "11 4\n")]
    [InlineData("--total=never", " 5  4 /first\n 6  1 /last\n")]
    [InlineData("--total=auto", " 5  4 /first\n 6  1 /last\n11  4 total\n")]
    public async Task Wc_UsesCombinedSizeAndLastTotalMode(string mode, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "word\n");
        host.AddFile("/last", "x\ny\nz\n");
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-cL", "--total=never", mode, "/first", "/last")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Wc_RejectsAnInvalidEarlierTotalMode()
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Wc.TryParse(BuildInvocation("wc", "--total=bad", "--total=only")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("bad", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Fact]
    public async Task Wc_TotalOnlyPreservesOpenErrorsAndSuccessfulSizes()
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "abc");
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-c", "--total=only", "/missing", "/input")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("3\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("wc: /missing: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("--total=auto", "")]
    [InlineData("--total=only", "0\n")]
    [InlineData("--total=always", "0 total\n")]
    public async Task Wc_EmptyListDoesNotConsumeStdin(string mode, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/list", "");
        host.SetStandardInput("keep");
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "--files0-from=list", "-c", mode)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
        var bytes = new byte[4];
        Assert.Equal(4, (await host.ReadBytesAsync(FileDescriptor.StdIn, bytes, CancellationToken.None)).BytesRead);
        Assert.Equal("keep"u8.ToArray(), bytes);
    }

    [Theory]
    [InlineData("--total=always", "missing", "")]
    [InlineData("--total=only", "missing", "")]
    [InlineData("--total=always", "directory", "0 total\n")]
    [InlineData("--total=only", "list", "3\n")]
    public async Task Wc_TotalRequiresOpeningTheEffectiveList(string mode, string source, string expected)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/directory");
        host.AddFile("/list", "missing\0input\0");
        host.AddFile("/input", "abc");
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-c", "--files0-from=list",
            mode, "--files0-from=" + source)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Wc_NamedListUsesLastSourceAndPreservesStdinAsData()
    {
        var host = new MockFileSystem();
        host.AddFile("/list", "x y\0-\0-flag");
        host.AddFile("/x y", "abc");
        host.AddFile("/-flag", "abcd");
        host.SetStandardInput("stdin");
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "-c", "--files0-from=missing", "--files0-from", "list")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("      3 x y\n      5 -\n      4 -flag\n     12 total\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Wc_StdinListDiagnosesInvalidNamesAndCountsLaterEntries()
    {
        var host = new MockFileSystem();
        host.AddFile("/-", "ab");
        host.AddFile("/last", "123456789");
        host.SetStandardInputBytes([.. "./-\0\0-\0a\nb\0"u8, 0xff, 0, .. "last\0"u8]);
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "--files0-from=-", "-c")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("2 ./-\n9 last\n11 total\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("wc: -:2: invalid zero-length file name\n"
            + "wc: when reading file names from standard input, no file name of '-' allowed\n"
            + "wc: -:4: invalid path in file list\nwc: -:5: invalid UTF-8 in file name\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Wc_ListReadFailureCannotTurnAPartialNameIntoAnOperand()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("name"u8.ToArray(), ByteReadResult.Failure(4, OperationError.BadFileDescriptor, true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Wc>(Wc.TryParse(BuildInvocation("wc", "--files0-from=-")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("wc: -: Bad file descriptor\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task Wc_FileOperandsConflictWithListBeforeReading()
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Wc.TryParse(BuildInvocation("wc", "file", "--files0-from=-")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("--files0-from", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }
}
