using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ColumnHeaderTests
{
    [Theory]
    [InlineData("-K", "K   V\na   12\nbb  2\n")]
    [InlineData("-K -K", "K   V\na   12\nbb  2\n")]
    [InlineData("--table-header-as-columns -d", "a   12\nbb  2\n")]
    [InlineData("-t -K -R V -O V", " V  K\n12  a\n 2  bb\n")]
    [InlineData("-t -C name=K -C name=V", "K   V\nK   V\na   12\nbb  2\n")]
    [InlineData("-t --table-column=name=A,hidden -Cname=B,right", " B\n V\n12\n 2\n")]
    public async Task HeadingSourcesHaveDistinctRepetitionRules(string options, string output)
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "K:V\na:12\n");
        host.AddFile("/second", "bb:2\n");
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column",
            ["--input-separator=:", .. options.Split(' '), "first", "second"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-K -N a,b")]
    [InlineData("-N a,b -K")]
    [InlineData("-C name=A -K")]
    [InlineData("-K -C name=A")]
    [InlineData("-N A -C name=B")]
    [InlineData("-C name=B -N A")]
    public async Task ConflictingHeadingSourcesFailBeforeReading(string options)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(Column.TryParse(BuildInvocation("column", ["-t", .. options.Split(' ')])));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.ReadCallCount);
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-K", "K:V\n")]
    [InlineData("-J -K", "K:V\n")]
    [InlineData("-t -C name=A", "")]
    public async Task HeadingsAloneProduceNoOutput(string options, string input)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column", ["-s:", .. options.Split(' ')])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-K", "K:V\na\n")]
    [InlineData("-C name=K -C name=V", "a:\n")]
    public async Task JsonUsesHeaderNamesForMissingAndEmptyCells(string options, string input)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column", ["-Js:", .. options.Split(' ')])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("{\n   \"table\": [\n      {\n         \"k\": \"a\",\n         \"v\": null\n      }\n   ]\n}\n",
            host.GetOutput(FileDescriptor.StdOut));
    }
}
