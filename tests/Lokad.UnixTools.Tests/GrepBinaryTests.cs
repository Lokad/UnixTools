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
    [InlineData("-F", "780A", Summary)]
    [InlineData("-FI", "780A", "")]
    [InlineData("-Fo", "780A780A", "")]
    [InlineData("-Fa", "78FF0A780A", "")]
    public async Task OnlyMalformedOutputIsSuppressed(string options, string hex, string stderr)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([.. "x"u8, 0xff, .. "\nx\n"u8]);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", options, "x")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(hex), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(stderr, host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-F", "4552524F520A4552524F520A", "grep: input: binary file matches\n")]
    [InlineData("-Fa", "4552524F520A4552524F520AFF4552524F520A", "")]
    [InlineData("-Fc", "330A", "")]
    public async Task MalformedSelectedBytesWithoutNulFollowTheOutputMode(string flags, string hex, string error)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", [.. "ERROR\nERROR\n"u8, 0xff, .. "ERROR\n"u8]);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", flags, "ERROR", "input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(hex), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(error, host.GetOutput(FileDescriptor.StdErr));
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
