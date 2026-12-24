using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class LsTests
{
    [Theory]
    [InlineData(8000)]
    [InlineData(32000)]
    public void WideHorizontalFitRejectsImpossibleCountsWithoutRescanning(int count)
    {
        var calls = 0;
        var width = 2 * count;
        var widths = new int[(width - 1) / 3 + 1];
        var columns = Ls.FitColumns(count, (ulong)width, false, widths, _ =>
        {
            calls++;
            return 7;
        }, CancellationToken.None);
        Assert.Equal((width + 1) / 9, columns);
        Assert.InRange(calls, count, 5 * count);
    }

    [Fact]
    public void HorizontalBoundPreservesTheWidestFittingLayout()
    {
        // Exhaustive small listings with short labels, mixed widths and a
        // wide last column. Test the bound against every candidate directly.
        for (var pattern = 0; pattern < 256; pattern++)
        for (var limit = 1; limit <= 60; limit++)
        {
            int Width(int index) => (pattern & (1 << index)) == 0 ? 1 : 7;
            var maximum = Math.Min(8, (limit - 1) / 3 + 1);
            var expected = maximum;
            for (; expected > 1; expected--)
            {
                var total = 0;
                for (var col = 0; col < expected; col++)
                {
                    var column = 3;
                    for (var i = col; i < 8; i += expected)
                        column = Math.Max(column, Width(i) + (col == expected - 1 ? 0 : 2));
                    total += column;
                }
                if (total < limit || total == 3 * expected)
                    break;
            }
            Assert.Equal(expected, Ls.FitColumns(8, (ulong)limit, false, new int[maximum], Width, CancellationToken.None));
        }
    }

    [Theory]
    [InlineData("-f", ".\n..\nz\n.x\na\n")]
    [InlineData("-ff --hide=z", ".\n..\nz\n.x\na\n")]
    [InlineData("-fA", "z\n.x\na\n")]
    [InlineData("-Af", ".\n..\nz\n.x\na\n")]
    [InlineData("-SfA", "z\n.x\na\n")]
    [InlineData("-fAS", "a\n.x\nz\n")]
    [InlineData("-f --sort=name", ".\n..\n.x\na\nz\n")]
    [InlineData("--sort=name -f", ".\n..\nz\n.x\na\n")]
    [InlineData("--color=always -fA", "z\n.x\na\n")]
    [InlineData("-fA --color=always", "z\n.x\na\n")]
    public async Task UnsortedAllRespectsLaterSortAndVisibility(string options, string expected)
    {
        var host = new MockFileSystem
        {
            ListingOverride = _ => DirectoryListingResult.Success(
                [new("z", FilePathKind.File), new(".x", FilePathKind.File), new("a", FilePathKind.File)])
        };
        host.AddFile("/z", "z");
        host.AddFile("/.x", "xx");
        host.AddFile("/a", "aaa");
        var tool = UnixToolRegistry.All.Factories["ls"](BuildInvocation("ls", options.Split(' ')));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-fl")]
    [InlineData("-lf")]
    [InlineData("-g")]
    [InlineData("-o")]
    [InlineData("-oggo")]
    [InlineData("-g1")]
    [InlineData("-mo")]
    [InlineData("-gml")]
    public async Task CompactLongListingOmitsBothIdentityColumns(string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "aaa");
        var tool = UnixToolRegistry.All.Factories["ls"](BuildInvocation("ls", flags, "a"));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("-rwxrwxrwx 3 a\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-m1", "A.cs\nB.txt\nc.log\nm\n")]
    [InlineData("-1m", "A.cs, B.txt, c.log, m\n")]
    [InlineData("-gom", "A.cs, B.txt, c.log, m\n")]
    [InlineData("-lm", "A.cs, B.txt, c.log, m\n")]
    [InlineData("-l --format=single-column", "A.cs\nB.txt\nc.log\nm\n")]
    [InlineData("--width 40 -w12 --format=commas", "A.cs, B.txt,\nc.log, m\n")]
    [InlineData("-w12 --width=40 -m", "A.cs, B.txt, c.log, m\n")]
    [InlineData("-m --zero", "A.cs\0B.txt\0c.log\0m\0")]
    [InlineData("--zero -mw12", "A.cs, B.txt,\0c.log, m\0")]
    [InlineData("-C --format=across -w13", "A.cs   B.txt\nc.log  m\n")]
    [InlineData("-x --format=vertical -w13", "A.cs   c.log\nB.txt  m\n")]
    [InlineData("--sort=width", "m\nA.cs\nB.txt\nc.log\n")]
    public async Task FormatsApplyInOrderToBothOperandsAndChildren(string options, string output)
    {
        foreach (var explicitFiles in new[] { true, false })
        {
            var governor = new MemoryGovernor(1024 * 1024);
            var host = new MockFileSystem { MemoryBudget = governor };
            string[] names = ["B.txt", "m", "c.log", "A.cs"];
            foreach (var name in names)
                host.AddFile("/" + name, "");
            var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls",
                [.. options.Split(' '), .. explicitFiles ? names : Array.Empty<string>()])));

            Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
            Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
            Assert.Equal(0, governor.ReservedBytes);
        }
    }

    [Theory]
    [InlineData("-xw17", "a  bb\tccccc\nd  eee\tffff\ng\n")]
    [InlineData("-xw17 -T0", "a  bb   ccccc\nd  eee  ffff\ng\n")]
    [InlineData("-Cw17", "a      d     g\nbb     eee\nccccc  ffff\n")]
    [InlineData("-xw0", "a  bb  ccccc  d  eee  ffff  g\n")]
    [InlineData("-Cw0", "a  bb  ccccc  d  eee  ffff  g\n")]
    [InlineData("-xw10", "a\nbb\nccccc\nd\neee\nffff\ng\n")]
    public async Task GridFitsCompleteColumnsAndLeavesNoTrailingPadding(string options, string output)
    {
        var host = new MockFileSystem();
        foreach (var name in new[] { "a", "bb", "ccccc", "d", "eee", "ffff", "g" })
            host.AddFile("/" + name, "");
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", options.Split(' '))));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-xw10", "a  b c\nd  é\né  界\n")]
    [InlineData("-mw10", "a, b c, d,\né, é, 界\n")]
    [InlineData("-x --quoting-style=shell", " a  'b c'   d   é   é   界\n")]
    [InlineData("--sort=width --quoting-style=escape", "a\nd\né\né\n界\nb\\ c\n")]
    public async Task DisplayWidthsAccountForEscapingWideAndCombiningCharacters(string options, string output)
    {
        var host = new MockFileSystem();
        foreach (var name in new[] { "a", "b c", "d", "界", "é", "é" })
            host.AddFile("/" + name, "");
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", options.Split(' '))));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("--quoting-style=shell", "a\n'b\"'\n'c d'\n\"e'\"\n'f\\g'\n")]
    [InlineData("--quoting-style=c", "\"a\"\n\"b\\\"\"\n\"c d\"\n\"e'\"\n\"f\\\\g\"\n")]
    [InlineData("--quoting-style=c-maybe", "a\n\"b\\\"\"\nc d\ne'\nf\\g\n")]
    [InlineData("-Q --quoting-style=literal", "a\nb\"\nc d\ne'\nf\\g\n")]
    public async Task ListingQuotesFollowTheLastStyle(string options, string output)
    {
        var host = new MockFileSystem();
        foreach (var name in new[] { "a", "b\"", "c d", "e'", "f\\g" })
            host.AddFile("/" + name, "");
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", options.Split(' '))));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("--width=-1")]
    [InlineData("-w=5")]
    [InlineData("-Tbad")]
    public async Task InvalidEarlierWidthsFailBeforeListing(string invalid)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(Ls.TryParse(BuildInvocation("ls", invalid, "-w80", "-T8")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.PathInfoBatches);
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
    }
}
