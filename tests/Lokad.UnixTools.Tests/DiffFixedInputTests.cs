using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class DiffFixedInputTests
{
    [Theory]
    [InlineData("--from-file=c", "1a2\n> b\n1a2\n> B\n")]
    [InlineData("--to-file=c", "2d1\n< b\n2d1\n< B\n")]
    [InlineData("--from-file=c --from-file c", "1a2\n> b\n1a2\n> B\n")]
    [InlineData("--to-file c --to-file=c", "2d1\n< b\n2d1\n< B\n")]
    [InlineData("--from-file=c --unchanged-line-format=", "b\nB\n")]
    [InlineData("-q --from-file=c", "Files c and a differ\nFiles c and b differ\n")]
    public async Task ReusesOneFixedSnapshotAcrossIndependentComparisons(string options, string output)
    {
        var host = new MockFileSystem();
        host.AddFile("/c", "A\nc\n");
        host.AddFile("/a", "A\nb\nc\n");
        host.AddFile("/b", "A\nB\nc\n");
        host.AfterReadOpen = path =>
        {
            if (path.Path == "/c")
                host.AddFile("/c", "replacement\n");
            return Task.CompletedTask;
        };
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", [..options.Split(' '), "a", "b"])));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Single(host.ResolutionBatches.SelectMany(batch => batch), path => path.Path == "/c");
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("--from-file=a --to-file=a")]
    [InlineData("--from-file=a --from-file=b")]
    [InlineData("--to-file=b --to-file=a --to-file=b")]
    [InlineData("--from-file=a --from-file=./a")]
    public async Task DifferentFixedOperandsAreRejectedBeforeIO(string options)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Diff.TryParse(BuildInvocation("diff", [..options.Split(' '), "a", "b"])));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.ResolutionBatches);
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task ErrorsDoNotMaskLaterComparisonsOrLoseTroubleStatus()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\n");
        host.AddFile("/b", "b\n");
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", "--from-file=a", "missing", "b", "a")));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("1c1\n< a\n---\n> b\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task DirectoryPairsReuseExclusionsAndOmitOtherOperandsFromPreambles()
    {
        var host = new MockFileSystem();
        host.AddFile("/d/a", "a\n");
        host.AddFile("/e/a", "e\n");
        host.AddFile("/f/a", "f\n");
        host.AddFile("/f/skip", "hidden");
        host.SetStandardInput("skip\n");
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", "-X", "-", "--from-file=d", "e", "f")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("diff -X - '--from-file=d' d/a e/a\n1c1\n< a\n---\n> e\n" +
            "diff -X - '--from-file=d' d/a f/a\n1c1\n< a\n---\n> f\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task FixedStdinCannotBeReopened()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a\n");
        host.AddFile("/b", "b\n");
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", "--from-file=-", "b", "b")));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("1c1\n< a\n---\n> b\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("stream", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task NoOtherOperandsRequiresNoFileReads()
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", "--from-file=unused")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.ResolutionBatches);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
    }
}
