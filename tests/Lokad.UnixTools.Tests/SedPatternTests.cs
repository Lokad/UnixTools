using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class SedPatternTests
{
    [Theory]
    [InlineData("-i", @"/\t/d", "cat\n")]
    [InlineData("-Ei", @"/\t/d", "cat\n")]
    [InlineData("-i.bak", @"/\t/d", "cat\n")]
    [InlineData("-i.bak", @"s/\t/_/g", "cat\nx_y\n")]
    [InlineData("-Ei.bak", @"s/\t/_/g", "cat\nx_y\n")]
    public async Task EditMatchesTabAndKeepsLiteralT(string flags, string script, string expected)
    {
        const string input = "cat\nx\ty\n";
        var host = new MockFileSystem();
        host.AddFile("/input", input);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", flags, script, "input")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.ReadFile("/input"));
        if (flags.EndsWith(".bak", StringComparison.Ordinal))
            Assert.Equal(input, host.ReadFile("/input.bak"));
        else
            Assert.False(host.FileExists("/input.bak"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(@"s/\s/_/g", "a\tb\r\n", "a_b_\n")]
    [InlineData(@"s/\S/_/g", "a\tb\r\n", "_\t_\r\n")]
    [InlineData(@"s/\w/_/g", "é 1_\n", "_ __\n")]
    [InlineData(@"s/\b/_/g", "a cat\n", "_a_ _cat_\n")]
    [InlineData(@"s/[\w]/_/g", "w\\1\n", "__1\n")]
    [InlineData(@"N;s/^/x/mg", "a\nb\n", "xa\nxb\n")]
    [InlineData(@"N;s/^/x/Mmg", "a\n\n", "xa\nx\n")]
    [InlineData(@"N;s/$/x/Mg", "a\nb\n", "ax\nbx\n")]
    [InlineData(@"N;s/^b/x/;s/^b/y/M", "a\nb\n", "a\ny\n")]
    [InlineData(@"N;s/./x/mg", "a\nb\n", "x\nx\n")]
    [InlineData(@"N;s/[^z]/x/mg", "a\nb\n", "x\nx\n")]
    [InlineData(@"N;s/./x/g", "a\nb\n", "xxx\n")]
    [InlineData(@"N;/^B/MIMs//x/g", "a\nb\n", "a\nx\n")]
    [InlineData(@"N;s/^B/x/miMg", "a\nb\n", "a\nx\n")]
    [InlineData(@"s/\r$//", "cat\r\nr\n", "cat\nr\n")]
    [InlineData(@"s/\x61/b/g", "ax61aa", "bx61bb")]
    [InlineData(@"s/\d97/b/g", "ad97aa", "bd97bb")]
    [InlineData(@"s/\o141/b/g", "ao141aa", "bo141bb")]
    [InlineData(@"s/\x00/Z/g", "a\0b\n", "aZb\n")]
    [InlineData(@"s/\x2e/_/g", "aé.\n", "___\n")]
    [InlineData(@"s/\xc3\xa9/c/", "é\n", "c\n")]
    [InlineData(@"s/\cC/C/", "a\u0003\n", "aC\n")]
    [InlineData(@"s/\a\f\v/-/", "\a\f\v\n", "-\n")]
    [InlineData(@"s/\\t/_/g", "t\t\\t", "t\t_")]
    [InlineData(@"s/[\t\x61]/_/g", "a\tb", "__b")]
    [InlineData(@"s/\x28a\x29/<\1>/", "ab\n", "<a>b\n")]
    [InlineData(@"s#\x23#x#", "#\n", "x\n")]
    [InlineData(@"s/\//-/g", "/\n", "-\n")]
    [InlineData(@"N;s/\n/_/g", "a\nb\n", "a_b\n")]
    [InlineData(@"\#\x61#,/\t/d", "x\na\nb\nz\t\nt\n", "x\nt\n")]
    public async Task DecodeScriptBytesBeforeCompilingExtendedRegex(string script, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-E", script)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(@"1s/b/x/;2s//z/g", "aa\nzz\n")]
    [InlineData(@"/\(a\)/s//<\1>/g", "<a><a>\nbb\n")]
    [InlineData(@"s/a/x/;s//<\1>/", "x<>\nbb\n")]
    [InlineData(@"/A/Is//X/g", "XX\nbb\n")]
    [InlineData(@"s/\x61/x/;3s/b/q/;s//y/g", "xy\nbb\n")]
    [InlineData(@"/b/!d;//p", "bb\nbb\n")]
    public async Task EmptyPatternReusesLastEvaluatedExpression(string script, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("aa\nbb\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", script)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task SeparateInputsResetLineNumbersButRememberTheExpression()
    {
        var host = new MockFileSystem();
        host.AddFile("/f", "aa\nbb\n");
        host.AddFile("/g", "aa\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-s", "2s/a/x/;$s//Y/g", "f", "g")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("aa\nbb\nYY\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("1p;2s//X/", "a\nb\n", 1, "a\n")]
    [InlineData("//p", "a\n", 1, "")]
    [InlineData("//p", "", 0, "")]
    [InlineData("//Mp", "", 1, "")]
    [InlineData("s//X/m", "", 1, "")]
    [InlineData(@"s//X/I", "", 1, "")]
    [InlineData(@"//Ip", "", 1, "")]
    [InlineData(@"/a/s//<\1>/", "a\n", 1, "")]
    public async Task MissingHistoryFailsOnUseAndModifiersFailAtCompileTime(
        string script, string input, int status, string output)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", script)));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status != 0, host.GetOutputBytes(FileDescriptor.StdErr).Length > 0);
    }

    [Fact]
    public async Task FailedReuseDiscardsPartialEdit()
    {
        var host = new MockFileSystem();
        host.AddFile("/f", "a\nb\n");
        host.AddFile("/f.bak", "backup\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i.bak", "1p;2s//X/", "f")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\nb\n", host.ReadFile("/f"));
        Assert.Equal("backup\n", host.ReadFile("/f.bak"));
        Assert.False(host.FileExists("/f.sed-tmp"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Contains("no previous", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task NumericEscapesCanFormBasicCaptureGroups()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("ab\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", @"s/\x5c(a\x5c)/<\1>/")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("<a>b\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("s/$/X/", "61FF0A", "61FF580A")]
    [InlineData("s/^/X/", "61FF0A", "5861FF0A")]
    [InlineData("s/a/A/g", "61FF0A", "41FF0A")]
    [InlineData("s/./X/g", "61FF62FF0A", "58FF58FF0A")]
    [InlineData("s/.*$/X/", "61FF0A", "61FF580A")]
    [InlineData("s/.*$/X/", "61FF620A", "61FF580A")]
    [InlineData("s/^$/X/", "FF0A", "FF0A")]
    [InlineData("s/^|$/X/g", "61FF0A", "5861FF580A")]
    [InlineData("s/a|$/X/g", "61FF0A", "58FF580A")]
    [InlineData("s/.* /X/g", "61FF0A", "61FF0A")]
    [InlineData("s/.*/X/g", "61FFFF0A", "58FF58FF580A")]
    [InlineData("s/b*/X/g", "C3A9E2820A", "58C358A958E25882580A")]
    [InlineData("s/a*/X/g", "C3A90A", "58C358A9580A")]
    [InlineData("s/a*/X/2", "C3A90A", "C358A90A")]
    [InlineData("s/a*/X/2g", "C3A90A", "C358A9580A")]
    [InlineData("s/a*/X/g", "F09F90B10A", "58F0589F589058B1580A")]
    [InlineData("s/a*/X/g", "FFA80A", "58FF58A8580A")]
    [InlineData(@"s/(a*)/[\1]/g", "61C3A9610A", "5B615DC35B5DA95B615D0A")]
    [InlineData("s/b|a*/X/g", "C3A90A", "58C358A9580A")]
    [InlineData(@"s/\B/X/g", "C3A90A", "C3A90A")]
    [InlineData("s/^/X/g", "C3A90A", "58C3A90A")]
    [InlineData("s/./X/g", "C3A90A", "580A")]
    [InlineData(@"s/(b*)$/<\1>/", "61FF0A", "61FF3C3E0A")]
    [InlineData("/$/d", "61FF0A", "")]
    public async Task MalformedBytesKeepValidIslandsAndAnchorContext(string script, string input, string output)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(Convert.FromHexString(input));
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-E", script)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(output), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("s/$/X/", "61FF580A")]
    [InlineData("s/./X/g", "58580A")]
    [InlineData("s/b*/X/g", "586158FF580A")]
    public async Task ByteModeAcceptsAnyTrailingByte(string script, string output)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([0x61, 0xff, 0x0a]);
        var tool = Assert.IsType<Sed>(Sed.TryParse(BuildInvocation("sed", script),
            PcreNetUnixRegexEngine.Instance, UnixRegexTextMode.Bytes));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(output), host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task ByteModeUsesAsciiWordCharacters()
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([0xe9, 0x61, 0x0a]);
        var tool = Assert.IsType<Sed>(Sed.TryParse(BuildInvocation("sed", @"s/\w/X/g"),
            PcreNetUnixRegexEngine.Instance, UnixRegexTextMode.Bytes));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 0xe9, 0x58, 0x0a }, host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task ByteModeMatchesEscapedNonUtf8Bytes()
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([0xfe, 0xff, 0x0a]);
        var tool = Assert.IsType<Sed>(Sed.TryParse(BuildInvocation("sed", @"s/\xff/X/"),
            PcreNetUnixRegexEngine.Instance, UnixRegexTextMode.Bytes));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 0xfe, 0x58, 0x0a }, host.GetOutputBytes(FileDescriptor.StdOut));
    }
}
