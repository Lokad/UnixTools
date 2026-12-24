using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class StatTests
{
    [Theory]
    [InlineData("%%s\\t%n\\n", "%s\ta\n%s\tb\n", FilePathInfoRequest.Metadata)]
    [InlineData("%s\\t%n\\n", "1\ta\n2\tb\n", FilePathInfoRequest.MetadataWithExactSize)]
    public async Task RepeatedFormatAfterMissingInput(string format, string expected, FilePathInfoRequest request)
    {
        var budget = new Hosting.Memory.MemoryGovernor(256 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/a", "a");
        host.AddFile("/b", "ab");
        var tool = Parse("--printf", format, "missing", "a", "b");
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.All(host.PathInfoBatches, batch => Assert.Equal(request, batch.Request));
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("-c", "%q", "?\n")]
    [InlineData("--printf", "X%qY%04Q", "X?Y?")]
    public async Task UnknownDirectivesDoNotRequireMetadata(string option, string format, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "ab");
        Assert.Equal(0, await Parse(option, format, "a").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("%10s|%-10s|%010s|%.5s", "         2|2         |0000000002|00002")]
    [InlineData("%010.3s|%+s|%-10.3F|%08n", "       002|2|reg       |       a")]
    [InlineData("%N|%6N|%-6.2N", "'a'|   'a'|'a    ")]
    [InlineData("%.3Y|%.Y|%15.6Y", "1700000000.123|1700000000.123456700|1700000000.123456")]
    [InlineData("%+.0Y|%+.3Y|%.12Y", "+1700000000|+1700000000.123|1700000000.123456700000")]
    [InlineData("%5.3X|%-5.1Z", "    -|-    ")]
    public async Task Stat_FormatsWidthAndPrecisionByFieldType(string format, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "ab", DateTimeOffset.FromUnixTimeSeconds(1700000000).AddTicks(1234567));

        Assert.Equal(0, await Parse("--printf", format, "a").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Stat_SignedFractionsNearEpochAndOctalPermissions()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var metadata = new FileMetadata(0, DateTimeOffset.UnixEpoch.AddTicks(-1234567), FileAccessRights.Read,
            statusChangedAt: DateTimeOffset.UnixEpoch.AddTicks(1), accessedAt: DateTimeOffset.UnixEpoch,
            specialModeBits: null, ownershipMatch: null, identity: null);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, metadata));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Parse("-c%Y|%.0Y|%010.3Y|%.7X|%.7Z|%#a|%#.5a|%.s", "a");

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("-1|-1|-00000.123|0.0000000|0.0000001|0444|00444|\n",
            Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
    }

    [Theory]
    [InlineData("it's here", "\"it's here\"")]
    [InlineData("a'\"b", "'a'\\''\"b'")]
    [InlineData("a\u0085b", "'a'$'\\302\\205''b'")]
    public async Task Stat_QuotesTheOperandSpelling(string name, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/" + name, "");
        Assert.Equal(0, await Parse("-c%N", name).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Stat_StringPrecisionAndWidthCountBytes()
    {
        var host = new MockFileSystem();
        host.AddFile("/é", "");
        Assert.Equal(0, await Parse("--printf", "%2.1n", "é").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 32, 0xc3 }, host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Stat_ModificationTimeShowsHostTicksAndOffset()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var modified = DateTimeOffset.FromUnixTimeSeconds(1700000000).AddTicks(1234567).ToOffset(TimeSpan.FromMinutes(-210));
        var metadata = new FileMetadata(2, modified, FileAccessRights.Read, null, null, null, null, null);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, metadata));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(0, await Parse("-c%y", "a").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("2023-11-14 18:43:20.123456700 -0330\n", Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
    }

    [Theory]
    [InlineData(false, FilePathKind.SymbolicLink, null, "symbolic link")]
    [InlineData(true, FilePathKind.File, null, "regular file")]
    [InlineData(true, FilePathKind.File, 0L, "regular empty file")]
    [InlineData(true, FilePathKind.File, 4L, "regular file")]
    public async Task FinalLinkPolicyPreservesTraversalAndReportsKnownSize(
        bool follow, FilePathKind kind, long? size, string expected)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var metadata = new FileMetadata(size, DateTimeOffset.UnixEpoch, FileAccessRights.Read,
            null, null, null, null, null);
        host.EnqueuePathInfo(new FilePathInfo(kind, metadata));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = follow ? Parse("-LL", "--dereference", "-c%F", "dir/../link")
            : Parse("-c%F", "dir/../link");
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var lookup = Assert.Single(host.PathInfoRequests);
        Assert.Equal("/dir/../link", lookup.Path);
        Assert.Equal(follow ? FileLinkFollowing.Follow : FileLinkFollowing.NoFollow, lookup.LinkFollowing);
        Assert.Equal(expected + "\n", Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
    }

    [Theory]
    [InlineData("-c", null, false, "-|-\n")]
    [InlineData("-c", null, true, "-|-\n")]
    [InlineData("--printf", null, true, "-|-")]
    [InlineData("-c", 0, true, "0|1970-01-01 02:00:00.000000000 +0200\n")]
    [InlineData("--printf", 1, false, "1|1970-01-01 02:00:01.000000000 +0200")]
    public async Task OptionalTimes_DistinguishUnknownFromKnownEpoch(
        string option, int? seconds, bool hasOtherTime, string expected)
    {
        var modifiedAt = DateTimeOffset.UnixEpoch.AddDays(2);
        DateTimeOffset? otherTime = hasOtherTime ? DateTimeOffset.UnixEpoch.AddDays(1) : null;
        DateTimeOffset? requestedTime = seconds is { } value
            ? DateTimeOffset.UnixEpoch.AddSeconds(value).ToOffset(TimeSpan.FromHours(2)) : null;
        foreach (var access in new[] { true, false })
        {
            var metadata = new FileMetadata(0, modifiedAt, FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute,
                access ? otherTime : requestedTime, access ? requestedTime : otherTime, null, null, identity: null);
            Assert.Equal(requestedTime, access ? metadata.AccessedAt : metadata.StatusChangedAt);
            var host = new TestOperationVisitor([]) { RecordAppends = true };
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, metadata));
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

            Assert.Equal(0, await Parse(option, access ? "%X|%x" : "%Z|%z", "/file").ExecuteAsync(host, CancellationToken.None));

            var append = Assert.Single(host.Appends);
            Assert.Equal(FileDescriptor.StdOut, append.Descriptor);
            Assert.Equal(expected, Encoding.UTF8.GetString(append.Content));
        }
    }

    [Theory]
    [InlineData("-c")]
    [InlineData("--printf")]
    public async Task RepeatedNames_StreamCompleteOutputInBoundedWrites(string option)
    {
        const int Repetitions = 2048;
        var path = string.Concat(Enumerable.Repeat("./", 256)) + "報告😀";
        var format = string.Concat(Enumerable.Repeat("%n", Repetitions));
        var host = new MockFileSystem();
        host.AddFile("/報告😀", "");
        var opened = await host.OpenWritableFileAsync(new FilePathLookup(new ShellPath("/out"), FileLinkFollowing.Follow), WritableFileOpenMode.WriteTruncate, FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, CancellationToken.None);
        var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
        var tool = Assert.IsType<Stat>(Stat.TryParse(new CommandInvocation(
            "stat", [ShellValue.FromText(option), ShellValue.FromText(format), ShellValue.FromText(path)], currentDirectory: ShellPath.Root, [], FileDescriptor.StdIn, descriptor, FileDescriptor.StdErr)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        await host.CloseDescriptorAsync(descriptor);

        var bytes = host.ReadFileBytes("/out");
        var name = Encoding.UTF8.GetBytes(path);
        Assert.Equal(name.Length * Repetitions + (option == "-c" ? 1 : 0), bytes.Length);
        for (var index = 0; index < Repetitions; index++)
            Assert.True(bytes.AsSpan(index * name.Length, name.Length).SequenceEqual(name));
        if (option == "-c")
            Assert.Equal((byte)'\n', bytes[^1]);
        Assert.InRange(host.MaximumOpenFileAppendLength, 1, 64 * 1024);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("-t", false)]
    [InlineData("-c", false)]
    [InlineData("--printf", false)]
    [InlineData("", true)]
    [InlineData("-t", true)]
    [InlineData("-c", true)]
    [InlineData("--printf", true)]
    public async Task OutputClosure_StopsFormattingAndLaterOperands(string option, bool appendFailed)
    {
        var path = string.Concat(Enumerable.Repeat("./", 1024)) + "a";
        var format = string.Concat(Enumerable.Repeat("%n", 1024));
        string[] arguments = option is "-c" or "--printf"
            ? [option, format, path, "/must-not-stat"]
            : option.Length == 0 ? [path, "/must-not-stat"] : [option, path, "/must-not-stat"];
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        // A second metadata lookup or output write would exhaust the queued results.
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File,
            new FileMetadata(0, DateTimeOffset.UnixEpoch, FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, statusChangedAt: null, accessedAt: null, specialModeBits: null, ownershipMatch: null, identity: null)));
        host.EnqueueAppendResult(!appendFailed
            ? DescriptorWriteResult.Closed
            : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (appendFailed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var output = new FileDescriptor(8);
        var error = new FileDescriptor(9);
        var tool = Assert.IsType<Stat>(Stat.TryParse(new CommandInvocation(
            "stat", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], FileDescriptor.StdIn, output, error)));

        Assert.Equal(appendFailed ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(output, host.Appends[0].Descriptor);
        Assert.InRange(host.Appends[0].Content.Length, 1, 64 * 1024);
        Assert.Equal(!appendFailed ? 1 : 2, host.Appends.Count);
        if (appendFailed)
        {
            Assert.Equal(error, host.Appends[1].Descriptor);
            Assert.Equal("stat: Write failed\n"u8.ToArray(), host.Appends[1].Content);
        }
    }

    [Theory]
    [InlineData("-c", "%1048577s", "stat: field width or precision exceeds 1048576\n")]
    [InlineData("--printf", "%.9999999999999Y", "stat: field width or precision exceeds 1048576\n")]
    [InlineData("-c", "%W", "'%W' is not supported on this system.\n")]
    [InlineData("--printf", "%m", "'%m' is not supported on this system.\n")]
    [InlineData("-c", "%", "dangling '%' in format\n")]
    [InlineData("--printf", "%", "dangling '%' in format\n")]
    public async Task InvalidFormat_EmitsNoPartialRecordAndPreservesPathErrors(
        string option, string suffix, string diagnostic)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");
        var format = new string('x', 70_000) + "%n" + suffix;
        var tool = Parse(option, format, "/missing", "/a", "/a");

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("stat: cannot stat /missing: No such file or directory\n" + diagnostic + diagnostic,
            host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-c")]
    [InlineData("--printf")]
    public async Task UnicodeAndEscapes_SurviveOutputBoundaries(string option)
    {
        var host = new MockFileSystem();
        host.AddFile("/報告😀", "");
        var prefix = new string('x', 65_533);
        var format = prefix + "😀|" + @"\😀|\%n|%n|\q|\0|\r|\t|\n|\";
        var expected = prefix + (option == "--printf"
            ? "😀|😀|%n|/報告😀|q|\0|\r|\t|\n|\\"
            : "😀|\\😀|\\/報告😀|/報告😀|\\q|\\0|\\r|\\t|\\n|\\\n");

        Assert.Equal(0, await Parse(option, format, "/報告😀").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task DefaultFormat_PreservesLayout()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "abc", DateTimeOffset.UnixEpoch);

        Assert.Equal(0, await Parse("/a").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("  File: /a\n  Size: 3\n  Type: regular file\nAccess: (-rwxrwxrwx/777)\n"
            + "Owner: lokad:lokad\nAccess: -\n"
            + "Modify: 1970-01-01 00:00:00.000000000 +0000\nChange: -\n",
            host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task CancellationBeforeFormatting_DoesNotWriteOutput()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { BeforeGetPathInfo = _ => cancellation.Cancel() };
        host.AddFile("/a", "");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Parse("-c", "%n", "/a").ExecuteAsync(host, cancellation.Token));

        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    private static Stat Parse(params string[] arguments) =>
        Assert.IsType<Stat>(Stat.TryParse(new CommandInvocation("stat", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], null, null, null)));
}
