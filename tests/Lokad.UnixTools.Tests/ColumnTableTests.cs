using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ColumnTableTests
{
    [Theory]
    [InlineData("-N A,B -N C,D", "C   D   \na   22  c\nbb  3   dd\nz       \n")]
    [InlineData("-N A,B,C -H1 -H2", "A   C\na   c\nbb  dd\nz   \n")]
    [InlineData("-N A,B,C -O C,A -H A -R C", " C  B\n c  22\ndd  3\n    \n")]
    [InlineData("-N A,B,C -R 2 -R 1 -O 2 -O 3", "C    A  B\nc    a  22\ndd  bb  3\n     z  \n")]
    [InlineData("-N First,B,C -R 2 -dd", "a   22  c\nbb   3  dd\nz       \n")]
    [InlineData("-N A,B,C -R 2,3", "A    B   C\na   22   c\nbb   3  dd\nz       \n")]
    [InlineData("-R0 -H-1 -o,", " a,22\nbb, 3\n z,\n")]
    [InlineData("-l3 -l2", "a   22:c\nbb  3:dd\nz   \n")]
    [InlineData("-l1", "a:22:c\nbb:3:dd\nz\n")]
    [InlineData("--table-columns=A,B --table-hide=-", "A   B\na   22\nbb  3\nz   \n")]
    [InlineData("-H1-3", "\n\n\n")]
    public async Task TableSelectorsUseOriginalPositionsAcrossRaggedRows(string options, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a:22:c\nbb:3:dd\nz\n");
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column", ["-ts:", .. options.Split(' ')])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-N x,x,y -O y,x", "c,a,b")]
    [InlineData("-N x,1,z -O 1", "b,a,c")]
    [InlineData("-N x,y,z -O 2,2", "b,a,c")]
    [InlineData("-N x,y,z -O z -O y", "b,a,c")]
    public async Task FirstHeadingPrecedesPositionAndDuplicateSelectorsRetainData(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a:b:c\n");
        var tool = UnixToolRegistry.All.Factories["column"](BuildInvocation("column",
            ["-ts:", "-d", "-o,", ..flags.Split(' ')]));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task WideNamedColumnOrderReleasesItsIndex()
    {
        var names = Enumerable.Range(0, 2048).Select(i => $"n{i:D4}").ToArray();
        var budget = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.SetStandardInput(string.Join(':', names) + "\n");
        var expected = string.Join(',', names.Reverse());
        var tool = UnixToolRegistry.All.Factories["column"](BuildInvocation("column",
            "-ts:", "-d", "-o,", "-N", string.Join(',', names), "-O", expected));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task FinalWhitespaceColumnRetainsInnerAndTrailingSpaces()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("  foo   b   2  \nx  33  45\n");
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column", "-tl2")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("foo  b   2  \nx    33  45\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task JsonUsesVisibleColumnNamesAndEscapesValues()
    {
        var memory = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.SetStandardInput("é:xx:\"\\z\t\ny:\n");
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column",
            "-JJ", "-N", "First,B,C", "-s:", "-H", "B", "-O", "C", "-n", "Records")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("""
            {
               "records": [
                  {
                     "c": "\"\\z\t",
                     "first": "é"
                  },{
                     "c": null,
                     "first": "y"
                  }
               ]
            }
            """.ReplaceLineEndings("\n") + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Theory]
    [InlineData("-J", "required for --json")]
    [InlineData("-J -N A,B", "name of the column 3 is required")]
    [InlineData("-t -H4", "undefined column name '4'")]
    [InlineData("-t -N A,B,C -R b", "undefined column name 'b'")]
    [InlineData("-N A,B", "option --table required")]
    [InlineData("-t -l0 -l2", "columns limit")]
    public async Task InvalidLayoutNeverPrintsAPartialTable(string options, string reason)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "a:b\n1:2:3\n");
        var tool = Column.TryParse(BuildInvocation("column", ["-s:", .. options.Split(' '), "input"]));
        Assert.NotNull(tool);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Contains(reason, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
