using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class GrepBinaryTests
{
    private const string Summary = "grep: (standard input): binary file matches\n";

    [Theory]
    [InlineData(0, "", Summary)]
    [InlineData(1, "", "", "-I")]
    [InlineData(0, "x\0x\n", "", "--binary-files=text")]
    [InlineData(0, "", Summary, "-a", "--binary-files=binary")]
    [InlineData(0, "x\0x\n", "", "-aIa")]
    [InlineData(1, "", "", "-a", "--binary-files=without-match")]
    [InlineData(1, "0\n", "", "-Ic")]
    [InlineData(0, "2\n", "", "-c")]
    [InlineData(0, "", "", "-q")]
    [InlineData(0, "", Summary, "-s")]
    [InlineData(0, "src\n", "", "--label=src", "-l")]
    [InlineData(1, "src\n", "", "--label=src", "-IL")]
    [InlineData(0, "x\0x\n\0", "", "-Iz")]
    public async Task NulDetectionUsesTheLastBinaryMode(int status, string stdout, string stderr, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("x\0x\n");
        var tool = Assert.IsType<Grep>(Grep.TryParse(BuildInvocation("grep", ["-F", .. arguments, "x"]),
            UnixToolOptions.Default));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(stderr, host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(64, "", Summary)]
    [InlineData(2, "x\n", Summary)]
    public async Task DetectionDoesNotRetractOutputOfEarlierWindows(int size, string stdout, string stderr)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = size };
        host.SetStandardInput("x\nx\0b\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-F", "x")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(stderr, host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-F", "78FF0A780A")]
    [InlineData("-FI", "78FF0A780A")]
    [InlineData("-Fo", "780A780A")]
    [InlineData("-Fa", "78FF0A780A")]
    [InlineData("-Fz", "78FF0A780A00")]
    [InlineData("-Fc", "320A")]
    public async Task CLocalePreservesNonNulBytes(string options, string hex)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([.. "x"u8, 0xff, .. "\nx\n"u8]);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", options, "x")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(hex), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-F", "FF4552524F520A")]
    [InlineData("-FB1", "FE0AFF4552524F520A")]
    [InlineData("-FA1", "FF4552524F520AFD0A")]
    public async Task SelectedAndContextLinesPreserveFileBytes(string flags, string hex)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", [0xfe, 10, 0xff, .. "ERROR\n"u8, 0xfd, 10]);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", flags, "ERROR", "input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(hex), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-Ec", "one|two", "3\n")]
    [InlineData("-Evc", "one|two", "2\n")]
    [InlineData("-Ec", "one|", "5\n")]
    [InlineData("-Ec", "^one|two$", "2\n")]
    public async Task CountAlternativesAcrossWindowsAndUnterminatedRows(string flags, string expression, string expected)
    {
        foreach (var window in new[] { 3, 17, 64 })
        {
            var host = new MockFileSystem { MaximumReadWindowBytes = window };
            host.AddFile("/input", "miss\none two two\nxone\nmiss\ntwo");
            var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", flags, expression, "input")));

            Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
            Assert.Equal(0, host.OpenFileCount);
        }
    }

    [Fact]
    public async Task InvalidEarlierBinaryModeIsNotMasked()
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(SearchTestTools.ParseGrep(BuildInvocation("grep",
            "-F", "--binary-files=oops", "--binary-files=text", "x")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("binary-files", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }
}
