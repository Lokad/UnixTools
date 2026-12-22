using System.Text;
using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class SedReplacementTests
{
    [Theory]
    [InlineData(@"s/ /\t/g", "a b c\n", "a\tb\tc\n")]
    [InlineData(@"s/a/\r\a\f\v\cC\n\cc/", "a\n", "\r\a\f\v\u0003\n\u0003\n")]
    [InlineData(@"s/a/\x41\o101\d65/", "a\n", "AAA\n")]
    [InlineData(@"s/a/\x26\o046\d38\x5c1\x24\x00/", "a\n", "&&&\\1$\0\n")]
    [InlineData(@"s/a/\\t\&$\$\0&/", "a", @"\t&$$aa")]
    [InlineData(@"s&a&\&&", "a", "&")]
    [InlineData(@"s/(b)?(a)/\u\1\2/g", "a ba a\n", "A Ba A\n")]
    [InlineData(@"s/(b)?a/\u\1z/g", "a ba a\n", "Z Bz Z\n")]
    [InlineData(@"s/(b)?a/\u\1/g", "a-ba-a\n", "-B-\n")]
    [InlineData(@"s/([a-z]+)/\U\l&xx\Efoo/g", "ab cd", "aBXXfoo cDXXfoo")]
    [InlineData(@"s/(.+)/\L\u\1\E-\U\1/", "éCôLe\n", "Écôle-ÉCÔLE\n")]
    [InlineData(@"s/a/\U\xc3\xa9/", "a\n", "É\n")]
    public async Task ReplacementsPreserveBytesOnStdoutAndInPlace(string script, string input, string expected)
    {
        foreach (var inPlace in new[] { false, true })
        {
            var host = new MockFileSystem();
            host.AddFile("/input", input);
            var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed",
                inPlace ? "-Ei" : "-E", script, "input")));
            Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
            Assert.Equal(Encoding.UTF8.GetBytes(inPlace ? expected : input), host.ReadFileBytes("/input"));
            Assert.Equal(Encoding.UTF8.GetBytes(inPlace ? "" : expected), host.GetOutputBytes(FileDescriptor.StdOut));
            Assert.Equal(0, host.OpenFileCount);
        }
    }

    [Theory]
    [InlineData(UnixRegexTextMode.Utf8, "FFC38941000AFF")]
    [InlineData(UnixRegexTextMode.Bytes, "FFC3A941000AFF")]
    public async Task CaseConversionHonorsTextModeAndPreservesMalformedBytes(UnixRegexTextMode mode, string hex)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "a");
        var tool = Assert.IsType<Sed>(Sed.TryParse(BuildInvocation("sed", @"s/a/\U\xffé&\x00\n\o777/", "input"),
            PcreNetUnixRegexEngine.Instance, mode));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(hex), host.GetOutputBytes(FileDescriptor.StdOut));
    }
}
