using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Theory]
    [InlineData("data[1].txt")]
    [InlineData("data?.txt")]
    [InlineData("data*.txt")]
    public async Task Tar_ExtractionFiltersKeepWildcardCharactersLiteral(string selected)
    {
        var source = new MockFileSystem();
        source.AddFile("/" + selected, "selected");
        source.AddFile("/data1.txt", "unselected");
        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "/" + selected, "/data1.txt")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));
        var target = new MockFileSystem();
        target.AddFile("/archive.tar", source.ReadFileBytes("/archive.tar"));
        target.AddFile("/data1.txt", "keep");

        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar", selected)));
        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));
        Assert.Equal("selected", target.ReadFile("/" + selected));
        Assert.Equal("keep", target.ReadFile("/data1.txt"));
    }

    [Theory]
    [InlineData(TarEntryType.Directory, "sub/")]
    [InlineData(TarEntryType.RegularFile, "sub/file")]
    public async Task Tar_ReportsDirectoryCreationFailureWithMemberAndProviderDetail(TarEntryType type, string member)
    {
        const string detail = "provider refused \r\n\n";
        using var content = new MemoryStream("data"u8.ToArray());
        var host = new MockFileSystem
        {
            CreateDirectoryOverride = path => path.Path == "/"
                ? new DirectoryCreationResult.AlreadyExistsAsDirectory()
                : new DirectoryCreationResult.Failed(new OperationError(detail))
        };
        var entry = new PaxTarEntry(type, member);
        if (type == TarEntryType.RegularFile)
            entry.DataStream = content;
        host.AddFile("/archive.tar", await CreateArchiveAsync(entry));
        var tool = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal($"tar: {member}: {detail}", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Tar_CreateAndExtract_RoundTripsFilesAndDirectories()
    {
        var source = new MockFileSystem();
        source.AddFile("/input/a.txt", "alpha\n");
        source.AddFile("/input/nested/b.txt", "bravo\n");

        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "/input")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));

        var target = new MockFileSystem();
        target.AddFile("/archive.tar", source.ReadFileBytes("/archive.tar"));
        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar")));
        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));

        Assert.Equal("alpha\n", target.ReadFile("/input/a.txt"));
        Assert.Equal("bravo\n", target.ReadFile("/input/nested/b.txt"));
    }

    [Fact]
    public async Task Tar_RelativePaths_UseCurrentDirectory()
    {
        var source = new MockFileSystem();
        source.AddFile("/work/input/a.txt", "relative\n");

        var create = Assert.IsType<Tar>(Tar.TryParse(InvocationAt(
            "tar",
            ["-cf", "archive.tar", "input"],
            "/work")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));

        var target = new MockFileSystem();
        target.AddFile("/copy/archive.tar", source.ReadFileBytes("/work/archive.tar"));
        var extract = Assert.IsType<Tar>(Tar.TryParse(InvocationAt(
            "tar",
            ["-xf", "archive.tar"],
            "/copy")));
        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));

        Assert.Equal("relative\n", target.ReadFile("/copy/input/a.txt"));
        Assert.False(target.FileExists("/copy/work/input/a.txt"));
        Assert.False(target.FileExists("/work/input/a.txt"));
    }

    [Fact]
    public async Task Tar_Extract_OverwritesExistingFile()
    {
        var source = new MockFileSystem();
        source.AddFile("/input/a.txt", "new\n");
        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "/input")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));

        var target = new MockFileSystem();
        target.AddFile("/archive.tar", source.ReadFileBytes("/archive.tar"));
        target.AddFile("/input/a.txt", "old\n");
        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar")));

        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));
        Assert.Equal("new\n", target.ReadFile("/input/a.txt"));
    }

    [Fact]
    public async Task Tar_RoundTripsLiteralBackslashInFileName()
    {
        var source = new MockFileSystem();
        source.AddFile("/input/a\\b.txt", "backslash\n");
        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "/input")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));

        var target = new MockFileSystem();
        target.AddFile("/archive.tar", source.ReadFileBytes("/archive.tar"));
        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar")));
        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));

        Assert.Equal("backslash\n", target.ReadFile("/input/a\\b.txt"));
        Assert.False(target.FileExists("/input/a/b.txt"));
    }

    [Fact]
    public async Task Tar_List_WritesMemberNames()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/a.txt", "alpha\n");
        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "/input")));
        Assert.Equal(0, await create.ExecuteAsync(fs, CancellationToken.None));

        var list = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-tf", "/archive.tar")));
        Assert.Equal(0, await list.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("input/a.txt\n", fs.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tar_CreateToStdout_AndExtractFromStdin()
    {
        var source = new MockFileSystem();
        source.AddFile("/a.txt", "from pipe\n");
        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-c", "/a.txt")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));

        var target = new MockFileSystem();
        target.SetStandardInputBytes(source.GetOutputBytes(FileDescriptor.StdOut));
        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-x")));
        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));
        Assert.Equal("from pipe\n", target.ReadFile("/a.txt"));
    }

    [Fact]
    public async Task Tar_CreateFromRoot_UsesRelativeMemberNames()
    {
        var source = new MockFileSystem();
        source.AddFile("/input/a.txt", "alpha\n");

        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "/")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));

        var target = new MockFileSystem();
        target.AddFile("/archive.tar", source.ReadFileBytes("/archive.tar"));
        var list = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-tf", "/archive.tar")));
        Assert.Equal(0, await list.ExecuteAsync(target, CancellationToken.None));

        Assert.Contains("input/a.txt\n", target.GetOutput(FileDescriptor.StdOut));
        Assert.DoesNotContain("/input/a.txt\n", target.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tar_Gzip_RoundTripsFiles()
    {
        var source = new MockFileSystem();
        source.AddFile("/input/a.txt", "compressed\n");
        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-czf", "/archive.tar.gz", "/input")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));

        var target = new MockFileSystem();
        target.AddFile("/archive.tar.gz", source.ReadFileBytes("/archive.tar.gz"));
        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xzf", "/archive.tar.gz")));
        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));

        Assert.Equal("compressed\n", target.ReadFile("/input/a.txt"));
    }

    [Fact]
    public async Task Tar_ExtractWithMemberFilter_ExtractsOnlySelectedTree()
    {
        var source = new MockFileSystem();
        source.AddFile("/input/a.txt", "alpha\n");
        source.AddFile("/other/b.txt", "bravo\n");
        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "/input", "/other")));
        Assert.Equal(0, await create.ExecuteAsync(source, CancellationToken.None));

        var target = new MockFileSystem();
        target.AddFile("/archive.tar", source.ReadFileBytes("/archive.tar"));
        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar", "input")));
        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));

        Assert.Equal("alpha\n", target.ReadFile("/input/a.txt"));
        Assert.False(target.FileExists("/other/b.txt"));
    }

    [Fact]
    public async Task Tar_Create_RejectsArchiveInsideInputTree()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/a.txt", "alpha\n");
        fs.AddFile("/input/archive.tar", "preserve\n");

        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/input/archive.tar", "/input")));
        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));

        Assert.Equal("preserve\n", fs.ReadFile("/input/archive.tar"));
        Assert.Contains("archive file is inside an input path", fs.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Tar_Create_RejectsDirectConfiguredExtension()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input.sample", "payload\n");

        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "/input.sample"), new UnixToolOptions([".sample"], new Dictionary<string, string>())));

        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Equal("tar: file excluded from archive: /input.sample\n", fs.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Tar_Create_RejectsNestedConfiguredExtension()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/allowed.txt", "allowed\n");
        fs.AddFile("/input/nested/rejected.sample", "payload\n");

        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "/input"), new UnixToolOptions([".sample"], new Dictionary<string, string>())));

        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains(
            "tar: file excluded from archive: /input/nested/rejected.sample\n",
            fs.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public void Tar_ParseRejectsMissingOrConflictingModes()
    {
        Assert.IsType<Error>(Tar.TryParse(Invocation("tar")));
        Assert.IsType<Error>(Tar.TryParse(Invocation("tar", "-ctx")));
    }

    [Fact]
    public void Tar_ParseSupportsLongOptions()
    {
        Assert.IsType<Tar>(Tar.TryParse(Invocation(
            "tar",
            "--create",
            "--gzip",
            "--file",
            "/archive.tar.gz",
            "/input")));
    }

    [Fact]
    public async Task Tar_HelpPrintsUsage()
    {
        var fs = new MockFileSystem();
        var help = Assert.IsAssignableFrom<IShellTool>(Tar.TryParse(Invocation("tar", "--help")));

        Assert.Equal(0, await help.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("Usage: tar", fs.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tar_Create_PreservesOverlappingInputRoots()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/nested/a.txt", "alpha\n");

        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation(
            "tar",
            "-cf",
            "/archive.tar",
            "/input/nested",
            "/input",
            "/input/nested")));
        Assert.Equal(0, await create.ExecuteAsync(fs, CancellationToken.None));

        var list = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-tf", "/archive.tar")));
        Assert.Equal(0, await list.ExecuteAsync(fs, CancellationToken.None));

        Assert.Equal("input/nested/\ninput/nested/a.txt\ninput/\ninput/nested/\ninput/nested/a.txt\n" +
            "input/nested/\ninput/nested/a.txt\n", fs.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-cf")]
    [InlineData("-czf")]
    public async Task Tar_Create_ContinuesAfterMissingInputAndKeepsRepeatedMembers(string option)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A");
        host.AddFile("/b", "B");
        var create = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", option, "t", "a", "missing", "b", "a")));
        Assert.Equal(2, await create.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("tar: missing: Cannot stat", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        var list = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "tf", "t")));
        Assert.Equal(0, await list.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\nb\na\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("/absolute.txt")]
    [InlineData("folder/./file.txt")]
    [InlineData("folder//file.txt")]
    public async Task Tar_ExtractRejectsUnsafeMember(string memberName)
    {
        var fs = new MockFileSystem();
        fs.AddFile("/archive.tar", await CreateArchiveAsync(new PaxTarEntry(TarEntryType.RegularFile, memberName)
        {
            DataStream = new MemoryStream("content\n"u8.ToArray(), writable: false)
        }));

        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar")));
        Assert.Equal(1, await extract.ExecuteAsync(fs, CancellationToken.None));
        Assert.False(fs.FileExists("/outside.txt"));
        Assert.False(fs.FileExists("/absolute.txt"));
        Assert.False(fs.FileExists("/folder/file.txt"));
    }

    [Fact]
    public async Task Tar_ExtractRejectsUnsupportedEntryType()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/archive.tar", await CreateArchiveAsync(
            new PaxTarEntry(TarEntryType.SymbolicLink, "link") { LinkName = "../outside.txt" }));

        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar")));
        Assert.Equal(1, await extract.ExecuteAsync(fs, CancellationToken.None));
        Assert.False(fs.FileExists("/link"));
    }

    [Fact]
    public async Task Tar_ExtractRejectsMalformedArchive()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/archive.tar", [1, 2, 3, 4]);

        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar")));
        Assert.Equal(1, await extract.ExecuteAsync(fs, CancellationToken.None));
    }

    [Fact]
    public async Task Tar_ExtractRejectsMemberWithControlCharacter()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/archive.tar", await CreateArchiveAsync(
            new PaxTarEntry(TarEntryType.RegularFile, "invalid\u0001name")
            {
                DataStream = new MemoryStream("content\n"u8.ToArray(), writable: false)
            }));

        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar")));
        Assert.Equal(1, await extract.ExecuteAsync(fs, CancellationToken.None));
    }

    private static async Task<byte[]> CreateArchiveAsync(params TarEntry[] entries)
    {
        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, leaveOpen: true))
        {
            foreach (var entry in entries)
                await writer.WriteEntryAsync(entry, CancellationToken.None);
        }

        return output.ToArray();
    }

    private static CommandInvocation Invocation(string command, params string[] arguments) =>
        new(command, new List<string>(arguments).Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);

    private static CommandInvocation InvocationAt(
        string command,
        IReadOnlyList<string> arguments,
        string currentDirectory) =>
        new(command, arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: new ShellPath(currentDirectory), [new EnvironmentVariable("PWD", ShellValue.FromText(currentDirectory))], stdIn: null, stdOut: null, stdErr: null);
}
