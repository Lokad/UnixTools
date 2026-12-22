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

    [Fact]
    public async Task NumericEscapesCanFormBasicCaptureGroups()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("ab\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", @"s/\x5c(a\x5c)/<\1>/")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("<a>b\n", host.GetOutput(FileDescriptor.StdOut));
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
