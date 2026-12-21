using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class PrintfTests
{
    [Theory]
    [InlineData("%d", "9223372036854775808", "9223372036854775807")]
    [InlineData("%i", "-9223372036854775809", "-9223372036854775808")]
    [InlineData("%d", "0x8000000000000000", "9223372036854775807")]
    [InlineData("%x", "18446744073709551616", "ffffffffffffffff")]
    [InlineData("%u", "-18446744073709551616", "18446744073709551615")]
    [InlineData("%f", "1e50000", "inf")]
    public async Task OutOfRangeConversionPreservesTheResultAndContinues(string format, string value, string expected)
    {
        var host = new MockFileSystem();
        Assert.Equal(1, await Parse(format + ":%s", value, "next").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + ":next", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal($"printf: {value}: Numerical result out of range\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("%d", "9223372036854775807", "9223372036854775807")]
    [InlineData("%d", "-9223372036854775808", "-9223372036854775808")]
    [InlineData("%u", "18446744073709551615", "18446744073709551615")]
    [InlineData("%u", "-1", "18446744073709551615")]
    [InlineData("%u", "-18446744073709551615", "1")]
    public async Task ExactLimitsAndUnsignedNegationDoNotWarn(string format, string value, string expected)
    {
        var host = new MockFileSystem();
        Assert.Equal(0, await Parse(format, value).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task InvalidSuffixTakesPrecedenceAfterALongNumericPrefix()
    {
        var host = new MockFileSystem();
        var value = new string('9', 64 * 1024) + "x";
        Assert.Equal(1, await Parse("%d", value).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("9223372036854775807", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal($"printf: {value}: invalid number\n", host.GetOutput(FileDescriptor.StdErr));
    }

    private static Printf Parse(params string[] args) =>
        Assert.IsType<Printf>(Printf.TryParse(new CommandInvocation("printf",
            args.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [], null, null, null)));
}
