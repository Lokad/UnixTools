using System.Globalization;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class DuTests
{
    [Fact]
    public async Task Du_AllListsFilesAndDirectories()
    {
        var fileSystem = BuildDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-a", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("3\t/docs/a.txt\n5\t/docs/b.txt\n8\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_FollowsCommandLineSymlinksOptionAsNoOp()
    {
        var fileSystem = BuildDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-H", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("8\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_UsesKibibyteBlocks()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/payload.bin", new string('a', 1_500));

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-k", "/payload.bin")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("2\t/payload.bin\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_FollowsAllSymlinksOptionAsNoOp()
    {
        var fileSystem = BuildDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-L", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("8\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_ReportsBytesForFiles()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/alpha.txt", "abcd");
        fileSystem.AddFile("/beta.txt", "xy");

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-b", "/alpha.txt", "/beta.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("4\t/alpha.txt\n2\t/beta.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_LongBytesAliasReportsBytesForFiles()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/alpha.txt", "abcd");

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "--bytes", "/alpha.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("4\t/alpha.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_SummaryOnly()
    {
        var fileSystem = BuildNestedDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-s", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("10\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_SummarizesDirectoryWithTotal()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/a.txt", "abc");
        fileSystem.AddFile("/docs/b.txt", "hello");

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-s", "-c", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("8\t/docs\n8\ttotal\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_LongTotalAliasAddsGrandTotal()
    {
        var fileSystem = BuildDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "--total", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("8\t/docs\n8\ttotal\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_ShortMaxDepthLimitsDepth()
    {
        var fileSystem = BuildNestedDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-d", "1", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("2\t/docs/archive\n10\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_LimitsDepthWithMaxDepth()
    {
        var fileSystem = BuildNestedDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "--max-depth", "1", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("2\t/docs/archive\n10\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("fr-FR")]
    [InlineData("en-US")]
    public async Task Du_UsesSiUnits(string culture)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/payload.bin", new string('a', 1_500));

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "--si", "/payload.bin")));
            Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
            Assert.Equal("1.5k\t/payload.bin\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("-bk", 1999, "2")]
    [InlineData("-k --bytes", 1999, "1999")]
    [InlineData("-b --apparent-size", 1999, "1999")]
    [InlineData("--apparent-size", 1999, "2")]
    [InlineData("-h --si", 1001, "1.1k")]
    [InlineData("--si -bh", 1024, "1.0K")]
    [InlineData("-h --human-readable", 1999, "2.0K")]
    [InlineData("--si", 10001, "11k")]
    [InlineData("--si", 999999, "1.0M")]
    [InlineData("-h", 1048575, "1.0M")]
    public async Task LastUnitControlsPresentation(string options, int size, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", new string('x', size));
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", [..options.Split(' '), "a"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\ta\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-as")]
    [InlineData("--summarize --all")]
    [InlineData("-sd1")]
    [InlineData("--max-depth=2 -s")]
    [InlineData("-d-1 -d1")]
    public async Task InvalidDepthOrSummaryFailsBeforeLookups(string options)
    {
        var host = BuildDocsTree();
        var tool = Assert.IsType<Error>(Du.TryParse(BuildInvocation("du", [..options.Split(' '), "/docs"])));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.PathInfoBatches);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task ZeroDepthSummaryWarnsButStillWritesOneTotal()
    {
        var host = BuildDocsTree();
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-ssccd0", "--null", "-0", "/docs")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("8\t/docs\08\ttotal\0", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("warning", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task MissingOperandDoesNotDiscardSuccessfulSubtotal()
    {
        var host = BuildDocsTree();
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bcc", "/docs", "/missing")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("8\t/docs\n8\ttotal\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("/missing", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Du_StaysOnOneFilesystemOptionAsNoOp()
    {
        var fileSystem = BuildDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-x", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("8\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    private static MockFileSystem BuildDocsTree()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/a.txt", "abc");
        fileSystem.AddFile("/docs/b.txt", "hello");
        return fileSystem;
    }

    private static MockFileSystem BuildNestedDocsTree()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddDirectory("/docs/archive");
        fileSystem.AddFile("/docs/readme.txt", "1234");
        fileSystem.AddFile("/docs/archive/old.txt", "12");
        fileSystem.AddFile("/docs/log.txt", "abcd");
        return fileSystem;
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
}
