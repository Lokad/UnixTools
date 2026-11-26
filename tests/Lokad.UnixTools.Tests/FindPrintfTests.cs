using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class FindPrintfTests
{
    [Theory]
    [InlineData("%p")]
    [InlineData("%f")]
    [InlineData("%h")]
    [InlineData("%H")]
    [InlineData("%P")]
    public async Task RepeatedPaths_StreamCompleteOutputInBoundedWrites(string directive)
    {
        const int Repetitions = 1024;
        var root = "/" + new string('x', 1024) + "😀";
        var name = new string('y', 1024) + "報告";
        var path = root + "/" + name;
        var host = new MockFileSystem();
        host.AddFile(path, "");
        var opened = await host.OpenWritableFileAsync(new FilePathLookup(new ShellPath("/out"), FileLinkFollowing.Follow), WritableFileOpenMode.WriteTruncate, FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, CancellationToken.None);
        var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
        var format = string.Concat(Enumerable.Repeat(directive, Repetitions));
        var tool = Assert.IsType<Find>(Find.TryParse(new CommandInvocation("find",
            [ShellValue.FromText(root), ShellValue.FromText("-mindepth"), ShellValue.FromText("1"), ShellValue.FromText("-maxdepth"), ShellValue.FromText("1"), ShellValue.FromText("-printf"), ShellValue.FromText(format)], currentDirectory: ShellPath.Root, [],
            FileDescriptor.StdIn, descriptor, FileDescriptor.StdErr)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        await host.CloseDescriptorAsync(descriptor);

        var field = Encoding.UTF8.GetBytes(directive switch
        {
            "%p" => path,
            "%f" or "%P" => name,
            _ => root
        });
        var bytes = host.ReadFileBytes("/out");
        Assert.Equal(field.Length * Repetitions + 1, bytes.Length);
        for (var index = 0; index < Repetitions; index++)
            Assert.True(bytes.AsSpan(index * field.Length, field.Length).SequenceEqual(field));
        Assert.Equal((byte)'\n', bytes[^1]);
        Assert.InRange(host.MaximumOpenFileAppendLength, 1, 64 * 1024);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false, false, FilePathKind.Directory)]
    [InlineData(false, true, FilePathKind.File)]
    [InlineData(true, false, FilePathKind.Directory)]
    [InlineData(true, true, FilePathKind.File)]
    public async Task OutputClosure_StopsFormattingActionsAndLaterOperands(
        bool appendFailed, bool largeRecord, FilePathKind kind)
    {
        var path = "/" + new string('x', 2048);
        var format = largeRecord ? string.Concat(Enumerable.Repeat("%p", 1024)) : "ok";
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        // Any later lookup, output write or command dispatch exhausts the queued results.
        host.EnqueuePathInfo(new FilePathInfo(kind,
            new FileMetadata(0, DateTimeOffset.UnixEpoch, FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, statusChangedAt: null, accessedAt: null, specialModeBits: null, ownershipMatch: null, identity: null)));
        host.EnqueueAppendResult(!appendFailed
            ? DescriptorWriteResult.Closed
            : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (appendFailed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var output = new FileDescriptor(8);
        var error = new FileDescriptor(9);
        var tool = Assert.IsType<Find>(Find.TryParse(new CommandInvocation("find",
            [ShellValue.FromText(path), ShellValue.FromText("/must-not-stat"), ShellValue.FromText("-maxdepth"), ShellValue.FromText("1"), ShellValue.FromText("-exec"), ShellValue.FromText("pending"), ShellValue.FromText("{}"), ShellValue.FromText("+"),
                ShellValue.FromText("-printf"), ShellValue.FromText(format), ShellValue.FromText("-exec"), ShellValue.FromText("after"), ShellValue.FromText("{}"), ShellValue.FromText(";")], currentDirectory: ShellPath.Root, [], FileDescriptor.StdIn, output, error)));

        Assert.Equal(appendFailed ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.CommandNames);
        Assert.Equal(output, host.Appends[0].Descriptor);
        Assert.InRange(host.Appends[0].Content.Length, 1, 64 * 1024);
        Assert.Equal(!appendFailed ? 1 : 2, host.Appends.Count);
        if (appendFailed)
        {
            Assert.Equal(error, host.Appends[1].Descriptor);
            Assert.Equal("find: Write failed\n"u8.ToArray(), host.Appends[1].Content);
        }
    }

    [Theory]
    [InlineData("%F")]
    [InlineData("%Tq")]
    public async Task InvalidFormat_EmitsNoPartialRecord(string suffix)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");
        var format = new string('x', 70_000) + "%p" + suffix;

        Assert.Equal(1, await Parse("/a", "-printf", format).ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal($"'{suffix}' is not supported on this system.\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("", "\n")]
    [InlineData("%", "%\n")]
    [InlineData("%%", "%\n")]
    [InlineData("%P", "\n")]
    [InlineData(@"x\c%F", "x\n")]
    [InlineData(@"\c%F", "\n")]
    [InlineData(@"\n\c%F", "\n")]
    [InlineData(@"\0", "\0")]
    [InlineData(@"\012", "\u000012\n")]
    [InlineData(@"\101\777", "Aǿ\n")]
    [InlineData(@"\q\%p", "\\q\\%p\n")]
    [InlineData(@"\", "\\\n")]
    public async Task Formatting_PreservesEscapesAndTerminators(string format, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");

        Assert.Equal(0, await Parse("/a", "-printf", format).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Unicode_SurvivesLiteralAndOutputBoundaries()
    {
        var host = new MockFileSystem();
        host.AddFile("/報告😀", "");
        var prefix = new string('x', 65_533);
        var format = prefix + @"😀|\😀|%p|\n";

        Assert.Equal(0, await Parse("/報告😀", "-printf", format).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(prefix + "😀|\\😀|/報告😀|\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("/missing -printf '%F'", "")]
    [InlineData("/a -name absent -printf '%F'", "")]
    [InlineData("/a -printf before -exec echo middle {} \\; -printf after", "before\nmiddle /a\nafter\n")]
    [InlineData("/a -printf before -print -printf after", "before\n/a\nafter\n")]
    public async Task Formatting_PreservesExpressionEvaluation(string arguments, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "")]);

        var result = await EndToEndHarness.RunScriptAsync("find " + arguments, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task CancellationBeforeFormatting_DoesNotWriteOutput()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { BeforeGetPathInfo = _ => cancellation.Cancel() };
        host.AddFile("/a", "");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Parse("/a", "-maxdepth", "0", "-printf", "%p").ExecuteAsync(host, cancellation.Token));

        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    private static Find Parse(params string[] arguments) =>
        Assert.IsType<Find>(Find.TryParse(new CommandInvocation("find", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], null, null, null)));
}
