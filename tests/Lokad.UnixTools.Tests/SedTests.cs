using System;
using Lokad.UnixTools.Hosting.Memory;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;

namespace Lokad.UnixTools.Tests;

public sealed partial class SedTests
{
    [Fact]
    public async Task Sed_InPlacePublishesTheClosedSiblingWithoutDeletingItsFormerName()
    {
        var host = new MockFileSystem { DeleteFileError = new OperationError("unexpected cleanup\n") };
        host.AddFile("/file", "old\n");
        var renames = 0;
        host.RenameEntryError = (source, destination, _) =>
        {
            Assert.Equal(0, host.OpenFileCount);
            Assert.Equal("/file.sed-tmp", source.Path);
            Assert.Equal("/file", destination.ResolveWithoutSymbolicLinks().Item1.Path);
            renames++;
            return null;
        };
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i", "s/old/new/", "./file")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(1, renames);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("new\n", host.ReadFile("/file"));
        Assert.False(host.FileExists("/file.sed-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sed_InPlaceRenameFailurePreservesTheInputAndReportsCleanupErrors(bool cleanupFails)
    {
        var host = new MockFileSystem
        {
            RenameEntryError = (_, _, _) => new FileTransferError(
                new OperationError("rename denied\n"), FileTransferOperand.Destination),
            DeleteFileError = cleanupFails ? new OperationError("cleanup denied\n") : null
        };
        host.AddFile("/file", "old\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i.bak", "s/old/new/", "./file")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("sed: ./file: rename denied\n" + (cleanupFails ? "sed: /file.sed-tmp: cleanup denied\n" : ""),
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("old\n", host.ReadFile("/file"));
        Assert.Equal("old\n", host.ReadFile("/file.bak"));
        Assert.Equal(cleanupFails, host.FileExists("/file.sed-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    /// <summary>
    /// Covers the direct sed tool behavior without going through shell parsing.
    /// These tests define expected sed semantics rather than the current implementation.
    /// </summary>
    [Fact]
    public async Task Sed_SubstitutesFirstMatch()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "foo bar\nfoo\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/foo/baz/", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("baz bar\nbaz\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SubstitutesGlobally()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "foo foo\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/foo/bar/g", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("bar bar\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("s/.*/&&/")]
    [InlineData(@"s/.*/\U&&/")]
    [InlineData(@"s/^\(.*\)$/\1\1/g")]
    public async Task Sed_RejectsRepeatedSubstitutionGrowth(string substitution)
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new MemoryGovernor(16L * 1024 * 1024) };
        fileSystem.AddFile("/file.txt", "x\n");
        // The substitutions would produce 32 MiB before accounting for earlier results.
        var script = string.Join(';', Enumerable.Repeat(substitution, 25));
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", script, "/file.txt")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var exitCode = await tool.ExecuteAsync(fileSystem, cancellation.Token);

        Assert.Equal(2, exitCode);
        Assert.Contains("shared memory budget exhausted", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task Sed_RejectsGlobalLiteralReplacementGrowth()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new MemoryGovernor(8L * 1024 * 1024) };
        fileSystem.AddFile("/file.txt", new string('x', 4096));
        var script = "s/x/" + new string('y', 4097) + "/g";
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", script, "/file.txt")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var exitCode = await tool.ExecuteAsync(fileSystem, cancellation.Token);

        Assert.Equal(2, exitCode);
        Assert.Contains("shared memory budget exhausted", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_RejectsOversizedUtf8SubstitutionResult()
    {
        const long MemoryBudgetBytes = 24L * 1024 * 1024;
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        // The source and doubled result need 9 and 18 MiB respectively.
        fileSystem.AddFile("/file.txt", new string('\u754c', 3 * 1024 * 1024));
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "s/.*/&&/", "/file.txt")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var exitCode = await tool.ExecuteAsync(fileSystem, cancellation.Token);

        Assert.Equal(2, exitCode);
        Assert.Contains("shared memory budget exhausted", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_AllowsSubstitutionWithinTheSharedAllowance()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", new string('x', 8 * 1024 * 1024));
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "s/.*/&&/", "/file.txt")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var exitCode = await tool.ExecuteAsync(fileSystem, cancellation.Token);

        Assert.Equal(0, exitCode);
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SubstitutionPreservesUnicodeAcrossBuilderChunks()
    {
        var fileSystem = new MockFileSystem();
        var original = new string('a', 4095) + "\U0001f680\n";
        fileSystem.AddFile("/file.txt", original);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/a/a/", "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(original, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_InPlaceSubstitutionLimitPreservesFilesAndClosesDescriptors()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new MemoryGovernor(8L * 1024 * 1024) };
        var original = new string('a', 40000) + "\n" + new string('x', 4096) + "\n";
        fileSystem.AddFile("/file.txt", original);
        fileSystem.AddFile("/file.txt.bak", "existing backup");
        var script = "2s/x/" + new string('y', 4097) + "/g";
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i.bak", script, "/file.txt")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var exitCode = await tool.ExecuteAsync(fileSystem, cancellation.Token);

        Assert.Equal(2, exitCode);
        Assert.Contains("shared memory budget exhausted", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(original, fileSystem.ReadFile("/file.txt"));
        Assert.Equal("existing backup", fileSystem.ReadFile("/file.txt.bak"));
        Assert.False(fileSystem.FileExists("/file.txt.sed-tmp"));
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task Sed_AutoPrintsUnchangedLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "foo\nkeep\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/foo/bar/", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("bar\nkeep\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_PrintRangeWithSuppress()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb\nc\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "1,2p", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("a\nb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_ListsLineWithEscapes()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\tb\r\ncontrol\u0001\\end\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "l", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\\tb\\r$\ncontrol\\001\\\\end$\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_ListsAddressedRangeWithSuppress()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\tb\nc\nd\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "1,2l", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\\tb$\nc$\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_ListsAddressedBlockWithSuppress()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\tb\nc\nd\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "1,2{l;}", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\\tb$\nc$\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_DollarAddressMatchesLastInputLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/a.txt", "a1\na2\n");
        fileSystem.AddFile("/b.txt", "b1\nb2\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "$p", "/a.txt", "/b.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("b2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_NegatesAddress()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb\nc\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "2!p", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\nc\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_QuitStopsAfterCurrentAutoPrintedLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb\nc\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "2q", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a\nb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SilentQuitStopsWithoutPrintingCurrentLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb\nc\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "2Q7", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(7, exitCode);
        Assert.Equal("a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SupportsDashRAsExtendedRegexAlias()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "foofoo\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-r", "s/(foo)+/bar/", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("bar\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SupportsRegexpExtendedLongAlias()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "foofoo\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "--regexp-extended", "s/(foo)+/bar/", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("bar\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-i.bak", "-i", false)]
    [InlineData("--in-place=.bak", "-i", false)]
    [InlineData("-i.bak", "--in-place", false)]
    [InlineData("-i", "-i.bak", true)]
    [InlineData("-i.old", "--in-place=.bak", true)]
    [InlineData("-i.bak", "-i*", false)]
    [InlineData("-i.bak", "--in-place=*", false)]
    [InlineData("-i", "-i*.bak", true)]
    [InlineData("-i*", "--in-place=*.bak", true)]
    public async Task Sed_LastInPlaceOptionSetsTheEntireSuffix(string first, string last, bool backup)
    {
        var transfers = new List<string>();
        var host = new MockFileSystem { BeforeFileTransfer = path => transfers.Add(path.Path) };
        host.AddFile("/a", "A\n");
        host.AddFile("/a.bak", "KEEP\n");
        host.AddFile("/a*", "unrelated");
        host.AddFile("/a*.bak", "unrelated");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", first, last, "s/A/X/", "a")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("X\n", host.ReadFile("/a"));
        Assert.Equal(backup ? "A\n" : "KEEP\n", host.ReadFile("/a.bak"));
        Assert.Equal("unrelated", host.ReadFile("/a*"));
        Assert.Equal("unrelated", host.ReadFile("/a*.bak"));
        Assert.Equal(backup ? new[] { "/a.bak", "/a" } : ["/a"], transfers);
        Assert.False(host.FileExists("/a.sed-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("**", "a", "aa")]
    [InlineData("before-*", "a", "before-a")]
    [InlineData("backups/*", "dir/a", "backups/dir/a")]
    [InlineData("bak*", "./a", "bak./a")]
    [InlineData("*.sed-tmp", "a", "a.sed-tmp")]
    public async Task Sed_BackupTemplateUsesOriginalOperandRelativeToWorkingDirectory(
        string template, string input, string backup)
    {
        var host = new MockFileSystem();
        var source = "/wd/" + (input.StartsWith("./", StringComparison.Ordinal) ? input[2..] : input);
        host.AddFile("/wd/" + backup, "prior");
        host.AddFile(source, "A");
        var args = new[] { "-i" + template, "s/A/B/", input }.Select(ShellValue.FromText).ToArray();
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(new CommandInvocation(
            "sed", args, new ShellPath("/wd"), [], null, null, null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("B", host.ReadFile(source));
        Assert.Equal("A", host.ReadFile("/wd/" + backup));
        Assert.False(host.FileExists("/wd/a.sed-tmp.1"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("./*")]
    [InlineData("../*")]
    [InlineData("bad\n*")]
    [InlineData("**")]
    public async Task Sed_RejectsAliasingOrInvalidBackupBeforeStaging(string template)
    {
        var host = new MockFileSystem { BeforeWritableOpen = _ => Assert.Fail("Unexpected staged edit") };
        var name = template == "**" ? new string('a', 2100) : "a";
        host.AddFile("/" + name, "original");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i" + template, "s/o/X/", name)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("original", host.ReadFile("/" + name));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Sed_CancellationDuringBackupDoesNotPublishTheEdit()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/a", "A");
        host.AddFile("/bak/a", "old");
        host.BeforeFileTransfer = path =>
        {
            Assert.Equal("/bak/a", path.Path);
            cancellation.Cancel();
        };
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-ibak/*", "s/A/B/", "a")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Equal("old", host.ReadFile("/bak/a"));
        Assert.Equal("A", host.ReadFile("/a"));
        Assert.False(host.FileExists("/a.sed-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Sed_MissingBackupDirectoryReportsExpandedPathAndDiscardsStage()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-ibackups/*", "s/A/B/", "a")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("backups/a", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("A", host.ReadFile("/a"));
        Assert.False(host.FileExists("/a.sed-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Sed_InPlaceRetriesCollisionsWithoutReadingInputOrChangingOccupiedNames()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\na\n");
        fileSystem.AddFile("/file.txt.sed-tmp", "occupied");
        var attempts = new List<string>();
        fileSystem.BeforeWritableOpen = path =>
        {
            attempts.Add(path.Path);
            Assert.Equal(0, fileSystem.ReadBytesConsumed);
            if (path.Path == "/file.txt.sed-tmp.2")
                fileSystem.AddFile(path.Path, "created concurrently");
        };
        fileSystem.BeforeGetPathInfo = path =>
            Assert.DoesNotContain(".sed-tmp", path.Path);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i.sed-tmp.1", "s/a/b/", "/file.txt")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));

        Assert.Equal(new[] { "/file.txt.sed-tmp", "/file.txt.sed-tmp.2", "/file.txt.sed-tmp.3" }, attempts);
        Assert.Equal("b\nb\n", fileSystem.ReadFile("/file.txt"));
        Assert.Equal("a\na\n", fileSystem.ReadFile("/file.txt.sed-tmp.1"));
        Assert.Equal("occupied", fileSystem.ReadFile("/file.txt.sed-tmp"));
        Assert.Equal("created concurrently", fileSystem.ReadFile("/file.txt.sed-tmp.2"));
        Assert.False(fileSystem.FileExists("/file.txt.sed-tmp.3"));
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task Sed_InPlaceCancellationBeforeClaimPreservesOccupiedName()
    {
        using var cancellation = new CancellationTokenSource();
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\n");
        fileSystem.BeforeWritableOpen = path =>
        {
            fileSystem.AddFile(path.Path, "created concurrently");
            cancellation.Cancel();
        };
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i", "s/a/b/", "/file.txt")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(fileSystem, cancellation.Token));

        Assert.Equal("a\n", fileSystem.ReadFile("/file.txt"));
        Assert.Equal("created concurrently", fileSystem.ReadFile("/file.txt.sed-tmp"));
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task Sed_InPlaceLongOptionWithSuffixCreatesBackup()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "--in-place=.orig", "s/a/b/", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("b\n", fileSystem.ReadFile("/file.txt"));
        Assert.Equal("a\n", fileSystem.ReadFile("/file.txt.orig"));
    }

    [Fact]
    public async Task Sed_ReadsScriptFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/script.sed", "1p\n$p\n");
        fileSystem.AddFile("/file.txt", "a\nb\nc\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "-f", "/script.sed", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\nc\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_PreservesScriptFileAndExpressionOrder()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/script.sed", "s/a/b/\n");
        fileSystem.AddFile("/file.txt", "a\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            "-n",
            "-f",
            "/script.sed",
            "-e",
            "s/b/c/",
            "-e",
            "p",
            "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("c\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SupportsLongAliases()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/script.sed", "2p\n");
        fileSystem.AddFile("/file.txt", "a\nb\nc\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            "--quiet",
            "--expression=1p",
            "--file=/script.sed",
            "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\nb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_UsesExplicitScripts()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "-e", "s/a/b/", "-e", "p", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_AllowsSemicolonsInsideSubstitution()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "plusSign: nonzero}\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            "1s/plusSign: nonzero}/plusSign: nonzero ; textColor: #(color)}/;1s/color/mainColor/",
            "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("plusSign: nonzero ; textColor: #(mainColor)}\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_AllowsSemicolonSubstitutionInsideAddressedBlock()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            "show scalar \"A\" c1 {tileTab: \"Tab\" ; tileColor: #(checkColor)} with\n" +
            "show table \"B\" with\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            @"/show scalar/ {/{tileTab:/ s/; tileColor/; textAlign: center ; tileColor/; }",
            "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(
            "show scalar \"A\" c1 {tileTab: \"Tab\" ; textAlign: center ; tileColor: #(checkColor)} with\n" +
            "show table \"B\" with\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_AppendsTextAfterAddressedLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "first\nsecond\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "1a inserted", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("first\ninserted\nsecond\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_AppendedTextKeepsSemicolon()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "first\nsecond\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "1a inserted;2p", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("first\ninserted;2p\nsecond\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_ChangesAddressedLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "first\nsecond\nthird\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", @"2c\changed", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("first\nchanged\nthird\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_ChangesAddressedRangeOnce()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "first\nsecond\nthird\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", @"1,2c\changed", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("changed\nthird\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_ReportsUnsupportedCommand()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "first\nsecond\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "1J", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("sed: unsupported command: J\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_HelpDescribesSupportedSubset()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "--help")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Contains("Supported commands: p, =, d, l", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_ReadsFromStandardInputWhenNoFileIsProvided()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("foo\nbar\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/foo/baz/")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("baz\nbar\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_ContinuesLineNumbersAcrossMultipleFiles()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/a.txt", "a1\na2\n");
        fileSystem.AddFile("/b.txt", "b1\nb2\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "2,3p", "/a.txt", "/b.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a2\nb1\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_ReportsMissingInputFileAndContinues()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/present.txt", "foo\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/foo/bar/", "/missing.txt", "/present.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("bar\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("sed: /missing.txt: No such file or directory\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_ReportsMissingScript()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("sed: missing script\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_ReportsInvalidOption()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-J", "s/a/b/")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("sed: invalid option -- -J\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_SupportsInPlaceOption()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i", "s/a/b/", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("b\n", fileSystem.ReadFile("/file.txt"));
    }

    [Fact]
    public async Task Sed_UsesBasicRegularExpressionsByDefault()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "foo\nfoofoo\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/(foo)/bar/", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("foo\nfoofoo\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_UsesExtendedRegularExpressionsWithDashE()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "foo\nfoofoo\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-E", "s/(foo)+/bar/", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("bar\nbar\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_BasicRegexSupportsStarQuantifier()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "fo\nfoo\nfooo\nf\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "/^fo*$/p", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("fo\nfoo\nfooo\nf\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_PrintRegexAddress()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "keep\nmatch this\nskip\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", @"/match/p", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("match this\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(@"\|/some/path|p", "/some/path\n")]
    [InlineData(@"\#^/some/path$#p", "/some/path\n")]
    [InlineData(@"\;/some/path;p;$p", "/some/path\nlast\n")]
    [InlineData(@"\{/some/path{p", "/some/path\n")]
    [InlineData(@"\}/some/path}p", "/some/path\n")]
    [InlineData(@"\\/some/path\p", "/some/path\n")]
    [InlineData(@"\|path\|with;{braces}|p", "path|with;{braces}\n")]
    [InlineData(@"\|/some/path|,\#last#p", "/some/path\npath|with;{braces}\nlast\n")]
    [InlineData(@"2,\|last|p", "/some/path\npath|with;{braces}\nlast\n")]
    [InlineData(@"\|/some/path|,3p", "/some/path\npath|with;{braces}\n")]
    [InlineData(@"/keep/,\|/some/path|p", "keep\n/some/path\n")]
    [InlineData(@"\|/some/path|!{p;}", "keep\npath|with;{braces}\nlast\n")]
    [InlineData(@"\|/some/path|{s|path|file|;p;}", "/some/file\n")]
    [InlineData(@"\|/some/path|i inserted;{text}", "inserted;{text}\n")]
    public async Task Sed_AlternateRegexAddressDelimiters(string script, string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "keep\n/some/path\npath|with;{braces}\nlast\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", script, "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(@"\|[^|]|p", "|\nx\n", "x\n")]
    [InlineData(@"\|[/|]|p", "/\n|\nx\n", "/\n|\n")]
    [InlineData(@"\;[;];p", ";\nx\n", ";\n")]
    [InlineData(@"/[/]/p", "/\nx\n", "/\n")]
    [InlineData(@"\|[]|]|p", "]\n|\nx\n", "]\n|\n")]
    [InlineData(@"\|[^]|]|p", "]\n|\nx\n", "x\n")]
    [InlineData(@"\|[[:digit:]|]|p", "1\n|\nx\n", "1\n|\n")]
    [InlineData(@"\|[[:punct:]|]|p", ".\n|\nx\n", ".\n|\n")]
    [InlineData(@"\:[[:digit:]]:p", "1\n:\nx\n", "1\n")]
    [InlineData(@"\:[[:punct:]]:p", ".\n:\nx\n", ".\n:\n")]
    [InlineData(@"\|[{};|]|{p;}", "{\n}\n;\n|\nx\n", "{\n}\n;\n|\n")]
    [InlineData(@"\|[|]|,\#[#]#p", "x\n|\nmiddle\n#\nz\n", "|\nmiddle\n#\n")]
    [InlineData(@"s|[|]|[|;p", "|\nx\n", "[\nx\n")]
    [InlineData(@"\|[[:digit:]|]|s|[|]|X|p", "1|\nx\n", "1X\n")]
    public async Task Sed_DelimitersInsideBracketExpressions(string script, string input, string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", input);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", script, "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(@"\")]
    [InlineData(@"\|unterminated")]
    [InlineData(@"\|escaped closing delimiter\|")]
    [InlineData("\\\np")]
    [InlineData(@"1,\|unterminated")]
    [InlineData(@"\|[|d")]
    [InlineData(@"\|[[:digit:]|d")]
    public async Task Sed_InvalidAlternateRegexAddressPreservesInPlaceFiles(string script)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "original\n");
        fileSystem.AddFile("/file.txt.bak", "previous backup\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i.bak", script, "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.StartsWith("sed: ", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("original\n", fileSystem.ReadFile("/file.txt"));
        Assert.Equal("previous backup\n", fileSystem.ReadFile("/file.txt.bak"));
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task Sed_RegexAddressExcludesTheTerminalNewline()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "one\ntwo\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "/\n/p", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_RegexAddressPreservesCarriageReturns()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "one\r\ntwo\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "/\r/p", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("one\r\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_AcceptsTheMaximumGroupNestingDepth()
    {
        const int groupDepth = 64;
        var script = string.Concat(Enumerable.Repeat("1{", groupDepth))
            + "p"
            + new string('}', groupDepth);
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "one\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", script, "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("one\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_RejectsExcessiveGroupNesting()
    {
        const int groupDepth = 65;
        var script = string.Concat(Enumerable.Repeat("1{", groupDepth))
            + "p"
            + new string('}', groupDepth);
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "one\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", script, "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("sed: group nesting limit exceeded\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_PrintMixedRangeFromLineToRegex()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb\nstop\nc\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", @"2,/stop/p", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("b\nstop\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_PrintMixedRangeFromRegexToLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nmark\nc\nd\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", @"/mark/,3p", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("mark\nc\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_ExtendedRegexSupportsQuestionQuantifier()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "color\ncolour\ncolouur\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "-E", "/colou?r/p", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("color\ncolour\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_BasicRegexTreatsQuestionMarkAsLiteral()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "color?\ncolour\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "/color?/p", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("color?\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SupportsBasicCaptureGroupsAndBackreferences()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "abc-123\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", @"s/^\([a-z][a-z][a-z]\)-\([0-9][0-9][0-9]\)$/\2:\1/", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("123:abc\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SupportsReplacementBackreferences()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "ab\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", @"s/^\(a\)\(b\)$/\2\1/", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("ba\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_DoesNotSupportForwardReferences()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "ab\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", @"s/^\(a\)\(b\)$/\3\1/", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.NotEqual(0, exitCode);
    }

    [Fact]
    public async Task Sed_SupportsEscapedLiteralsInPatterns()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a.c*\nabc\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", @"/^a\.c\*$/p", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a.c*\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_DeletesAddressedLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "first\nsecond\nthird\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "2d", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("first\nthird\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_DeletesLinesMatchingRegexAddress()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "keep\nskip this\nkeep too\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", @"/^skip /d", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("keep\nkeep too\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_DeletesMixedRangeFromLineToRegex()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "keep\nstart\nmiddle\nend\nkeep2\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", @"2,/end/d", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("keep\nkeep2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_DeletesMixedRangeFromRegexToLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "keep\nstart\nmiddle\nend\nkeep2\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", @"/start/,4d", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("keep\nkeep2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SupportsTypicalBasicRegexExamples()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "foo\nfao\nf123\n");

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "-e", "/^f.o$/p", "-e", "/^f[0-9][0-9][0-9]$/p", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("foo\nfao\nf123\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }
}
