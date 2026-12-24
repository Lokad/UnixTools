using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class UnzipTests
{
    [Fact]
    public async Task ListingUnmatchedDirectoryIsQuietAndClosesInput()
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            archive.CreateEntry(new string('a', 60_000) + "/");
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", bytes.ToArray());
        var filters = Enumerable.Repeat("absent", 2_000);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", ["-qql", "/archive.zip", ..filters])));

        Assert.Equal(11, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public void DirectorySelectionDoesNotCopyTheNameForEveryFilter()
    {
        var name = new string('a', 60_000) + "/";
        var filters = Enumerable.Repeat("absent", 2_000).ToArray();
        var selection = new ZipMemberSelection(filters, [], ignoreCase: false, CancellationToken.None);

        // Only the synchronous matcher is inside the per-thread measurement.
        var before = GC.GetAllocatedBytesForCurrentThread();
        var selected = selection.Select(name, CancellationToken.None);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.False(selected);
        Assert.InRange(allocated, 0, 8 * 1024 * 1024);
    }

    [Theory]
    [InlineData("data[1].txt", "data[[]1].txt")]
    [InlineData("data?.txt", "data[?].txt")]
    [InlineData("data*.txt", "data[*].txt")]
    public async Task Unzip_ExtractionCanSelectLiteralWildcardCharacters(string selected, string pattern)
    {
        var source = new MockFileSystem();
        source.AddFile("/" + selected, "selected");
        source.AddFile("/data1.txt", "unselected");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "/archive.zip", "/" + selected, "/data1.txt")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));
        var target = new MockFileSystem();
        target.AddFile("/archive.zip", source.ReadFileBytes("/archive.zip"));
        target.AddFile("/data1.txt", "keep");

        var extract = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "/archive.zip", pattern)));
        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));
        Assert.Equal("selected", target.ReadFile("/" + selected));
        Assert.Equal("keep", target.ReadFile("/data1.txt"));
    }

    [Theory]
    [InlineData("-p", "d/*.txt", 0, "BC")]
    [InlineData("-p", "*.txt", 0, "BC")]
    [InlineData("-p", "d", 11, "")]
    [InlineData("-qqt", "d/b.txt missing", 11, "")]
    [InlineData("-p", "d/b.txt missing", 11, "B")]
    [InlineData("-p", "d/* d/b.txt", 11, "BC")]
    [InlineData("-q", "d/* missing", 11, "")]
    public async Task MemberSelectionPreservesSuccessfulWork(string option, string filters, int status, string stdout)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var b = zip.CreateEntry("d/b.txt").Open()) b.Write("B"u8);
            using (var c = zip.CreateEntry("d/c.txt").Open()) c.Write("C"u8);
            using (var a = zip.CreateEntry("a").Open()) a.Write("A"u8);
        }
        var host = new MockFileSystem();
        host.AddFile("/t.zip", buffer.ToArray());
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation(
            "unzip", [option, "t.zip", ..filters.Split(' ')])));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        if (status == 11)
            Assert.Contains("filename not matched", host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        if (option == "-q")
        {
            Assert.Equal("B", host.ReadFile("/d/b.txt"));
            Assert.Equal("C", host.ReadFile("/d/c.txt"));
        }
        Assert.False(host.FileExists("/a"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("absent", 11, "")]
    [InlineData("*.txt", 0, "        0  01-02-2024 03:04   a.txt\n")]
    public async Task Unzip_ListChecksWholeNameAndReportsEmptySelection(string filter, int status, string output)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            archive.CreateEntry("a.txt").LastWriteTime = new DateTimeOffset(2024, 1, 2, 3, 4, 0, TimeSpan.Zero);
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", bytes.ToArray());

        var list = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-qql", "/archive.zip", filter)));
        Assert.Equal(status, await list.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("sub/", "/", "sub/")]
    [InlineData("sub/file", "/", "sub/file")]
    [InlineData("file", "./out", "./out")]
    public async Task Unzip_ReportsDirectoryCreationFailureWithOperandAndProviderDetail(string member, string destination, string context)
    {
        const string detail = "provider refused \r\n\n";
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            archive.CreateEntry(member);
        var host = new MockFileSystem
        {
            CreateDirectoryOverride = path => path.Path == "/"
                ? new DirectoryCreationResult.AlreadyExistsAsDirectory()
                : new DirectoryCreationResult.Failed(new OperationError(detail))
        };
        host.AddFile("/archive.zip", bytes.ToArray());
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "/archive.zip", "-d", destination)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal($"unzip: {context}: {detail}", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-qo")]
    [InlineData("-qBo")]
    [InlineData("-quo")]
    [InlineData("-qfo")]
    public async Task DestinationRequiresDirectoryTraversalBeforeWriting(string flags)
    {
        var host = ZipTestHelpers.Archive("a", "new"u8, 3, false);
        host.AddFile("/file", "regular");
        byte[] previous = [0xff, 0, 10];
        host.AddFile("/out/a", previous, DateTimeOffset.UnixEpoch);
        host.BeforeWritableOpen = _ => Assert.Fail("Unexpected file creation");
        host.BeforeFileTransfer = _ => Assert.Fail("Unexpected rename");
        host.BeforeDeleteFile = _ => Assert.Fail("Unexpected deletion");
        var command = UnixToolRegistry.All.Factories["unzip"](
            ZipTestHelpers.Invocation("unzip", flags, "t.zip", "-d", "file/../out"));

        Assert.NotEqual(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("file/../out", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(previous, host.ReadFileBytes("/out/a"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-quo")]
    [InlineData("-qBo")]
    public async Task ValidDestinationPreservesTraversalForNestedMembers(string flags)
    {
        var host = ZipTestHelpers.Archive("d/a", "new"u8, 3, false);
        host.AddDirectory("/base");
        var command = UnixToolRegistry.All.Factories["unzip"](
            ZipTestHelpers.Invocation("unzip", flags, "t.zip", "-d", "base/../out"));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("new", host.ReadFile("/out/d/a"));
        Assert.Contains(host.PathInfoBatches.SelectMany(batch => batch.Paths), p => p.Path == "/base/../out/d/a");
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ZipAndUnzip_UseStandardStreams()
    {
        var source = new MockFileSystem();
        source.AddFile("/input/a.txt", "alpha\n");

        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", "-", "/input/a.txt")));
        Assert.Equal(0, await zip.ExecuteAsync(source, CancellationToken.None));
        var archive = source.GetOutputBytes(FileDescriptor.StdOut);
        Assert.NotEmpty(archive);

        var target = new MockFileSystem();
        target.SetStandardInputBytes(archive);
        var unzip = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-")));

        Assert.Equal(0, await unzip.ExecuteAsync(target, CancellationToken.None));
        Assert.Equal("alpha\n", target.ReadFile("/input/a.txt"));
    }

    [Fact]
    public async Task Unzip_HelpPrintsUsage()
    {
        var fs = new MockFileSystem();
        var help = Assert.IsAssignableFrom<IShellTool>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "--help")));

        Assert.Equal(0, await help.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("Usage: unzip", fs.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("-q ", fs.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("-o ", fs.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Unzip_ExtractsFilesAndDirectories()
    {
        var source = new MockFileSystem();
        source.AddFile("/input/a.txt", "alpha\n");
        source.AddFile("/input/nested/b.txt", "bravo\n");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-r", "/archive.zip", "/input")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));

        var target = new MockFileSystem();
        target.AddFile("/archive.zip", source.ReadFileBytes("/archive.zip"));
        var extract = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "/archive.zip")));
        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));
        Assert.Equal("alpha\n", target.ReadFile("/input/a.txt"));
        Assert.Equal("bravo\n", target.ReadFile("/input/nested/b.txt"));
    }

    [Theory]
    [InlineData("-o --o", 1, "old")]
    [InlineData("-o --o -o", 0, "new")]
    [InlineData("-o -o --o", 0, "new")]
    [InlineData("-oo ---o", 1, "old")]
    [InlineData("-oo --o --o", 1, "old")]
    [InlineData("-o-o", 1, "old")]
    [InlineData("-o-", 0, "new")]
    [InlineData("-o- -o", 1, "old")]
    [InlineData("-o- -n", 0, "new")]
    [InlineData("--o", 1, "old")]
    [InlineData("--n -o", 0, "new")]
    [InlineData("-n -n --n", 1, "old")]
    [InlineData("-n --n -n", 0, "old")]
    [InlineData("-no --n", 0, "new")]
    [InlineData("-x -x -o", 0, "new")]
    [InlineData("-xx", 1, "old")]
    [InlineData("-o --", 0, "new")]
    public async Task OverwriteReversalsUseACountForOverwriteAndASwitchForSkip(string flags, int status, string content)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "t.zip", "a")));
        Assert.Equal(0, await zip.ExecuteAsync(host, CancellationToken.None));
        host.AddFile("/a", "old");
        host.SetStandardInput("y\n");
        host.BeforeDescriptorRead = descriptor => Assert.NotEqual(FileDescriptor.StdIn, descriptor);
        var unzip = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip",
            ["-qq", .. flags.Split(' '), "t.zip"])));
        Assert.Equal(status, await unzip.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(content, host.ReadFile("/a"));
        Assert.Equal(status == 1, host.GetOutput(FileDescriptor.StdErr).Length > 0);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-od--o")]
    [InlineData("-o -d --o")]
    [InlineData("--directory=--o -o")]
    public async Task ReversalsCannotComeFromValuesOrMemberPatterns(string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/--o", "new");
        host.AddFile("/a", "unselected");
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "t.zip", "--", "--o", "a")));
        Assert.Equal(0, await zip.ExecuteAsync(host, CancellationToken.None));
        var target = new MockFileSystem();
        target.AddFile("/t.zip", host.ReadFileBytes("/t.zip"));
        target.AddFile("/--o/--o", "old");
        var unzip = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip",
            [..flags.Split(' '), "t.zip", "--o"])));
        Assert.Equal(0, await unzip.ExecuteAsync(target, CancellationToken.None));
        Assert.Equal("new", target.ReadFile("/--o/--o"));
        Assert.False(target.FileExists("/--o/a"));
        Assert.Equal(0, target.OpenFileCount);
    }

    [Fact]
    public async Task Unzip_List_WritesMemberNames()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/a.txt", "alpha\n");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "/archive.zip", "/input/a.txt")));
        Assert.Equal(0, await create.ExecuteAsync(fs, CancellationToken.None));

        var list = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-l", "/archive.zip")));
        Assert.Equal(0, await list.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("input/a.txt\n", fs.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-o")]
    [InlineData("-qo")]
    [InlineData("-oq")]
    [InlineData("-q -o")]
    public async Task Unzip_ExplicitOverwriteReplacesOnlySelectedFiles(string options)
    {
        var source = new MockFileSystem();
        source.AddFile("/input/a.txt", "alpha\n");
        source.AddFile("/input/b.txt", "bravo\n");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-r", "/archive.zip", "/input")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));

        var target = new MockFileSystem();
        target.AddFile("/archive.zip", source.ReadFileBytes("/archive.zip"));
        target.AddFile("/destination/input/a.txt", "previous content is longer\n");
        var extract = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip",
            [..options.Split(' ', StringSplitOptions.RemoveEmptyEntries), "/archive.zip", "input/a.txt", "-d", "/destination"])));
        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));
        Assert.Equal("alpha\n", target.ReadFile("/destination/input/a.txt"));
        Assert.False(target.FileExists("/destination/input/b.txt"));
        Assert.False(target.FileExists("/input/a.txt"));
        Assert.Empty(target.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(target.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("/missing.zip")]
    [InlineData("/broken.zip")]
    public async Task Unzip_QuietOverwriteOptionsPreserveErrors(string archive)
    {
        var fs = new MockFileSystem();
        fs.AddFile("/broken.zip", [1, 2, 3, 4]);
        var extract = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-qo", archive)));

        Assert.Equal(1, await extract.ExecuteAsync(fs, CancellationToken.None));
        Assert.StartsWith("unzip: ", fs.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fs.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Unzip_Pipe_WritesSelectedMemberToStandardOutput()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/a.txt", "alpha\n");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "/archive.zip", "/input/a.txt")));
        Assert.Equal(0, await create.ExecuteAsync(fs, CancellationToken.None));

        var pipe = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-p", "/archive.zip", "input/a.txt")));
        Assert.Equal(0, await pipe.ExecuteAsync(fs, CancellationToken.None));
        Assert.Equal("alpha\n", fs.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Unzip_Test_ValidatesArchiveWithoutExtracting()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/a.txt", "alpha\n");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "/archive.zip", "/input/a.txt")));
        Assert.Equal(0, await create.ExecuteAsync(fs, CancellationToken.None));

        var test = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-t", "/archive.zip")));
        Assert.Equal(0, await test.ExecuteAsync(fs, CancellationToken.None));
    }

    [Fact]
    public async Task Unzip_Test_MalformedArchiveReturnsFailure()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/archive.zip", [1, 2, 3, 4]);
        var test = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-t", "/archive.zip")));
        Assert.Equal(1, await test.ExecuteAsync(fs, CancellationToken.None));
    }

    [Fact]
    public async Task Unzip_ReadFailureReturnsFailure()
    {
        var fs = new MockFileSystem
        {
            BeforeDescriptorRead = _ => throw new IOException("read failed")
        };
        fs.AddFile("/archive.zip", [1, 2, 3, 4]);
        var extract = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "/archive.zip")));
        Assert.Equal(1, await extract.ExecuteAsync(fs, CancellationToken.None));
    }

    [Fact]
    public async Task Unzip_Test_OnlyValidatesSelectedMembers()
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("good.txt").Open()))
                await writer.WriteAsync("valid");
            archive.CreateEntry("../unsafe.txt");
        }

        var fs = new MockFileSystem();
        fs.AddFile("/archive.zip", bytes.ToArray());
        var test = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-t", "/archive.zip", "good.txt")));
        Assert.Equal(0, await test.ExecuteAsync(fs, CancellationToken.None));
    }

    [Fact]
    public async Task Unzip_Extract_ReportsDirectoryCreationFailure()
    {
        var source = new MockFileSystem();
        source.AddFile("/input/a.txt", "alpha\n");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-r", "/archive.zip", "/input")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));

        var target = new MockFileSystem();
        target.AddFile("/archive.zip", source.ReadFileBytes("/archive.zip"));
        target.AddFile("/input", "not a directory");
        var extract = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "/archive.zip")));
        Assert.Equal(1, await extract.ExecuteAsync(target, CancellationToken.None));
    }

    [Fact]
    public async Task Unzip_ExtractRejectsUnsafeMember()
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(archive.CreateEntry("../outside.txt").Open()))
            await writer.WriteAsync("unsafe");

        var fs = new MockFileSystem();
        fs.AddFile("/archive.zip", bytes.ToArray());
        var extract = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-d", "/destination", "/archive.zip")));
        Assert.Equal(1, await extract.ExecuteAsync(fs, CancellationToken.None));
        Assert.False(fs.FileExists("/outside.txt"));
        Assert.False(fs.FileExists("/destination/outside.txt"));
    }
}
