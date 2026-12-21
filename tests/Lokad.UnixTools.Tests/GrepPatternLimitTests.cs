using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public class GrepPatternLimitTests
{
    private const string LimitError = "grep: patterns exceed the limit of 1MiB or 4096 patterns\n";

    [Theory]
    [InlineData("-Fqe", "-x")]
    [InlineData("-Fqe-x")]
    [InlineData("-F", "--regexp", "-é")]
    [InlineData("-F", "-regexp", "-x")]
    [InlineData("-F", "-n", "-nregexp", "-x")]
    [InlineData("-F", "-n", "-nregexp=-x")]
    [InlineData("-F", "-qqe-x")]
    public void NormalizedOptionsParseWithoutCopyAllowance(params string[] textArguments)
    {
        var arguments = textArguments.Select(ShellValue.FromText).ToArray();
        var invocation = new CommandInvocation("grep", arguments, currentDirectory: ShellPath.Root, [], null, null, null);
        Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));
    }

    [Fact]
    public void OversizedPositionalPatternDoesNotCopyTheArgumentList()
    {
        var arguments = new ShellValue[65536];
        arguments[0] = ShellValue.FromText(new string('x', 1024 * 1024 + 1));
        var invocation = new CommandInvocation("grep", arguments, currentDirectory: ShellPath.Root, [], null, null, null);
        SearchTestTools.ParseGrep(new CommandInvocation("grep", [ShellValue.FromText("-F"), ShellValue.FromText("warmup")], currentDirectory: ShellPath.Root, [], null, null, null));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var tool = SearchTestTools.ParseGrep(invocation);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsType<Error>(tool);
        Assert.InRange(allocated, 0, 128 * 1024);
    }

    [Theory]
    [InlineData(0, 'x', 1)]
    [InlineData(1024 * 1024, 'x', 1)]
    [InlineData(1024 * 1024 + 1, 'x', 2)]
    [InlineData(4096, '\n', 0)]
    [InlineData(4097, '\n', 2)]
    public async Task PatternFiles_BoundBytesAndCountBeforeMatching(int length, char value, int expectedStatus)
    {
        var host = new MockFileSystem { MemoryBudget = new MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        host.AddFile("/patterns", new string(value, length));
        host.SetStandardInput("hello\n");
        var errorDescriptor = new FileDescriptor(42);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep", [ShellValue.FromText("-s"), ShellValue.FromText("-Ff"), ShellValue.FromText("/patterns")], currentDirectory: ShellPath.Root, [], stdErr: errorDescriptor, stdIn: null, stdOut: null)));

        Assert.Equal(expectedStatus, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expectedStatus == 2 ? LimitError : "", host.GetOutput(errorDescriptor));
        Assert.Equal(expectedStatus == 0 ? "hello\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        if (expectedStatus == 2)
            Assert.DoesNotContain(FileDescriptor.StdIn, host.ReadDescriptors);
    }

    [Theory]
    [InlineData("positional", 512 * 1024, 1)]
    [InlineData("positional", 512 * 1024 + 1, 2)]
    [InlineData("short", 512 * 1024, 1)]
    [InlineData("short", 512 * 1024 + 1, 2)]
    [InlineData("short-equals", 0, 1)]
    [InlineData("short-equals", 512 * 1024 - 1, 1)]
    [InlineData("short-equals", 512 * 1024, 2)]
    [InlineData("duplicate-prefix-equals", 0, 1)]
    [InlineData("duplicate-prefix-equals", 512 * 1024 - 1, 1)]
    [InlineData("duplicate-prefix-equals", 512 * 1024, 2)]
    [InlineData("long", 512 * 1024, 1)]
    [InlineData("long", 512 * 1024 + 1, 2)]
    [InlineData("single-dash-regexp", 512 * 1024, 1)]
    [InlineData("single-dash-regexp", 512 * 1024 + 1, 2)]
    [InlineData("single-dash-fixed", 512 * 1024, 1)]
    [InlineData("single-dash-fixed", 512 * 1024 + 1, 2)]
    [InlineData("duplicate-prefix-fixed", 512 * 1024, 1)]
    [InlineData("duplicate-prefix-fixed", 512 * 1024 + 1, 2)]
    [InlineData("duplicate-middle-include", 512 * 1024, 1)]
    [InlineData("duplicate-middle-include", 512 * 1024 + 1, 2)]
    [InlineData("single-dash-exclude", 512 * 1024, 1)]
    [InlineData("single-dash-exclude", 512 * 1024 + 1, 2)]
    [InlineData("grouped", 512 * 1024, 1)]
    [InlineData("grouped", 512 * 1024 + 1, 2)]
    public async Task InlinePatterns_BoundUtf8Bytes(string syntax, int characters, int expectedStatus)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("hello\n");
        var tool = ParsePattern(new string('é', characters));
        if (expectedStatus != 2)
        {
            Assert.IsType<Grep>(tool);
            // Check the real byte boundary at parse time, then match a small equivalent.
            tool = ParsePattern(new string('é', Math.Min(characters, 2)));
        }
        else
            Assert.IsType<Error>(tool);

        Assert.NotNull(tool);
        Assert.Equal(expectedStatus, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expectedStatus == 2 ? LimitError : "", host.GetOutput(FileDescriptor.StdErr));
        if (expectedStatus == 2)
            Assert.Equal(0, host.ReadCallCount);

        IShellTool? ParsePattern(string pattern)
        {
            string[] arguments = syntax switch
            {
                "short" => ["-F", "-e", pattern],
                "short-equals" => ["-F", "-e=" + pattern],
                "duplicate-prefix-equals" => ["-F", "-Fe=" + pattern],
                "long" => ["-F", "--regexp=" + pattern],
                "single-dash-regexp" => ["-F", "-regexp=" + pattern],
                "single-dash-fixed" => ["-fixed-strings", pattern],
                "duplicate-prefix-fixed" => ["-n", "-nfixed-strings", pattern],
                "duplicate-middle-include" => ["-F", "-ininclude", "*.txt", pattern],
                "single-dash-exclude" => ["-F", "-exclude", "*.tmp", pattern],
                "grouped" => ["-Fe" + pattern],
                _ => ["-F", pattern]
            };
            return SearchTestTools.ParseGrep(new CommandInvocation("grep", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null));
        }
    }

    [Theory]
    [InlineData(new[] { "-F", "-e" }, false)]
    [InlineData(new[] { "-F", "-e=" }, false)]
    [InlineData(new[] { "-F", "-Fe=" }, false)]
    [InlineData(new[] { "-F", "-n", "-ne=" }, false)]
    [InlineData(new[] { "-F", "--regexp=" }, false)]
    [InlineData(new[] { "-F", "-regexp=" }, false)]
    [InlineData(new[] { "-F", "-n", "-nregexp=" }, false)]
    [InlineData(new[] { "-Fe" }, false)]
    [InlineData(new[] { "-nnFe" }, false)]
    [InlineData(new[] { "-F", "-e" }, true)]
    [InlineData(new[] { "-F", "--regexp" }, true)]
    [InlineData(new[] { "-F", "-regexp" }, true)]
    [InlineData(new[] { "-F", "-n", "-nregexp" }, true)]
    [InlineData(new[] { "-nnFe" }, true)]
    [InlineData(new[] { "-F", "--" }, true)]
    [InlineData(new[] { "-fixed-strings", "--" }, true)]
    [InlineData(new[] { "-F", "-exclude=*.tmp", "--" }, true)]
    [InlineData(new[] { "-F", "-exclude", "*.tmp", "--" }, true)]
    [InlineData(new[] { "-n", "-nfixed-strings", "--" }, true)]
    [InlineData(new[] { "-F", "-n", "-nexclude=*.tmp", "--" }, true)]
    [InlineData(new[] { "-F", "-n", "-nexclude", "*.tmp", "--" }, true)]
    [InlineData(new[] { "-ininclude", "*.txt", "--" }, true)]
    [InlineData(new[] { "-F", "-ininclude", "*.txt", "--" }, true)]
    [InlineData(new[] { "-r", "-F", "-ininclude", "*.txt", "--" }, true)]
    public async Task InlinePatterns_RejectBeforeCopyingArguments(string[] options, bool separateValue)
    {
        // A leading '-' also exercises normalization of separate option-like values.
        var pattern = "-" + new string('x', 8 * 1024 * 1024);
        string[] arguments = separateValue ? [..options, pattern] : [..options[..^1], options[^1] + pattern];
        var invocation = new CommandInvocation("grep", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var host = new MockFileSystem();

        // Exclude parser initialization and the caller's input allocations from the measurement.
        SearchTestTools.ParseGrep(new CommandInvocation("grep", [ShellValue.FromText("-F"), ShellValue.FromText("warmup")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var tool = SearchTestTools.ParseGrep(invocation);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, 0, 512 * 1024);
        Assert.NotNull(tool);
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(LimitError, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PatternPrecheck_DoesNotTreatFileOperandsAsPatterns(bool emptyInlinePattern)
    {
        var file = "/" + new string('x', 1024 * 1024);
        string[] arguments = emptyInlinePattern
            ? ["--regexp=", file]
            : [file, "-f", "/patterns"];

        Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation("grep", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));
    }

    [Fact]
    public async Task RewrittenLongOptions_DoNotConsumeLaterFlagsOrLimitTheirValuesAsPatterns()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("NEEDLE\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep", [ShellValue.FromText("-ininclude"), ShellValue.FromText(new string('x', 1024 * 1024 + 1)), ShellValue.FromText("-in"), ShellValue.FromText("needle")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("1:NEEDLE\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PatternLimits_AreSharedAcrossInlineAndFileSources(bool inlineFirst, bool countLimit)
    {
        var first = countLimit ? "" : new string('x', 512 * 1024);
        var second = countLimit ? new string('\n', 4096) : new string('y', 512 * 1024 + 1);
        var host = new MockFileSystem();
        host.AddFile("/first", countLimit ? "\n" : first);
        host.AddFile("/second", second);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep", [ShellValue.FromText("-F"), ShellValue.FromText(inlineFirst ? "-e" : "-f"), ShellValue.FromText(inlineFirst ? first : "/first"), ShellValue.FromText("-f"), ShellValue.FromText("/second")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(LimitError, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.DoesNotContain(FileDescriptor.StdIn, host.ReadDescriptors);
    }

    [Fact]
    public async Task PatternFiles_StopOversizedInputWithBoundedReads()
    {
        var host = new MockFileSystem();
        host.AddFile("/patterns", new string('x', 8 * 1024 * 1024));
        host.BeforeReadBuffer = buffer => Assert.InRange(buffer, 1, 4096);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep", [ShellValue.FromText("-f"), ShellValue.FromText("/patterns")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(LimitError, host.GetOutput(FileDescriptor.StdErr));
        Assert.InRange(host.ReadCallCount, 1, 257);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    public async Task PatternLimits_IncludeFileSeparatorsInTheByteAllowance(int extraBytes, int expectedStatus)
    {
        var host = new MockFileSystem { MemoryBudget = new MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        host.AddFile("/patterns", new string('x', 512 * 1024 - 1 + extraBytes) + "\n");
        host.SetStandardInput("hello\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep", [ShellValue.FromText("-F"), ShellValue.FromText("-e"), ShellValue.FromText(new string('y', 512 * 1024)), ShellValue.FromText("-f"), ShellValue.FromText("/patterns")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(expectedStatus, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expectedStatus == 2 ? LimitError : "", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("x\n")]
    [InlineData("[\n")]
    public async Task PatternLimits_PrecedeDeduplicationAndCompilation(string pattern)
    {
        var host = new MockFileSystem();
        host.AddFile("/patterns", string.Concat(System.Linq.Enumerable.Repeat(pattern, 4097)));
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep", [ShellValue.FromText("-f"), ShellValue.FromText("/patterns")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(LimitError, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.DoesNotContain(FileDescriptor.StdIn, host.ReadDescriptors);
    }

    [Theory]
    [InlineData("", "hello\n", 1, "")]
    [InlineData("\n", "hello\n", 0, "hello\n")]
    [InlineData("needle\n", "needle\nother\n", 0, "needle\n")]
    [InlineData("needle", "needle\nother\n", 0, "needle\n")]
    [InlineData("needle\r\n", "needle\nneedle\r\n", 0, "needle\r\n")]
    public async Task PatternFiles_PreserveLfAndEmptyPatternSemantics(
        string patterns, string input, int expectedStatus, string expectedOutput)
    {
        var host = new MockFileSystem();
        host.AddFile("/patterns", patterns);
        host.SetStandardInput(input);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep", [ShellValue.FromText("-F"), ShellValue.FromText("-f"), ShellValue.FromText("/patterns")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(expectedStatus, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expectedOutput, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task PatternFiles_CloseOnCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/patterns", "needle\n");
        host.BeforeRead = cancellation.Cancel;
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep", [ShellValue.FromText("-f"), ShellValue.FromText("/patterns")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PatternFiles_ReturnTwoAndCloseOnReadFailure(bool partialRead)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueOpenFileDescriptor(3);
        var partial = partialRead ? "needle\n"u8.ToArray() : [];
        var error = new OperationError("Permission denied\n") { Kind = OperationErrorKind.PermissionDenied };
        host.EnqueueByteReadResult(partial, ByteReadResult.Failure(partial.Length, error, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep", [ShellValue.FromText("-f"), ShellValue.FromText("/patterns")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("grep: /patterns: Permission denied\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }
}
