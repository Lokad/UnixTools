using System.Text;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class LsStreamingTests
{
    [Fact]
    public async Task PrintsSortedDirectoryHeadersBeforeLoadingEachListing()
    {
        var host = new MockFileSystem();
        host.AddFile("/root/a/inside-a", "");
        host.AddFile("/root/b/inside-b", "");
        host.AddFile("/zzz/end", "");
        var requests = new List<string>();
        host.BeforeListDirectory = path =>
        {
            requests.Add(path.Path);
            var expected = path.Path switch
            {
                "/root" => "/root:\n",
                "/root/a" => "/root:\na\nb\n\n/root/a:\n",
                "/root/b" => "/root:\na\nb\n\n/root/a:\ninside-a\n\n/root/b:\n",
                "/zzz" => "/root:\na\nb\n\n/root/a:\ninside-a\n\n/root/b:\ninside-b\n\n/zzz:\n",
                _ => throw new InvalidOperationException($"Unexpected listing: {path}")
            };
            Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        };

        Assert.Equal(0, await Parse("-R", "/zzz", "/root").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(["/root", "/root/a", "/root/b", "/zzz"], requests);
        Assert.EndsWith("/zzz:\nend\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-R", "a\nb\nc\n\n/root/a:\nx\nz\n\n/root/a/z:\n\n/root/b:\ny\n")]
    [InlineData("-Rr", "c\nb\na\n\n/root/b:\ny\n\n/root/a:\nz\nx\n\n/root/a/z:\n")]
    [InlineData("-Rt", "b\nc\na\n\n/root/b:\ny\n\n/root/a:\nx\nz\n\n/root/a/z:\n")]
    [InlineData("-RS", "c\na\nb\n\n/root/a:\nx\nz\n\n/root/a/z:\n\n/root/b:\ny\n")]
    public async Task PreservesRecursiveSortOrder(string options, string expected)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/root/a", DateTimeOffset.UnixEpoch);
        host.AddDirectory("/root/b", DateTimeOffset.UnixEpoch.AddDays(2));
        host.AddFile("/root/c", "cc", DateTimeOffset.UnixEpoch.AddDays(1));
        host.AddDirectory("/root/a/z", DateTimeOffset.UnixEpoch);
        host.AddFile("/root/a/x", "x", DateTimeOffset.UnixEpoch);
        host.AddFile("/root/b/y", "", DateTimeOffset.UnixEpoch);
        host.AddFile("/root/.hidden/ignored", "");

        Assert.Equal(0, await Parse(options, "/root").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/root:\n" + expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public async Task OutputClosureStopsBeforeFurtherListings(bool appendFailed, int completedDirectories)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        if (completedDirectories > 0)
        {
            host.EnqueueAppendResult(DescriptorWriteResult.Open); // Root header.
            host.EnqueueDirectoryEntries([new DirectoryEntry("a", FilePathKind.Directory), new DirectoryEntry("b", FilePathKind.Directory)]);
        }
        if (completedDirectories > 1)
        {
            host.EnqueueAppendResult(DescriptorWriteResult.Open); // Root contents.
            host.EnqueueAppendResult(DescriptorWriteResult.Open); // Child header.
            host.EnqueueDirectoryEntries([new DirectoryEntry("nested", FilePathKind.Directory)]);
        }
        host.EnqueueAppendResult(!appendFailed
            ? DescriptorWriteResult.Closed
            : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (appendFailed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open); // Diagnostic.
        // Further listings, metadata reads or writes have no queued result and fail the test.

        Assert.Equal(appendFailed ? 1 : 0, await Parse("-R", "/zzz", "/root").ExecuteAsync(host, CancellationToken.None));

        var stdout = string.Concat(host.Appends.Where(a => a.Descriptor == FileDescriptor.StdOut)
            .Select(a => Encoding.UTF8.GetString(a.Content)));
        Assert.Equal(completedDirectories switch
        {
            0 => "/root:\n",
            1 => "/root:\na\nb\n",
            _ => "/root:\na\nb\n\n/root/a:\nnested\n"
        }, stdout);
        var diagnostics = host.Appends.Where(a => a.Descriptor == FileDescriptor.StdErr).ToArray();
        if (!appendFailed)
            Assert.Empty(diagnostics);
        else
            Assert.Equal("ls: Write failed\n", Encoding.UTF8.GetString(Assert.Single(diagnostics).Content));
    }

    [Fact]
    public async Task LaterDirectoryPreservesHeadersAndMissingOperandDiagnostics()
    {
        var host = new MockFileSystem();
        host.AddFile("/file", "");
        host.AddFile("/dir/child", "");

        Assert.Equal(2, await Parse("/file", "/missing", "/dir").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/file\n\n/dir:\nchild\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("ls: cannot access '/missing': No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-d", "a\nb\nd\n")]
    [InlineData("-dr", "d\nb\na\n")]
    [InlineData("-dS", "b\na\nd\n")]
    [InlineData("-dt", "a\nd\nb\n")]
    [InlineData("-dU", "b\nd\na\n")]
    [InlineData("-dF", "a*\nb*\nd/\n")]
    [InlineData("--directory", "a\nb\nd\n")]
    [InlineData("-r", "b\na\n\nd:\ninside\n")]
    [InlineData("-t", "a\nb\n\nd:\ninside\n")]
    [InlineData("-R", "a\nb\n\nd:\ninside\n")]
    [InlineData("--zero", "a\0b\0\nd:\ninside\0")]
    public async Task OrdersExplicitOperandsAndOnlyLabelsListings(string options, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a", DateTimeOffset.UnixEpoch.AddDays(2));
        host.AddFile("/b", "bb", DateTimeOffset.UnixEpoch);
        host.AddDirectory("/d", DateTimeOffset.UnixEpoch.AddDays(1));
        host.AddFile("/d/inside", "");

        Assert.Equal(0, await Parse(options, "b", "d", "a").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task BatchesHundredsOfOperandsAndRetainsDuplicates()
    {
        var host = new MockFileSystem();
        var paths = Enumerable.Range(0, 519).Select(i => $"f{i:000}").ToArray();
        foreach (var name in paths)
            host.AddFile("/" + name, "");

        Assert.Equal(0, await Parse([.. paths.Reverse(), paths[0]]).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new[] { 256, 256, 8 }, host.PathInfoBatches.Select(batch => batch.Paths.Count));
        Assert.All(host.PathInfoBatches, batch => Assert.Equal(FilePathInfoRequest.KindOnly, batch.Request));
        Assert.Empty(host.DirectoryListingBatches);
        Assert.Equal("f000\n" + string.Concat(paths.Select(p => p + "\n")), host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task OperandDiagnosticsStayInInputOrderWhileDataIsSorted()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");
        host.AddFile("/b", "");

        Assert.Equal(2, await Parse("z", "b", "we'rd", "a", "a'$").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\nb\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("ls: cannot access 'z': No such file or directory\n" +
            "ls: cannot access \"we'rd\": No such file or directory\n" +
            "ls: cannot access 'a'\\''$': No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task PlainListingReservesNameSlotsBeforeSorting()
    {
        var memory = new MemoryGovernor(ShellOutputBuffer.TargetBufferSize);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.AddFile("/root/a", "");

        Assert.Equal(1, await Parse("/root").ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Fact]
    public async Task RefusesUnadmittedOperandStorageAndReleasesOutput()
    {
        var memory = new MemoryGovernor(ShellOutputBuffer.TargetBufferSize);
        var host = new MockFileSystem { MemoryBudget = memory };

        Assert.Equal(1, await Parse("b", "a").ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.PathInfoBatches);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Fact]
    public async Task EarlierMissingOperandRemainsAFailureWhenOutputCloses()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Missing, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueAppendResult(DescriptorWriteResult.Open); // Missing operand diagnostic.
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);

        Assert.Equal(2, await Parse("-R", "/missing", "/root", "/zzz").ExecuteAsync(host, CancellationToken.None));
    }

    [Fact]
    public async Task CancellationDuringTraversalStopsBeforeChildOutput()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/root/a/file", "");
        host.BeforeListDirectory = path =>
        {
            if (path.Path == "/root/a")
                cancellation.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Parse("-R", "/root").ExecuteAsync(host, cancellation.Token));

        Assert.Equal("/root:\na\n\n/root/a:\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("ls -RaA ./root/")]
    [InlineData("ls -AR ./root/")]
    [InlineData("ls -R --almost-all ./root/")]
    public async Task PreservesRelativeHeadersAndHiddenUnicodeDirectories(string listing)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/root/.hidden/file", ""),
            ("/work/root/報告/file", "")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /work; " + listing, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("./root/:\n.hidden\n報告\n\n./root/.hidden:\nfile\n\n./root/報告:\nfile\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task HeadCanCloseARecursiveListing()
    {
        var tree = EndToEndHarness.BuildTree(
            Enumerable.Range(0, 10_000).Select(i => ($"/root/file{i:D5}", "")).ToArray());

        await using var result = await EndToEndHarness.RunScriptAsync("ls -R /root | head -n 3", tree)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/root:\nfile00000\nfile00001\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    private static Ls Parse(params string[] arguments) =>
        Assert.IsType<Ls>(Ls.TryParse(new CommandInvocation("ls", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], null, null, null)));
}
