using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class XargsTests
{
    [Theory]
    [InlineData("quoted")]
    [InlineData("delimited")]
    [InlineData("replacement")]
    public async Task Xargs_RefusesUnfundedArgumentsAndReleasesTheirScope(string mode)
    {
        const long MemoryBudgetBytes = 512 * 1024;
        const int ShortArgumentCount = 65536;
        const int ReplacementInputBytes = 50 * 1024;
        var governor = new MemoryGovernor(MemoryBudgetBytes);
        var host = new MockFileSystem { MemoryBudget = governor };
        host.SetStandardInput(mode switch
        {
            "replacement" => new string('x', ReplacementInputBytes),
            "delimited" => string.Concat(Enumerable.Repeat("x\0", ShortArgumentCount)),
            _ => string.Concat(Enumerable.Repeat("x ", ShortArgumentCount))
        });
        string[] args = mode switch
        {
            "replacement" => ["-I", "{}", "echo", "{}{}{}{}{}{}{}{}"],
            "delimited" => ["-0", "echo"],
            _ => ["echo"]
        };
        var invocation = new CommandInvocation("xargs", args.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(invocation));

        await Assert.ThrowsAsync<MemoryBudgetExceededException>(() => tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.CommandInvocations);
        // Raw input, parsed arguments and replacement storage all end with this invocation.
        using var next = governor.Reserve(MemoryBudgetBytes);
    }

    [Fact]
    public async Task Xargs_ReleasesReplacementStorageAfterEachCommand()
    {
        const long MemoryBudgetBytes = 64 * 1024;
        const int CommandCount = 32;
        const int TemplateBytes = 8 * 1024;
        var governor = new MemoryGovernor(MemoryBudgetBytes);
        var host = new MockFileSystem { MemoryBudget = governor };
        host.SetStandardInput(string.Concat(Enumerable.Repeat("x\n", CommandCount)));
        var invocation = new CommandInvocation("xargs",
            new[] { "-I", "{}", "echo", new string('a', TemplateBytes) + "{}" }.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(CommandCount, host.CommandInvocations.Count);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        using var next = governor.Reserve(MemoryBudgetBytes / 2);
    }

    [Theory]
    [InlineData("-0")]
    [InlineData("-d\\n")]
    public async Task Xargs_BoundsInputBeforeParsing(string option)
    {
        const long MemoryBudgetBytes = 64 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        host.SetStandardInputBytes(new byte[64 * 1024]);
        var maximumRequest = 0;
        var requestedBytes = 0;
        host.BeforeReadBuffer = buffer =>
        {
            maximumRequest = Math.Max(maximumRequest, buffer);
            requestedBytes += buffer;
        };
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", [ShellValue.FromText(option), ShellValue.FromText("echo")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAsync<MemoryBudgetExceededException>(() => tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.CommandInvocations);
        Assert.InRange(host.ReadCallCount, 1, 8);
        Assert.Equal(8192, maximumRequest);
        Assert.InRange(requestedBytes, 8192, 64 * 1024);
    }

    [Theory]
    [InlineData("blank")]
    [InlineData("null")]
    [InlineData("line")]
    [InlineData("delimiter")]
    public async Task Xargs_BoundsInputItemCount(string mode)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(string.Concat(Enumerable.Repeat(mode == "null" ? "\0" : "x\n", 65537)));
        string[] args = mode switch
        {
            "null" => ["-0", "echo"],
            "line" => ["-I", "{}", "echo", "{}"],
            "delimiter" => ["-d", "\\n", "echo"],
            _ => ["echo"]
        };
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", args.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("xargs: input exceeds the 65536-item limit\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.CommandInvocations);
    }

    [Fact]
    public async Task Xargs_AcceptsItemCountAtTheLimit()
    {
        var host = new MockFileSystem();
        host.SetStandardInput(new string('\0', 65536));
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", [ShellValue.FromText("-0"), ShellValue.FromText("echo")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(65536, Assert.Single(host.CommandInvocations).Arguments.Count);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Xargs_BoundsInitialArgumentsBeforeReading(bool count)
    {
        string[] args = count ? Enumerable.Repeat("x", 65537).ToArray() : ["echo", new string('x', 8 * 1024 * 1024)];
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Xargs.TryParse(new CommandInvocation("xargs", args.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(count ? "65536-argument limit" : "UTF-16 argument limit", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.CommandInvocations);
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Xargs_BoundsCompleteGeneratedCommand(bool replacement)
    {
        var host = new MockFileSystem();
        // The unguarded command would contain only slightly more than 8 Mi UTF-16 units.
        var item = new string('x', 4 * 1024 * 1024);
        host.SetStandardInput(replacement ? item : item + "\0" + item);
        string[] args = replacement ? ["-I", "{}", "echo", "{}", "{}"] : ["-0", "echo"];
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", args.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("UTF-16 argument limit", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.CommandInvocations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Xargs_AcceptsGeneratedTextAtTheUtf16Limit(bool replacement)
    {
        const int characters = 8 * 1024 * 1024 - 4; // Reserve the command name, "echo".
        var host = new MockFileSystem();
        host.SetStandardInput(new string('é', replacement ? characters / 2 : characters));
        string[] args = replacement ? ["-I", "{}", "echo", "{}{}"] : ["-0", "echo"];
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", args.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(characters, Assert.Single(Assert.Single(host.CommandInvocations).Arguments).ToUtf8String().Length);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Xargs_CountsInitialArgumentsInGeneratedCommands()
    {
        var host = new MockFileSystem();
        host.SetStandardInput(new string('\0', 65536));
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", [ShellValue.FromText("-0"), ShellValue.FromText("echo"), ShellValue.FromText("prefix")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("65536-argument limit", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.CommandInvocations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Xargs_ExecutesEarlierCommandsBeforeBuildingAnOversizedLaterCommand(bool replacement)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a\n" + new string('x', (replacement ? 4 : 8) * 1024 * 1024));
        string[] args = replacement ? ["-I", "{}", "echo", "{}{}"] : ["-n", "1", "echo"];
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", args.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(replacement ? "aa" : "a", Assert.Single(Assert.Single(host.CommandInvocations).Arguments).ToUtf8String());
        Assert.Contains("UTF-16 argument limit", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("aa", "aaaaa", "xy\0", "xyxya")]
    [InlineData("aa", "aaaaa", "\0", "a")]
    [InlineData("{}", "{}:{}", "🚀\0", "🚀:🚀")]
    public async Task Xargs_ReplacementPreflightPreservesOrdinalReplacement(string placeholder, string template, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", [ShellValue.FromText("-0"), ShellValue.FromText("-I"), ShellValue.FromText(placeholder), ShellValue.FromText("echo"), ShellValue.FromText(template)], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, Assert.Single(Assert.Single(host.CommandInvocations).Arguments).ToUtf8String());
    }

    [Theory]
    [InlineData(",", 44)]
    [InlineData("\\n", 10)]
    [InlineData("\\t", 9)]
    [InlineData("\\r", 13)]
    [InlineData("\\a", 7)]
    [InlineData("\\b", 8)]
    [InlineData("\\f", 12)]
    [InlineData("\\v", 11)]
    [InlineData("\\\\", 92)]
    [InlineData("\\012", 10)]
    [InlineData("\\x0A", 10)]
    [InlineData("\\0", 0)]
    [InlineData("\\377", 255)]
    public async Task Xargs_DecodesByteDelimiter(string delimiter, byte separator)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([(byte)'a', separator, (byte)'b', separator]);
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", [ShellValue.FromText("-d"), ShellValue.FromText(delimiter), ShellValue.FromText("echo")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(["a", "b"], Assert.Single(host.CommandInvocations).Arguments.Select(argument => argument.ToUtf8String()));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Xargs_ExplicitDelimiterPreservesItemsWhileBatching()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("\n leading space \nowner's\".cs\nback\\slash\r\n\ncafé");
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", [ShellValue.FromText("-d"), ShellValue.FromText("\\n"), ShellValue.FromText("-n"), ShellValue.FromText("2"), ShellValue.FromText("echo"), ShellValue.FromText("prefix")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Collection(host.CommandInvocations,
            command => Assert.Equal(["prefix", "", " leading space "], command.Arguments.Select(argument => argument.ToUtf8String())),
            command => Assert.Equal(["prefix", "owner's\".cs", "back\\slash\r"], command.Arguments.Select(argument => argument.ToUtf8String())),
            command => Assert.Equal(["prefix", "", "café"], command.Arguments.Select(argument => argument.ToUtf8String())));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-0", "-d,", "a,b")]
    [InlineData("--delimiter=,", "--null", "a\0b")]
    [InlineData("-d,", @"-d\x", "a\0b")]
    [InlineData("-d,", @"-d\nX", "a\nb")]
    [InlineData("-d;", "--delimiter=,", "a,b")]
    public async Task Xargs_LastExplicitDelimiterWins(string first, string last, string input)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", [ShellValue.FromText(first), ShellValue.FromText(last), ShellValue.FromText("echo")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(["a", "b"], Assert.Single(host.CommandInvocations).Arguments.Select(argument => argument.ToUtf8String()));
    }

    [Theory]
    [InlineData("-dXX")]
    [InlineData("-dXX -d:")]
    [InlineData("-d: --delimiter=XX")]
    public async Task BadDelimiterCannotBeOverridden(string flags)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Xargs.TryParse(BuildInvocation("xargs", [.. flags.Split(' '), "echo"])));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("XX", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.CommandInvocations);
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("é")]
    [InlineData("\\q")]
    [InlineData("\\08")]
    [InlineData("\\x100")]
    [InlineData("\\400")]
    public async Task Xargs_InvalidDelimiterFailsBeforeReading(string delimiter)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(Xargs.TryParse(new CommandInvocation("xargs", [ShellValue.FromText("--delimiter"), ShellValue.FromText(delimiter), ShellValue.FromText("echo")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal($"xargs: invalid argument for --delimiter -- {delimiter}\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.CommandInvocations);
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-d")]
    [InlineData("--delimiter")]
    public async Task Xargs_MissingDelimiterFailsBeforeReading(string option)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(Xargs.TryParse(new CommandInvocation("xargs", [ShellValue.FromText(option)], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("requires an argument", host.GetOutput(FileDescriptor.StdErr));
        Assert.EndsWith("Try 'xargs --help' for more information.\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.CommandInvocations);
        Assert.Equal(0, host.ReadCallCount);
    }

    [Fact]
    public async Task Xargs_DoesNotExecuteOnInputReadFailure()
    {
        var host = new MockFileSystem();
        var invocation = new CommandInvocation("xargs", [ShellValue.FromText("echo")], currentDirectory: ShellPath.Root, [], new FileDescriptor(99), FileDescriptor.StdOut, FileDescriptor.StdErr);
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("xargs: Bad file descriptor\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.CommandInvocations);
    }

    [Fact]
    public async Task Xargs_DoesNotLaunchAccumulatedItemsAfterReadFailure()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueByteReadResult("one\0"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: false));
        host.EnqueueByteReadResult(new byte[] { 0xff }, ByteReadResult.Failure(1, error: new OperationError("read error\n"), reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var invocation = new CommandInvocation("xargs", [ShellValue.FromText("-0"), ShellValue.FromText("echo")],
            currentDirectory: ShellPath.Root, [], new FileDescriptor(71), FileDescriptor.StdOut, FileDescriptor.StdErr);
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.CommandNames);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task Xargs_PropagatesInputCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { BeforeRead = cancellation.Cancel };
        host.SetStandardInput("x");
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", [ShellValue.FromText("echo")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Empty(host.CommandInvocations);
    }
}
