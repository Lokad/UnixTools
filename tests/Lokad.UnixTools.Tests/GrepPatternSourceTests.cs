using System.Diagnostics.CodeAnalysis;
using System.Text;
using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

// GNU grep 3.12, LC_ALL=C.UTF-8. File pattern lists and argv lists have different EOF rules.
public sealed class GrepPatternSourceTests
{
    [Theory]
    [InlineData("red\nblue\n", "-F", "-e", "red", "-e", "blue")]
    [InlineData("red\nblue\n", "-Feblue", "--regexp=red")]
    [InlineData("red\nblue\n", "-F", "red\nblue")]
    [InlineData("red\nblue\n=\n-d\n\n", "-F", "-e", "", "-ered")]
    [InlineData("red\nblue\n=\n-d\n\n", "-F", "red\n")]
    [InlineData("red\nblue\n=\n-d\n\n", "-F", "red\n\nblue")]
    [InlineData("=\n-d\n", "-F", "-e=", "-e", "-d")]
    [InlineData("red\nblue\n", "-F", "-f", "/patterns", "-e", "red")]
    public async Task FixedPatternsPreserveAllValues(string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/patterns", "blue\n");
        host.SetStandardInput("red\nblue\n=\n-d\n\n");
        var tool = Assert.IsType<Grep>(Grep.TryParse(BuildInvocation("grep", arguments), UnixToolOptions.Default));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Encoding.UTF8.GetBytes(expected), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task RegexProviderSeesInlineAndFilePatternsInArgumentOrder()
    {
        var host = new MockFileSystem();
        host.AddFile("/patterns", "green\nblue\n");
        host.SetStandardInput("red\ngreen\nblue\nyellow\npurple\n");
        var options = UnixToolOptions.Default.WithSearchRegexEngine(new CheckPatternOrder());
        var tool = Assert.IsType<Grep>(Grep.TryParse(BuildInvocation("grep",
            "-Ee", "red\ncyan", "--file=/patterns", "-eyellow", "--regexp=red"), options));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("red\ngreen\nblue\nyellow\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    private sealed class CheckPatternOrder : IUnixSearchRegexEngine
    {
        public bool TryCompileGrep(IReadOnlyList<ReadOnlyMemory<byte>> patterns, GrepRegexOptions options,
            IMemoryBudget memoryBudget, CancellationToken cancellationToken,
            [NotNullWhen(true)] out IGrepRegex? compiled, out string error)
        {
            Assert.Equal(["red", "cyan", "green", "blue", "yellow"],
                patterns.Select(p => Encoding.UTF8.GetString(p.Span)));
            return PcreNetSearchRegexEngine.Instance.TryCompileGrep(patterns, options,
                memoryBudget, cancellationToken, out compiled, out error);
        }

        public bool TryCompileRg(IReadOnlyList<ReadOnlyMemory<byte>> patterns, RgRegexOptions options,
            IMemoryBudget memoryBudget, CancellationToken cancellationToken,
            [NotNullWhen(true)] out IRgRegex? compiled, out string error) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("grep")]
    [InlineData("rg")]
    public async Task PatternStdinIsBorrowedAndConsumedOnce(string command)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("red\n");
        host.AddFile("/file", "red\nblue\n");
        host.AfterDescriptorClose = descriptor =>
        {
            Assert.NotEqual(FileDescriptor.StdIn, descriptor);
            return null;
        };
        var invocation = command == "grep"
            ? BuildInvocation(command, "-Fh", "-f", "-", "--file=-", "/file")
            : BuildInvocation(command, "-FI", "-f", "-", "/file");
        var tool = command == "grep" ? SearchTestTools.ParseGrep(invocation) : SearchTestTools.ParseRg(invocation);
        Assert.NotNull(tool);

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("red\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InlineLimitAppliesBeforeDeduplicationOrOpeningPatternFiles(bool count)
    {
        var host = new MockFileSystem();
        var pattern = count ? new string('\n', 2048) : new string('x', 524_289);
        var tool = Assert.IsType<Error>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep", "-Fe", pattern, "-f", "/missing", "--regexp=" + pattern)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("patterns exceed", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }
}
