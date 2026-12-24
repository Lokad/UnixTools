using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class FileInspectionTests
{
    [Theory]
    [InlineData("-b", 0, "cannot open")]
    [InlineData("-Eb", 1, "ERROR: cannot stat")]
    public async Task EmptyOperandIsReportedInOrderOnStandardOutput(string flags, int status, string message)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "text\n");
        var tool = ParseFile([flags, "--", "", "a", ""], FileDescriptor.StdErr);
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        var missing = message + " `' (No such file or directory)\n";
        Assert.Equal(missing + "ASCII text\n" + missing, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(1, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-ib", "text/plain; charset=us-ascii")]
    [InlineData("-bii", "text/plain; charset=us-ascii")]
    [InlineData("-b --mime --mime", "text/plain; charset=us-ascii")]
    [InlineData("-b --mime-type", "text/plain")]
    [InlineData("-b --mime-encoding", "us-ascii")]
    [InlineData("-b --mime-encoding --mime-type", "text/plain; charset=us-ascii")]
    [InlineData("-b --mime-type --mime-encoding", "text/plain; charset=us-ascii")]
    [InlineData("-b --mime-type --mime-encoding --mime-type", "text/plain; charset=us-ascii")]
    public async Task MimeComponentsAccumulateInEitherOrderWithOneRead(string flags, string description)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "text\n");
        var tool = ParseFile([.. flags.Split(' '), "a"], FileDescriptor.StdErr);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(description + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(1, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("a", "", "inode/x-empty; charset=binary")]
    [InlineData("a", "x", "application/octet-stream; charset=binary")]
    [InlineData("a", "é\n", "text/plain; charset=utf-8")]
    [InlineData("a", "\ufeffabc", "text/plain; charset=utf-8")]
    [InlineData("a", "abc\0xyz", "application/octet-stream; charset=binary")]
    [InlineData("a", "{\"x\":5}\n", "application/json; charset=us-ascii")]
    [InlineData("a", "[1,2]\n{}\n", "application/x-ndjson; charset=us-ascii")]
    [InlineData("a.json", "{} junk\n", "text/plain; charset=us-ascii")]
    [InlineData("a.json", "{\"nested\":[}\n", "text/plain; charset=us-ascii")]
    [InlineData("a.json", "hello\n", "text/plain; charset=us-ascii")]
    [InlineData("a.json", "42\n", "text/plain; charset=us-ascii")]
    [InlineData("a.xml", "hello\n", "text/plain; charset=us-ascii")]
    [InlineData("a", "<?xml version=\"1.0\"?><r/>\n", "text/xml; charset=us-ascii")]
    [InlineData("a.csv", "hello\n", "text/plain; charset=us-ascii")]
    [InlineData("a.csv", "a,b\n1,2,3\n", "text/plain; charset=us-ascii")]
    [InlineData("a", "a,b\n1,\"2,3\"\n", "text/csv; charset=us-ascii")]
    [InlineData("a.csv", "x,y\n1,2\n", "text/csv; charset=us-ascii")]
    [InlineData("a.json", "{\"key\":\"é\"}\n", "application/json; charset=utf-8")]
    [InlineData("a.pdf", "%PDF-1.6\n", "application/pdf; charset=us-ascii")]
    [InlineData("a.xlsx", "PK\u0003\u0004\0\0", "application/zip; charset=binary")]
    public async Task MimeTypeAndCharsetComeFromTheSameSample(string name, string content, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/" + name, content);
        Assert.Equal(0, await ParseFile(["-bi", name], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-flist --mime-type -flist --mime-encoding", "ASCII text\nASCII text\nASCII text\n", 0)]
    [InlineData("--mime-type -flist --mime-encoding -flist", "text/plain\ntext/plain\ntext/plain\n", 0)]
    [InlineData("--mime-encoding -flist -i -flist", "us-ascii\nus-ascii\nus-ascii\n", 0)]
    [InlineData("-i -flist -flist", "text/plain; charset=us-ascii\ntext/plain; charset=us-ascii\ntext/plain; charset=us-ascii\n", 0)]
    [InlineData("-fempty -i -flist", "ASCII text\nASCII text\n", 0)]
    [InlineData("-fmissing -i -flist", "ASCII text\n", 1)]
    public async Task FirstFileListFixesMimeSelectionForLaterInputs(string flags, string expected, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "text\n");
        host.AddFile("/list", "a\n");
        host.AddFile("/empty", "");
        var tool = ParseFile(["-b", .. flags.Split(' '), "a"], FileDescriptor.StdErr);
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status != 0, host.GetOutputBytes(FileDescriptor.StdErr).Length > 0);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-b", "JSON text data")]
    [InlineData("-ib", "application/json; charset=us-ascii")]
    public async Task JsonOnStdinUsesTheSameSampleForDescriptionAndMime(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("{\"x\":5}\n");
        Assert.Equal(0, await ParseFile([flags, "-"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(8192, "application/json")]
    [InlineData(8193, "text/plain")]
    public async Task JsonRequiresCompleteBoundedInput(int length, string mediaType)
    {
        var host = new MockFileSystem();
        host.AddFile("/a.json", "{}" + new string(' ', length - 2));
        Assert.Equal(0, await ParseFile(["-b", "--mime-type", "a.json"], FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(mediaType + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task PngNeedsAnInitialHeaderChunk()
    {
        var host = new MockFileSystem();
        byte[] signature = [0x89, .."PNG\r\n\x1a\n"u8];
        host.AddFile("/sig", signature);
        host.AddFile("/wrong", (byte[])[..signature, .."\0\0\0\rNOPE"u8]);
        host.AddFile("/png", (byte[])[..signature, .."\0\0\0\rIHDR"u8]);
        Assert.Equal(0, await ParseFile(["-ib", "sig", "wrong", "png"], FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("text/plain; charset=unknown-8bit\napplication/octet-stream; charset=binary\nimage/png; charset=binary\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task MimeSignaturesTakePriorityOverFileNameHints()
    {
        var host = new MockFileSystem();
        host.AddFile("/a.csv", new byte[] { 0x1f, 0x8b, 8, 0 });
        host.AddFile("/b", new byte[] { 0xff, 0xfe, 65, 0 });
        var tar = new byte[512];
        "ustar\0"u8.CopyTo(tar.AsSpan(257));
        host.AddFile("/c", tar);
        var tool = ParseFile(["-bi", "a.csv", "b", "c"], FileDescriptor.StdErr);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("application/gzip; charset=binary\ntext/plain; charset=utf-16le\napplication/x-tar; charset=binary\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task GeneratedHelpRemainsAvailableAlongsideTheCommandOption()
    {
        var metadata = FileInspectionArgs.Help();
        Assert.Contains(metadata.Options, option => option.Label.Contains("--no-dereference", StringComparison.Ordinal));
        var host = new MockFileSystem();
        var tool = FileInspection.TryParse(BuildInvocation("file", "--help"));
        Assert.NotNull(tool);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("--no-dereference", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.ResolutionBatches);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_ListReadErrorPreservesCompleteNamesAndStopsBeforeLaterLists(bool stdin)
    {
        var files = new MockFileSystem();
        files.AddDirectory("/ok");
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = files };
        if (!stdin)
        {
            host.EnqueueOpenFileDescriptor(3);
            host.EnqueueCloseDescriptor();
        }
        host.EnqueueByteReadResult("ok\nbad"u8.ToArray(),
            ByteReadResult.Failure(6, new OperationError("read failed\n"), true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var source = stdin ? "-" : "names";
        var tool = ParseFile(["-f", source, "-f", "later", "unread"], FileDescriptor.StdErr);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("ok: directory\n", Utf8Text.Decode(host.Appends[0].Content));
        Assert.Equal($"file: {source}: read failed\n", Utf8Text.Decode(host.Appends[1].Content));
        Assert.Equal<FileDescriptor>(stdin ? [] : [new(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task File_ListMemoryRefusalClosesOwnedDescriptorAndReleasesReservations()
    {
        var budget = new Hosting.Memory.MemoryGovernor(128 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/list", new string('x', 8192) + "\n");
        var tool = ParseFile(["-f", "list", "later"], FileDescriptor.StdErr);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("-f missing -f good a", "b: ASCII text\n")]
    [InlineData("-f missing -f good -f good", "b: ASCII text\nb: ASCII text\n")]
    [InlineData("-f good -f missing -b -f good a", "b: ASCII text\nASCII text\n")]
    [InlineData("-f missing -b -f good a", "ASCII text\n")]
    public async Task File_OpenFailureAllowsLaterListsWithTheirOwnFormat(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/good", "b\n");
        host.AddFile("/b", "B\n");
        host.AddFile("/a", "A\n");
        var tool = ParseFile(flags.Split(' '), FileDescriptor.StdErr);
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("file: Cannot open `missing' (No such file or directory)\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task File_MergedDiagnosticsStayInListOrder()
    {
        var host = new MockFileSystem();
        host.AddFile("/good", "b\n");
        host.AddFile("/b", "B\n");
        var tool = ParseFile(["-f", "missing", "-f", "good", "-f", "absent", "a"], FileDescriptor.StdOut);
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("file: Cannot open `missing' (No such file or directory)\nb: ASCII text\n" +
            "file: Cannot open `absent' (No such file or directory)\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task File_ListCloseFailureIsTerminalAfterCompletedNames()
    {
        var files = new MockFileSystem();
        files.AddDirectory("/ok");
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = files };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("ok\n"u8.ToArray(), ByteReadResult.Success(3, true));
        host.EnqueueCloseDescriptorResult(new OperationError("close failed\n"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = ParseFile(["-f", "names", "-f", "later", "unread"], FileDescriptor.StdErr);
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("ok: directory\n", Utf8Text.Decode(host.Appends[0].Content));
        Assert.Equal("file: names: close failed\n", Utf8Text.Decode(host.Appends[1].Content));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task File_ListDiagnosticFailureStopsBeforeLaterOpens()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueFileOpenResult(FileOpenResult.Failed(new OperationError("open failed\n")));
        host.EnqueueAppendResult(DescriptorWriteResult.WriteFailure);
        var tool = ParseFile(["-f", "bad", "-f", "later", "unread"], FileDescriptor.StdErr);
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Single(host.Appends);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task File_MissingListStopsBeforePositionalInputs()
    {
        var host = new MockFileSystem();
        host.AddFile("/list", "a\n\n");
        host.AddFile("/a", "abc\n");
        var tool = ParseFile(["-N", "-f", "list", "-f", "missing", "a"], FileDescriptor.StdErr);
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a: ASCII text\n: cannot open `' (No such file or directory)\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("file: Cannot open `missing' (No such file or directory)\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-b", 0, "cannot open `a/no' (Not a directory)\n")]
    [InlineData("-bE", 1, "ERROR: cannot stat `a/no' (Not a directory)\n")]
    public async Task File_NonDirectoryAncestorIsDescribedOnStandardOutput(string option, int status, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "abc\n");
        var tool = ParseFile([option, "a/no", "a"], FileDescriptor.StdErr);
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "ASCII text\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task AssignmentsAndUndecodableOperandsFailBeforeLookup(bool assignment, int status)
    {
        var host = new MockFileSystem();
        var value = assignment ? ShellValue.FromText("--brief=0") : ShellValue.FromBytes(new byte[] { 0xff });
        var invocation = new CommandInvocation("file", [value], ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Error>(FileInspection.TryParse(invocation));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.StartsWith(assignment ? "file: " : "shell: ", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task StdinBorrowsTheDescriptorAndNeverResolvesADash()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("abc"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(0, await ParseFile(["-"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.ResolutionBatches);
        Assert.Empty(host.ClosedDescriptors);
        Assert.Equal("/dev/stdin: ASCII text\n"u8.ToArray(), Assert.Single(host.Appends).Content);
    }

    [Theory]
    [InlineData("-hL", FileLinkFollowing.Follow, FilePathKind.Directory, "directory")]
    [InlineData("-Lh", FileLinkFollowing.NoFollow, FilePathKind.SymbolicLink, "symbolic link")]
    [InlineData("--no-dereference", FileLinkFollowing.NoFollow, FilePathKind.SymbolicLink, "symbolic link")]
    public async Task LastLinkModeControlsTheCapturedLookup(
        string option, FileLinkFollowing policy, FilePathKind kind, string description)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(kind));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var command = ParseFile(["-b", option, "dir/../link"], FileDescriptor.StdErr);
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        var lookup = Assert.Single(Assert.Single(host.ResolutionBatches));
        Assert.Equal("/dir/../link", lookup.Path);
        Assert.Equal(policy, lookup.LinkFollowing);
        Assert.Equal(Utf8Text.EncodeLine(description).ToArray(), Assert.Single(host.Appends).Content);
    }

    [Theory]
    [InlineData("Permission denied\n")]
    [InlineData("Permission denied\r\n")]
    [InlineData("Permission denied\n\n")]
    public async Task File_PreservesHostOpenDiagnostic(string message)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "x");
        host.AddReadOpenError("/input", message);
        var tool = Assert.IsType<FileInspection>(FileInspection.TryParse(
            new CommandInvocation("file", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("file: /input: " + message, host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_ReturnsFailureAfterContentReadError(bool reachedEof)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueFileOpenResult(FileOpenResult.Opened(new FileDescriptor(3), readSize: 1));
        host.EnqueueByteReadResult(
            ReadOnlyMemory<byte>.Empty,
            ByteReadResult.Failure(0, error: new OperationError("provider detail\r \n\n"), reachedEof));
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<FileInspection>(FileInspection.TryParse(
            new CommandInvocation("file", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
        Assert.Equal("file: /input: provider detail\r \n\n"u8.ToArray(), Assert.Single(host.Appends).Content);
    }

    [Fact]
    public async Task File_PropagatesDescriptorCloseFailure()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueFileOpenResult(FileOpenResult.Opened(new FileDescriptor(3), readSize: 1));
        host.EnqueueByteReadResult(
            "x"u8.ToArray(),
            ByteReadResult.Success("x"u8.Length, reachedEoF: true));
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<FileInspection>(FileInspection.TryParse(
            new CommandInvocation("file", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var failure = await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("close failed", failure.Message);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task File_ReturnsFailureAfterOutputWriteError()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        var tool = Assert.IsType<FileInspection>(FileInspection.TryParse(
            new CommandInvocation("file", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task File_StopsAfterOutputWriteFailure()
    {
        var longDirectory = "/" + new string('a', 70_000);
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        var tool = Assert.IsType<FileInspection>(FileInspection.TryParse(
            new CommandInvocation("file", [ShellValue.FromText(longDirectory), ShellValue.FromText("/unread")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task File_PreservesReadExceptionWhenCloseThrows()
    {
        var readException = new InvalidOperationException("primary read failure");
        var host = new TestOperationVisitor([])
        {
            BeforeReadBytes = () => throw readException
        };
        host.EnqueueCloseDescriptorTask(Task.FromException(
            new InvalidOperationException("secondary close failure")));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueFileOpenResult(FileOpenResult.Opened(new FileDescriptor(3), readSize: 1));
        var tool = Assert.IsType<FileInspection>(FileInspection.TryParse(
            new CommandInvocation("file", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Same(readException, thrown);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("file", true)]
    [InlineData("/usr/bin/file", true)]
    [InlineData("/missing/file", false)]
    [InlineData("not-file", false)]
    public void TryParse_RecognizesOnlySupportedNames(string name, bool supported)
    {
        var tool = FileInspection.TryParse(new CommandInvocation(name, [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null));

        Assert.Equal(supported, tool is FileInspection);
    }

    [Theory]
    [InlineData(8192, true, "data")]
    [InlineData(8193, true, "Unicode text, UTF-8 text")]
    [InlineData(8192, false, "data")]
    [InlineData(8193, false, "Unicode text, UTF-8 text")]
    public async Task File_DistinguishesIncompleteSampleFromTruncatedUtf8(int size, bool sizeKnown, string description)
    {
        var sample = new byte[size];
        Array.Fill(sample, (byte)'a');
        sample[8191] = 0xC3;
        if (size > 8192)
            sample[8192] = 0xA9;
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueFileOpenResult(FileOpenResult.Opened(new FileDescriptor(3), readSize: sizeKnown ? size : null));
        host.EnqueueByteReadResult(sample, ByteReadResult.Success(sample.Length, reachedEoF: !sizeKnown));
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<FileInspection>(FileInspection.TryParse(
            new CommandInvocation("file", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
        Assert.Equal(Utf8Text.Encode($"/input: {description}\n").ToArray(),
            Assert.Single(host.Appends).Content);
    }

    [Fact]
    public async Task File_AccumulatesUtf8AcrossShortReads()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueFileOpenResult(FileOpenResult.Opened(new FileDescriptor(3), readSize: 3));
        host.EnqueueByteReadResult(new byte[] { (byte)'x', 0xC3 }, ByteReadResult.Success(2, reachedEoF: false));
        host.EnqueueByteReadResult(new byte[] { 0xA9 }, ByteReadResult.Success(1, reachedEoF: true));
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<FileInspection>(FileInspection.TryParse(
            new CommandInvocation("file", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
        Assert.Equal("/input: Unicode text, UTF-8 text\n"u8.ToArray(),
            Assert.Single(host.Appends).Content);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task File_DiscardsFailedSampleAndContinuesNextOperand(bool reachedEof, bool closeThrows)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        host.EnqueueFileOpenResult(FileOpenResult.Opened(new FileDescriptor(3), readSize: signature.Length));
        host.EnqueueByteReadResult(signature,
            ByteReadResult.Failure(signature.Length, new OperationError("provider detail\r \n"), reachedEof));
        if (closeThrows)
            host.EnqueueCloseDescriptorException(new IOException("cleanup failed"));
        else
            host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<FileInspection>(FileInspection.TryParse(
            new CommandInvocation("file", [ShellValue.FromText("/bad"), ShellValue.FromText("/directory")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
        Assert.Equal(2, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[0].Descriptor);
        Assert.Equal("file: /bad: provider detail\r \n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(FileDescriptor.StdOut, host.Appends[1].Descriptor);
        Assert.Equal("/directory: directory\n"u8.ToArray(), host.Appends[1].Content);
    }

    [Fact]
    public async Task File_PreservesCancellationWhenCloseFails()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new TestOperationVisitor([]) { BeforeReadBytes = cancellation.Cancel };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueFileOpenResult(FileOpenResult.Opened(new FileDescriptor(3), readSize: 1));
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        var tool = Assert.IsType<FileInspection>(FileInspection.TryParse(
            new CommandInvocation("file", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(65523, 0)]
    [InlineData(65523, 7)]
    [InlineData(70000, 0)]
    public async Task File_StopsBeforeReadingNextOperandWhenOutputCloses(int nameLength, int failureExitCode)
    {
        // ": directory\n" fills the remaining twelve bytes at the exact buffer boundary.
        var directory = "/" + new string('a', nameLength);
        var host = new MockFileSystem
        {
            AppendRemainsOpen = false,
            AppendError = failureExitCode == 0 ? null : new OperationError("Write failed\n"),
            BeforeReadBuffer = _ => throw new InvalidOperationException("The next operand must not be read.")
        };
        host.AddDirectory(directory);
        host.AddFile("/unread", "x");
        var tool = Assert.IsType<FileInspection>(FileInspection.TryParse(
            new CommandInvocation("file", [ShellValue.FromText(directory), ShellValue.FromText("/unread")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(failureExitCode == 0 ? 0 : 1, exitCode);
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task File_StoppedDiagnosticsOnlyStopLaterInputsWhenMerged(bool merged, bool writeFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        for (var index = 0; index < 3; index++)
            host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("bad"u8.ToArray(),
            ByteReadResult.Failure(3, new OperationError("provider detail\r \n"), reachedEoF: false));
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        if (!merged)
        {
            host.EnqueueFileOpenResult(FileOpenResult.Failed(new OperationError("open failed\n")));
            host.EnqueueOpenFileDescriptor(4);
            host.EnqueueByteReadResult("good"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: true));
            host.EnqueueCloseDescriptor();
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        }
        var standardError = merged ? FileDescriptor.StdOut : FileDescriptor.StdErr;

        Assert.Equal(1, await ParseFile(["./bad", "./also-bad", "./good"], standardError)
            .ExecuteAsync(host, CancellationToken.None));

        var diagnostic = Assert.Single(host.Appends, append => append.Descriptor == standardError);
        Assert.Equal("file: ./bad: provider detail\r \n"u8.ToArray(), diagnostic.Content);
        if (!merged)
            Assert.Equal("./good:     ASCII text\n"u8.ToArray(),
                Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdOut).Content);
        Assert.Equal<FileDescriptor>(merged ? [new(3)] : [new(3), new(4)], host.ClosedDescriptors);
        Assert.Single(host.ResolutionBatches);
    }

    [Fact]
    public async Task File_MergedOutputPublishesEarlierDescriptionsBeforeAStoppedDiagnostic()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueuePathInfoError(new OperationError("lookup failed\r \n"));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);

        Assert.Equal(1, await ParseFile(["./directory", "./bad", "./unread"], FileDescriptor.StdOut)
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(2, host.Appends.Count);
        Assert.All(host.Appends, append => Assert.Equal(FileDescriptor.StdOut, append.Descriptor));
        Assert.Equal("./directory: directory\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal("file: ./bad: lookup failed\r \n"u8.ToArray(), host.Appends[1].Content);
        Assert.Single(host.ResolutionBatches);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_DoesNotReportToMergedOutputThatStopsDuringFlush(bool writeFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueuePathInfoError(new OperationError("lookup failed\n"));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);

        Assert.Equal(1, await ParseFile(["./directory", "./missing", "./unread"], FileDescriptor.StdOut)
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("./directory: directory\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Single(host.ResolutionBatches);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_DoesNotHideSuccessfulSamplesCleanupFailureAfterAnEarlierInputFailed(bool expected)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfoError(new OperationError("lookup failed\n"));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("good"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: true));
        var closeError = new IOException("cleanup failed");
        if (expected)
            host.EnqueueCloseDescriptorResult(new OperationError("cleanup failed\n"));
        else
            host.EnqueueCloseDescriptorException(closeError);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = ParseFile(["./bad", "./input"], FileDescriptor.StdErr);

        if (expected)
        {
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal("file: ./input: cleanup failed\n"u8.ToArray(), host.Appends[1].Content);
        }
        else
            Assert.Same(closeError, await Record.ExceptionAsync(() => tool.ExecuteAsync(host, CancellationToken.None)));

        Assert.Equal(expected ? 2 : 1, host.Appends.Count);
        Assert.Equal("file: ./bad: lookup failed\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task File_PreservesReportingExceptionOrCancellationAfterFailedSampleCleanup(bool canceled)
    {
        using var cancellation = new CancellationTokenSource();
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueCloseDescriptorException(new IOException("cleanup failed"));
        Exception original = canceled ? new OperationCanceledException(cancellation.Token) : new IOException("diagnostic failed");
        host.BeforeAppend = (_, _) =>
        {
            if (canceled)
                cancellation.Cancel();
            throw original;
        };

        Assert.Same(original, await Record.ExceptionAsync(() =>
            ParseFile(["./input"], FileDescriptor.StdErr).ExecuteAsync(host, cancellation.Token)));
        Assert.Single(host.Appends);
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 9000)]
    [InlineData(false, 8192)]
    [InlineData(false, 8193)]
    [InlineData(false, 9000)]
    public async Task File_BoundsSamplingAndExcludesTheExtraProbeFromClassification(bool sizeKnown, int size)
    {
        var requests = new List<int>();
        var host = new MockFileSystem { PreparedReadSizeKnown = sizeKnown, BeforeReadBuffer = requests.Add };
        var content = new byte[size];
        Array.Fill(content, (byte)'a');
        if (size > 8192)
            content[8192] = 0;
        host.AddFile("/input", content);

        Assert.Equal(0, await ParseFile(["./input"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));

        var limit = sizeKnown ? 8192 : 8193;
        if (sizeKnown && size == 0)
            Assert.Empty(requests);
        else
            Assert.Equal(limit, Assert.Single(requests));
        Assert.Equal(Math.Min(size, limit), host.ReadBytesConsumed);
        Assert.Equal(size == 0 ? "./input: empty\n" : "./input: ASCII text\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static FileInspection ParseFile(string[] files, FileDescriptor standardError) =>
        Assert.IsType<FileInspection>(FileInspection.TryParse(new CommandInvocation("file",
            files.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, standardError)));
}
