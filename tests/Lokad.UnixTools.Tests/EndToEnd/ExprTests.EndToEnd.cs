namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class ExprTestsEndToEnd
{
    [Theory]
    [InlineData("expr length hello", "5\n", 0)]
    [InlineData("expr length ''", "0\n", 1)]
    [InlineData("expr length '😀界é'", "4\n", 0)]
    [InlineData("expr length 000", "3\n", 0)]
    [InlineData("expr length $'\\377a\\342\\202'", "4\n", 0)]
    [InlineData("expr length + length", "6\n", 0)]
    [InlineData("expr length length hello", "1\n", 0)]
    [InlineData("expr length '(' 99 + 1 ')'", "3\n", 0)]
    [InlineData("expr 1 + length ab '*' 3", "7\n", 0)]
    [InlineData("expr + length", "length\n", 0)]
    [InlineData("expr ''", "\n", 1)]
    public async Task LengthPreservesLiteralSpellingAndBindsBeforeArithmetic(string command, string output, int status)
    {
        await using var result = await EvaluationTestHelper.RunAsync(command);

        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(status, result.ExitCode);
    }

    [Theory]
    [InlineData("expr 00 = 0", "1", 0)]
    [InlineData("expr -00 == 0", "1", 0)]
    [InlineData("expr 1 '<' 2", "1", 0)]
    [InlineData("expr -101 '<=' -11", "1", 0)]
    [InlineData("expr 10000000000000000000 '>' 9999999999999999999", "1", 0)]
    [InlineData("expr 1 + 2 '>=' 2 '*' 3", "0", 1)]
    [InlineData("expr foo '!=' bar", "1", 0)]
    [InlineData("expr +1 = 1", "0", 1)]
    [InlineData("expr 00 '|' 000", "0", 1)]
    [InlineData("expr 0 '|' 001", "001", 0)]
    [InlineData("expr foo '&' 4", "foo", 0)]
    [InlineData("expr foo '|' 1 / 0", "foo", 0)]
    [InlineData("expr 0 '&' 1 / 0", "0", 1)]
    [InlineData("expr -0 '&' 1 + abc", "0", 1)]
    [InlineData("expr 001 '|' 0 '&' 2", "001", 0)]
    [InlineData("expr 1 '|' match a '['", "1", 0)]
    public async Task ComparisonsAndShortCircuitOperators(string command, string output, int status)
    {
        await using var result = await EvaluationTestHelper.RunAsync(command);
        Assert.Equal(status, result.ExitCode);
        Assert.Equal(output + "\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("expr substr 'é🙂foo' 2 2", "🙂f", 0)]
    [InlineData("expr substr 000123 2 2", "00", 1)]
    [InlineData("expr substr abc 0 1", "", 1)]
    [InlineData("expr substr abc 2 -1", "", 1)]
    [InlineData("expr substr abc 2 92233720368547758080", "bc", 0)]
    [InlineData("expr substr abc bad 3", "", 1)]
    [InlineData("expr index abracadabra rb", "2", 0)]
    [InlineData("expr index 'é🙂foo' of", "3", 0)]
    [InlineData("expr index abc ''", "0", 1)]
    [InlineData("expr index $'\\377\\376' $'\\376'", "2", 0)]
    [InlineData("expr abc : 'a\\(.*\\)'", "bc", 0)]
    [InlineData("expr match abc 'b\\(.*\\)'", "", 1)]
    [InlineData("expr abc : 'b.*'", "0", 1)]
    [InlineData("expr 1 : 1", "1", 0)]
    [InlineData("expr 'é🙂' : '..'", "2", 0)]
    [InlineData("expr length abc : .", "1", 0)]
    [InlineData("expr match ab '.*' + 1", "3", 0)]
    public async Task CharacterOperationsAndAnchoredBasicExpressions(string command, string output, int status)
    {
        await using var result = await EvaluationTestHelper.RunAsync(command);
        Assert.Equal(status, result.ExitCode);
        Assert.Equal(output + "\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("expr 0 + 1", "1\n", 0)]
    [InlineData("expr 7 - 7", "0\n", 1)]
    [InlineData("expr 10 - 3 - 2", "5\n", 0)]
    [InlineData("expr 2 + 3 '*' 4", "14\n", 0)]
    [InlineData("expr '(' 2 + 3 ')' '*' 4", "20\n", 0)]
    [InlineData("expr -- -7 / 2", "-3\n", 0)]
    [InlineData("expr -7 '%' 2", "-1\n", 0)]
    [InlineData("expr 7 '%' -2", "1\n", 0)]
    [InlineData("expr 08 + 01", "9\n", 0)]
    [InlineData("expr 007", "007\n", 0)]
    [InlineData("expr '(' -00 ')'", "-00\n", 1)]
    [InlineData("expr 2147483647 + 1", "2147483648\n", 0)]
    [InlineData("expr -9223372036854775808 '%' -1", "0\n", 1)]
    public async Task Arithmetic_PreservesArgumentSemanticsAndExitStatus(
        string script, string output, int status)
    {
        await using var result = await EvaluationTestHelper.RunAsync(script);

        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(status, result.ExitCode);
    }

    [Theory]
    [InlineData("expr", "syntax error", 2)]
    [InlineData("expr 1 +", "syntax error", 2)]
    [InlineData("expr '(' 1 + 2", "syntax error", 2)]
    [InlineData("expr 1 2", "syntax error", 2)]
    [InlineData("expr 1 / 0", "division by zero", 2)]
    [InlineData("expr 1 '%' 0", "division by zero", 2)]
    [InlineData("expr 9223372036854775807 + 1", "integer overflow", 3)]
    [InlineData("expr -9223372036854775808 - 1", "integer overflow", 3)]
    [InlineData("expr 9223372036854775807 '*' 2", "integer overflow", 3)]
    [InlineData("expr -9223372036854775808 / -1", "integer overflow", 3)]
    [InlineData("expr 1 '|' '(' 2 + ')'", "syntax error", 2)]
    [InlineData("expr 0 '|' 1 / 0", "division by zero", 2)]
    [InlineData("expr 1 '&' 1 / 0", "division by zero", 2)]
    [InlineData("expr match a '['", "invalid regular expression", 2)]
    public async Task InvalidArithmetic_ReportsFailureWithoutOutput(string script, string error, int status)
    {
        await using var result = await EvaluationTestHelper.RunAsync(script);

        Assert.Empty(result.StdOut);
        Assert.Equal($"expr: {error}\n", result.StdErr);
        Assert.Equal(status, result.ExitCode);
    }

    [Theory]
    [InlineData("''")]
    [InlineData("'1 + 2'")]
    [InlineData("'+1'")]
    [InlineData("' 1'")]
    [InlineData("'1\r'")]
    [InlineData("'1\0'")]
    [InlineData("0x10")]
    [InlineData("counter")]
    [InlineData("9223372036854775808")]
    public async Task Operands_RequireCompleteDecimalIntegers(string operand)
    {
        await using var result = await EvaluationTestHelper.RunAsync($"expr {operand} + 1");

        Assert.Empty(result.StdOut);
        Assert.Equal("expr: expected a signed 64-bit decimal integer\n", result.StdErr);
        Assert.Equal(2, result.ExitCode);
    }

    [Fact]
    public async Task RecordedCounter_ProducesDistinctNumberedAnchors()
    {
        await using var result = await EvaluationTestHelper.RunAsync(string.Join("\n",
            "number=0",
            "for file in first second third",
            "do",
            "number=`expr \"$number\" + 1`",
            "anchor=`printf 'code-file-%03d' \"$number\"`",
            "printf '%d. <a href=\"#%s\">%s</a>\\n' \"$number\" \"$anchor\" \"$file\"",
            "done"));

        Assert.Equal(
            "1. <a href=\"#code-file-001\">first</a>\n" +
            "2. <a href=\"#code-file-002\">second</a>\n" +
            "3. <a href=\"#code-file-003\">third</a>\n", result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task ExitStatusSubstitutionAndRedirection_PreserveResults()
    {
        await using var result = await EvaluationTestHelper.RunAsync(string.Join("\n",
            "expr 1 - 1",
            "printf '%s\\n' \"$?\"",
            "value=$(expr 2 + 4)",
            "printf '%s\\n' \"$value\"",
            "> /result expr 2 '*' 3",
            "cat /result"));

        Assert.Equal("0\n1\n6\n6\n", result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task ExcessiveNesting_IsRejected()
    {
        var script = "expr " + string.Concat(Enumerable.Repeat("'(' ", 1000))
            + "1 " + string.Concat(Enumerable.Repeat("')' ", 1000));
        await using var result = await EvaluationTestHelper.RunAsync(script);

        Assert.Empty(result.StdOut);
        Assert.Equal("expr: expression nesting limit exceeded\n", result.StdErr);
        Assert.Equal(3, result.ExitCode);
    }
}
