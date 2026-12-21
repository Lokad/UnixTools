using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class SplitTests
{
    [Theory]
    [InlineData("")]
    [InlineData("ab,c", "ab,c")]
    [InlineData("ab,cd", "ab,", "cd")]
    [InlineData("a,b,cd", "a,b,", "cd")]
    [InlineData("abcdefg,h", "abcde", "fg,h")]
    [InlineData("a,12345,6", "a,", "12345", ",6")]
    [InlineData("a,bcde,", "a,", "bcde,")]
    [InlineData("a,\0bb", "a,", "\0bb")]
    [InlineData("a,b,cde,gh,,i", "a,b,", "cde,", "gh,,", "i")]
    public async Task LineBytes_PrefersCompleteRecordsAcrossReadBoundaries(string input, params string[] expected)
    {
        var bytes = Utf8Text.Encode(input);
        for (var stride = 1; stride <= Math.Max(1, bytes.Length); stride++)
        {
            var files = new MockFileSystem();
            var host = new TestOperationVisitor([]) { FileHost = files };
            for (var offset = 0; offset < bytes.Length; offset += stride)
            {
                var chunk = bytes.Slice(offset, Math.Min(bytes.Length - offset, stride));
                host.EnqueueByteReadResult(chunk, ByteReadResult.Success(chunk.Length, reachedEoF: false));
            }
            host.EnqueueByteReadResult(default, ByteReadResult.EndOfFile);

            Assert.Equal(0, await CreateSplit("--line-bytes=5", "-t,").ExecuteAsync(host, CancellationToken.None));
            for (var index = 0; index < expected.Length; index++)
                Assert.Equal(expected[index], files.ReadFile($"/xa{(char)('a' + index)}"));
            Assert.False(files.FileExists($"/xa{(char)('a' + expected.Length)}"));
            Assert.Equal(0, files.OpenFileCount);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LineBytes_ChargesPendingBytesAndReportsPartialReadFailure(bool exhaust)
    {
        var files = new MockFileSystem();
        var budget = new MemoryGovernor(exhaust ? 65536 : 131072);
        var host = new TestOperationVisitor([]) { FileHost = files, MemoryBudget = budget };
        host.EnqueueByteReadResult("a,12"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: false));
        host.EnqueueByteReadResult("34"u8.ToArray(), ByteReadResult.Failure(2, new OperationError("read error\n"), false));

        Assert.Equal(1, await CreateSplit("-C5", "-t,").ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(exhaust ? "budget" : "read error", files.GetOutput(FileDescriptor.StdErr));
        if (!exhaust)
        {
            Assert.Equal("a,", files.ReadFile("/xaa"));
            Assert.Equal("1234", files.ReadFile("/xab"));
        }
        Assert.Equal(0, files.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("-C0")]
    [InlineData("-Cbogus")]
    [InlineData("-C3", "-b4")]
    [InlineData("-l3", "-C4")]
    [InlineData("-C3", "--line-bytes=3")]
    public void RejectsInvalidOrConflictingChunkLimits(params string[] args) =>
        Assert.IsType<Error>(Split.TryParse(BuildInvocation("split", args)));
}
