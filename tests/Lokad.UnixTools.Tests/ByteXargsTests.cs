using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class ByteXargsTests
{
    [Theory]
    [InlineData("xargs -I $'\\377'", 0, "")]
    [InlineData("xargs --max-args=$'\\377'", 1,
        "78617267733A20696E76616C6964206E756D6265722022FF2220666F72202D6E206F7074696F6E0A54727920277861726773202D2D68656C702720666F72206D6F726520696E666F726D6174696F6E2E0A")]
    public async Task Evaluation_ContinuesAfterByteOptions(string command, int status, string errorHex)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            command + "; printf 'after:%s\\n' \"$?\"", EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"after:{status}\n", result.StdOut);
        Assert.Equal(Convert.FromHexString(errorHex), result.Host.StandardError.Content.ToArray());
    }

    [Theory]
    [InlineData(5, 2)]
    [InlineData(6, 0)]
    public async Task Parse_RetainsArgumentCopyAccounting(int remaining, int status)
    {
        var invocation = new CommandInvocation("xargs",
            [ShellValue.FromText("echo"), ShellValue.FromBytes(new byte[] { 0xff, 0xfe })], currentDirectory: ShellPath.Root, [], null, null, null);
        Assert.True(invocation.TryChargeArgumentCopies(16 * 1024 * 1024 - remaining, out _));
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(Xargs.TryParse(invocation));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(status != 0, invocation.ArgumentCopyLimitExceeded);
        if (status == 0)
        {
            Assert.False(invocation.TryChargeArgumentCopies(1, out _));
            Assert.Equal("FFFE", Convert.ToHexString(Assert.Single(Assert.Single(host.CommandInvocations).Arguments).Bytes.Span));
        }
        else
        {
            Assert.Equal(0, host.ReadCallCount);
            Assert.Empty(host.CommandInvocations);
            Assert.Equal("shell: word expansion exceeds its word or character limit\n", host.GetOutput(FileDescriptor.StdErr));
        }
    }

    [Theory]
    [InlineData("printf '\\376\\377\\375\\377' | xargs -d $'\\377' echo", "FE20FD0A")]
    [InlineData("printf '\\376\\377\\375\\377' | xargs $'-d\\377' echo", "FE20FD0A")]
    [InlineData("printf '\\376\\377\\375\\377' | xargs $'--delimiter=\\377' echo", "FE20FD0A")]
    [InlineData("printf '\\376\\377\\375\\377' | xargs -d $'\\377' -I {} echo '[{}]'", "5BFE5D0A5BFD5D0A")]
    [InlineData("printf '\\376,\\375,' | xargs -d , echo", "FE20FD0A")]
    public async Task Evaluation_PreservesBytesWithExplicitDelimiters(string script, string outputHex)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Convert.FromHexString(outputHex), result.Host.StandardOutput.Content.ToArray());
        Assert.Empty(result.Host.StandardError.Content.ToArray());
    }

    [Theory]
    [InlineData("printf '\\xff\\0\\xc3\\0\\xa9' | xargs -0 echo\n", "FF20C320A90A")]
    [InlineData("printf '\\xff \\xfe\\n' | xargs echo\n", "FF20FE0A")]
    [InlineData("printf \"'\\xff \\xfe'\\n\" | xargs echo\n", "FF20FE0A")]
    [InlineData("printf '\\xff' | xargs echo $'\\376'\n", "FE20FF0A")]
    [InlineData("printf '\\xff\\0\\xfe\\0\\xfd\\0' | xargs -0 -n2 echo\n", "FF20FE0AFD0A")]
    [InlineData("printf '\\xfe\\n' | xargs -I $'\\377' echo $'x\\377y\\377z'\n", "78FE79FE7A0A")]
    [InlineData("printf '\\xfe\\n' | xargs $'-I\\377' echo $'x\\377y'\n", "78FE790A")]
    [InlineData("printf '\\xfe\\n' | xargs $'--replace=\\377' echo $'\\377/\\377'\n", "FE2FFE0A")]
    [InlineData("printf '\\xfe\\0\\xfd\\0' | xargs -0 -I $'\\377' echo $'[\\377]'\n", "5BFE5D0A5BFD5D0A")]
    [InlineData("printf '\\xfe\\n' | xargs -I $'\\377' echo $'\\375'\n", "FD0A")]
    [InlineData("printf '\\xfe\\n' | xargs -I aa echo aaa\n", "FE610A")]
    [InlineData("printf '\\xff\\r\\n' | xargs -I '{}' echo '[{}]'\n", "5BFF0D5D0A")]
    [InlineData("printf 'a\\rb\\n' | xargs echo\n", "610D620A")]
    [InlineData("printf '\\xff\\0' | xargs -0 sh -c 'printf \"<%s>\" \"$1\"' sh\n", "3CFF3E")]
    public async Task Evaluation_PreservesCommandArgumentBytes(string script, string outputHex)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Convert.FromHexString(outputHex), result.Host.StandardOutput.Content.ToArray());
        Assert.Empty(result.Host.StandardError.Content.ToArray());
    }

    [Theory]
    [InlineData("C09-child-error", "printf 'a\\nb\\n' | xargs -n1 sh -c 'printf \"%s\" \"$1\"; exit 7' sh\n", "", 123, "6162", "")]
    [InlineData("C09-child-abort", "printf 'a\\nb\\n' | xargs -n1 sh -c 'printf \"%s\" \"$1\"; exit 255' sh\n", "", 124, "61", "xargs: sh: exited with status 255; aborting\n")]
    [InlineData("C09-child-127", "printf a | xargs sh -c 'exit 127'\n", "", 123, "", "")]
    [InlineData("C09-direct-failed-prefix-abort", "xargs -n1 sh -c 'exit 255'", "6120276261640A", 124, "", "xargs: unmatched single quote; by default quotes are special to xargs unless you use the -0 option\nxargs: sh: exited with status 255; aborting\n")]
    [InlineData("C09-number-leading-formfeed", "printf 'a b c\\n' | xargs -n $'\\f2' echo\n", "", 0, "6120620A630A", "")]
    [InlineData("C09-number-leading-cr", "printf 'a b c\\n' | xargs -n $'\\r2' echo\n", "", 0, "6120620A630A", "")]
    [InlineData("C09-missing-command", "printf 'a b\\n' | xargs -n1 nonexistent-xargs-command\n", "", 127, "", "xargs: nonexistent-xargs-command: No such file or directory\n")]
    [InlineData("C09-invalid-prefix-childfailure", "printf \"a 'bad\\n\" | xargs -n1 sh -c 'exit 7'\n", "", 123, "", "xargs: unmatched single quote; by default quotes are special to xargs unless you use the -0 option\n")]
    public async Task Evaluation_MatchesRecordedGnuBehavior(
        string caseId, string script, string inputHex, int exitCode, string outputHex, string error)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            script, EndToEndHarness.BuildTree([]), Convert.FromHexString(inputHex));

        Assert.True(result.ExitCode == exitCode, $"{caseId}: expected {exitCode}, got {result.ExitCode}");
        Assert.Equal(Convert.FromHexString(outputHex), result.Host.StandardOutput.Content.ToArray());
        Assert.Equal(Encoding.UTF8.GetBytes(error), result.Host.StandardError.Content.ToArray());
    }

    // These exact raw-byte diagnostics use the saved Linux oracle, not MSYS getopt wording.
    [Theory]
    [InlineData("xargs -n $'\\377' echo\n", "78617267733A20696E76616C6964206E756D6265722022FF2220666F72202D6E206F7074696F6E0A54727920277861726773202D2D68656C702720666F72206D6F726520696E666F726D6174696F6E2E0A")]
    [InlineData("xargs $'--\\377'\n", "78617267733A20756E7265636F676E697A6564206F7074696F6E20272D2DFF270A54727920277861726773202D2D68656C702720666F72206D6F726520696E666F726D6174696F6E2E0A")]
    [InlineData("xargs $'-\\377'\n", "78617267733A20696E76616C6964206F7074696F6E202D2D2027FF270A54727920277861726773202D2D68656C702720666F72206D6F726520696E666F726D6174696F6E2E0A")]
    public async Task Evaluation_PreservesRawOptionErrorBytes(string script, string errorHex)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Host.StandardOutput.Content.ToArray());
        Assert.Equal(Convert.FromHexString(errorHex), result.Host.StandardError.Content.ToArray());
    }

    [Fact]
    public async Task Replacement_RetainsUnchangedArgumentStorage()
    {
        var bytes = new byte[] { 0xff, 0xc3 };
        var argument = ShellValue.FromBytes(bytes);
        var invocation = new CommandInvocation("xargs",
            [ShellValue.FromText("-I{}"), ShellValue.FromText("echo"), argument], currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(invocation));
        var host = new MockFileSystem();
        host.SetStandardInputBytes("one\n"u8.ToArray());

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        var generated = Assert.Single(host.CommandInvocations);
        Assert.True(((ReadOnlyMemory<byte>)bytes).Equals(Assert.Single(generated.Arguments).Bytes));
    }

    [Theory]
    [InlineData("2D72FF", "78617267733A20696E76616C6964206F7074696F6E202D2D2027FF270A")]
    [InlineData("2D2DFF3DFE", "78617267733A20756E7265636F676E697A6564206F7074696F6E20272D2DFF3DFE270A")]
    [InlineData("2D2D6D61782D617267733DFF", "78617267733A20696E76616C6964206E756D6265722022FF2220666F72202D6E206F7074696F6E0A")]
    public async Task OptionTokens_PreserveRawNamesAndAttachedValues(string argumentHex, string errorHex)
    {
        var invocation = new CommandInvocation("xargs",
            [ShellValue.FromBytes(Convert.FromHexString(argumentHex))], currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Error>(Xargs.TryParse(invocation));
        var host = new MockFileSystem();

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(0, host.ReadCallCount);
        Assert.Empty(host.CommandInvocations);
        Assert.Equal(Convert.FromHexString(errorHex)
            .Concat("Try 'xargs --help' for more information.\n"u8.ToArray()),
            host.GetOutputBytes(FileDescriptor.StdErr));
    }
}
