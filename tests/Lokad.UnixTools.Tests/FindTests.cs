using Lokad.UnixTools.Files;
using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class FindTests
{
    [Theory]
    [InlineData("-false , -true", "a\n")]
    [InlineData("-true -o -false , -false", "")]
    [InlineData("-true -or -false , -false -and -true", "")]
    [InlineData("-false , -false -o -true", "a\n")]
    [InlineData("-false , -printf X , -print", "Xa\n")]
    [InlineData("-true , -quit , -print", "")]
    [InlineData("! ( -true , -false )", "a\n")]
    public async Task CommaHasLowestPrecedenceAndRespectsQuit(string expression, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "x");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", ["a", .. expression.Split(' ')])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task CommaBeforeTheExpressionIsAnOperand()
    {
        var host = new MockFileSystem();
        host.AddFile("/,", "x");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", ",", "-print")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(",\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("/missing", "--help")]
    [InlineData("/input", "-delete", "--help")]
    [InlineData("/input", "-exec", "echo", "{}", ";", "--help")]
    public async Task Find_HelpOnlyWritesToStandardOutput(params string[] arguments)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<TextToolHelp>(Find.TryParse(BuildInvocation("find", arguments)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        var write = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, write.Descriptor);
        var text = Utf8Text.Decode(write.Content);
        Assert.StartsWith("Usage: find ", text);
        Assert.Contains("-mtime", text);
        Assert.Contains("-print0", text);
        Assert.Contains("-exec", text);
        Assert.EndsWith("\n", text);
        Assert.DoesNotContain('\r', text);
        Assert.Empty(host.PathInfoRequests);
        Assert.Empty(host.DirectoryListingRequests);
        Assert.Empty(host.CommandNames);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(FilePathKind.BlockDevice, "b")]
    [InlineData(FilePathKind.CharacterDevice, "c")]
    [InlineData(FilePathKind.Fifo, "p")]
    [InlineData(FilePathKind.Socket, "s")]
    public async Task Find_UsesSpecialKindsForTypePredicatesAndFormatting(FilePathKind kind, string type)
    {
        foreach (var child in new[] { false, true })
        {
            var host = new TestOperationVisitor([]) { RecordAppends = true };
            host.EnqueuePathInfo(FilePathInfo.FromKind(child ? FilePathKind.Directory : kind));
            if (child)
                host.EnqueueDirectoryEntries([new DirectoryEntry("special", kind)]);
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            var arguments = child ? new[] { "/root", "-mindepth", "1" } : new[] { "/special" };
            var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
                [.. arguments, "-type", type, "!", "-type", "f", "!", "-type", "d", "!", "-empty", "-printf", "%y"])));

            Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal(type, Utf8Text.Decode(Assert.Single(host.Appends).Content));
            Assert.Single(host.PathInfoRequests);
        }
    }

    [Theory]
    [InlineData(false, new[] { "-type", "f", "-print", "-delete" }, "")]
    [InlineData(true, new[] { "-type", "f", "-print", "-delete" }, "")]
    [InlineData(false, new[] { "-type", "d", "-print" }, "")]
    [InlineData(true, new[] { "-name", "special", "-empty", "-print" }, "")]
    [InlineData(false, new[] { "-printf", "%y" }, "?")]
    [InlineData(true, new[] { "-printf", "%y" }, "?")]
    public async Task Find_PreservesSpecialKindsFromOperandsAndDirectoryEntries(
        bool child, string[] expression, string expectedOutput)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(child ? FilePathKind.Directory : FilePathKind.Other));
        if (child)
            host.EnqueueDirectoryEntries([new DirectoryEntry("special", FilePathKind.Other)]);
        if (expectedOutput.Length > 0)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var arguments = child ? new[] { "/root", "-mindepth", "1" } : new[] { "/special" };
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", [.. arguments, .. expression])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expectedOutput, string.Concat(host.Appends.Select(append => Utf8Text.Decode(append.Content))));
        Assert.Equal(child ? [new FilePathLookup(new ShellPath("/root"), FileLinkFollowing.NoFollow)] : Array.Empty<FilePathLookup>(), host.DirectoryListingRequests);
        Assert.Single(host.PathInfoRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Find_ListingFailurePreservesSiblingsLaterRootsAndQueuedBatches(bool batch)
    {
        var host = new MockFileSystem();
        host.AddFile("/dir/a-before.txt", "match");
        host.AddDirectory("/dir/failed");
        host.AddFile("/dir/z-after.txt", "match");
        host.AddFile("/later.txt", "match");
        host.BeforeListDirectory = path =>
        {
            if (path.Path == "/dir/failed")
                host.AddFile(path.Path, "replacement");
        };
        string[] arguments = batch
            ? ["/dir", "/later.txt", "-type", "f", "-exec", "echo", "{}", "+"]
            : ["/dir", "/later.txt", "-type", "f"];
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", arguments)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("find: /dir/failed: Not a directory\n", host.GetOutput(FileDescriptor.StdErr));
        if (batch)
        {
            var command = Assert.Single(host.CommandInvocations);
            Assert.Equal("echo", command.CommandName);
            Assert.Equal(["/dir/a-before.txt", "/dir/z-after.txt", "/later.txt"],
                command.Arguments.Select(argument => argument.ToUtf8String()));
        }
        else
        {
            Assert.Equal("/dir/a-before.txt\n/dir/z-after.txt\n/later.txt\n", host.GetOutput(FileDescriptor.StdOut));
        }

        var healthyHost = new MockFileSystem();
        healthyHost.AddDirectory("/dir");
        healthyHost.AddFile("/later.txt", "match");
        Assert.Equal(0, await tool.ExecuteAsync(healthyHost, CancellationToken.None));
        Assert.Empty(healthyHost.GetOutput(FileDescriptor.StdErr));
        if (batch)
            Assert.Equal("/later.txt", Assert.Single(Assert.Single(healthyHost.CommandInvocations).Arguments).ToUtf8String());
    }

    [Theory]
    [InlineData("-empty", "")]
    [InlineData("! -empty", "content")]
    [InlineData("! -empty -print", "content")]
    [InlineData("-empty -o -print", "content")]
    public async Task Find_EmptyListingFailureSkipsOnlyTheFailedPath(string expression, string content)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dir/failed");
        host.AddFile("/dir/good.txt", content);
        host.BeforeListDirectory = path =>
        {
            if (path.Path == "/dir/failed")
                host.AddFile(path.Path, "replacement");
        };
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
            ["/dir", "-mindepth", "1", .. expression.Split(' ')])));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("find: /dir/failed: Not a directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("/dir/good.txt\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_DeleteListingFailurePreservesTheFailedPathAndProcessesLaterRoots()
    {
        var host = new MockFileSystem();
        host.AddDirectory("/root/failed");
        host.AddFile("/root/good.txt", "match");
        host.AddFile("/later.txt", "match");
        host.BeforeListDirectory = path =>
        {
            if (path.Path == "/root/failed")
                host.AddFile(path.Path, "replacement");
        };
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/root", "/later.txt", "-delete")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("find: /root/failed: Not a directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(FilePathKind.File, await host.GetPathKindAsync(new FilePathLookup(new ShellPath("/root/failed"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal(FilePathKind.Directory, await host.GetPathKindAsync(new FilePathLookup(new ShellPath("/root"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal(FilePathKind.Missing, await host.GetPathKindAsync(new FilePathLookup(new ShellPath("/root/good.txt"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal(FilePathKind.Missing, await host.GetPathKindAsync(new FilePathLookup(new ShellPath("/later.txt"), FileLinkFollowing.Follow), CancellationToken.None));
    }

    [Theory]
    [InlineData("-type f -delete -o -print", "/root/parent\n/root\n", false)]
    [InlineData("-delete -o -print", "/root/parent\n/root\n", false)]
    [InlineData("-name parent -quit -o -type f -delete", "", true)]
    [InlineData("-delete -o -quit", "", true)]
    public async Task Find_ListingFailurePreservesAncestorExpressions(string expression, string expectedOutput, bool quit)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/root/parent/failed");
        host.AddFile("/root/parent/good.txt", "match");
        host.AddFile("/root/sibling.txt", "match");
        host.AddFile("/later.txt", "match");
        host.BeforeListDirectory = path =>
        {
            if (path.Path == "/root/parent/failed")
                host.AddFile(path.Path, "replacement");
        };
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
            ["/root", "/later.txt", .. expression.Split(' ')])));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("find: /root/parent/failed: Not a directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(expectedOutput, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(FilePathKind.File, await host.GetPathKindAsync(new FilePathLookup(new ShellPath("/root/parent/failed"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal(FilePathKind.Directory, await host.GetPathKindAsync(new FilePathLookup(new ShellPath("/root/parent"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal(FilePathKind.Directory, await host.GetPathKindAsync(new FilePathLookup(new ShellPath("/root"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal(FilePathKind.Missing, await host.GetPathKindAsync(new FilePathLookup(new ShellPath("/root/parent/good.txt"), FileLinkFollowing.Follow), CancellationToken.None));
        var remainingKind = quit ? FilePathKind.File : FilePathKind.Missing;
        Assert.Equal(remainingKind, await host.GetPathKindAsync(new FilePathLookup(new ShellPath("/root/sibling.txt"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal(remainingKind, await host.GetPathKindAsync(new FilePathLookup(new ShellPath("/later.txt"), FileLinkFollowing.Follow), CancellationToken.None));
    }

    [Fact]
    public void Find_TryParse_ReturnsNullWhenNotFind()
    {
        var invocation = BuildInvocation("grep", "pattern");
        Assert.Null(Find.TryParse(invocation));
    }

    [Fact]
    public async Task Find_DefaultPrintsRootAndEntries()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/notes.txt", "notes");
        fileSystem.AddFile("/readme.md", "readme");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(".\n./docs\n./docs/notes.txt\n./readme.md\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_MaxDepthLimitsTraversal()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/notes.txt", "notes");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-maxdepth", "0")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_MinDepthSkipsRoot()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/notes.txt", "notes");
        fileSystem.AddFile("/readme.md", "readme");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-mindepth", "1")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/docs\n/docs/notes.txt\n/readme.md\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_TypeFileMatchesOnlyFiles()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/notes.txt", "notes");
        fileSystem.AddFile("/readme.md", "readme");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-maxdepth", "1", "-type", "f")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/readme.md\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_TypeDirectoryMatchesDirectories()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/notes.txt", "notes");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-mindepth", "1", "-maxdepth", "1", "-type", "d")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_TypeSymlinkNeverMatches()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "data");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-type", "l")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_FlushesSelectedSiblingsBeforeListingAnotherDirectory()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryEntries([
            new DirectoryEntry("a.cs", FilePathKind.File),
            new DirectoryEntry("b.txt", FilePathKind.File),
            new DirectoryEntry("é.cs", FilePathKind.File),
            new DirectoryEntry("nested", FilePathKind.Directory)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "src", "-type", "f", "-name", "*.cs", "-print0")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("src/a.cs\0src/é.cs\0", Utf8Text.Decode(Assert.Single(host.Appends).Content));
        Assert.Single(host.DirectoryListingRequests);
    }

    [Fact]
    public async Task Find_NameMatchesPattern()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/readme.md", "readme");
        fileSystem.AddFile("/readme.txt", "readme");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-maxdepth", "1", "-name", "*.md")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/readme.md\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_INamesMatchCaseInsensitive()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/Readme.MD", "readme");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-maxdepth", "1", "-iname", "*.md")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/Readme.MD\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_PathMatchesPattern()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/notes.txt", "notes");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-path", "/docs/*")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/docs/notes.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_IPathMatchesCaseInsensitive()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/Notes.TXT", "notes");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-ipath", "/DOCS/*")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/docs/Notes.TXT\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_NotNegatesPredicate()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/readme.md", "readme");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-mindepth", "1", "-not", "-name", "*.md")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_ExclamationNegatesPredicate()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/readme.md", "readme");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-mindepth", "1", "!", "-name", "*.md")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_GroupingWithParenthesesIsSupported()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/readme.md", "readme");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation(
            "find",
            "/",
            "-mindepth",
            "1",
            "(",
            "-name",
            "readme.md",
            "-o",
            "-name",
            "docs",
            ")")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/docs\n/readme.md\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_PruneSkipsDescendants()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/skip");
        fileSystem.AddFile("/skip/inner.txt", "inner");
        fileSystem.AddFile("/keep.txt", "keep");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-name", "skip", "-prune", "-print")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/skip\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_Print0UsesNullTerminators()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "data");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-maxdepth", "1", "-name", "file.txt", "-print0")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt\0", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_DeleteRemovesMatchingFilesWithoutPrinting()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/remove.tmp", "data");
        fileSystem.AddFile("/keep.txt", "data");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-maxdepth", "1", "-name", "*.tmp", "-delete")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.False(await ExistsAsync(fileSystem, FilePathKind.File, "/remove.tmp"));
        Assert.True(await ExistsAsync(fileSystem, FilePathKind.File, "/keep.txt"));
    }

    [Fact]
    public async Task Find_DeleteRemovesDirectoriesAfterChildren()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir/sub");
        fileSystem.AddFile("/dir/sub/file.txt", "data");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/dir", "-delete")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.False(await ExistsAsync(fileSystem, FilePathKind.Directory, "/dir"));
    }

    [Fact]
    public async Task Find_DeleteReliesOnHostToRejectNewChildrenWithoutListingAgain()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir");
        var listings = 0;
        fileSystem.BeforeListDirectory = _ => listings++;
        fileSystem.BeforeDeleteDirectory = path => fileSystem.AddFile(path.Path + "/new", "keep");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/dir", "-maxdepth", "0", "-delete")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("find: cannot delete /dir: Directory not empty\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, listings);
        Assert.Equal("keep"u8.ToArray(), fileSystem.ReadFileBytes("/dir/new"));
    }

    [Fact]
    public async Task Find_PrintfEmitsDepth()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/notes.txt", "notes");
        fileSystem.AddFile("/readme.md", "readme");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-printf", "%d %p\\n")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "0 /\n1 /docs\n2 /docs/notes.txt\n1 /readme.md\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_PrintfTUsesModifiedTime()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            "data",
            new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero));

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation(
            "find",
            "/",
            "-maxdepth",
            "1",
            "-name",
            "file.txt",
            "-printf",
            "%T+")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2024-01-02+03:04:05.0000000000", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_PrintfTWeekNumbersUseGnuSemantics()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            "data",
            new DateTimeOffset(2024, 01, 01, 03, 04, 05, TimeSpan.Zero));

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation(
            "find",
            "/",
            "-maxdepth",
            "1",
            "-name",
            "file.txt",
            "-printf",
            "%TU %TW\\n")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("00 01\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_PrintfMEmitsSymbolicPermissions()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs", permission: FileTreePermission.ReadOnly);
        fileSystem.AddFile("/file.txt", "data", permission: FileTreePermission.ReadWrite);

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-maxdepth", "1", "-printf", "%M %p\\n")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "drwxrwxrwx /\ndr-xr-xr-x /docs\n-rwxrwxrwx /file.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_PrintfmEmitsOctalPermissions()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs", permission: FileTreePermission.ReadOnly);
        fileSystem.AddFile("/file.txt", "data", permission: FileTreePermission.ReadWrite);

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-maxdepth", "1", "-printf", "%m %p\\n")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "777 /\n555 /docs\n777 /file.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_PrintfUnsupportedDirectiveFailsCleanly()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "data");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation(
            "find",
            "/",
            "-maxdepth",
            "1",
            "-name",
            "file.txt",
            "-printf",
            "%F")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("'%F' is not supported on this system.\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Find_ExecRunsPerMatch()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/a.txt", "a");
        fileSystem.AddFile("/b.txt", "b");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation(
            "find", "/", "-maxdepth", "1", "-name", "*.txt", "-exec", "echo", "{}", ";")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(2, fileSystem.CommandInvocations.Count);
        Assert.Equal("echo", fileSystem.CommandInvocations[0].CommandName);
        Assert.Equal("/a.txt", fileSystem.CommandInvocations[0].Arguments[0].ToUtf8String());
        Assert.Equal("/b.txt", fileSystem.CommandInvocations[1].Arguments[0].ToUtf8String());
    }

    [Fact]
    public async Task Find_ExecPlusBatchesMatches()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/a.txt", "a");
        fileSystem.AddFile("/b.txt", "b");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation(
            "find", "/", "-maxdepth", "1", "-name", "*.txt", "-exec", "echo", "{}", "+")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Single(fileSystem.CommandInvocations);
        var invocation = fileSystem.CommandInvocations[0];
        Assert.Equal("echo", invocation.CommandName);
        Assert.Equal("/a.txt", invocation.Arguments[0].ToUtf8String());
        Assert.Equal("/b.txt", invocation.Arguments[1].ToUtf8String());
    }

    [Theory]
    [InlineData("-mtime 0 -daystart -mtime 1", "yesterday\nmidnight\n")]
    [InlineData("-daystart -mtime 0", "noon\nlate\n")]
    [InlineData("-daystart -daystart -mmin 1", "late\n")]
    [InlineData("-newermt @0", "noon\nlate\n")]
    [InlineData("-newermt 1970-01-01", "noon\nlate\n")]
    [InlineData("-newermt now -newermt now", "late\n")]
    [InlineData("-newermm noon", "late\n")]
    public async Task AgeAnchorsArePositionalAndReferencesAreStrict(string predicates, string expected)
    {
        var clock = new DateTestClock { Now = DateTimeOffset.UnixEpoch.AddHours(12) };
        var host = new MockFileSystem();
        host.AddFile("/yesterday", "", DateTimeOffset.UnixEpoch.AddMinutes(-1));
        host.AddFile("/midnight", "", DateTimeOffset.UnixEpoch);
        host.AddFile("/noon", "", clock.Now);
        host.AddFile("/late", "", DateTimeOffset.UnixEpoch.AddDays(1).AddSeconds(-30));
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
            ["yesterday", "midnight", "noon", "late", .. predicates.Split(' ')])));
        Assert.Equal(0, await tool.ExecuteAsync(host, clock, CancellationToken.None));
        Assert.Equal(1, clock.Reads);
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("2023-11-14 23:00 -2 days", true)]
    [InlineData("2023-11-15 00:13:20 B", true)]
    [InlineData("2023-11-15 00:13:19 +02", false)]
    public async Task NewerThanTimeUsesClockZoneBeforeDeleting(string date, bool retained)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "keep", DateTimeOffset.FromUnixTimeSeconds(1700000000));
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "a", "-newermt", date, "-delete")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(retained, host.FileExists("/a"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task InvalidDateFailsBeforeTraversalEvenWhenUnreachable()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "keep");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "a", "-delete", "-o", "-newermt", "@x")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("-newermt", host.GetOutput(FileDescriptor.StdErr));
        Assert.True(host.FileExists("/a"));
    }

    // GNU findutils 4.10.0, with file timestamps fixed around 2026-01-01 00:00 UTC.
    [Theory]
    [InlineData("-mmin", "+0.5", 30, "/older\n")]
    [InlineData("-mmin", "-.5", 30, "/younger\n")]
    [InlineData("-mmin", "5e-1", 30, "/younger\n")]
    [InlineData("-mtime", ".5", 43200, "/cutoff\n/older\n")]
    [InlineData("-mtime", "+.5", 129600, "/older\n")]
    [InlineData("-mmin", "0", 0, "/younger\n")]
    [InlineData("-mmin", "1", 60, "/younger\n")]
    [InlineData("-mmin", "2", 60, "/cutoff\n/older\n")]
    [InlineData("-mmin", "+1", 60, "/older\n")]
    [InlineData("-mmin", "-10", 600, "/younger\n")]
    [InlineData("-mtime", "0", 86400, "/younger\n")]
    [InlineData("-mtime", "1", 86400, "/cutoff\n/older\n")]
    [InlineData("-mtime", "+1", 172800, "/older\n")]
    [InlineData("-mtime", "-1", 86401, "/younger\n")]
    [InlineData("-mtime", "2147483647", 0, "")]
    public async Task Find_AgePredicatesShareOneClockReading(string option, string count, int seconds, string expected)
    {
        var clock = new DateTestClock { Now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var baseline = clock.Now.AddSeconds(-seconds);
        var host = new MockFileSystem();
        host.AddFile("/younger", "a", baseline.AddTicks(1));
        host.AddFile("/cutoff", "b", baseline);
        host.AddFile("/older", "c", baseline.AddTicks(-1));

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation(
            "find", "/younger", "/cutoff", "/older", option, count)));
        Assert.Equal(0, await tool.ExecuteAsync(host, clock, CancellationToken.None));
        Assert.Equal(1, clock.Reads);
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-1k", "/0\0")]
    [InlineData("0", "/0\0")]
    [InlineData("1", "/1\0/2\0/3\0/511\0/512\0")]
    [InlineData("1b", "/1\0/2\0/3\0/511\0/512\0")]
    [InlineData("1w", "/1\0/2\0")]
    [InlineData("2c", "/2\0")]
    [InlineData("2", "/513\0/1023\0/1024\0")]
    [InlineData("+1", "/513\0/1023\0/1024\0/1025\0/2049\0")]
    [InlineData("2k", "/1025\0")]
    [InlineData("+1k", "/1025\0/2049\0")]
    [InlineData("-2k", "/0\0/1\0/2\0/3\0/511\0/512\0/513\0/1023\0/1024\0")]
    [InlineData("+2147483648c", "")]
    [InlineData("18446744073709551615G", "")]
    public async Task SizeComparesTheRoundedNumberOfUnits(string size, string selected)
    {
        int[] lengths = [0, 1, 2, 3, 511, 512, 513, 1023, 1024, 1025, 2049];
        var host = new MockFileSystem();
        foreach (var length in lengths)
            host.AddFile("/" + length, new string('a', length));
        var invocation = BuildInvocation("find",
            [.. lengths.Select(length => "/" + length), "-size", size, "-print0"]);
        var tool = Assert.IsType<Find>(Find.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Utf8Text.Encode(selected).ToArray(), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-1k", true)]
    [InlineData("1", false)]
    [InlineData("1M", false)]
    [InlineData("1G", false)]
    [InlineData("+1c", false)]
    public async Task SizeSelectsFilesForDeletion(string size, bool kept)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "xx");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "a", "-size", size, "-delete")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(kept, host.FileExists("/a"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("1K")]
    [InlineData("1m")]
    [InlineData("1g")]
    [InlineData("+")]
    [InlineData("1kb")]
    [InlineData("18446744073709551616")]
    public async Task InvalidSizeFailsBeforeMutation(string size)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "xx");
        var error = Assert.IsType<Error>(Find.TryParse(BuildInvocation("find", "a", "-size", size, "-delete")));

        Assert.Equal(1, await error.ExecuteAsync(host, CancellationToken.None));
        Assert.True(host.FileExists("/a"));
        Assert.Contains("-size", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Find_EmptyMatchesEmptyFileAndDirectory()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/empty");
        fileSystem.AddFile("/empty.txt", string.Empty);
        fileSystem.AddFile("/content.txt", "x");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/", "-maxdepth", "1", "-empty")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/empty\n/empty.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_InvalidPredicateReturnsError()
    {
        var fileSystem = new MockFileSystem();
        var tool = Assert.IsType<Error>(Find.TryParse(BuildInvocation("find", "-unknown")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("find: unknown predicate: -unknown\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Find_SymlinkModeOptionIsAccepted()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "data");

        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "-L", "/", "-maxdepth", "1")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/\n/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    private static async Task<bool> ExistsAsync(MockFileSystem fileSystem, FilePathKind kind, string path)
    {
        return await fileSystem.GetPathKindAsync(new FilePathLookup(new ShellPath(path), FileLinkFollowing.Follow), CancellationToken.None) == kind;
    }
}
