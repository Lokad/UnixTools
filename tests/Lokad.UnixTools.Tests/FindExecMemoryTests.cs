using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class FindExecMemoryTests
{
    // Two path slots remain in a legal batch after the literal prefix.
    private static IEnumerable<ShellValue> TwoPathBatch()
    {
        yield return ShellValue.FromText("-exec");
        yield return ShellValue.FromText("capture");
        for (var index = 0; index < 65534; index++)
            yield return ShellValue.Empty;
        yield return ShellValue.FromText("{}");
        yield return ShellValue.FromText("+");
    }

    [Fact]
    public async Task ArgumentCount_IncludesLiteralsAndEveryPath()
    {
        var host = new MockFileSystem();
        string[] paths = ["/a", "/b", "/c"];
        foreach (var path in paths)
            host.AddFile(path, "");
        var tool = Assert.IsType<Find>(Find.TryParse(new CommandInvocation("find",
            [.. paths.Select(ShellValue.FromText), .. TwoPathBatch()], ShellPath.Root, [], null, null, null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(2, host.CommandInvocations.Count);
        Assert.Equal(65536, host.CommandInvocations[0].Arguments.Count);
        Assert.Equal(65535, host.CommandInvocations[1].Arguments.Count);
        Assert.Equal(paths, host.CommandInvocations.SelectMany(c => c.Arguments.Skip(65534)).Select(a => a.ToUtf8String()));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData('x')]
    [InlineData('界')]
    public async Task ArgumentBytes_BoundExpandedUtf16AndPreserveEveryPath(char value)
    {
        string[] paths = ["/" + value + "1", "/" + value + "2", "/" + value + "3"];
        var host = new MockFileSystem();
        foreach (var path in paths)
            host.AddFile(path, "");
        var literal = ShellValue.FromText(new string('x', 8 * 1024 * 1024 - "capture".Length - 6));
        var tool = Assert.IsType<Find>(Find.TryParse(new CommandInvocation("find",
            [.. paths.Select(ShellValue.FromText), ShellValue.FromText("-exec"), ShellValue.FromText("capture"),
                literal, ShellValue.FromText("{}"), ShellValue.FromText("+")], ShellPath.Root, [], null, null, null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(2, host.CommandInvocations.Count);
        Assert.Equal(3, host.CommandInvocations[0].Arguments.Count);
        Assert.All(host.CommandInvocations, command => Assert.Equal(literal, command.Arguments[0]));
        Assert.Equal(paths, host.CommandInvocations.SelectMany(c => c.Arguments.Skip(1)).Select(a => a.ToUtf8String()));
    }

    [Fact]
    public async Task RefusedPendingBatchDoesNotDispatchToRecoverMemory()
    {
        const int AllowanceBytes = 96 * 1024;
        const int PathCount = 200;
        const int PathCharacters = 100;
        var governor = new MemoryGovernor(AllowanceBytes);
        var host = new MockFileSystem { MemoryBudget = governor };
        var paths = Enumerable.Range(0, PathCount).Select(index => "/" + new string('x', PathCharacters) + index).ToArray();
        foreach (var path in paths)
            host.AddFile(path, "");
        var tool = Assert.IsType<Find>(Find.TryParse(new CommandInvocation("find",
            [.. paths.Select(ShellValue.FromText), .. new[] { "-exec", "capture", "{}", "+" }.Select(ShellValue.FromText)],
            currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        // The host command boundary translates this refusal into a nonzero exit status.
        await Assert.ThrowsAsync<MemoryBudgetExceededException>(() => tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.CommandInvocations);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OversizedSingleExpansion_ReportsAnErrorWithoutDispatch(bool countLimit)
    {
        var path = countLimit ? "/a" : "/" + new string('x', 8192);
        var placeholders = countLimit ? 65537 : 1024;
        var host = new MockFileSystem();
        host.AddFile(path, "");
        var errorDescriptor = new FileDescriptor(42);
        var tool = Assert.IsType<Find>(Find.TryParse(new CommandInvocation("find",
            [ShellValue.FromText(path), ShellValue.FromText("-exec"), ShellValue.FromText("capture"), .. Enumerable.Repeat("{}", placeholders).Select(ShellValue.FromText), ShellValue.FromText(";")], currentDirectory: ShellPath.Root, [], stdErr: errorDescriptor, stdIn: null, stdOut: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.CommandInvocations);
        Assert.Equal("find: -exec command exceeds the 65536-argument or 16 MiB UTF-16 argument limit\n",
            host.GetOutput(errorDescriptor));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Cancellation_DiscardsUnfinishedBatches()
    {
        var host = new MockFileSystem();
        foreach (var path in new[] { "/a", "/b", "/c", "/d" })
            host.AddFile(path, "");
        var tool = Assert.IsType<Find>(Find.TryParse(new CommandInvocation("find",
            [ShellValue.FromText("/a"), ShellValue.FromText("/b"), ShellValue.FromText("/c"), ShellValue.FromText("/d"), .. TwoPathBatch()], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));
        using var cancellation = new CancellationTokenSource();
        host.BeforeGetPathInfo = path =>
        {
            if (path.Path == "/d")
                cancellation.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Single(host.CommandInvocations);

        host.BeforeGetPathInfo = null;
        host.CommandInvocations.Clear();
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(2, host.CommandInvocations.Count);
        Assert.Equal<string>(["/a", "/b", "/c", "/d"], host.CommandInvocations.SelectMany(command => command.Arguments.Skip(65534)).Select(argument => argument.ToUtf8String()));
    }

    [Fact]
    public async Task FailedBatches_DoNotShortCircuitLaterActionsOrLoseTheFailureStatus()
    {
        var host = new MockFileSystem { CommandExitCode = 7 };
        foreach (var path in new[] { "/a", "/b", "/c", "/d" })
            host.AddFile(path, "");
        var tool = Assert.IsType<Find>(Find.TryParse(new CommandInvocation("find",
            [ShellValue.FromText("/a"), ShellValue.FromText("/b"), ShellValue.FromText("/c"), ShellValue.FromText("/d"), .. TwoPathBatch(), ShellValue.FromText("-exec"), ShellValue.FromText("after"), ShellValue.FromText("{}"), ShellValue.FromText("+")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));
        host.BeforeGetPathInfo = path =>
        {
            // The first batch has failed while visiting /c; its final batch succeeds.
            if (path.Path == "/d")
                host.CommandExitCode = 0;
        };

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal<string>(["capture", "capture", "after"], host.CommandInvocations.Select(command => command.CommandName));
        Assert.Equal<string>(["/a", "/b", "/c", "/d"], host.CommandInvocations[^1].Arguments.Select(argument => argument.ToUtf8String()));

        host.BeforeGetPathInfo = null;
        host.CommandExitCode = 0;
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
    }

    [Theory]
    [InlineData("+", 1)]
    [InlineData("\\;", 0)]
    public async Task FailureStatus_PreservesTheDifferenceBetweenBatchedAndPredicateExec(string terminator, int expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("find /input -exec sh -c 'exit 7' find-sh {} " + terminator,
            EndToEndHarness.BuildTree([("/input", "")]));

        Assert.Equal(expected, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
