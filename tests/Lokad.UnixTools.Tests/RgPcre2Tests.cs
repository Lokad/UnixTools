using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class RgPcre2Tests
{
    [Fact]
    public async Task Rg_Pcre2_InvalidPattern_ReturnsPcreCompileError()
    {
        var result = await RunAsync("(", "sample\n");

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("rg: PCRE2: Invalid pattern '(': missing closing parenthesis at offset 1.\n", result.StdErr);
    }

    [Theory]
    [InlineData("(*UTF)(*UCP)\\w+", "cafe\ncafé\n", "/file.txt:cafe\n/file.txt:café\n")]
    [InlineData("(?|(Sat)ur|(Sun))day", "Saturday\nSunday\nMonday\n", "/file.txt:Saturday\n/file.txt:Sunday\n")]
    [InlineData("^(?<p>\\((?:[^()]++|(?&p))*\\))$", "(a)\n((a)(b))\n(a\n", "/file.txt:(a)\n/file.txt:((a)(b))\n")]
    [InlineData("(?(DEFINE)(?<hex>[0-9A-Fa-f]{2}))^(?&hex){3}$", "FFA07C\nXYZ123\n", "/file.txt:FFA07C\n")]
    [InlineData("\\bfoo\\b(*SKIP)(*FAIL)|\\bbar\\b", "foo\nbar\nfoo bar\n", "/file.txt:bar\n/file.txt:foo bar\n")]
    [InlineData("ab(?C1)cd", "abcd\nabxd\n", "/file.txt:abcd\n")]
    [InlineData("foo(*napla:bar)", "foobar\nfoobaz\n", "/file.txt:foobar\n")]
    [InlineData("foo\\Kbar", "foobar\nfooqux\n", "/file.txt:foobar\n")]
    [InlineData("a\\Rb", "a\u2028b\nplain\n", "/file.txt:a\u2028b\n")]
    [InlineData("^\\X$", "a\n🙂\nab\n", "/file.txt:a\n/file.txt:🙂\n")]
    [InlineData("a\\h+b", "a b\na\t b\na\nb\n", "/file.txt:a b\n/file.txt:a\t b\n")]
    [InlineData("a\\V+b", "a b\na-b\na\nb\n", "/file.txt:a b\n/file.txt:a-b\n")]
    [InlineData("a\\N+b", "a b\na-b\na\nb\n", "/file.txt:a b\n/file.txt:a-b\n")]
    [InlineData("A\\CB", "A1B\nA12B\n", "/file.txt:A1B\n")]
    [InlineData("\\Q1+1=2\\E", "1+1=2\n11=2\n", "/file.txt:1+1=2\n")]
    [InlineData("\\o{141}", "a\nb\n", "/file.txt:a\n")]
    [InlineData("\\x{1F642}", "🙂\nX\n", "/file.txt:🙂\n")]
    [InlineData("\\w++:", "abc:\nabc\n", "/file.txt:abc:\n")]
    [InlineData("(?P<word>\\w+)", "hello\n", "/file.txt:hello\n")]
    [InlineData("(\\w+)-\\g{1}", "abc-abc\nabc-def\n", "/file.txt:abc-abc\n")]
    [InlineData("(?<word>\\w+)-(?P=word)", "abc-abc\nabc-def\n", "/file.txt:abc-abc\n")]
    [InlineData("foo(*pla:bar)", "foobar\nfoobaz\n", "/file.txt:foobar\n")]
    [InlineData("(*atomic:\\d+)x", "123x\n123y\n", "/file.txt:123x\n")]
    [InlineData("\\x{263A}", "☺\nX\n", "/file.txt:☺\n")]
    [InlineData("\\v", "a\u2028b\nplain\n", "/file.txt:a\u2028b\n")]
    public async Task Rg_Pcre2_MatchesLikeRipgrep(string pattern, string content, string expectedOutput)
    {
        var result = await RunAsync(pattern, content);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expectedOutput, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Rg_ShortP_EnablesPcre2()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "Saturday\nSunday\nMonday\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-P", "(?|(Sat)ur|(Sun))day", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt:Saturday\n/file.txt:Sunday\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_Pcre2_FilePattern_MatchesPcreSyntax()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/patterns.txt", "(?|(Sat)ur|(Sun))day\n");
        fileSystem.AddFile("/file.txt", "Saturday\nSunday\nMonday\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-P", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt:Saturday\n/file.txt:Sunday\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_Pcre2OnlyMatchingOutputsEachMatch()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "Saturday Sunday Monday\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-P", "-o", "(?|(Sat)ur|(Sun))day", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt:Saturday\n/file.txt:Sunday\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(string pattern, string content)
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", content);

        var tool = SearchTestTools.ParseRg(BuildInvocation("rg", "--pcre2", pattern, "/file.txt"))!;
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        return (
            exitCode,
            fileSystem.GetOutput(FileDescriptor.StdOut),
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    private static CommandInvocation BuildInvocation(string command, params string[] arguments)
    {
        var argumentBytes = new List<string>(arguments.Length);
        for (var index = 0; index < arguments.Length; index++)
        {
            argumentBytes.Add(arguments[index]);
        }

        return new CommandInvocation(command, argumentBytes.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
    }

    private sealed class RgTestHost
    {
        public RgTestHost()
        {
            Host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        }

        public BasicShellHost Host { get; }

        public FileTree FileTree => Host.FileTree;

        public void AddFile(string path, string content)
        {
            EnsureParentDirectory(path);
            var descriptor = FileTree.OpenFileAsync(path, FileOpenMode.WriteTruncate, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            if (descriptor == null)
            {
                throw new InvalidOperationException($"Could not open {path} for writing.");
            }

            descriptor.WriteAsync(Encoding.UTF8.GetBytes(content), CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            descriptor.CloseAsync(CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        }

        public string GetOutput(FileDescriptor descriptor)
        {
            if (descriptor == FileDescriptor.StdOut)
            {
                return Host.StandardOutput.TextContent;
            }

            if (descriptor == FileDescriptor.StdErr)
            {
                return Host.StandardError.TextContent;
            }

            throw new ArgumentOutOfRangeException(nameof(descriptor));
        }

        private void EnsureParentDirectory(string path)
        {
            var slash = path.LastIndexOf('/');
            if (slash <= 0)
            {
                return;
            }

            FileTree.CreateDirectoryAsync(path[..slash], CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        }
    }
}
