using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class HostResultTests
{
    [Fact]
    public async Task DefaultErrorSurvivesFailureFactoriesAndDiagnosticOutput()
    {
        OperationError failure = default;
        Assert.Equal(OperationErrorKind.Unknown, failure.Kind);
        Assert.Equal("Unknown error\n", failure.Message);
        Assert.Equal("Unknown error", DescriptorWriteResult.Failure(failure).Error?.MessageWithoutTerminator);

        var host = new MockFileSystem();
        var result = FileOpenResult.Failed(default);
        Assert.Equal(FileOpenOutcome.Failed, result.Outcome);
        Assert.Equal(0, await ShellToolErrors.WritePathErrorAsync(host, FileDescriptor.StdErr,
            "cat", "input"u8.ToArray(), result.Error, CancellationToken.None));
        Assert.Equal("cat: input: Unknown error\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public void MetadataDistinguishesUnknownFromEmptyAndRejectsNegativeSizes()
    {
        Assert.Null(Metadata(null).Size);
        Assert.Equal(0, Metadata(0).GetRequiredSize());
        Assert.Equal(long.MaxValue, Metadata(long.MaxValue).GetRequiredSize());
        Assert.Throws<ArgumentOutOfRangeException>("size", () => Metadata(-1));

        static FileMetadata Metadata(long? size) =>
            new(size, DateTimeOffset.UnixEpoch, FileAccessRights.Read, null, null, null, null, null);
    }
}
