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
    [InlineData("[%10p][%-5s][%05s][%.1s]", "[         a][12   ][   12][1]")]
    [InlineData("[%5.3s][%.0s][%04d][%+5.3d]", "[   12][][0000][ +000]")]
    [InlineData("[%4y][%-3Y][%.0Y][%05y]", "[   f][f  ][][    f]")]
    [InlineData("[%6.4T@][%6.4T+]", "[  1700][  2023]")]
    [InlineData("[%#m][%05m][%6.4m]", "[0777][00777][  0777]")]
    public async Task WidthAndPrecisionApplyPerUseOfTheSameValue(string format, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "123456789012", DateTimeOffset.FromUnixTimeSeconds(1700000000));
        Assert.Equal(0, await Parse("a", "-printf", format).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.InRange(host.PathInfoBatches.Count, 1, 2);
    }

    [Fact]
    public async Task ReportPrecisionCountsBytesAndKeepsTruncatedUtf8()
    {
        var host = new MockFileSystem();
        host.AddFile("/éabc", "data");
        Assert.Equal(0, await Parse("éabc", "-fprintf", "report", "%3.2p|%-3.1f|%2s").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 32, 0xc3, 0xa9, 124, 0xc3, 32, 32, 124, 32, 52 }, host.ReadFileBytes("/report"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("%2147483648p")]
    [InlineData("%.99999999999p")]
    [InlineData("%5")]
    public async Task InvalidSizeCannotPublishAPartialRecord(string suffix)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");
        Assert.Equal(1, await Parse("a", "-printf", "prefix" + suffix).ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Contains("width or precision", host.GetOutput(FileDescriptor.StdErr));
    }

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
        Assert.Equal(field.Length * Repetitions, bytes.Length);
        for (var index = 0; index < Repetitions; index++)
            Assert.True(bytes.AsSpan(index * field.Length, field.Length).SequenceEqual(field));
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
    [InlineData("", "")]
    [InlineData("%%", "%")]
    [InlineData("%P", "")]
    [InlineData(@"x\c%F", "x")]
    [InlineData(@"\c%F", "")]
    [InlineData(@"\n\c%F", "\n")]
    [InlineData(@"\0", "\0")]
    [InlineData(@"\012", "\n")]
    [InlineData(@"\q\%p", "\\q\\%p")]
    [InlineData(@"\", "\\")]
    public async Task Formatting_PreservesEscapesAndTerminators(string format, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");

        Assert.Equal(0, await Parse("/a", "-printf", format).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task OctalEscapesEmitSingleBytes()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");

        Assert.Equal(0, await Parse("/a", "-printf", @"\101\777\000x").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 65, 255, 0, 120 }, host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task MissingSpecifierRejectsTheWholeRecord()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");

        Assert.Equal(1, await Parse("/a", "-printf", "prefix%").ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Contains("% at end", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("a", "a||.|a|a")]
    [InlineData("./a", "./a||.|./a|a")]
    [InlineData("/a", "/a|||/a|a")]
    [InlineData("d/", "d/||.|d/|d/")]
    [InlineData("d//", "d//||.|d//|d/")]
    public async Task PathFieldsRetainRelativeRoot(string root, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");
        host.AddDirectory("/d");
        Assert.Equal(0, await Parse(root, "-printf", "%p|%P|%h|%H|%f").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("%%s%%k%%t%%M%%T@%%m", "%s%k%t%M%T@%m")]
    [InlineData(@"ok\c%s%M%T@", "ok")]
    public async Task LiteralFieldsRequireNoMetadata(string format, string expected)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([new DirectoryEntry("child", FilePathKind.File)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(0, await Parse("dir", "-printf", format).ExecuteAsync(host, CancellationToken.None));
        Assert.Single(host.PathInfoRequests);
        Assert.Equal([expected, expected], host.Appends.Select(a => Encoding.UTF8.GetString(a.Content)));
    }

    [Fact]
    public async Task TimeFieldsUseFractionalSecondsEvenBeforeTheEpoch()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "", DateTimeOffset.UnixEpoch.AddTicks(-9999000));

        Assert.Equal(0, await Parse("/a", "-printf", "%T@ %TS %TT %t").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("-1.0001000000 59.0001000000 23:59:59.0001000000 Wed Dec 31 23:59:59.0001000000 1969",
            host.GetOutput(FileDescriptor.StdOut));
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
    [InlineData("/a -name absent -printf '%F'", "")]
    [InlineData("/a -printf before -exec echo middle {} \\; -printf after", "beforemiddle /a\nafter")]
    [InlineData("/a -printf before -print -printf after", "before/a\nafter")]
    public async Task Formatting_PreservesExpressionEvaluation(string arguments, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "")]);

        await using var result = await EndToEndHarness.RunScriptAsync("find " + arguments, tree);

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
