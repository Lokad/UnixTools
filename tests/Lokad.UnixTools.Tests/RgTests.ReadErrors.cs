using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("--files-without-match")]
    [InlineData("-c", "--include-zero")]
    public async Task Rg_FailedInputDoesNotEstablishAbsence(params string[] options)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("miss\n"u8.ToArray(), ByteReadResult.Failure(5, new OperationError("failed\n"), true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. options, "-F", "hit", "-"])));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Rg_PatternFileReadFailureStopsBeforeLaterFilesAndSearch(
        bool successfulPrefix, bool reachedEof)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        if (successfulPrefix)
            host.EnqueueByteReadResult("match\n"u8.ToArray(), ByteReadResult.Success(6, reachedEoF: false));
        // Even malformed pattern bytes must not be compiled after a failed read.
        host.EnqueueByteReadResult("[\n"u8.ToArray(), ByteReadResult.Failure(2, error: new OperationError("provider: read refused \r\n\n"), reachedEof));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-f", "patterns.txt", "-f", "next.txt", "/input.txt")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal("rg: patterns.txt: provider: read refused \r\n\n"u8.ToArray(), error.Content);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("--quiet", true)]
    [InlineData("--no-messages", false)]
    [InlineData("--json", true)]
    public async Task Rg_PatternFileReadFailureHonorsDiagnosticMode(string option, bool reportsError)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        if (reportsError)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", option, "-f", "patterns.txt", "/input.txt")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        if (reportsError)
        {
            var error = Assert.Single(host.Appends);
            Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
            Assert.Equal("rg: patterns.txt: Bad file descriptor\n"u8.ToArray(), error.Content);
        }
        else
        {
            Assert.Empty(host.Appends);
        }
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Rg_PatternFileReadFailureRetainsToolStatusWhenDiagnosticWriteFails()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-f", "patterns.txt", "/input.txt")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal("rg: patterns.txt: Bad file descriptor\n"u8.ToArray(), error.Content);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }
}
