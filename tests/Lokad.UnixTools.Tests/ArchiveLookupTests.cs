using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class ArchiveLookupTests
{
    [Theory]
    [InlineData("tar", "/dir/../data/input", "/dir//../data/input")]
    [InlineData("zip", "/dir/../data/input", "/dir//../data/input")]
    [InlineData("tar", "/./dir/./.././data/input", "/dir/../data/input")]
    [InlineData("zip", "/./dir/./.././data/input", "/dir/../data/input")]
    [InlineData("tar", "/dir/../data", "/dir//.././data/input")]
    [InlineData("zip", "/dir/../data", "/dir//.././data/input")]
    public async Task Creation_RecognizesEquivalentTraversalsWithoutIdentity(string command, string first, string second)
    {
        var files = new MockFileSystem();
        files.AddFile("/dir/keep", "not selected\n");
        files.AddFile("/data/input", "match\n");
        Assert.Null((await files.GetPathInfoAsync(new FilePathLookup(new ShellPath("/data/input"), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata,
            CancellationToken.None)).Metadata.Identity);
        string[] arguments = command == "tar"
            ? ["-cf", "/archive", first, second] : ["-r", "/archive", first, second];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(command == "tar" ? Tar.TryParse(invocation) : Zip.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(files, CancellationToken.None));

        if (command == "tar")
        {
            using var stream = new MemoryStream(files.ReadFileBytes("/archive"));
            using var archive = new System.Formats.Tar.TarReader(stream);
            var count = 0;
            while (archive.GetNextEntry() is { } entry)
            {
                if (entry.EntryType == System.Formats.Tar.TarEntryType.Directory)
                    continue;
                Assert.Equal("data/input", entry.Name);
                using var reader = new StreamReader(entry.DataStream ?? Stream.Null);
                Assert.Equal("match\n", await reader.ReadToEndAsync());
                count++;
            }
            Assert.Equal(2, count);
        }
        else
        {
            var contents = await ReadContentsAsync(command, files.ReadFileBytes(command == "zip" ? "/archive.zip" : "/archive"));
            Assert.Equal("data/input", Assert.Single(contents).Key);
            Assert.Equal("match\n", contents["data/input"].Content);
        }
        Assert.Empty(files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("tar", ".")]
    [InlineData("zip", ".")]
    [InlineData("tar", "//")]
    [InlineData("zip", "//")]
    [InlineData("tar", "//.//./")]
    [InlineData("zip", "//.//./")]
    public async Task Creation_ExcludesOutputThroughEquivalentSpellingsWithoutIdentity(string command, string operand)
    {
        var files = new MockFileSystem();
        files.AddFile("/input", "match\n");
        Assert.Null((await files.GetPathInfoAsync(new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata,
            CancellationToken.None)).Metadata.Identity);
        string[] arguments = command == "tar"
            ? ["-cf", "/archive", operand] : ["-r", "/archive", operand];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(command == "tar" ? Tar.TryParse(invocation) : Zip.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(files, CancellationToken.None));

        var contents = await ReadContentsAsync(command, files.ReadFileBytes(command == "zip" ? "/archive.zip" : "/archive"));
        Assert.Equal("input", Assert.Single(contents).Key);
        Assert.Equal("match\n", contents["input"].Content);
        Assert.Empty(files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("tar", false, false)]
    [InlineData("zip", false, false)]
    [InlineData("tar", false, true)]
    [InlineData("zip", false, true)]
    [InlineData("tar", true, true)]
    [InlineData("zip", true, true)]
    public async Task Creation_ExcludesOnlyTheActualOutput(string command, bool sameFile, bool knownIdentity)
    {
        var files = new MockFileSystem();
        files.AddFile("/physical/archive.bin", "match\n");
        var selected = await files.ResolveFileAsync(
            new FilePathLookup(new ShellPath("/physical/archive.bin"), FileLinkFollowing.Follow), CancellationToken.None);
        var output = await files.OpenWritableFileAsync(
            new FilePathLookup(new ShellPath("/archive.bin"), FileLinkFollowing.Follow), WritableFileOpenMode.WriteTruncate, FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, CancellationToken.None);
        var host = new TestOperationVisitor([]) { FileHost = files, PathResolutions = [selected], RecordAppends = true };
        host.EnqueueFileOpenResult(output);
        // /alias can lead to /physical/nested: /alias/../archive.bin then differs from /archive.bin.
        // When the identities match instead, this traversal reaches the output itself.
        host.EnqueuePathInfo(Info(FilePathKind.Directory, null));
        host.EnqueuePathInfo(Info(FilePathKind.File,
            knownIdentity ? new FileIdentity(files, sameFile ? "output" : "input") : null));
        if (knownIdentity)
            host.EnqueuePathInfo(Info(FilePathKind.File, new FileIdentity(files, "output")));
        host.EnqueueDirectoryEntries([new DirectoryEntry("archive.bin", FilePathKind.File)]);
        for (var i = 0; i < 128; i++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        string[] arguments = command == "tar"
            ? ["-cf", "/archive.bin", "/alias/.."]
            : ["-r", "/archive.bin", "/alias/.."];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(command == "tar" ? Tar.TryParse(invocation) : Zip.TryParse(invocation));

        if (sameFile && command == "zip")
        {
            // The test owns the descriptor because discovery rejected the only
            // candidate before attempting to open an archive.
            Assert.Equal(12, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Empty(host.ClosedDescriptors);
            Assert.DoesNotContain(host.Appends, append => append.Descriptor == output.FileDescriptor);
            await files.CloseDescriptorAsync(Assert.IsType<FileDescriptor>(output.FileDescriptor));
            Assert.Equal(0, files.OpenFileCount);
            return;
        }

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        var contents = await ReadContentsAsync(command, host.Appends
            .Where(append => append.Descriptor == output.FileDescriptor).SelectMany(append => append.Content).ToArray());
        if (sameFile)
        {
            Assert.Empty(contents);
            Assert.Equal(output.FileDescriptor, Assert.Single(host.ClosedDescriptors));
        }
        else
        {
            Assert.Equal("archive.bin", Assert.Single(contents).Key);
            Assert.Equal("match\n", contents["archive.bin"].Content);
        }
        Assert.Equal(new[] { "/alias/..", "/alias/../archive.bin" },
            host.ResolutionBatches.SelectMany(batch => batch).Select(path => path.Path));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("tar")]
    [InlineData("zip")]
    public async Task Creation_KeepsDistinctDirectoriesWithTheSameNormalizedPath(string command)
    {
        var files = new MockFileSystem();
        files.AddFile("/physical/input", "match\n");
        var selected = await files.ResolveFileAsync(
            new FilePathLookup(new ShellPath("/physical/input"), FileLinkFollowing.Follow), CancellationToken.None);
        var host = new TestOperationVisitor([]) { FileHost = files, PathResolutions = [selected], RecordAppends = true };
        foreach (var name in new[] { "first", "second" })
        {
            // The roots share a member prefix, but contain different files.
            host.EnqueuePathInfo(Info(FilePathKind.Directory, null));
            host.EnqueuePathInfo(Info(FilePathKind.Directory, null));
            host.EnqueuePathInfo(Info(FilePathKind.File, null));
            host.EnqueuePathInfo(Info(FilePathKind.Missing, null));
            host.EnqueueDirectoryEntries([new DirectoryEntry(name, FilePathKind.File)]);
        }
        for (var i = 0; i < 128; i++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        string[] arguments = command == "tar"
            ? ["-cf", "-", "/dir", "/alias/../dir"]
            : ["-r", "-", "/dir", "/alias/../dir"];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(command == "tar" ? Tar.TryParse(invocation) : Zip.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { "/dir", "/alias/../dir" }, host.DirectoryListingRequests.Select(path => path.Path));
        Assert.Equal(new[] { "/dir", "/dir/first", "/alias/../dir", "/alias/../dir/second" },
            host.ResolutionBatches.SelectMany(batch => batch).Select(path => path.Path));
        Assert.Contains(host.PathInfoRequests, path => path.Path == "/alias/../dir/first");
        var contents = await ReadContentsAsync(command, host.Appends.SelectMany(append => append.Content).ToArray());
        Assert.Equal(2, contents.Count);
        Assert.Equal("match\n", contents["dir/first"].Content);
        Assert.Equal("match\n", contents["dir/second"].Content);
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("tar", false)]
    [InlineData("zip", false)]
    [InlineData("tar", true)]
    [InlineData("zip", true)]
    public async Task Creation_RejectsConflictsThroughOriginalLookups(string command, bool nested)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        if (nested)
        {
            host.EnqueuePathInfo(Info(FilePathKind.Directory, null));
            host.EnqueuePathInfo(Info(FilePathKind.Directory, null));
            host.EnqueueDirectoryEntries([new DirectoryEntry("input", FilePathKind.File)]);
        }
        host.EnqueuePathInfo(Info(FilePathKind.File, null));
        host.EnqueuePathInfo(Info(FilePathKind.File, null));
        for (var i = 0; i < 128; i++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var relative = "alias/../dir" + (nested ? "" : "/input");
        var absolute = "/alias2/../dir" + (nested ? "" : "/input");
        string[] arguments = command == "tar"
            ? ["-cf", "-", relative, absolute]
            : ["-r", "-", relative, absolute];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(),
            new ShellPath("/work"), [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(command == "tar" ? Tar.TryParse(invocation) : Zip.TryParse(invocation));

        Assert.Equal(command == "zip" ? 16 : 1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/alias2/../dir/input", host.PathInfoRequests[^1].Path);
        Assert.Contains("conflicting archive member: dir/input", string.Concat(host.Appends
            .Where(append => append.Descriptor == FileDescriptor.StdErr).Select(append => Utf8Text.Decode(append.Content))));
        Assert.Equal(nested ? new[] { "/work/alias/../dir", "/work/alias/../dir/input" } : ["/work/alias/../dir/input"],
            host.ResolutionBatches.SelectMany(batch => batch).Select(path => path.Path));
        Assert.Empty(host.ClosedDescriptors);
    }

    private static FilePathInfo Info(FilePathKind kind, FileIdentity? identity) => new(kind, new FileMetadata(
        kind == FilePathKind.File ? 6 : 0, DateTimeOffset.UnixEpoch,
        FileAccessRights.Read, null, null, null, null, identity));

    private sealed record ArchivedFile(string Content, DateTimeOffset ModifiedAt);

    private static async Task<Dictionary<string, ArchivedFile>> ReadContentsAsync(string command, byte[] bytes)
    {
        var contents = new Dictionary<string, ArchivedFile>();
        using var buffer = new MemoryStream(bytes);
        if (command == "zip")
        {
            using var archive = new System.IO.Compression.ZipArchive(buffer);
            foreach (var entry in archive.Entries.Where(entry => entry.Name.Length > 0))
            {
                using var reader = new StreamReader(entry.Open());
                contents.Add(entry.FullName, new ArchivedFile(await reader.ReadToEndAsync(), entry.LastWriteTime));
            }
        }
        else
        {
            using var archive = new System.Formats.Tar.TarReader(buffer);
            while (archive.GetNextEntry() is { } entry)
            {
                if (entry.EntryType != System.Formats.Tar.TarEntryType.RegularFile)
                    continue;
                using var reader = new StreamReader(entry.DataStream ?? Stream.Null);
                contents.Add(entry.Name, new ArchivedFile(await reader.ReadToEndAsync(), entry.ModificationTime));
            }
        }
        return contents;
    }
}
