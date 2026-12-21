using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("", "/input:x\n/next:x\n")]
    [InlineData("-n", "/input:256:x\n/next:1:x\n")]
    [InlineData("-o", "/input:x\n/next:x\n")]
    [InlineData("-c", "/input:1\n/next:1\n")]
    [InlineData("-C1", "/input-miss\n/input:x\n--\n/next:x\n")]
    [InlineData("--json", "{\"type\":\"match\",\"path\":\"/input\",\"line_number\":256,\"line\":\"x\\n\"}\n{\"type\":\"match\",\"path\":\"/next\",\"line_number\":1,\"line\":\"x\\n\"}\n")]
    public async Task Rg_ReadFailureRetainsReturnedMatchesAndContinues(string option, string expected)
    {
        var prefix = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("miss\n", 255)) + "x\n");
        var stream = new SearchReadFailureStream(prefix, new IOException("storage unavailable"));
        var store = new MemoryStore();
        var written = await store.WriteAsync(prefix, CancellationToken.None);
        var blob = new ObservedBlob(store[written.Hash], false)
            { ContentStream = stream };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", 1024 * 1024, blob)));
        await fileSystem.AddFileAsync("/next", "x\n");
        var invocation = option.Length == 0
            ? BuildInvocation("rg", "x", "/input", "/next")
            : BuildInvocation("rg", option, "x", "/input", "/next");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(invocation));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("rg: /input: storage unavailable\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, stream.FailureCalls);
        Assert.Equal(1, stream.CloseCalls);
        Assert.Equal(1, blob.OpenCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rg_ReadFailureStatusSurvivesLaterQuietMatch(bool prefixWithoutMatch, bool silent)
    {
        byte[] prefix = prefixWithoutMatch ? Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("miss\n", 256))) : [];
        var stream = new SearchReadFailureStream(prefix, new IOException("storage unavailable"));
        var store = new MemoryStore();
        var written = await store.WriteAsync("data"u8.ToArray(), CancellationToken.None);
        var blob = new ObservedBlob(store[written.Hash], false)
            { ContentStream = stream };
        var nextBlob = store[(await store.WriteAsync("x\n"u8.ToArray(), CancellationToken.None)).Hash];
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.BlobFile("input", 1024 * 1024, blob),
            TreeSource.BlobFile("next", 1024 * 1024, nextBlob)));
        var invocation = silent
            ? BuildInvocation("rg", "--no-messages", "-q", "x", "/input", "/next")
            : BuildInvocation("rg", "-q", "x", "/input", "/next");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(invocation));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(silent ? "" : "rg: /input: storage unavailable\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, stream.FailureCalls);
        Assert.Equal(1, stream.CloseCalls);
    }

    [Theory]
    [InlineData("-q", "")]
    [InlineData("-m1", "/input:x\n")]
    [InlineData("-l", "/input\n")]
    [InlineData("--files-with-matches", "/input\n")]
    [InlineData("-lc", "/input\n")]
    [InlineData("-l -m100", "/input\n")]
    [InlineData("-l --json", "{\"type\":\"file\",\"path\":\"/input\"}\n")]
    public async Task Rg_EarlyStopDoesNotObserveAnUnrequestedReadFailure(string option, string expected)
    {
        var prefix = Encoding.UTF8.GetBytes("x\n" + string.Concat(Enumerable.Repeat("miss\n", 255)));
        var stream = new SearchReadFailureStream(prefix, new IOException("unrequested failure"));
        var store = new MemoryStore();
        var written = await store.WriteAsync(prefix, CancellationToken.None);
        var blob = new ObservedBlob(store[written.Hash], false)
            { ContentStream = stream };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", 1024 * 1024, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. option.Split(' '), "x", "/input"])));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, stream.FailureCalls);
        Assert.Equal(1, stream.CloseCalls);
    }

    [Fact]
    public async Task Rg_ReadFailureIsNotReplacedByOwnedCloseFailure()
    {
        var stream = new SearchReadFailureStream([], new IOException("read failed"))
            { CloseFailure = new IOException("close failed") };
        var store = new MemoryStore();
        var written = await store.WriteAsync("data"u8.ToArray(), CancellationToken.None);
        var blob = new ObservedBlob(store[written.Hash], false)
            { ContentStream = stream };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", 1024 * 1024, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "x", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Equal("rg: /input: read failed\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, stream.CloseCalls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rg_UnexpectedReadFailureAndCancellationSurviveCloseFailure(bool canceled, bool large)
    {
        using var cancellation = new CancellationTokenSource();
        Exception failure = canceled
            ? new OperationCanceledException("canceled", cancellation.Token)
            : new InvalidOperationException("unexpected read failure");
        var stream = new SearchReadFailureStream([], failure)
        {
            CloseFailure = new IOException("close failed"),
            BeforeFailure = canceled ? cancellation.Cancel : null
        };
        var store = new MemoryStore();
        var written = await store.WriteAsync("data"u8.ToArray(), CancellationToken.None);
        var blob = new ObservedBlob(store[written.Hash], false)
            { ContentStream = stream };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", large ? 1024 * 1024 : 16, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "x", "/input")));

        var actual = await Record.ExceptionAsync(() => tool.ExecuteAsync(fileSystem.Host, cancellation.Token));
        if (canceled)
        {
            // The scheduler may observe caller cancellation before consuming the failed read task.
            var cancellationError = Assert.IsAssignableFrom<OperationCanceledException>(actual);
            Assert.True(cancellationError.CancellationToken.IsCancellationRequested);
        }
        else
            Assert.Same(failure, actual);

        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, stream.CloseCalls);
    }

    [Fact]
    public async Task Rg_SearchReadFailureSurvivesHostDispatch()
    {
        var stream = new SearchReadFailureStream([], new IOException("read failed"));
        var store = new MemoryStore();
        var written = await store.WriteAsync("data"u8.ToArray(), CancellationToken.None);
        var blob = new ObservedBlob(store[written.Hash], false)
            { ContentStream = stream };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", 1024 * 1024, blob)));

        var result = await fileSystem.Host.RunCommandAsync(BuildInvocation("rg", "x", "./input"),
            CommandLaunchFailureReporting.Host, CancellationToken.None);
        Assert.Equal(2, Assert.IsType<CommandExecutionResult.Completed>(result).ExitCode);

        Assert.Equal("rg: ./input: read failed\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, stream.CloseCalls);
    }

    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 2)]
    public async Task Rg_ReadErrorSurvivesClosureButNotOutputFailure(bool earlierFile, bool appendFailed, int expected)
    {
        var prefix = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("miss\n", 255)) + "x\n");
        var failed = new SearchReadFailureStream(earlierFile ? [] : prefix, new IOException("read failed"))
            { CloseFailure = new IOException("close failed") };
        var next = new SearchReadFailureStream(prefix, new IOException("unrequested read failure"));
        var store = new MemoryStore();
        var content = store[(await store.WriteAsync(prefix, CancellationToken.None)).Hash];
        var input = new ObservedBlob(content, false) { ContentStream = failed };
        var following = new ObservedBlob(content, false) { ContentStream = next };
        var unopened = new ObservedBlob(content, false);
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.BlobFile("input", 1024 * 1024, input),
            TreeSource.BlobFile("next", 1024 * 1024, following),
            TreeSource.BlobFile("later", 1024 * 1024, unopened)));
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = fileSystem.Host };
        for (var i = 0; i < 3; i++)
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(!appendFailed ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        var invocation = earlierFile
            ? BuildInvocation("rg", "-o", "x", "/input", "/next", "/later")
            : BuildInvocation("rg", "-c", "x", "/input", "/next", "/later");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(invocation));

        Assert.Equal(expected, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal([FileDescriptor.StdErr, FileDescriptor.StdOut], host.Appends.Select(append => append.Descriptor));
        Assert.Equal("rg: /input: read failed\n", Utf8Text.Decode(host.Appends[0].Content));
        Assert.Equal(earlierFile ? "/next:x\n" : "/input:1\n", Utf8Text.Decode(host.Appends[1].Content));
        Assert.Equal(1, failed.FailureCalls);
        Assert.Equal(1, failed.CloseCalls);
        Assert.Equal(earlierFile ? 1 : 0, following.OpenCount);
        Assert.Equal(0, next.FailureCalls);
        Assert.Equal(earlierFile ? 1 : 0, next.CloseCalls);
        Assert.Equal(0, unopened.OpenCount);
    }

    [Theory]
    [InlineData("--encoding=auto", false)]
    [InlineData("--encoding=none", false)]
    [InlineData("--encoding=auto", true)]
    [InlineData("--encoding=none", true)]
    public async Task Rg_StandardInputFailureRetainsOutputAndDoesNotCloseBorrowedInput(string encoding, bool implicitInput)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueReadResult(ReadResult.Success("x\n"u8.ToArray(), [], reachedEoF: false));
        host.EnqueueReadResult(ReadResult.Failure(error: new OperationError("provider: read refused \r\n\n")));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            implicitInput ? [encoding, "x"] : [encoding, "x", "-"])));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal([FileDescriptor.StdOut, FileDescriptor.StdErr], host.Appends.Select(append => append.Descriptor));
        Assert.Equal("x\n", Utf8Text.Decode(host.Appends[0].Content));
        Assert.Equal("rg: <stdin>: provider: read refused \r\n\n", Utf8Text.Decode(host.Appends[1].Content));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("--encoding=auto")]
    [InlineData("--encoding=none")]
    public async Task Rg_ImplicitStandardInputFailureDoesNotFallBackToDirectorySearch(string encoding)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueReadResult(ReadResult.ReadFailure);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", encoding, "x")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("rg: <stdin>: Bad file descriptor\n", Utf8Text.Decode(Assert.Single(host.Appends).Content));
        Assert.Empty(host.PathInfoRequests);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("-n", "/input:1:x\n/next:1:x\n")]
    [InlineData("-c", "/input:1\n/next:1\n")]
    [InlineData("-U", "/next:x\n")]
    [InlineData("-q", "")]
    [InlineData("-l", "/input\n/next\n")]
    [InlineData("--no-messages", "/input:x\n/next:x\n")]
    public async Task Rg_SmallFileReadFailureKeepsLoadedPrefix(string option, string expected)
    {
        var stream = new SearchReadFailureStream("x\n"u8.ToArray(), new ShellDescriptorReadException(new OperationError("provider: read refused \r\n\n")
            { Kind = OperationErrorKind.PermissionDenied }))
            { CloseFailure = new IOException("close failed") };
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("x\n"u8.ToArray(), CancellationToken.None)).Hash], false)
            { ContentStream = stream };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", 16, blob)));
        await fileSystem.AddFileAsync("/next", option == "-q" ? "absent\n" : "x\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, "x", "/input", "/next")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(option == "--no-messages" ? "" : "rg: /input: provider: read refused \r\n\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, stream.FailureCalls);
        Assert.Equal(1, stream.CloseCalls);
    }

    [Theory]
    [InlineData("--encoding=none", "-c", "/input:1\n")]
    [InlineData("--encoding=auto", "-c", "/input:1\n")]
    [InlineData("--encoding=utf-16le", "-c", "/input:1\n")]
    [InlineData("--encoding=utf-16le", "-n", "/input:256:x\n")]
    [InlineData("--encoding=utf-16le", "-U", "")]
    public async Task Rg_EncodedReadFailurePreservesOnlyReturnedLines(string encoding, string option, string expected)
    {
        // The first complete batch is searchable; bytes hidden in a failed refill are not.
        var codec = encoding == "--encoding=utf-16le" ? Encoding.Unicode : Encoding.UTF8;
        var prefix = codec.GetBytes(string.Concat(Enumerable.Repeat("miss\n", 255)) + "x\n");
        var stream = new SearchReadFailureStream(prefix, new ShellDescriptorReadException(new OperationError("provider: read refused \r\n\n")
            { Kind = OperationErrorKind.PermissionDenied }));
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync(prefix, CancellationToken.None)).Hash], false)
            { ContentStream = stream };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", 1024 * 1024, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", encoding, option, "x", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("rg: /input: provider: read refused \r\n\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, stream.CloseCalls);
    }

    [Theory]
    [InlineData("-n", "/input:256:x\n", 2)]
    [InlineData("-c", "/input:1\n", 2)]
    [InlineData("-U", "", 2)]
    [InlineData("-l", "/input\n", 0)]
    public async Task Rg_BufferedHostPreservesReturnedLinesAndObservedFailures(string option, string expected, int expectedStatus)
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/input", "unused snapshot content");
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = fileSystem.Host };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        var prefix = Utf8Text.Encode(string.Concat(Enumerable.Repeat("miss\n", 255)) + "x\n");
        host.EnqueueByteReadResult(prefix, ByteReadResult.Success(prefix.Length, reachedEoF: false));
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.Failure(0, error: new OperationError("read error\n"), reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, "x", "/input")));

        Assert.Equal(expectedStatus, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expectedStatus == 2 ? "rg: /input: read error\n" : "",
            string.Concat(host.Appends.Where(append => append.Descriptor == FileDescriptor.StdErr)
                .Select(append => Utf8Text.Decode(append.Content))));
        Assert.Equal(expected, string.Concat(host.Appends.Where(append => append.Descriptor == FileDescriptor.StdOut)
            .Select(append => Utf8Text.Decode(append.Content))));
        Assert.Single(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, "-n", false)]
    [InlineData(false, "-n", true)]
    [InlineData(true, "-n", false)]
    [InlineData(true, "-n", true)]
    [InlineData(true, "-c", false)]
    [InlineData(true, "-c", true)]
    [InlineData(true, "-U", false)]
    [InlineData(true, "-U", true)]
    public async Task Rg_MergedReadDiagnosticStopsOutput(bool large, string option, bool appendFailed)
    {
        var prefix = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("miss\n", 255)) + "x\n");
        var stream = new SearchReadFailureStream(prefix, new IOException("read failed"));
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync(prefix, CancellationToken.None)).Hash], false)
            { ContentStream = stream };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", large ? 1024 * 1024 : prefix.Length, blob)));
        var host = OutputHost(fileSystem.Host, appendFailed);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        var invocation = new CommandInvocation("rg", [ShellValue.FromText(option), ShellValue.FromText("x"), ShellValue.FromText("/input")],
            ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: FileDescriptor.StdOut);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(invocation));

        var stopsBeforeReadError = large && option == "-n";
        Assert.Equal(appendFailed || !stopsBeforeReadError ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        AssertOutput(host, stopsBeforeReadError ? "/input:256:x\n" : "rg: /input: read failed\n");
        Assert.Equal(stopsBeforeReadError ? 0 : 1, stream.FailureCalls);
        Assert.Equal(1, stream.CloseCalls);
    }

    [Theory]
    [InlineData(false, "-n", true)]
    [InlineData(true, "-n", true)]
    [InlineData(true, "-c", true)]
    [InlineData(false, "-n", false)]
    [InlineData(true, "-n", false)]
    [InlineData(true, "-c", false)]
    public async Task Rg_LaterCleanupPreservesOnlyKnownReadFailures(bool large, string option, bool earlierReadFailure)
    {
        var store = new MemoryStore();
        var stream = new OutputSearchStream("x\n"u8.ToArray(), failOnClose: true);
        var blob = new ObservedBlob(store[(await store.WriteAsync("x\n"u8.ToArray(), CancellationToken.None)).Hash], false)
            { ContentStream = stream };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", large ? 1024 * 1024 : 2, blob)));
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = fileSystem.Host };
        host.EnqueueReadResult(earlierReadFailure ? ReadResult.ReadFailure : ReadResult.EndOfFile);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, "x", "-", "/input")));

        if (earlierReadFailure)
        {
            Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal([FileDescriptor.StdErr, FileDescriptor.StdOut], host.Appends.Select(append => append.Descriptor));
            Assert.Equal("rg: <stdin>: Bad file descriptor\n", Utf8Text.Decode(host.Appends[0].Content));
            Assert.Equal(option == "-c" ? "/input:1\n" : "/input:1:x\n", Utf8Text.Decode(host.Appends[1].Content));
        }
        else
        {
            Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Contains(host.Appends, append => append.Descriptor == FileDescriptor.StdErr
                && Utf8Text.Decode(append.Content) == "rg: /input: close failed\n");
        }
        Assert.Equal(1, stream.CloseCount);
    }

    private sealed class SearchReadFailureStream(byte[] prefix, Exception failure) : MemoryStream(prefix, writable: false)
    {
        public int FailureCalls { get; private set; }
        public int CloseCalls { get; private set; }
        public Exception? CloseFailure { get; init; }
        public Action? BeforeFailure { get; init; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Position != Length)
                return base.ReadAsync(buffer, cancellationToken);
            FailureCalls++;
            BeforeFailure?.Invoke();
            return ValueTask.FromException<int>(failure);
        }

        protected override void Dispose(bool disposing)
        {
            CloseCalls++;
            base.Dispose(disposing);
            if (CloseFailure is { } error)
                throw error;
        }
    }
}
