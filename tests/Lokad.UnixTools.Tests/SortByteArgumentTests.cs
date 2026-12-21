using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class SortByteArgumentTests
{
    [Theory]
    [InlineData(0xff)]
    [InlineData(0x1b)]
    [InlineData(0x61)]
    public async Task OversizedSeparatorDiagnosticsUseABoundedPreview(int value)
    {
        var bytes = new byte[1024 * 1024];
        Array.Fill(bytes, (byte)value);
        var invocation = new CommandInvocation("sort",
            [ShellValue.FromText("-t"), ShellValue.FromBytes(bytes)], currentDirectory: ShellPath.Root, [], null, null, null);
        var host = new MockFileSystem();

        var before = GC.GetAllocatedBytesForCurrentThread();
        var tool = Assert.IsType<Error>(Sort.TryParse(invocation));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, 0, 64 * 1024);
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        var diagnostic = host.GetOutput(FileDescriptor.StdErr);
        Assert.StartsWith("sort: multi-character tab ‘", diagnostic);
        Assert.EndsWith("... [truncated]’\n", diagnostic);
        Assert.InRange(host.GetOutputBytes(FileDescriptor.StdErr).Length, 1, 1100);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
    }

    // Git Bash 5.2.37 / GNU sort 8.32, LC_ALL=C.UTF-8; inspect raw status/stdout/stderr.
    [Theory]
    [InlineData("printf 'a\\3772\\nc\\37710\\nb\\3771\\n' | sort -t $'\\377' -k2,2nr\n", 0, "63FF31300A61FF320A62FF310A", "")]
    [InlineData("printf 'a\\3772\\nc\\37710\\nb\\3771\\n' | sort -t$'\\377' -k2,2nr\n", 0, "63FF31300A61FF320A62FF310A", "")]
    [InlineData("printf 'a\\3772\\nc\\37710\\nb\\3771\\n' | sort --field-separator $'\\377' --key 2,2nr\n", 0, "63FF31300A61FF320A62FF310A", "")]
    [InlineData("printf 'a\\3772\\nc\\37710\\nb\\3771\\n' | sort --field-separator=$'\\377' --key=2,2nr\n", 0, "63FF31300A61FF320A62FF310A", "")]
    [InlineData("printf 'a\\3772\\nc\\37710\\nb\\3771\\n' | sort -nrt$'\\377' -k2,2\n", 0, "63FF31300A61FF320A62FF310A", "")]
    [InlineData("printf 'a\\3772\\nc\\37710\\nb\\3771\\n' | sort -t$'\\377' --field-separator=$'\\377' -k2,2nr\n", 0, "63FF31300A61FF320A62FF310A", "")]
    [InlineData("sort -t: -t,\n", 2, "", "736F72743A20696E636F6D70617469626C6520746162730A")]
    [InlineData("sort -t $'\\377x' -t:\n", 2, "", "736F72743A206D756C74692D6368617261637465722074616220E280985C33373778E280990A")]
    [InlineData("sort -t '' -t:\n", 2, "", "736F72743A20656D707479207461620A")]
    [InlineData("sort -t --\n", 2, "", "736F72743A206D756C74692D6368617261637465722074616220E280982D2DE280990A")]
    [InlineData("sort -t -r\n", 2, "", "736F72743A206D756C74692D6368617261637465722074616220E280982D72E280990A")]
    [InlineData("printf 'a-2\\nc-10\\nb-1\\n' | sort -t - -k2,2nr\n", 0, "632D31300A612D320A622D310A", "")]
    [InlineData("sort -t $'a\\377é’\\\\'\n", 2, "", "736F72743A206D756C74692D6368617261637465722074616220E28098615C333737C3A95CE280995C5CE280990A")]
    [InlineData("sort /missing.txt -t $'\\377x'\n", 2, "", "736F72743A206D756C74692D6368617261637465722074616220E280985C33373778E280990A")]
    [InlineData("printf 'a\\0002\\nc\\00010\\nb\\0001\\n' | sort -t '\\0' -k2,2nr\n", 0, "630031300A6100320A6200310A", "")]
    [InlineData("sort -t '\\00'\n", 2, "", "736F72743A206D756C74692D6368617261637465722074616220E280985C5C3030E280990A")]
    [InlineData("printf 'a=2\\nc=10\\nb=1\\n' | sort -t= -k2,2nr\n", 0, "633D31300A613D320A623D310A", "")]
    [InlineData("sort -t=:\n", 2, "", "736F72743A206D756C74692D6368617261637465722074616220E280983D3AE280990A")]
    [InlineData("printf '10\\n2\\n1\\n' | sort -nn --numeric-sort\n", 0, "310A320A31300A", "")]
    public async Task SeparatorMatchesRecordedNativeBytes(string script, int status, string outputHex, string errorHex)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(status, result.ExitCode);
        Assert.Equal(Convert.FromHexString(outputHex), result.Host.StandardOutput.Content.ToArray());
        Assert.Equal(Convert.FromHexString(errorHex), result.Host.StandardError.Content.ToArray());
    }

    [Theory]
    [InlineData("unique", "u")]
    [InlineData("ignore-leading-blanks", "b")]
    [InlineData("dictionary-order", "d")]
    [InlineData("ignore-case", "f")]
    [InlineData("general-numeric-sort", "g")]
    [InlineData("human-numeric-sort", "h")]
    [InlineData("ignore-nonprinting", "i")]
    [InlineData("month-sort", "M")]
    [InlineData("numeric-sort", "n")]
    [InlineData("random-sort", "R")]
    [InlineData("reverse", "r")]
    [InlineData("version-sort", "V")]
    [InlineData("zero-terminated", "z")]
    public async Task LongFlagsRetainTheirShortOptionBehavior(string longName, string shortName)
    {
        var input = shortName == "z"
            ? "b\0a\0b\0"u8.ToArray()
            : " 10 v2\n2 v10\n-1 v1\nA\nb\nA\n"u8.ToArray();
        var tree = EndToEndHarness.BuildTree([]);
        await using var shortResult = await EndToEndHarness.RunScriptAsync("sort -" + shortName, tree, input);
        await using var longResult = await EndToEndHarness.RunScriptAsync("sort --" + longName, tree, input);

        Assert.Equal(shortResult.ExitCode, longResult.ExitCode);
        Assert.Equal(shortResult.Host.StandardOutput.Content.ToArray(), longResult.Host.StandardOutput.Content.ToArray());
        Assert.Equal(shortResult.Host.StandardError.Content.ToArray(), longResult.Host.StandardError.Content.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0xc3)]
    [InlineData(0xa9)]
    public async Task DirectInvocationRetainsSingleByteSeparator(int separator)
    {
        var host = new MockFileSystem();
        var input = new byte[] { (byte)'b', (byte)separator, (byte)'2', (byte)'\n',
                                (byte)'a', (byte)separator, (byte)'1', (byte)'\n' };
        host.AddFile("/input", input);
        var invocation = new CommandInvocation("sort",
            [ShellValue.FromText("-t"), ShellValue.FromBytes(new byte[] { (byte)separator }),
             ShellValue.FromText("-k2,2n"), ShellValue.FromText("/input")],
            currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Sort>(Sort.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { (byte)'a', (byte)separator, (byte)'1', (byte)'\n',
                                  (byte)'b', (byte)separator, (byte)'2', (byte)'\n' },
            host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task TerminatorKeepsOptionLookingFilenameAnOperand()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "sort -t: -k2,2n -- -input",
            EndToEndHarness.BuildTree([("/-input", "b:2\na:1\n")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a:1\nb:2\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    // Generic usage/key/path errors retain Lokad's policy, not a GNU parity claim.
    [Theory]
    [InlineData("sort -t", "sort: option `-t` expects a value\n")]
    [InlineData("sort --field-separator", "sort: option `--field-separator` expects a value\n")]
    [InlineData("sort -k", "sort: option `-k` expects a value\n")]
    [InlineData("sort --key", "sort: option `--key` expects a value\n")]
    [InlineData("sort --unique=x", "sort: unexpected option `--unique`\n")]
    [InlineData("sort -k1 -k0", "sort: invalid key\n")]
    [InlineData("sort -k1 --key", "sort: option `--key` expects a value\n")]
    [InlineData("sort -k $'\\377'", "shell: text argument must be valid UTF-8\n")]
    [InlineData("sort -k1 --key=$'\\377'", "shell: text argument must be valid UTF-8\n")]
    [InlineData("sort ''", "sort: invalid value ``\n")]
    public async Task InvalidArgumentsReturnCommandErrors(string script, string diagnostic)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(diagnostic, result.StdErr);
        Assert.Empty(result.StdOut);
    }

    [Theory]
    [InlineData("sort -$'\\377'", "sort: unknown short option `-", "`\n")]
    [InlineData("sort --$'\\377'", "sort: unknown option `--", "`\n")]
    public async Task InvalidOptionDiagnosticsRetainBytes(string script, string prefix, string suffix)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));
        var expected = ByteMemoryBuilder.CreateUnaccounted(0).Append(Utf8Text.Encode(prefix))
            .Append((byte)0xff).Append(Utf8Text.Encode(suffix)).ToMemory();

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(expected.ToArray(), result.Host.StandardError.Content.ToArray());
        Assert.Empty(result.Host.StandardOutput.Content.ToArray());
    }
}
