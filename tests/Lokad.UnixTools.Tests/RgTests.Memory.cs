using Lokad.ContentAddr;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    private const int SmallFileBytes = 4096;
    private const int SmallFileCount = 100;
    private const int SmallSearchMemoryBytes = 1024 * 1024;
    private const int LargeFileBytes = 1024 * 1024;
    private const int LargeFileCount = 3;
    private const int LargeSearchMemoryBytes = 12 * 1024 * 1024;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuietMatchDoesNotHideRefusedSpeculativeClose(bool refused)
    {
        var governor = new MemoryGovernor(SmallSearchMemoryBytes);
        var store = new MemoryStore();
        var match = store[(await store.WriteAsync("match\n"u8.ToArray(), CancellationToken.None)).Hash];
        var other = store[(await store.WriteAsync("other\n"u8.ToArray(), CancellationToken.None)).Hash];
        var stream = new SearchReadFailureStream("other\n"u8.ToArray(), new IOException("read failed"))
        {
            CloseFailure = refused ? new MemoryBudgetExceededException() : new IOException("close failed")
        };
        var blob = new ObservedBlob(other, delayOpen: false) { ContentStream = stream };
        await using var host = new BasicShellHost(
            TreeSource.Source(TreeSource.BlobFile("a", 6, match), TreeSource.BlobFile("b", 6, blob)),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, governor);
        await host.FileTree.ListDirectoryAsync("/", CancellationToken.None);
        var baseline = governor.ReservedBytes;
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-q", "match", "/a", "/b")));

        Assert.Equal(refused ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(1, stream.CloseCalls);
        Assert.Equal(baseline, governor.ReservedBytes);
        if (refused)
            Assert.Contains("shared memory budget exhausted", host.StandardError.TextContent, StringComparison.OrdinalIgnoreCase);
        else
            Assert.Empty(host.StandardError.TextContent);
    }

    [Theory]
    [InlineData("--files", false)]
    [InlineData("--files", true)]
    [InlineData("absent", false)]
    [InlineData("absent", true)]
    public async Task DiscoveryAdmitsRetainedPathsAndReleasesThemAfterExecution(string options, bool limited)
    {
        const int Files = 1_000;
        const int DirectoryCharacters = 1_000;
        const int SmallAllowanceBytes = 2 * 1024 * 1024;
        const int LargeAllowanceBytes = 16 * 1024 * 1024;
        const int MaximumDiagnosticBytes = 4 * 1024;
        var directory = new string('d', DirectoryCharacters);
        var files = Enumerable.Range(0, Files)
            .Select(i => (FileTreeSourceNode)TreeSource.File($"f{i:D4}", "")).ToArray();
        var governor = new MemoryGovernor(limited ? SmallAllowanceBytes : LargeAllowanceBytes);
        var counted = new CountingMemoryBudget(governor);
        await using var host = new BasicShellHost(TreeSource.Source(TreeSource.Directory(directory, files)),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, counted);
        await host.FileTree.ListDirectoryAsync("/" + directory, CancellationToken.None);
        var baseline = governor.ReservedBytes;
        var before = counted.AdmissionCalls;

        var result = await host.RunAsync($"rg {options} / >/dev/null", CancellationToken.None);

        Assert.Equal(limited ? 2 : options == "--files" ? 0 : 1, result.ExitCode);
        if (limited)
            Assert.Contains("shared memory budget exhausted", host.StandardError.TextContent, StringComparison.OrdinalIgnoreCase);
        else
            Assert.Empty(host.StandardError.TextContent);
        if (options == "--files")
            Assert.InRange(counted.AdmissionCalls - before, 1, Files / 4);
        Assert.InRange(governor.ReservedBytes - baseline, 0, MaximumDiagnosticBytes);
        Assert.Equal(0, (await host.RunAsync("true", CancellationToken.None)).ExitCode);
    }

    [Fact]
    public async Task QuietMatchDoesNotHideRefusedSpeculativeInput()
    {
        var governor = new MemoryGovernor(SmallSearchMemoryBytes);
        var host = new MockFileSystem { MemoryBudget = governor, PreparedReadsAreBuffered = false };
        host.AddFile("/a", "match\n");
        host.AddFile("/b", "other\n");
        const int SecondInputDescriptor = 4;
        host.BeforeDescriptorRead = descriptor =>
        {
            if (descriptor.Id == SecondInputDescriptor)
                governor.Reserve(governor.LimitBytes + 1);
        };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-q", "match", "/a", "/b")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StdinContextStaysChargedAcrossReadsAndReleasesWhenSearchEnds(bool cancel)
    {
        const int LineBytes = 16 * 1024;
        const int ContextLines = 2;
        var input = string.Concat(Enumerable.Repeat(new string('x', LineBytes - 1) + "\n", 3))
            + "match\nnext\nlast\n";
        var withoutContext = await ObserveReadsAsync(0);
        var withContext = await ObserveReadsAsync(ContextLines);

        Assert.Equal(withoutContext.Count, withContext.Count);
        Assert.True(withContext[1] - withoutContext[1] >= LineBytes);
        Assert.True(withContext[2] - withoutContext[2] >= ContextLines * LineBytes);
        // Eviction keeps the same number of live context lines.
        Assert.Equal(withContext[2] - withoutContext[2], withContext[3] - withoutContext[3]);
        // Draining context retains prepaid capacity for reuse until the search ends.
        if (!cancel)
            Assert.InRange(withContext[4] - withoutContext[4], 0, withContext[3] - withoutContext[3]);

        async Task<List<long>> ObserveReadsAsync(int contextLines)
        {
            var governor = new MemoryGovernor(SmallSearchMemoryBytes);
            var host = new MockFileSystem { MemoryBudget = governor };
            host.SetStandardInput(input);
            var observations = new List<long>();
            using var cancellation = new CancellationTokenSource();
            host.BeforeRead = () =>
            {
                observations.Add(governor.ReservedBytes);
                if (cancel && observations.Count == 4)
                    cancellation.Cancel();
            };
            var invocation = new Lokad.UnixTools.Hosting.Commands.CommandInvocation("rg",
                [ShellValue.FromText("-Enone"), ShellValue.FromText("-B"), ShellValue.FromText(contextLines.ToString()), ShellValue.FromText("match"), ShellValue.FromText("-")],
                ShellPath.Root, [], stdIn: null, stdOut: FileDescriptor.DevNull, stdErr: FileDescriptor.DevNull);
            var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(invocation));
            if (cancel)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
            else
                Assert.Equal(0, await tool.ExecuteAsync(host, cancellation.Token));
            Assert.Equal(0, governor.ReservedBytes);
            return observations;
        }
    }

    [Theory]
    [InlineData(false, SmallFileBytes, SmallFileCount, SmallSearchMemoryBytes, "")]
    [InlineData(true, SmallFileBytes, SmallFileCount, SmallSearchMemoryBytes, "")]
    [InlineData(true, LargeFileBytes, LargeFileCount, LargeSearchMemoryBytes, "")]
    [InlineData(false, SmallFileBytes, SmallFileCount, SmallSearchMemoryBytes, "-c")]
    [InlineData(true, SmallFileBytes, SmallFileCount, SmallSearchMemoryBytes, "-U")]
    public async Task CompletedFilesReleaseTheirSearchAllowance(bool blobBacked, int length, int count, int allowance, string options)
    {
        const int LargeFileLineBytes = 16 * 1024;
        // Expanded paths and other evaluation data remain owned by the host.
        const int MaximumRetainedCommandBytes = 64 * 1024;
        var bytes = new byte[length];
        Array.Fill(bytes, (byte)'x');
        var lineLength = length < LargeFileBytes ? 1 : LargeFileLineBytes;
        for (var end = lineLength - 1; end < length; end += lineLength)
            bytes[end] = (byte)'\n';
        var store = new MemoryStore();
        var blob = store[(await store.WriteAsync(bytes, CancellationToken.None)).Hash];
        var files = Enumerable.Range(0, count).Select(index => blobBacked
            ? TreeSource.BlobFile("file" + index, bytes.Length, blob)
            : TreeSource.File("file" + index, bytes)).ToArray();
        var governor = new MemoryGovernor(allowance);
        await using var host = new BasicShellHost(TreeSource.Source(files), StandardShellTools.Registry,
            store, ShellCaptureLimits.Standard, governor);
        var baseline = governor.ReservedBytes;

        var result = await host.RunAsync($"rg {options} absent /file* >/dev/null", CancellationToken.None);

        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(host.StandardOutput.TextContent);
        Assert.InRange(governor.ReservedBytes - baseline, 0, MaximumRetainedCommandBytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rg_CountsOccurrencesWithoutReservingMatchStorage(bool count)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(System.Text.Encoding.UTF8.GetBytes(new string(' ', 1_024)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", count ? "-Fco" : "-Fo", " ", "-")));
        using var budget = new Rg.SearchBudget(new MemoryGovernor(2 * 1024 * 1024));
        // The remaining allowance fits a line and one output buffer, not a list
        // retaining each of its 1,024 occurrences.

        var status = await tool.ExecuteAsync(fileSystem.Host, budget, CancellationToken.None);

        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, status);
        Assert.Equal(count ? "1024\n" : string.Concat(Enumerable.Repeat(" \n", 1024)), fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-q", "")]
    [InlineData("-l", "<stdin>\n")]
    public async Task Rg_StandardInputIgnoresContextWhenItIsNotPrinted(string mode, string expectedOutput)
    {
        var host = CreateRepeatedLineHost("\n"u8.ToArray(), 1024, "hit\n"u8.ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", mode, "-C", "2147483647", "hit", "-")));
        const int SearchAllowanceBytes = 128 * 1024;
        host.MemoryBudget = new MemoryGovernor(SearchAllowanceBytes);
        using var budget = new Rg.SearchBudget(host.MemoryBudget);
        // Fits matching and output, but not retained context for all 1,024 lines.

        Assert.Equal(0, await tool.ExecuteAsync(host, budget, CancellationToken.None));
        if (expectedOutput.Length == 0)
            Assert.Empty(host.Appends);
        else
        {
            var append = Assert.Single(host.Appends);
            Assert.Equal(FileDescriptor.StdOut, append.Descriptor);
            Assert.Equal(System.Text.Encoding.UTF8.GetBytes(expectedOutput), append.Content);
        }
    }

    [Theory]
    [InlineData("0", 1)]
    [InlineData("2", 1)]
    [InlineData("2147483647", 2)]
    public async Task Rg_StandardInputBoundsRetainedLineMemory(string context, int expectedStatus)
    {
        var host = CreateRepeatedLineHost("\n"u8.ToArray(), 1024, []);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-C", context, "absent", "-")));
        const int SearchAllowanceBytes = 64 * 1024;
        host.MemoryBudget = new MemoryGovernor(SearchAllowanceBytes);
        using var budget = new Rg.SearchBudget(host.MemoryBudget);
        // Fits short context and streaming reads, but not all 1,024 retained lines.

        Assert.Equal(expectedStatus, await tool.ExecuteAsync(host, budget, CancellationToken.None));
        if (expectedStatus == 2)
        {
            var append = Assert.Single(host.Appends);
            Assert.Equal(FileDescriptor.StdErr, append.Descriptor);
            Assert.Equal("rg: Shared memory budget exhausted.\n"u8.ToArray(), append.Content);
        }
        else
            Assert.Empty(host.Appends);
    }

    private static TestOperationVisitor CreateRepeatedLineHost(byte[] line, int count, byte[] suffix)
    {
        var repeated = ReadResult.Success(line, [], reachedEoF: false);
        var final = suffix.Length == 0
            ? ReadResult.EndOfFile : ReadResult.Success(suffix, [], reachedEoF: true);
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            ReadLinesOverride = () => ValueTask.FromResult(count-- > 0 ? repeated : final)
        };
        // The queued first line supports non-consuming BOM lookahead. The override
        // supplies the remaining lines once that queued prefix has been consumed.
        count--;
        host.EnqueueByteReadResult(line, ByteReadResult.Success(line.Length, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        return host;
    }

    [Fact]
    public async Task Rg_StandardInputReleasesJsonMemory()
    {
        const int lineLength = 512;
        const int lineCount = 10_000;
        var content = new byte[lineLength * lineCount];
        Array.Fill(content, (byte)'x');
        for (var end = lineLength - 1; end < content.Length; end += lineLength)
            content[end] = (byte)'\n';
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(content);
        var result = await fileSystem.Host.RunAsync("rg --json x - | wc -l", CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("10000\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rg_ReportsOversizedFileLineAsToolError(bool blobBacked, bool trailingNewline)
    {
        const int AllowanceBytes = 8 * 1024 * 1024;
        var content = new byte[5 * 1024 * 1024];
        Array.Fill(content, (byte)'a');
        if (trailingNewline)
            content[^1] = (byte)'\n';
        var store = new MemoryStore();
        var blob = store[(await store.WriteAsync(content, CancellationToken.None)).Hash];
        await using var fileSystem = new RgTestHost(TreeSource.Source(blobBacked
            ? TreeSource.BlobFile("input.txt", content.Length, blob)
            : TreeSource.File("input.txt", content)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "--no-messages", "-F", "absent", "/input.txt")));

        using var budget = new Rg.SearchBudget(new MemoryGovernor(AllowanceBytes));
        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, budget, CancellationToken.None));
        Assert.Contains("memory budget", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_JsonMatchPreservesEscapingAndTerminator()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/a<é>.txt", "a<é>\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "--json", "-F", "a<é>", "/")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal("{\"type\":\"match\",\"path\":\"/a\\u003C\\u00E9\\u003E.txt\",\"line_number\":1,\"line\":\"a\\u003C\\u00E9\\u003E\\n\"}\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_JsonFilePreservesEscapingAndTerminator(bool matchingFilesOnly)
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/a<é>.txt", "hello\n");
        var invocation = matchingFilesOnly
            ? BuildInvocation("rg", "--json", "-l", "hello", "/")
            : BuildInvocation("rg", "--json", "--files", "/");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal("{\"type\":\"file\",\"path\":\"/a\\u003C\\u00E9\\u003E.txt\"}\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(OutputInputKind.Inline)]
    [InlineData(OutputInputKind.SmallBlob)]
    [InlineData(OutputInputKind.LargeBlob)]
    public async Task Rg_ReleasesLineAndMatchMemory(OutputInputKind kind)
    {
        await using var fileSystem = await OutputInputAsync(kind, new string('\n', 16_384));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "absent", "/input")));
        using var budget = new Rg.SearchBudget(new MemoryGovernor(2 * 1024 * 1024));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem.Host, budget, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_PendingLoadsShareAllowanceAndReleaseItOnRefusal()
    {
        const int FileBytes = 512 * 1024;
        // Leave discovery and pattern workspace alongside exactly two pending payloads.
        const int WorkspaceBytes = 64 * 1024;
        const long MemoryBudgetBytes = 2L * FileBytes + WorkspaceBytes;
        var content = new byte[FileBytes];
        Array.Fill(content, (byte)'\n');
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync(content, CancellationToken.None)).Hash], delayOpen: true);
        var source = TreeSource.Source(Enumerable.Range(0, 6)
            .Select(index => TreeSource.BlobFile($"{index}.txt", content.Length, blob)).ToArray());
        var governor = new MemoryGovernor(MemoryBudgetBytes);
        var host = new BasicShellHost(source, StandardShellTools.Registry, store, ShellCaptureLimits.Standard, governor);
        await host.FileTree.ListDirectoryAsync("/", CancellationToken.None);
        var baseline = governor.ReservedBytes;
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "absent", "/")));

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.Equal(2, await tool.ExecuteAsync(host, cancellation.Token));
        Assert.Contains("memory budget", host.StandardError.TextContent);
        Assert.Equal(2, blob.OpenCount);
        Assert.Equal(2, blob.CancelledOpenCount);
        Assert.Equal(baseline, governor.ReservedBytes);
    }

    [Theory]
    [InlineData("-Fo")]
    [InlineData("-o")]
    [InlineData("-Po")]
    public async Task Rg_StreamsDenseMatchesWithinTheRemainingAllowance(string options)
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/matches.txt", new string('a', 1024));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-I", options, "a", "/matches.txt")));
        using var budget = new Rg.SearchBudget(new MemoryGovernor(2 * 1024 * 1024));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, budget, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(string.Concat(Enumerable.Repeat("a\n", 1024)), fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(1024 * 1024, 'a', 1)]
    [InlineData(1024 * 1024 + 1, 'a', 2)]
    [InlineData(4096, '\n', 0)]
    [InlineData(4097, '\n', 2)]
    public async Task Rg_BoundsPatternFileBytesAndCount(int length, char value, int expectedExitCode)
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/patterns.txt", new string(value, length));
        await fileSystem.AddFileAsync("/input.txt", "hello\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "--no-messages", "-Ff", "/patterns.txt", "/input.txt")));

        Assert.Equal(expectedExitCode, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expectedExitCode == 2 ? "rg: patterns exceed the limit of 1MiB or 4096 patterns\n" : string.Empty,
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_SharesPatternLimitAcrossFiles()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/one.txt", new string('a', 512 * 1024));
        await fileSystem.AddFileAsync("/two.txt", new string('b', 512 * 1024 + 1));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-Ff", "/one.txt", "-f", "/two.txt", "/")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Contains("patterns exceed", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_RejectsOversizedInlinePatternBeforeEncoding()
    {
        await using var fileSystem = new RgTestHost();
        var tool = SearchTestTools.ParseRg(BuildInvocation("rg", "-F", new string('é', 512 * 1024 + 1), "/"));

        Assert.NotNull(tool);
        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Contains("patterns exceed", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_BoundsSmallBlobReadWhenMetadataUnderstatesSize()
    {
        var store = new MemoryStore();
        var blob = store[(await store.WriteAsync("hello\n"u8.ToArray(), CancellationToken.None)).Hash];
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("small.txt", 1, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", "/")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal("rg: file content exceeds its declared size\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_QuietAvoidsUnnecessarySmallLoads(bool delayOpen)
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("hello\n"u8.ToArray(), CancellationToken.None)).Hash], delayOpen);
        var source = TreeSource.Source(Enumerable.Range(0, 20)
            .Select(index => TreeSource.BlobFile($"{index}.txt", 6, blob)).ToArray());
        await using var fileSystem = new RgTestHost(source);
        await fileSystem.AddFileAsync("/inline.txt", "hello\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-q", "hello", "/")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(0, blob.OpenCount);
        Assert.Equal(0, blob.CancelledOpenCount);
    }

    [Fact]
    public async Task Rg_SearchesAllFilesWithBoundedPrefetch()
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("hello\n"u8.ToArray(), CancellationToken.None)).Hash], delayOpen: false);
        var source = TreeSource.Source(Enumerable.Range(0, 20)
            .Select(index => TreeSource.BlobFile($"{index}.txt", 6, blob)).ToArray());
        await using var fileSystem = new RgTestHost(source);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", "/")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(20, blob.OpenCount);
        Assert.Equal(Enumerable.Range(0, 20).Select(index => $"/{index}.txt:hello").Order(),
            fileSystem.GetOutput(FileDescriptor.StdOut).Split('\n', StringSplitOptions.RemoveEmptyEntries).Order());
    }

    [Fact]
    public async Task Rg_QuietAvoidsUnnecessaryLargeOpen()
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("hello\n"u8.ToArray(), CancellationToken.None)).Hash], delayOpen: true);
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("large.txt", 1024 * 1024, blob)));
        await fileSystem.AddFileAsync("/inline.txt", "hello\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-q", "hello", "/")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(0, blob.OpenCount);
        Assert.Equal(0, blob.CancelledOpenCount);
    }

}
