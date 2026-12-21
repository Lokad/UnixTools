using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class StreamCounterTests
{
    [Theory]
    [InlineData(6, '\t', "2147483648\t")]
    [InlineData(7, ' ', "2147483648 ")]
    public void CatAndUniqFieldsExpandBeyondInt32(int width, char separator, string expected)
    {
        Span<byte> field = stackalloc byte[20];
        var length = NumberFormatting.WriteCountField((long)int.MaxValue + 1, width, (byte)separator, field);
        Assert.True(field[..length].SequenceEqual(Utf8Text.Encode(expected).Span));
        Assert.Equal(20, NumberFormatting.WriteCountField(long.MaxValue, width, (byte)separator, field));
    }

    [Fact]
    public void GrepLineNumberBytePositionAndCountAdvanceIndependentlyBeyondInt32()
    {
        var progress = new Grep.SearchProgress(int.MaxValue - 1, int.MaxValue, int.MaxValue - 1);
        Assert.Equal(int.MaxValue, progress.LineNumber);
        Assert.True(progress.TrySelect(int.MaxValue));
        progress.Advance(new DelimitedRecord("x"u8.ToArray(), true));
        Assert.False(progress.TrySelect(int.MaxValue));
        Assert.Equal(2147483648L, progress.LineNumber);
        Assert.Equal(2147483649L, progress.ByteOffset);
        Assert.True(progress.TrySelect(2147483648L));
        Assert.False(progress.TrySelect(2147483648L));
        progress.Advance(new DelimitedRecord("y"u8.ToArray(), false));
        Assert.Equal(2147483650L, progress.ByteOffset);
        var grep = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-Fc", "x")));
        Assert.Equal("file:2147483648\n", Utf8Text.Decode(
            grep.FormatCountLine("file"u8.ToArray(), progress.MatchCount, includeFilename: true)));
    }

    [Theory]
    [InlineData("-m1 --max-count=2147483648", 0, "2\n")]
    [InlineData("--max-count=9223372036854775808 -m1", 0, "1\n")]
    [InlineData("-m-2", 0, "2\n")]
    [InlineData("-m-0", 1, "")]
    [InlineData("-m1x -m2", 2, "")]
    public async Task GrepValidatesEveryCountAndAppliesTheLast(string arguments, int status, string stdout)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("x\nx\n");
        var grep = SearchTestTools.ParseGrep(BuildInvocation("grep", ["-Fc", ..arguments.Split(' '), "x"]));
        Assert.NotNull(grep);
        Assert.Equal(status, await grep.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status == 2, host.GetOutput(FileDescriptor.StdErr).Length > 0);
    }
}
