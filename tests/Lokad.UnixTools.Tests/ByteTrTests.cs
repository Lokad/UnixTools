using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class ByteTrTests
{
    [Theory]
    [InlineData("printf '\\xffa\\xff' | tr $'\\377' $'\\376'\n", "FE61FE")]
    [InlineData("printf 'é' | tr $'\\303' X\n", "58A9")]
    [InlineData("printf '\\xffa\\xff' | tr -d $'\\377'\n", "61")]
    [InlineData("printf '\\xffa\\xfe' | tr -cd $'\\377'\n", "FF")]
    [InlineData("printf '\\xff\\xff\\xffa\\xff' | tr -s $'\\377'\n", "FF61FF")]
    [InlineData("printf '\\xfd\\xfe\\xff' | tr $'\\375-\\377' ABC\n", "414243")]
    [InlineData("printf '\\xfd\\xfe\\xff' | tr '\\375-\\377' ABC\n", "414243")]
    [InlineData("printf abc | tr abc $'[\\377*]'\n", "FFFFFF")]
    [InlineData("printf '\\xffa' | tr -d $'[=\\377=]'\n", "61")]
    [InlineData("printf 'a\\xffB' | tr '[:lower:]' '[:upper:]'\n", "41FF42")]
    [InlineData("printf '\\xffa' | tr $'\\\\\\377' X\n", "5861")]
    [InlineData("printf '%s' '=\\[]' | tr -d '[=\\=]'\n", "5C")]
    [InlineData("printf '%s' '=\\[]' | tr -d '[=\\\\=]'\n", "3D5B5D")]
    [InlineData("printf '%s' '=\\[]' | tr -d '[=\\==]'\n", "5C5B5D")]
    [InlineData("printf '%s' '=\\[]' | tr -d '[=\\075=]'\n", "5C5B5D")]
    [InlineData("printf '%s' '=\\[]' | tr -d '[=a=\\]'\n", "5C")]
    [InlineData("printf Aab9 | tr -d '[:\\154ower:]'\n", "4139")]
    [InlineData("printf Aab9 | tr '[:\\lower:]' '[:\\165pper:]'\n", "41414239")]
    [InlineData("printf a | tr a '[:*2]x:]'\n", "3A")]
    [InlineData("printf a | tr a '[=*2]x=]'\n", "3D")]
    [InlineData("printf a | tr a '[:*]x:]'\n", "78")]
    [InlineData("printf a | tr a '[=*]x=]'\n", "78")]
    [InlineData("printf '[:x]' | tr -d '[:*2]x:]'\n", "5B")]
    [InlineData("printf '[=x]' | tr -d '[=*2]x=]'\n", "5B")]
    public async Task Evaluation_PreservesCommandArgumentBytes(string script, string outputHex)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Convert.FromHexString(outputHex), result.Host.StandardOutput.Content.ToArray());
        Assert.Empty(result.Host.StandardError.Content.ToArray());
    }

    // GNU tr, C.UTF-8, except resource-limit cases documenting the platform cap.
    [Theory]
    [InlineData("printf 'é-z' | tr 'é-z' ABC\n", 1, "", "tr: range-endpoints of '\\251-z' are in reverse collating sequence order\n")]
    [InlineData("tr $'[:\\377:]' x\n", 1, "", "tr: invalid character class ‘\\\\377’\n")]
    [InlineData("tr $'\\377'\n", 1, "", "tr: missing operand after ‘\\377’\nTwo strings must be given when translating.\nTry 'tr --help' for more information.\n")]
    [InlineData("printf aaa | tr a b -s\n", 1, "", "tr: extra operand ‘-s’\nTry 'tr --help' for more information.\n")]
    [InlineData("printf ab | tr --comp a x\n", 0, "6178", "")]
    [InlineData("tr -d a b\n", 1, "", "tr: extra operand ‘b’\nOnly one string may be given when deleting without squeezing repeats.\nTry 'tr --help' for more information.\n")]
    [InlineData("tr '[:é:]' x\n", 1, "", "tr: invalid character class ‘\\\\303\\\\251’\n")]
    [InlineData("tr \"[:a'b:]\" x\n", 1, "", "tr: invalid character class ‘a'b’\n")]
    [InlineData("tr '[:a\\b:]' x\n", 1, "", "tr: invalid character class ‘a\\\\b’\n")]
    [InlineData("tr '[:\\z:]' x\n", 1, "", "tr: invalid character class ‘z’\n")]
    [InlineData("tr '[=a\\n=]' x\n", 1, "", "tr: a\\n: equivalence class operand must be a single character\n")]
    [InlineData("printf abc | tr abc '[x*]y'\n", 0, "787879", "")]
    [InlineData("printf aa | tr a '[x*1000000]'\n", 0, "7878", "")]
    [InlineData("tr a '[x*09]'\n", 1, "", "tr: invalid repeat count ‘09’ in [c*n] construct\n")]
    [InlineData("printf abc | tr abc '[x*][y*]'\n", 1, "", "tr: only one [c*] repeat construct may appear in string2\n")]
    [InlineData("tr '[=ab=]' x\n", 1, "", "tr: ab: equivalence class operand must be a single character\n")]
    [InlineData("printf '\\\\' | tr '\\' x\n", 0, "78", "tr: warning: an unescaped backslash at end of string is not portable\n")]
    [InlineData("tr '\\001-\\000' x\n", 1, "", "tr: range-endpoints of '\\001-\\000' are in reverse collating sequence order\n")]
    [InlineData("printf a | tr '[a*3]' xyz\n", 0, "7A", "")]
    [InlineData("tr '[a*]' x\n", 1, "", "tr: the [c*] repeat construct may not appear in string1\n")]
    [InlineData("printf aA | tr '[:lower:]' '[:lower:]'\n", 0, "6141", "")]
    [InlineData("printf b | tr 'b[:lower:]' 'x[:lower:]'\n", 0, "78", "")]
    [InlineData("printf B | tr 'B[:upper:]' 'x[:upper:]'\n", 0, "78", "")]
    [InlineData("printf ab | tr 'ab[:lower:]' 'xy[:lower:]'\n", 0, "6179", "")]
    [InlineData("printf AB | tr 'AB[:upper:]' 'xy[:upper:]'\n", 0, "4179", "")]
    [InlineData("printf ab | tr '[:lower:][:lower:]' '[x*26][:lower:]'\n", 0, "6178", "")]
    [InlineData("printf b | tr 'b[:lower:]b' 'x[:lower:]b'\n", 0, "62", "")]
    [InlineData("printf bB | tr 'bB[:lower:][:upper:]' 'xy[:lower:][:upper:]'\n", 0, "7879", "")]
    [InlineData("printf bbb | tr -s 'b[:lower:]' 'x[:lower:]'\n", 0, "78", "")]
    [InlineData("printf b | tr -t 'b[:lower:]z' 'x[:lower:]'\n", 0, "78", "")]
    [InlineData("printf ab | tr 'ab[:lower:]' '[x*][:lower:]'\n", 0, "6178", "")]
    [InlineData("printf aA | tr '[:lower:][:upper:]' '[a*26][:lower:]'\n", 0, "6161", "")]
    [InlineData("printf 1a | tr '[:digit:][:lower:]' '[x*10][:upper:]'\n", 0, "7841", "")]
    [InlineData("printf aaabbb | tr -s a 'xx[:lower:]'\n", 0, "7862", "")]
    [InlineData("printf aaabbb | tr a 'xx[:lower:]'\n", 0, "787878626262", "")]
    [InlineData("printf aaabbb | tr -st a 'xx[:lower:]'\n", 0, "7862", "")]
    [InlineData("printf aaabbb | tr -s '' 'x[:lower:]'\n", 0, "6162", "")]
    [InlineData("printf aaabbb | tr -s a '[x*26][:lower:]'\n", 0, "7862", "")]
    [InlineData("printf aaabbb | tr -s '[:lower:]' '[:upper:]x[:lower:]'\n", 0, "4142", "")]
    [InlineData("tr a '[:digit:]'\n", 1, "", "tr: when translating, the only character classes that may appear in\nstring2 are 'upper' and 'lower'\n")]
    [InlineData("tr a 'xx[:digit:]'\n", 1, "", "tr: when translating, the only character classes that may appear in\nstring2 are 'upper' and 'lower'\n")]
    [InlineData("tr a 'xx[:lower:][:digit:]'\n", 1, "", "tr: when translating, the only character classes that may appear in\nstring2 are 'upper' and 'lower'\n")]
    [InlineData("printf xa | tr 'x[:lower:]' '[z*][:upper:]'\n", 0, "5841", "")]
    [InlineData("printf '\\0777' | tr '\\777' xy\n", 0, "7879", "tr: warning: the ambiguous octal escape \\777 is being\n\tinterpreted as the 2-byte sequence \\077, 7\n")]
    [InlineData("tr a '[x*'\n", 0, "", "")]
    [InlineData("tr a '[x*abc]'\n", 1, "", "tr: invalid repeat count ‘abc’ in [c*n] construct\n")]
    [InlineData("tr '[=a' x\n", 0, "", "")]
    [InlineData("tr '\\' '\\'\n", 0, "", "tr: warning: an unescaped backslash at end of string is not portable\ntr: warning: an unescaped backslash at end of string is not portable\n")]
    [InlineData("printf aaabbb | tr -ds x '[a*]b'\n", 1, "", "tr: the [c*] construct may appear in string2 only when translating\n")]
    [InlineData("tr $'\\n'\n", 1, "", "tr: missing operand after ‘\\n’\nTwo strings must be given when translating.\nTry 'tr --help' for more information.\n")]
    [InlineData("tr $'\\t'\n", 1, "", "tr: missing operand after ‘\\t’\nTwo strings must be given when translating.\nTry 'tr --help' for more information.\n")]
    [InlineData("tr $'\\001'\n", 1, "", "tr: missing operand after ‘\\001’\nTwo strings must be given when translating.\nTry 'tr --help' for more information.\n")]
    [InlineData("tr 'é'\n", 1, "", "tr: missing operand after ‘é’\nTwo strings must be given when translating.\nTry 'tr --help' for more information.\n")]
    [InlineData("tr '[:a’b:]' x\n", 1, "", "tr: invalid character class ‘a\\\\342\\\\200\\\\231b’\n")]
    [InlineData("printf a | tr a '[x*2147483648]'\n", 2, "", "tr: expanded character array exceeds 1 MiB\n")]
    [InlineData("printf a | tr a '[x*9223372036854775808]'\n", 2, "", "tr: expanded character array exceeds 1 MiB\n")]
    [InlineData("printf a | tr a '[x*18446744073709551614]'\n", 2, "", "tr: expanded character array exceeds 1 MiB\n")]
    [InlineData("tr a '[x*18446744073709551615]'\n", 1, "", "tr: invalid repeat count ‘18446744073709551615’ in [c*n] construct\n")]
    [InlineData("tr a '[x*18446744073709551616]'\n", 1, "", "tr: invalid repeat count ‘18446744073709551616’ in [c*n] construct\n")]
    [InlineData("printf a | tr a '[x*18446744073709551613]y'\n", 2, "", "tr: expanded character array exceeds 1 MiB\n")]
    [InlineData("tr a '[x*18446744073709551614]y'\n", 2, "", "tr: expanded character array exceeds 1 MiB\n")]
    [InlineData("tr a '[x*9223372036854775807][y*9223372036854775808]'\n", 2, "", "tr: expanded character array exceeds 1 MiB\n")]
    [InlineData("printf a | tr -t '[a*18446744073709551614]' ''\n", 2, "", "tr: expanded character array exceeds 1 MiB\n")]
    [InlineData("tr -t '[a*18446744073709551614]b' ''\n", 2, "", "tr: expanded character array exceeds 1 MiB\n")]
    [InlineData("printf a | tr a '[x*01777777777777777777776]'\n", 2, "", "tr: expanded character array exceeds 1 MiB\n")]
    [InlineData("printf ab | tr ab '[x*+1]y'\n", 0, "7879", "")]
    [InlineData("printf ab | tr ab '[x* 1]y'\n", 0, "7879", "")]
    [InlineData("tr a '[x*1 ]'\n", 1, "", "tr: invalid repeat count ‘1 ’ in [c*n] construct\n")]
    [InlineData("tr a '[x*-1]'\n", 1, "", "tr: invalid repeat count ‘-1’ in [c*n] construct\n")]
    [InlineData("tr a '[x*-0]'\n", 1, "", "tr: invalid repeat count ‘-0’ in [c*n] construct\n")]
    [InlineData("printf abc | tr abc '[x*+0]y'\n", 0, "787879", "")]
    [InlineData("printf ab | tr ab '[x* 010]y'\n", 0, "7878", "")]
    [InlineData("tr a $'[x*\\377]'\n", 1, "", "tr: invalid repeat count ‘\\\\377’ in [c*n] construct\n")]
    [InlineData("printf ab | tr ab '[x*\\061]y'\n", 0, "5B78", "")]
    [InlineData("printf abcdefghijk | tr abcdefghijk '[x* 010]y'\n", 0, "7878787878787878787879", "")]
    [InlineData("printf ab | tr ab $'[x*\\t\\v\\f\\r\\n+1]y'\n", 0, "7879", "")]
    [InlineData("tr a '[x*18446744073709551614][:lower:]'\n", 2, "", "tr: expanded character array exceeds 1 MiB\n")]
    [InlineData("tr a '[x*18446744073709551614]y-z'\n", 2, "", "tr: expanded character array exceeds 1 MiB\n")]
    [InlineData("printf ab | tr ab '[x*1\\]]'\n", 0, "5B78", "")]
    [InlineData("tr -d a 'a’b'\n", 1, "", "tr: extra operand ‘a\\’b’\nOnly one string may be given when deleting without squeezing repeats.\nTry 'tr --help' for more information.\n")]
    [InlineData("tr 'a’b'\n", 1, "", "tr: missing operand after ‘a\\’b’\nTwo strings must be given when translating.\nTry 'tr --help' for more information.\n")]
    [InlineData("tr -d a 'a\\’b'\n", 1, "", "tr: extra operand ‘a\\\\\\’b’\nOnly one string may be given when deleting without squeezing repeats.\nTry 'tr --help' for more information.\n")]
    public async Task Evaluation_PreservesSetSemanticsAndDiagnostics(
        string script, int exitCode, string outputHex, string error)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(Convert.FromHexString(outputHex), result.Host.StandardOutput.Content.ToArray());
        Assert.Equal(Utf8Text.Encode(error).ToArray(), result.Host.StandardError.Content.ToArray());
    }

    [Theory]
    [InlineData("-c", "[:lower:]", "x", 0, "xabx")]
    [InlineData("-c", "[:lower:]", "xx", 0, "xabx")]
    [InlineData("-c", "[:lower:]", "xy", 1, "")]
    [InlineData("-ct", "[:lower:]", "x", 1, "")]
    [InlineData("-ct", "[:lower:]", "[x*230]", 0, "xabx")]
    [InlineData("-c", "[:lower:]", "[x*231]", 1, "")]
    [InlineData("-ct", "[:lower:]", "[x*]", 0, "xabx")]
    [InlineData("-ct", "[:lower:]", "x[y*]", 1, "")]
    [InlineData("-c", "[:lower:]", "[x*230][y*]", 0, "xabx")]
    [InlineData("-c", "a-z", "xy", 0, "yaby")]
    [InlineData("-ct", "\\000-\\377[:lower:]", "", 1, "")]
    public async Task Tool_ValidatesComplementedClassTranslations(
        string options, string first, string second, int status, string output)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("Aab9");
        var invocation = new CommandInvocation("tr",
            [ShellValue.FromText(options), ShellValue.FromText(first), ShellValue.FromText(second)],
            currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(Tr.TryParse(invocation));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status == 0 ? "" : "tr: when translating with complemented character classes,\n" +
            "string2 must map all characters in the domain to one\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("a", 1_048_576, 8 * 1024 * 1024)]
    [InlineData("\\000-\\377", 4096, 8 * 1024 * 1024)]
    [InlineData("[:print:]", 11_037, 8 * 1024 * 1024)]
    [InlineData("[=\\141=]", 1_048_576, 8 * 1024 * 1024)]
    [InlineData("[a*1048576]", 1, 32 * 1024)]
    public void Tool_KeepsLargeSetsCompact(string token, int count, int allocationLimit)
    {
        var invocation = new CommandInvocation("tr",
            [ShellValue.FromText("-d"), ShellValue.FromText(string.Concat(Enumerable.Repeat(token, count)))],
            currentDirectory: ShellPath.Root, [], null, null, null);
        // Warm initialization before measuring; leave room for buffer growth, not per-byte run records.
        Tr.TryParse(new CommandInvocation("tr", [ShellValue.FromText("a"), ShellValue.FromText("b")],
            currentDirectory: ShellPath.Root, [], null, null, null));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var tool = Tr.TryParse(invocation);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsType<Tr>(tool);
        Assert.True(allocated < allocationLimit, $"Parsing allocated {allocated} bytes.");
    }

    [Fact]
    public async Task Evaluation_ReportsRawInvalidOption()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("tr $'-\\377'\n", EndToEndHarness.BuildTree([]));
        var expected = ByteMemoryBuilder.CreateUnaccounted(0).Append("tr: invalid option -- '"u8)
            .Append(0xff).Append("'\nTry 'tr --help' for more information.\n"u8);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Host.StandardOutput.Content.ToArray());
        Assert.Equal(expected.ToMemory().ToArray(), result.Host.StandardError.Content.ToArray());
    }

    [Theory]
    [InlineData("[a*2147483647]b", "[x*2147483647]y")]
    [InlineData("[a*2147483647]", "xy")]
    [InlineData("abc", "[x*2147483647]")]
    [InlineData("[a*18446744073709551613]b", "[x*]y")]
    [InlineData("[a*18446744073709551614]", "xy")]
    [InlineData("[x*9223372036854775808][:lower:]", "[z*][:upper:]")]
    public async Task Tool_RejectsHugeRepeatsWithoutExpandingThem(string first, string second)
    {
        var host = new TestOperationVisitor([]);
        var invocation = new CommandInvocation("tr",
            [ShellValue.FromText(first), ShellValue.FromText(second)], currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Error>(Tr.TryParse(invocation));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.BeforeAppend = (descriptor, content) =>
        {
            Assert.Equal(FileDescriptor.StdErr, descriptor);
            Assert.Equal("tr: expanded character array exceeds 1 MiB\n", Utf8Text.Decode(content));
        };

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.CommandNames);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("-c", "[a*1048577]", "x")]
    [InlineData("-t", "[a*1048577]", "x")]
    [InlineData("-d", "[a*1048577]")]
    [InlineData("-s", "[a*1048577]")]
    public async Task Tool_EnforcesLogicalLimitBeforeTransformingSets(params string[] arguments)
    {
        var host = new MockFileSystem();
        var invocation = new CommandInvocation("tr",
            arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Error>(Tr.TryParse(invocation));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal("tr: expanded character array exceeds 1 MiB\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("[a*1048575]b", "[x*1048575]y", "ab", "xy")]
    [InlineData("[a*1048576]", "xy", "a", "y")]
    [InlineData("abc", "[x*1048576]", "abc", "xxx")]
    [InlineData("[a*1048575]b", "[x*]y", "ab", "xy")]
    [InlineData("[x*1048550][:lower:]", "[z*][:upper:]", "xq", "XQ")]
    public async Task Tool_TranslatesCompactRepeatsWithinTheLimit(
        string first, string second, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var invocation = new CommandInvocation("tr",
            [ShellValue.FromText(first), ShellValue.FromText(second)], currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Tr>(Tr.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Tool_SqueezesBytesBeyondTheTranslatedPrefix()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("xxxyyy");
        var invocation = new CommandInvocation("tr",
            [ShellValue.FromText("-s"), ShellValue.FromText("a"), ShellValue.FromText("[x*1048575]y")],
            currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Tr>(Tr.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("xy", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("a-z", "[:upper:]", "upper")]
    [InlineData("[:digit:]", "[:upper:]", "upper")]
    [InlineData("[:lower:]x[:upper:]", "[:upper:][:lower:]", "lower")]
    [InlineData("[:lower:][:upper:]", "[:upper:]x[:lower:]", "lower")]
    [InlineData("a", "x[:lower:]", "lower")]
    [InlineData("", "[:upper:]", "upper")]
    [InlineData("[:lower:]", "[:upper:][:lower:]", "lower")]
    public async Task Tool_ReportsMisalignedClasses(string first, string second, string className)
    {
        var invocation = new CommandInvocation("tr",
            [ShellValue.FromText(first), ShellValue.FromText(second)], currentDirectory: ShellPath.Root, [], null, null, null);
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Tr.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal($"tr: misaligned [:{className}:] construct\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Tool_AlignsLargeClassSequences()
    {
        var first = string.Concat(Enumerable.Repeat("[:lower:]", 16_000));
        var second = string.Concat(Enumerable.Repeat("[:upper:]", 16_000));
        var invocation = new CommandInvocation("tr",
            [ShellValue.FromText(first), ShellValue.FromText(second)], currentDirectory: ShellPath.Root, [], null, null, null);
        var host = new MockFileSystem();
        host.SetStandardInput("aAzZ");
        var tool = Assert.IsType<Tr>(Tr.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("AAZZ", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 0)]
    public async Task Tool_ChargesRawArgumentCopies(int remaining, int expectedStatus)
    {
        var invocation = new CommandInvocation("tr",
            [ShellValue.FromBytes(new byte[] { 0xff }), ShellValue.FromBytes(new byte[] { 0xfe })],
            currentDirectory: ShellPath.Root, [], null, null, null);
        Assert.True(invocation.TryChargeArgumentCopies(16 * 1024 * 1024 - remaining, out _));
        var host = new MockFileSystem();
        host.SetStandardInputBytes([0xff]);
        var tool = Assert.IsAssignableFrom<IShellTool>(Tr.TryParse(invocation));

        Assert.Equal(expectedStatus, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expectedStatus != 0, invocation.ArgumentCopyLimitExceeded);
        Assert.Equal(expectedStatus == 0 ? new byte[] { 0xfe } : [], host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(expectedStatus == 0 ? "" : "shell: word expansion exceeds its word or character limit\n",
            host.GetOutput(FileDescriptor.StdErr));
        if (expectedStatus == 0)
            Assert.False(invocation.TryChargeArgumentCopies(1, out _));
    }

    [Theory]
    [InlineData(22)]
    [InlineData(370_000)]
    public async Task Tool_BoundsWarningsAcrossBothOperands(int repeatCount)
    {
        var operand = string.Concat(Enumerable.Repeat("\\777", repeatCount));
        var invocation = new CommandInvocation("tr",
            [ShellValue.FromText(operand), ShellValue.FromText(operand)], currentDirectory: ShellPath.Root, [], null, null, null);
        var host = new MockFileSystem();
        host.SetStandardInput("input must not be processed");
        var tool = Assert.IsType<Error>(Tr.TryParse(invocation));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        var diagnostic = host.GetOutput(FileDescriptor.StdErr);
        Assert.EndsWith("tr: warnings exceed 4 KiB\n", diagnostic);
        Assert.True(diagnostic.Length < 4200);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("option")]
    [InlineData("class")]
    [InlineData("equivalence")]
    [InlineData("repeat")]
    public async Task Tool_BoundsInvalidOperandDiagnostics(string kind)
    {
        var bytes = new byte[32 * 1024];
        Array.Fill(bytes, (byte)0xff);
        var operand = ShellValue.FromBytes(bytes);
        var a = ShellValue.FromText("a");
        IReadOnlyList<ShellValue> arguments = kind switch
        {
            "missing" => [operand],
            "extra" => [a, a, operand],
            "option" => [Wrap("--", "")],
            "class" => [Wrap("[:", ":]"), a],
            "equivalence" => [Wrap("[=", "=]"), a],
            "repeat" => [a, Wrap("[x*", "]")],
            _ => throw new ArgumentException(nameof(kind))
        };
        var invocation = new CommandInvocation("tr", arguments, currentDirectory: ShellPath.Root, [], null, null, null);
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Tr.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        var diagnostic = host.GetOutput(FileDescriptor.StdErr);
        Assert.Contains("... [truncated]", diagnostic);
        Assert.True(diagnostic.Length < 1200);

        ShellValue Wrap(string prefix, string suffix) => ShellValue.FromBytes(
            ByteMemoryBuilder.CreateUnaccounted(0).Append(Utf8Text.Encode(prefix)).Append(bytes.AsSpan())
                .Append(Utf8Text.Encode(suffix)).ToMemory());
    }

    [Theory]
    [InlineData("[a*", "")]
    [InlineData("[a*", "\\1]")]
    [InlineData("[=", "\\=]")]
    [InlineData("[:", "\\:]")]
    public async Task Tool_HandlesLongLiteralBracketSequences(string prefix, string suffix)
    {
        var operand = string.Concat(Enumerable.Repeat(prefix, 320_000)) + suffix;
        var invocation = new CommandInvocation("tr",
            [ShellValue.FromText("-d"), ShellValue.FromText(operand)], currentDirectory: ShellPath.Root, [], null, null, null);
        var host = new MockFileSystem();
        host.SetStandardInput(prefix + "x");
        var tool = Assert.IsType<Tr>(Tr.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("x", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Tool_ChoosesReadFailureStatus()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueReadResult(ReadResult.Failure(error: new OperationError("read error\n")));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var invocation = new CommandInvocation("tr", [ShellValue.FromText("a"), ShellValue.FromText("b")],
            currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Tr>(Tr.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        var diagnostic = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, diagnostic.Descriptor);
        Assert.Equal("tr: read error\n"u8.ToArray(), diagnostic.Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("--version")]
    [InlineData("a")]
    public async Task Tool_PropagatesAppendFailure(string first)
    {
        var host = new MockFileSystem { FailOpenFileAppends = true };
        host.SetStandardInput("aaa");
        var opened = await host.OpenWritableFileAsync(new FilePathLookup(new ShellPath("/output"), FileLinkFollowing.Follow), WritableFileOpenMode.WriteTruncate, FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, CancellationToken.None);
        var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
        IReadOnlyList<ShellValue> arguments = first == "a"
            ? [ShellValue.FromText("a"), ShellValue.FromText("b")]
            : [ShellValue.FromText(first)];
        var invocation = new CommandInvocation("tr", arguments, currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: descriptor, stdErr: null);
        var tool = Assert.IsType<Tr>(Tr.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(1, host.AppendCallCount);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }
}
