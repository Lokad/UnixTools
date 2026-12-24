namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class SeqTestsEndToEnd
{
    [Theory]
    [InlineData("seq -w -0.00 0.25 1.0", "-0.00\n00.25\n00.50\n00.75\n01.00\n")]
    [InlineData("seq -w -0 100 200", "-00\n100\n200\n")]
    [InlineData("seq -0x0 1 1", "-0\n1\n")]
    [InlineData("seq -0.0 -0.25 -1.0", "-0.00\n-0.25\n-0.50\n-0.75\n-1.00\n")]
    [InlineData("seq -f %g -0 1 2", "-0\n1\n2\n")]
    [InlineData("seq -f %g 1 -1 -1", "1\n0\n-1\n")]
    [InlineData("seq -1 1 1", "-1\n0\n1\n")]
    [InlineData("seq -s, 3", "1,2,3\n")]
    [InlineData("seq -s : --separator , -1 1", "-1,0,1\n")]
    [InlineData("seq -ws, 9 10", "09,10\n")]
    [InlineData("seq -s -1 2", "1-12\n")]
    [InlineData("seq -s -- 3", "1--2--3\n")]
    [InlineData("seq --separator='' 3", "123\n")]
    [InlineData("seq -s, 3 1", "")]
    [InlineData("seq -f %03g -1 2", "-01\n000\n001\n002\n")]
    [InlineData("seq -s: -f %d --format=%03g 3", "001:002:003\n")]
    [InlineData("seq --format='%%%03g%%' 1", "%001%\n")]
    [InlineData("seq -f 'X%05.1f\\n' 2", "X001.0\\n\nX002.0\\n\n")]
    [InlineData("seq -f '%.2e' 999 1000", "9.99e+02\n1.00e+03\n")]
    [InlineData("seq -f %g 1000000 1000001", "1e+06\n1e+06\n")]
    [InlineData("seq -f %.0Lf 9223372036854775807 9223372036854775807", "9223372036854775807\n")]
    [InlineData("seq 0x1 0x2 0x8", "1\n3\n5\n7\n")]
    [InlineData("seq -0x2 +0X2", "-2\n-1\n0\n1\n2\n")]
    [InlineData("seq 0x10 -0x1 0xE", "16\n15\n14\n")]
    [InlineData("seq -w 0x01 0x4 0x10", "1\n5\n9\n13\n")]
    [InlineData("seq -w 0x9 0010", "0009\n0010\n")]
    [InlineData("seq 0x1 0.5 0x2", "1.0\n1.5\n2.0\n")]
    [InlineData("seq 0x7fffffffffffffff 0x7fffffffffffffff", "9223372036854775807\n")]
    [InlineData("seq -0x8000000000000000 -0x8000000000000000", "-9223372036854775808\n")]
    [InlineData("seq 3", "1\n2\n3\n")]
    [InlineData("seq 2 4", "2\n3\n4\n")]
    [InlineData("seq 2 3 9", "2\n5\n8\n")]
    [InlineData("seq 3 -2 -2", "3\n1\n-1\n")]
    [InlineData("seq -2 0", "-2\n-1\n0\n")]
    [InlineData("seq -- -2 -1", "-2\n-1\n")]
    [InlineData("seq 0", "")]
    [InlineData("seq 3 1", "")]
    [InlineData("seq 1 -1 3", "")]
    [InlineData("seq -w 8 10", "08\n09\n10\n")]
    [InlineData("seq --equal-width -02 2", "-02\n-01\n000\n001\n002\n")]
    [InlineData("seq -w +008 0010", "0008\n0009\n0010\n")]
    [InlineData("seq -w 1 0002 5", "1\n3\n5\n")]
    [InlineData("seq -w 9 100 10", "09\n")]
    [InlineData("seq +008 10", "8\n9\n10\n")]
    [InlineData("seq 9223372036854775806 9223372036854775807", "9223372036854775806\n9223372036854775807\n")]
    [InlineData("seq -9223372036854775807 -1 -9223372036854775808", "-9223372036854775807\n-9223372036854775808\n")]
    [InlineData("seq 0 -9223372036854775808 -9223372036854775808", "0\n-9223372036854775808\n")]
    public async Task IntegerRangesAndPadding(string script, string expected)
    {
        await using var result = await EvaluationTestHelper.RunAsync(script);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("seq 1.5", "1\n")]
    [InlineData("seq 1e1 12", "10\n11\n12\n")]
    [InlineData("seq 0 0.1 0.5", "0.0\n0.1\n0.2\n0.3\n0.4\n0.5\n")]
    [InlineData("seq -s, 0.50 -.25 -0.5", "0.50,0.25,0.00,-0.25,-0.50\n")]
    [InlineData("seq -w -.2 .1 .3", "-0.2\n-0.1\n00.0\n00.1\n00.2\n00.3\n")]
    [InlineData("seq -w 01.0 1.000 3.00000", "01.000\n02.000\n03.000\n")]
    [InlineData("seq 1e-2 2e-2 .05", "0.01\n0.03\n0.05\n")]
    [InlineData("seq -f %.2f 1 .5 2", "1.00\n1.50\n2.00\n")]
    [InlineData("seq 1.1 .1 1.199", "1.1\n")]
    [InlineData("seq -1.1 .1 -1.099", "-1.1\n")]
    [InlineData("seq 1.1 -.1 1.099", "1.1\n")]
    [InlineData("seq 0 1e-18 1e-18", "0.000000000000000000\n0.000000000000000001\n")]
    [InlineData("seq 9223372036854775806.9 .1 9223372036854775807", "9223372036854775806.9\n9223372036854775807.0\n")]
    public async Task DecimalStepAndDisplayPrecision(string script, string expected)
    {
        await using var result = await EvaluationTestHelper.RunAsync(script);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("seq")]
    [InlineData("seq 1 2 3 4")]
    [InlineData("seq 1 0 3")]
    [InlineData("seq 1.5.0")]
    [InlineData("seq 1e9999")]
    [InlineData("seq 0 1e-19 1")]
    [InlineData("seq 0 -0.00 1")]
    [InlineData("seq .")]
    [InlineData("seq 0x")]
    [InlineData("seq 0x1z")]
    [InlineData("seq 0x1 0x0 0x3")]
    [InlineData("seq 0x8000000000000000")]
    [InlineData("seq -0x8000000000000001")]
    [InlineData("seq nan")]
    [InlineData("seq inf")]
    [InlineData("seq -9223372036854775808.1")]
    [InlineData("seq 9223372036854775808")]
    [InlineData("seq '1\r'")]
    [InlineData("seq '1\0'")]
    [InlineData("seq -f %d 2")]
    [InlineData("seq -f %d 3 1")]
    [InlineData("seq -f %g%g 2")]
    [InlineData("seq -f '%*g' 2")]
    [InlineData("seq -f %% 2")]
    [InlineData("seq -f %.12345678g 1")]
    [InlineData("seq -w -f %03g 2")]
    [InlineData("seq -f %03g -w 2")]
    [InlineData("seq --unsupported 3")]
    [InlineData("seq 1 -w 3")]
    public async Task InvalidArgumentsDoNotProducePartialOutput(string script)
    {
        await using var result = await EvaluationTestHelper.RunAsync(script);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.StartsWith("seq: ", result.StdErr);
    }

    [Fact]
    public async Task RecordedNumberedFileLoopRunsEveryIteration()
    {
        await using var result = await EvaluationTestHelper.RunAsync(
            "count=0; for i in $(seq -w 8 10); do " +
            "printf 'Items_%s.sample\\n' \"$i\"; count=$((count+1)); done; printf 'count=%s\\n' \"$count\"");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("Items_08.sample\nItems_09.sample\nItems_10.sample\ncount=3\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task LargeRangeStopsWhenHeadClosesThePipe()
    {
        await using var result = await EvaluationTestHelper.RunAsync("seq 9223372036854775807 | head -3");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("1\n2\n3\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task RangeSpanningOutputBuffersReachesItsLastNumber()
    {
        await using var result = await EvaluationTestHelper.RunAsync("seq 13000 | tail -3");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("12998\n12999\n13000\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task RegisteredCommandSupportsCanonicalPathAndRedirection()
    {
        await using var result = await EvaluationTestHelper.RunAsync("which seq; /usr/bin/seq 2 > /numbers; cat /numbers");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/usr/bin/seq\n1\n2\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task HelpDocumentsSupportedForms()
    {
        await using var result = await EvaluationTestHelper.RunAsync("seq --help");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("FIRST INCREMENT LAST", result.StdOut);
        Assert.Contains("--equal-width", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
