using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr.Memory;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class SplitTests
{
    [Theory]
    [InlineData("-2", "xaa", "a\nb\n", "xab", "c\n")]
    [InlineData("-2 -1", "xaa", "a\n", "xab", "b\n")]
    [InlineData("-1 -2", "xaa", "a\nb\n", "xab", "c\n")]
    [InlineData("-2 -1 -2", "xaa", "a\nb\n", "xab", "c\n")]
    [InlineData("-0 -2 -2", "xaa", "a\nb\n", "xab", "c\n")]
    [InlineData("-d2 -1d", "x00", "a\n", "x01", "b\n")]
    [InlineData("-1d2", "x00", "a\nb\nc\n", "x01", null)]
    [InlineData("-10", "xaa", "a\nb\nc\n", "xab", null)]
    public async Task HistoricalCountsAccumulateDigitsOnlyWithinOneWord(
        string flags, string first, string firstContent, string next, string? nextContent)
    {
        var host = new MockFileSystem();
        host.AddFile("/-3", "a\nb\nc\n");
        var tool = CreateSplit([.. flags.Split(' '), "--", "-3"]);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(firstContent, host.ReadFile("/" + first));
        if (nextContent == null)
            Assert.False(host.FileExists("/" + next));
        else
            Assert.Equal(nextContent, host.ReadFile("/" + next));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-2 -0")]
    [InlineData("-2 -l1")]
    [InlineData("-l2 -2")]
    [InlineData("-l2 -l1")]
    [InlineData("-2 -b2")]
    [InlineData("-2 -C2")]
    [InlineData("-n2 -2")]
    [InlineData("-l=1")]
    [InlineData("-dl=1")]
    [InlineData("-b=1")]
    [InlineData("-n=2")]
    [InlineData("-C=2")]
    [InlineData("-a=2")]
    public async Task InvalidOrConflictingCountsLeaveExistingOutputsAlone(string option)
    {
        var host = new MockFileSystem
        {
            BeforeWritableOpen = _ => throw new InvalidOperationException("Unexpected file creation")
        };
        host.AddFile("/input", "a\nb\n");
        host.AddFile("/xaa", "keep");
        var tool = Assert.IsType<Error>(Split.TryParse(BuildInvocation("split", [.. option.Split(' '), "input"])));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("keep", host.ReadFile("/xaa"));
        Assert.False(host.FileExists("/xab"));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task LargeLineBatchSpansBuffersAndLeavesAnUnterminatedRecord()
    {
        var host = new MockFileSystem();
        var batch = string.Concat(Enumerable.Repeat("123456789=", 10000));
        host.AddFile("/input", batch + batch + "last");
        var tool = CreateSplit("-t=", "-l10000", "input");
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(batch, host.ReadFile("/xaa"));
        Assert.Equal(batch, host.ReadFile("/xab"));
        Assert.Equal("last", host.ReadFile("/xac"));
        Assert.False(host.FileExists("/xad"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-t=")]
    [InlineData("-t =")]
    [InlineData("--separator==")]
    public async Task AttachedEqualsCanSeparateRecords(string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "a=b=");
        var tool = CreateSplit([..flags.Split(' '), "-l1", "input"]);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a=", host.ReadFile("/xaa"));
        Assert.Equal("b=", host.ReadFile("/xab"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("xaa", "x", false)]
    [InlineData("./xaa", "x", false)]
    [InlineData("xaa", "dir/../x", false)]
    [InlineData("xab", "x", true)]
    public async Task Split_OnlyPublishesChunksBeforeInputCollision(string input, string prefix, bool later)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dir");
        var original = later ? "/xab" : "/xaa";
        host.AddFile(original, "ABC");
        var writes = new List<string>();
        host.BeforeWritableOpen = path => writes.Add(path.Path);
        var tool = CreateSplit("-b1", input, prefix);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("ABC", host.ReadFile(original));
        Assert.Equal(later ? new[] { "/xaa" } : [], writes);
        if (later)
            Assert.Equal("A", host.ReadFile("/xaa"));
        else
            Assert.False(host.FileExists("/xab"));
        Assert.False(host.FileExists("/xac"));
        Assert.Contains("would overwrite input", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Single(host.ResolutionBatches);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Split_UsesCapturedInputIdentityForAliasCheck(bool same)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FileWithIdentity(host, 1));
        host.EnqueuePathInfo(FileWithIdentity(host, same ? 1 : 2));
        host.EnqueueOpenFileDescriptor(3);
        if (!same)
        {
            host.EnqueueOpenFileDescriptor(4);
            host.EnqueueCloseDescriptor();
        }
        host.EnqueueCloseDescriptor();
        host.EnqueueByteReadResult("A"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(same ? 1 : 0, await CreateSplit("input", "dir/../x").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(["/input", "/dir/../xaa"], host.PathInfoRequests.Select(r => r.Path));
        Assert.Single(host.ResolutionBatches);
        if (same)
        {
            Assert.Empty(host.WritableOpenRequests);
            Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
        }
        else
        {
            Assert.Equal("/dir/../xaa", Assert.Single(host.WritableOpenRequests).Path.Path);
            Assert.Equal("A"u8.ToArray(), Assert.Single(host.Appends).Content);
        }
        Assert.Equal(new FileDescriptor(3), host.ClosedDescriptors[^1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Split_OnlyClaimsAnAbsentOutputAfterSuccessfulLookup(bool lookupFails)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FileWithIdentity(host, 1));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("A"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: true));
        if (lookupFails)
            host.EnqueuePathInfoError(new OperationError("lookup failed\n"));
        else
        {
            host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
            host.EnqueueOpenFileDescriptor(4);
            host.EnqueueCloseDescriptor();
        }
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();

        Assert.Equal(lookupFails ? 1 : 0, await CreateSplit("input").ExecuteAsync(host, CancellationToken.None));
        if (lookupFails)
        {
            Assert.Empty(host.WritableOpenRequests);
            Assert.Equal("split: xaa: lookup failed\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        }
        else
        {
            Assert.Equal(FileCreationMode.CreateNew, Assert.Single(host.WritableOpenRequests).CreationMode);
            Assert.Equal("A"u8.ToArray(), Assert.Single(host.Appends).Content);
        }
        Assert.Equal(new FileDescriptor(3), host.ClosedDescriptors[^1]);
    }

    private static FilePathInfo FileWithIdentity(IShellHost host, int key) =>
        new(FilePathKind.File, new FileMetadata(1, DateTimeOffset.UnixEpoch, FileAccessRights.Read,
            null, null, null, null, new FileIdentity(host, key)));

    [Theory]
    [InlineData("missing/../out", false)]
    [InlineData("input/../out", false)]
    [InlineData("dir/../out", true)]
    public async Task Split_PreservesOutputPrefixTraversal(string prefix, bool succeeds)
    {
        var host = new BasicShellHost(TreeSource.Source(TreeSource.Directory("dir"),
            TreeSource.File("input", "new"), TreeSource.File("outaa", "original")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var result = await host.RunAsync($"split -b 3 input {prefix}", CancellationToken.None);

        Assert.Equal(succeeds ? 0 : 1, result.ExitCode);
        Assert.Equal(succeeds, host.StandardError.TextContent.Length == 0);
        Assert.Equal(succeeds ? "new" : "original", await host.ReadFileAsync(
            new FilePathLookup(new ShellPath("/outaa"), FileLinkFollowing.Follow), CancellationToken.None));
        if (!succeeds)
            Assert.Empty(host.FileTree.GetDiff().Changes);
    }

    [Fact]
    public async Task Split_ArgumentCopyBudgetFailureStopsBeforeFileAccess()
    {
        var invocation = new CommandInvocation("split", [ShellValue.FromText("-b2"), ShellValue.FromText("/input")],
            ShellPath.Root, [], null, null, null);
        Assert.True(invocation.TryChargeArgumentCopies(16 * 1024 * 1024, out _));
        var tool = Assert.IsAssignableFrom<IShellTool>(Split.TryParse(invocation));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.ClosedDescriptors);
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
    }

    [Theory]
    [InlineData("--bytes")]
    [InlineData("--additional-suffix")]
    public async Task Split_RejectsInvalidUtf8OptionValues(string option)
    {
        var invocation = new CommandInvocation("split", [ShellValue.FromText(option), ShellValue.FromBytes(new byte[] { 0xFF })],
            ShellPath.Root, [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(Split.TryParse(invocation));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("shell: text argument must be valid UTF-8\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("-")]
    [InlineData("-d")]
    [InlineData("-b")]
    [InlineData("--")]
    public async Task Split_RejectsInvalidUtf8OptionNamesAndGroups(string prefix)
    {
        byte[] bytes = [..System.Text.Encoding.UTF8.GetBytes(prefix), 0xFF];
        var invocation = new CommandInvocation("split", [ShellValue.FromBytes(bytes)],
            ShellPath.Root, [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(Split.TryParse(invocation));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("shell: text argument must be valid UTF-8\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("é")]
    [InlineData("😀")]
    public async Task Split_ReportsUnknownUnicodeShortOptionsWithoutCorruptingText(string character)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "split -" + character, TreeSource.Empty());

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Contains("-" + character, result.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Split_ReturnsFailureAfterInputReadError()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(
            ReadOnlyMemory<byte>.Empty,
            ByteReadResult.Failure(0, error: new OperationError("read error\n"), reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Split>(Split.TryParse(new CommandInvocation("split", [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal("split: read error\n"u8.ToArray(), error.Content);
    }

    [Fact]
    public async Task Split_ReportsFixedSuffixExhaustion()
    {
        const int suffixCount = 26 * 26;
        var content = Utf8Text.Encode(string.Concat(Enumerable.Repeat("x\n", suffixCount + 1)));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(
            content,
            ByteReadResult.Success(content.Length, reachedEoF: true));
        for (var index = 0; index < suffixCount; index++)
        {
            host.EnqueueOpenFileDescriptor(index + 3);
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            host.EnqueueCloseDescriptor();
        }
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = CreateSplit("-l", "1", "-a", "2");

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(suffixCount, host.ClosedDescriptors.Count);
        Assert.Equal(suffixCount + 1, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[^1].Descriptor);
        Assert.Equal("split: output file suffixes exhausted\n"u8.ToArray(), host.Appends[^1].Content);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Split_OutputWriteFailureReportsPathAndAllowsShellRecovery(bool failClose, bool ownedInput)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        if (ownedInput)
            host.EnqueueOpenFileDescriptor(4);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(
            "one\n"u8.ToArray(),
            ByteReadResult.Success("one\n"u8.Length, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (failClose)
            host.EnqueueCloseDescriptorTask(Task.FromException(new IOException("secondary close failure")));
        else
            host.EnqueueCloseDescriptor();
        if (ownedInput)
            host.EnqueueCloseDescriptorException(new IOException("input close failed"));
        var shell = new BasicShellHost(TreeSource.Empty(),
            StandardShellTools.Registry.WithCustomTools(new Dictionary<string, Func<BasicShellHost, CommandInvocation, IShellTool>>
            {
                ["run-split"] = (_, _) => new SplitWithHost(host, CreateSplit(ownedInput ? ["/input"] : []))
            }), store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var result = await shell.RunAsync("run-split || echo recovered", CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("recovered\n", shell.StandardOutput.TextContent);
        Assert.Equal(ownedInput ? [new FileDescriptor(3), new FileDescriptor(4)] : [new FileDescriptor(3)], host.ClosedDescriptors);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[1].Descriptor);
        Assert.Equal("split: xaa: Write failed\n"u8.ToArray(), host.Appends[1].Content);
    }

    [Fact]
    public async Task Split_PropagatesOutputCloseFailure()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(
            "one\n"u8.ToArray(),
            ByteReadResult.Success("one\n"u8.Length, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        var tool = Assert.IsType<Split>(Split.TryParse(new CommandInvocation("split", [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var failure = await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("close failed", failure.Message);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Split_PropagatesInputCloseFailure()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Split>(Split.TryParse(new CommandInvocation("split", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var failure = await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("close failed", failure.Message);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Split_PreservesReadExceptionWhenOutputCloseThrows(bool ioError)
    {
        Exception readException = ioError
            ? new IOException("primary read failure")
            : new InvalidOperationException("primary read failure");
        var host = new TestOperationVisitor([])
        {
            BeforeReadBytes = CreateReadHook(readException)
        };
        host.EnqueueCloseDescriptorTask(Task.FromException(
            new InvalidOperationException("secondary close failure")));
        host.EnqueueByteReadResult(
            "one\n"u8.ToArray(),
            ByteReadResult.Success("one\n"u8.Length, reachedEoF: false));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Split>(Split.TryParse(new CommandInvocation("split", [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var thrown = await Record.ExceptionAsync(
            async () => await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Same(readException, thrown);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);

        static Action CreateReadHook(Exception exception)
        {
            var readCount = 0;
            return () =>
            {
                if (readCount++ > 0)
                    throw exception;
            };
        }
    }

    [Theory]
    [InlineData("split", true)]
    [InlineData("/usr/bin/split", true)]
    [InlineData("/missing/split", false)]
    [InlineData("not-split", false)]
    public void TryParse_RecognizesOnlySupportedNames(string name, bool supported)
    {
        var tool = Split.TryParse(new CommandInvocation(name, [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null));

        Assert.Equal(supported, tool is Split);
    }

    [Theory]
    [InlineData("-l", 1)]
    [InlineData("-l", 1000)]
    [InlineData("-b", 2)]
    public async Task Split_PreservesBytesReturnedWithReadFailure(string option, int unitsPerChunk)
    {
        byte[] input = [0, 0xFF, (byte)'\n', 0x80, (byte)'\n', 42];
        byte[][] chunks = option == "-b" ? [input[..2], input[2..4], input[4..]]
            : unitsPerChunk == 1 ? [input[..3], input[3..5], input[5..]] : [input];
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(
            input,
            ByteReadResult.Failure(input.Length, error: new OperationError("read error\n"), reachedEoF: false));
        for (var index = 0; index < chunks.Length; index++)
        {
            host.EnqueueOpenFileDescriptor(index + 3);
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            host.EnqueueCloseDescriptor();
        }
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = CreateSplit(option, unitsPerChunk.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(chunks.Length, host.ClosedDescriptors.Count);
        Assert.Equal(chunks.Length + 1, host.Appends.Count);
        for (var index = 0; index < chunks.Length; index++)
        {
            Assert.Equal(new FileDescriptor(index + 3), host.ClosedDescriptors[index]);
            Assert.Equal(new FileDescriptor(index + 3), host.Appends[index].Descriptor);
            Assert.Equal(chunks[index], host.Appends[index].Content);
        }
        Assert.Equal(FileDescriptor.StdErr, host.Appends[^1].Descriptor);
        Assert.Equal("split: read error\n"u8.ToArray(), host.Appends[^1].Content);
    }

    [Fact]
    public async Task Split_PreservesCancellationAndClosesInputWhenOutputCloseThrows()
    {
        using var cancellation = new CancellationTokenSource();
        var reads = 0;
        var host = new TestOperationVisitor([])
        {
            BeforeReadBytes = () =>
            {
                if (reads++ > 0)
                    cancellation.Cancel();
            }
        };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult("x"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorTask(Task.FromException(
            new InvalidOperationException("secondary close failure")));
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Split>(Split.TryParse(new CommandInvocation("split", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal([new FileDescriptor(4), new FileDescriptor(3)], host.ClosedDescriptors);
    }

    // Run the real tool against fault-injected I/O while the outer shell evaluates status and recovery.
    private sealed class SplitWithHost(IShellHost faultingHost, Split tool) : IShellTool
    {
        public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken) =>
            tool.ExecuteAsync(faultingHost, cancellationToken);
    }
}
