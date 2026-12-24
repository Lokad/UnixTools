using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Formatting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class PrintfTests
{
    [Theory]
    [InlineData("count", "beforeafter")]
    [InlineData("invalid-name", "before")]
    public void OutputOnlyFormattingValidatesCountNamesWithoutAssigning(string name, string expected)
    {
        var governor = new MemoryGovernor(65536);
        using (var scope = governor.CreateScope())
        {
            var format = ShellValue.FromText("before%nafter");
            ShellValue[] args = [ShellValue.FromText(name)];
            Assert.Equal(expected, System.Text.Encoding.UTF8.GetString(PrintfFormatting.Format(format, args, scope).Span));
            var command = PrintfFormatting.EvaluateCommand(format, args, scope);
            Assert.Equal(1, command.ExitCode);
            Assert.Empty(command.Assignments);
            Assert.Single(command.Diagnostics);
            Assert.Equal("before", System.Text.Encoding.UTF8.GetString(command.Output.Span));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public void ImplicitTimestampsUseTheUnixEpoch()
    {
        var governor = new MemoryGovernor(65536);
        using (var scope = governor.CreateScope())
        {
            var output = PrintfFormatting.Format(ShellValue.FromText("%(%s)T,%(%s)T"),
                [ShellValue.FromText("-1"), ShellValue.FromText("-2")], scope);
            Assert.Equal("0,0", System.Text.Encoding.UTF8.GetString(output.Span));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData("0b", "0")]
    [InlineData("0b2", "0")]
    [InlineData("0b102", "2")]
    public async Task MalformedBinaryIntegerPreservesTheValidPrefixAndLaterOutput(string input, string result)
    {
        var host = new MockFileSystem();
        Assert.Equal(1, await Parse("%d:%s", input, "next").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(result + ":next", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal($"printf: {input}: invalid number\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("102", "%d", "1", "", "2")]
    [InlineData("0", "%x", "")]
    [InlineData("0", "%u", "")]
    [InlineData("0.000000", "%f", "")]
    [InlineData("a", "%*s", "", "a")]
    [InlineData("", "%.*s", "", "a")]
    [InlineData("0", "%(%s)T", "")]
    public async Task EmptyNumericArgumentWarnsAndContinues(string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        Assert.Equal(1, await Parse(arguments).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("printf: : invalid number\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("0:0:0.000000", "%d:%x:%f")]
    [InlineData("1:23:0", "%d:%d", "1", "2", "3")]
    [InlineData("", "%*.*s")]
    public async Task MissingNumericArgumentDefaultsToZero(string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        Assert.Equal(0, await Parse(arguments).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("%d", "0b1000000000000000000000000000000000000000000000000000000000000000", "9223372036854775807")]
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
    [InlineData("%d", "0b111", "7")]
    [InlineData("%i", " -0B101", "-5")]
    [InlineData("%u", "-0b1", "18446744073709551615")]
    [InlineData("%x", "+0B1111", "f")]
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
