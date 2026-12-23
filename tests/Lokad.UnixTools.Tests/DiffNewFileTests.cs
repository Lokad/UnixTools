using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class DiffNewFileTests
{
    private const string Epoch = "\t1970-01-01 00:00:00.000000000 +0000\n";
    private const string First = "\t2023-11-14 22:13:20.000000000 +0000\n";
    private const string Second = "\t2023-11-14 22:13:20.123456700 +0000\n";

    [Theory]
    [InlineData("-u a b", "--- a" + First + "+++ b" + Second)]
    [InlineData("-c a b", "*** a" + First + "--- b" + Second)]
    [InlineData("-u -Lleft a b", "--- left\n+++ b" + Second)]
    [InlineData("-c -Lleft -Lright a b", "*** left\n--- right\n")]
    [InlineData("-u - b", "--- -\n+++ b" + Second)]
    [InlineData("-Nu a missing", "--- a" + First + "+++ missing" + Epoch)]
    [InlineData("-Nu missing b", "--- missing" + Epoch + "+++ b" + Epoch)]
    public async Task DiffHeadersUseCapturedUtcMetadataExceptOnLabelledSides(string args, string header)
    {
        var host = new MockFileSystem();
        var time = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        host.AddFile("/a", "old\n", time);
        host.AddFile("/b", "new\n", time.AddTicks(1234567).ToOffset(TimeSpan.FromHours(2)));
        host.SetStandardInput("stdin\n");
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", args.Split(' '))));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.StartsWith(header, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(args.Contains(" - b") ? 1 : 2, host.ResolutionBatches.Count);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("--unidirectional-new-file missing a", 1, "0a1\n> a\n")]
    [InlineData("--unidirectional-new-file missing empty", 0, "")]
    [InlineData("-y --unidirectional-new-file missing empty", 0, "")]
    [InlineData("--unidirectional-new-file -N a missing", 1, "1d0\n< a\n")]
    [InlineData("-N --unidirectional-new-file a missing", 1, "1d0\n< a\n")]
    [InlineData("-NN missing a", 1, "0a1\n> a\n")]
    [InlineData("--new-file a missing", 1, "1d0\n< a\n")]
    [InlineData("-N - missing", 1, "1d0\n< stdin\n")]
    [InlineData("-NyW30 a missing", 1, "a\t      <\n")]
    [InlineData("-Nq a missing", 1, "Files a and missing differ\n")]
    [InlineData("-Ns missing empty", 0, "Files missing and empty are identical\n")]
    [InlineData("-N missing binary", 1, "Binary files missing and binary differ\n")]
    [InlineData("-N -U0 -Lold -Lnew missing a", 1, "--- old\n+++ new\n@@ -0,0 +1 @@\n+a\n")]
    public async Task SingleConfirmedMissingOperandIsEmpty(string flags, int status, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\n");
        host.AddFile("/empty", "");
        host.AddFile("/binary", "a\0b");
        host.SetStandardInput("stdin\n");
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", flags.Split(' '))));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/missing"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("a missing")]
    [InlineData("-y a missing")]
    [InlineData("missing absent")]
    [InlineData("--to-file=missing a")]
    public async Task OneSidedModeReportsMissingRightOperand(string arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\n");
        var tool = UnixToolRegistry.All.Factories["diff"](
            BuildInvocation("diff", ["--unidirectional-new-file", .. arguments.Split(' ')]));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ReadFailureOnBorrowedInputIsStillAnError()
    {
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            PathResolutions = [FilePathResolutionResult.Success(FilePathInfo.FromKind(FilePathKind.Missing))
                with { File = FileSnapshotResult.Failure(new OperationError("missing\n")) }]
        };
        host.EnqueueByteReadResult("a\n"u8.ToArray(),
            ByteReadResult.Failure(2, new OperationError("read failed\n"), false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", "-Na", "-", "missing")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task TwoMissingOperandsRemainErrors()
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", "-N", "a", "b")));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("diff: a: No such file or directory\ndiff: b: No such file or directory\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("Permission denied\n")]
    [InlineData("No such file or directory\n")]
    public async Task FailedCaptureOfKnownFileNeverBecomesAnEmptyFile(string error)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\n");
        host.AddFile("/b", "b\n");
        host.AddReadOpenError("/b", error);
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", "-N", "a", "b")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("diff: b: " + error, host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(2, host.ResolutionBatches.Count);
    }
}
