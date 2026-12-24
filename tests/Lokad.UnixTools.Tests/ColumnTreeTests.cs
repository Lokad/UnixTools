using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ColumnTreeTests
{
    private const string Input = "1:0:root\n2:1:first\n3:1:second\n4:2:leaf\n5:0:other\n";
    private const string Text = "root\n├─first\n│ └─leaf\n└─second\nother\n";
    private const string Tree = "-r3 -i1 -p2 -H1,2";

    [Theory]
    [InlineData(Tree, Text)]
    [InlineData("-t -r2 -r3 -i1 -p2 -H1,2", Text)]
    [InlineData("-i3 --tree-id=1 -p3 --tree-parent=2 --tree=3 -H1,2", Text)]
    [InlineData("-N ID,Parent,Text -rText -iID -pParent -H1,2", "Text\n" + Text)]
    [InlineData("-r3 -i1 -p2 -H3", "1  0\n2  1\n4  2\n3  1\n5  0\n")]
    [InlineData("-r3 -i1 -p2 -O3,1", "root      1  0\n├─first   2  1\n│ └─leaf  4  2\n└─second  3  1\nother     5  0\n")]
    [InlineData(Tree + " -T3 -c5", "root\n├─fir\n│ └─l\n└─sec\nother\n")]
    [InlineData(Tree + " -R3", "    root\n ├─first\n│ └─leaf\n└─second\n   other\n")]
    public Task TreeSelectorsPrecedeDisplayChoices(string options, string expected) => CheckAsync(options, Input, expected);

    [Theory]
    [InlineData("2:1:child\n1:0:root\n3:1:j\n", "root\n├─child\n└─j\n")]
    [InlineData("1:0:r\n2:6:missing\n3:1:c\n", "r\n└─c\nmissing\n")]
    [InlineData("1:0:r\n1:0:q\n2:1:c\n", "r\nq\n└─c\n")]
    [InlineData("1:1:r\n2:1:c\n", "r\n└─c\n")]
    [InlineData("1:2:r\n2:1:c\n", "r\n└─c\n")]
    [InlineData("1:2:A\n2:3:B\n3:1:C\n", "B\n└─A\n  └─C\n")]
    [InlineData("z::r\na:z:a\nb:z:b\n", "r\n├─a\n└─b\n")]
    [InlineData("1:0:root\n2:1\n", "root\n└─\n")]
    public Task RelationshipsKeepEveryRowAndTerminate(string input, string expected) => CheckAsync(Tree, input, expected);

    [Fact]
    public Task JsonEncodesChildrenWithoutBranchMarkers() =>
        CheckAsync("-K -J -rT -iID -pP -H1,2", "ID:P:T\n" + Input, """
            {
               "table": [
                  {
                     "t": "root",
                     "children": [
                        {
                           "t": "first",
                           "children": [
                              {
                                 "t": "leaf"
                              }
                           ]
                        },{
                           "t": "second"
                        }
                     ]
                  },{
                     "t": "other"
                  }
               ]
            }
            """.ReplaceLineEndings("\n") + "\n");

    [Theory]
    [InlineData("-r3")]
    [InlineData("-r3 -i1")]
    [InlineData("-r4 -i1 -p2")]
    [InlineData("-r3 -i0 -p2")]
    [InlineData("-r3 -i1 -punknown")]
    public async Task InvalidTreesFailBeforeRendering(string options)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(Input);
        var tool = Assert.IsAssignableFrom<IShellTool>(Column.TryParse(BuildInvocation("column", ["-s:", ..options.Split(' ')])));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(12, 20, 20)]
    [InlineData(30, 10, 47)]
    [InlineData(30, 40, 47)]
    [InlineData(80, 20, 126)]
    public async Task TreeReductionStopsAtTheBranchWidth(int count, int width, int expectedWidth)
    {
        var input = string.Concat(Enumerable.Range(1, count).Select(i => $"{i}:{i - 1}:x\n"));
        var expected = new System.Text.StringBuilder("x\n");
        for (var depth = 1; depth < count; depth++)
        {
            var line = new string(' ', (depth - 1) * 2) + "└─x";
            expected.Append(line, 0, Math.Min(line.Length, expectedWidth)).Append('\n');
        }
        await CheckAsync($"{Tree} -T3 -c{width}", input, expected.ToString());
    }

    [Fact]
    public Task TreeWidthLimitIncludesTheVisibleIdentifiers() =>
        CheckAsync("-r3 -i1 -p2 -T3 -c5", "1:0:x\n2:1:x\n3:2:x\n", "1  0  x\n2  1  └\n3  2   \n");

    [Theory]
    [InlineData(1024 * 1024, 0)]
    [InlineData(512 * 1024, 1)]
    public async Task DeepTreeAdmitsOneSharedPrefixBeforeWriting(int limit, int status)
    {
        var budget = new MemoryGovernor(limit);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.SetStandardInput(string.Concat(Enumerable.Range(1, 1000).Select(i => $"{i}:{i - 1}:x\n")));
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column", ["-s:", ..Tree.Split(' ')])));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        if (status == 0)
        {
            Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
            Assert.Equal(1_001_000, host.GetOutput(FileDescriptor.StdOut).Length);
        }
        else
        {
            Assert.Contains("memory budget", host.GetOutput(FileDescriptor.StdErr));
            Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    private static async Task CheckAsync(string options, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column", ["-s:", ..options.Split(' ')])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }
}
