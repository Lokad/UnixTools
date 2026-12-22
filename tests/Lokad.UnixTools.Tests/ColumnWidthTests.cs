using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ColumnWidthTests
{
    private const string Outlier = "a        1\nabcdefghijkl\n         2\nc        3\n";
    private const string FullWidth = "a             1\nabcdefghijkl  2\nc             3\n";

    [Theory]
    [InlineData("-m -c16", "1   0   root    \n2   1   first   \n3   1   second  \n")]
    [InlineData("-c16 -mm -c20", "1    0     root     \n2    1     first    \n3    1     second   \n")]
    [InlineData("-c20 --table-maxout -c16", "1   0   root    \n2   1   first   \n3   1   second  \n")]
    [InlineData("-m -c16 -c20 -c16", "1   0   root    \n2   1   first   \n3   1   second  \n")]
    [InlineData("-m -H2 -c16", "1     root      \n2     first     \n3     second    \n")]
    [InlineData("-m -R3 -c16", "1   0       root\n2   1      first\n3   1     second\n")]
    [InlineData("-m -c0", "1  0  root  \n2  1  first \n3  1  second\n")]
    public Task MaxOutUsesLastWidthAndPadsVisibleCells(string flags, string expected) =>
        CheckAsync(flags, "1:0:root\n2:1:first\n3:1:second\n", expected);

    [Theory]
    [InlineData("-m -W2", "a   界    \nbb  123456\n    78    \nz   k     \n")]
    [InlineData("-m -T2", "a   界    \nbb  123456\nz   k     \n")]
    [InlineData("-m -o,", "a ,界     \nbb,12345678\n  ,       \nz ,k      \n")]
    public Task MaxOutPreservesWideCellsAndPadsContinuations(string flags, string expected) =>
        CheckAsync(flags, "a:界\nbb:12345678\nz:k\n", expected);

    [Theory]
    [InlineData("--color=never --color=never")]
    [InlineData("--color=always --color=auto")]
    [InlineData("--color=always --color=never")]
    public Task UnstyledCellsStayPlain(string flags) => CheckAsync(flags, "a:b\n", "a  b\n");

    [Fact]
    public async Task InvalidEarlierColorFailsBeforeReading()
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Column.TryParse(BuildInvocation("column", "--color=bad", "--color=never")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("bad", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-E1", Outlier)]
    [InlineData("-E1 -E1", Outlier)]
    [InlineData("-E2", FullWidth)]
    [InlineData("-E1 -E2", FullWidth)]
    [InlineData("-E2 --table-noextreme=1", Outlier)]
    [InlineData("-E1 -E2 -E1", Outlier)]
    [InlineData("-E100 -E1", Outlier)]
    [InlineData("-E0", Outlier)]
    [InlineData("-E1 -c0", FullWidth)]
    [InlineData("-E1 -R1", "      a  1\nabcdefghijkl  2\n      c  3\n")]
    [InlineData("-E1 -T1", "a        1\nabcdefg  2\nc        3\n")]
    [InlineData("-E1 -W1", "a        1\nabcdefg  2\nhijkl    \nc        3\n")]
    [InlineData("-N A,B -EA", "A        B\n" + Outlier)]
    [InlineData("-Cname=A,noextremes -Cname=B", "A        B\n" + Outlier)]
    public Task LastNoExtremeSelectorPreservesTheFullOutlier(string flags, string expected) =>
        CheckAsync(flags, "a:1\nabcdefghijkl:2\nc:3\n", expected);

    [Theory]
    [InlineData("-T2", "K   V\na   abcdef\nbb  2\n")]
    [InlineData("-T1 -T2", "K   V\na   abcdef\nbb  2\n")]
    [InlineData("-T2 -T1", "K   V\na   abcdefghijkl\nbb  2\n")]
    [InlineData("-W2 -W1", "K   V\na   abcdefghijkl\nbb  2\n")]
    [InlineData("-W2 -W1 -W2", "K   V\na   abcdef\n    ghijkl\nbb  2\n")]
    [InlineData("--table-wrap=2 --table-truncate=2", "K   V\na   abcdef\nbb  2\n")]
    [InlineData("-T2 -W2", "K   V\na   abcdef\nbb  2\n")]
    [InlineData("-K -W V -O2", "V       K\nabcdef  a\nghijkl  \n2       bb\n")]
    [InlineData("-W2 -R2", "K        V\na   abcdef\n    ghijkl\nbb       2\n")]
    [InlineData("-W2 -o ,", "K ,V\na ,abcdefg\n  ,hijkl\nbb,2\n")]
    [InlineData("-W2 -c0", "K   V\na   abcdefghijkl\nbb  2\n")]
    [InlineData("-C name=K -C name=V,wrap", "K   V\nK   V\na   abcdef\n    ghijkl\nbb  2\n")]
    [InlineData("-C name=K -C name=V,trunc", "K   V\nK   V\na   abcdef\nbb  2\n")]
    public Task FinalSelectorsUseOriginalPositions(string flags, string expected) =>
        CheckAsync(flags, "K:V\na:abcdefghijkl\nbb:2\n", expected);

    [Theory]
    [InlineData("-E2 -o.. -c12", "a:1:c\nzz:abcdefghijkl:d\nf:3:e\n",
        "a ..1    ..c\nzz..abcdefghijkl\n  ..     ..d\nf ..3    ..e\n")]
    [InlineData("-E1", "a:1\nabcdefghijkl\n", "a        1\nabcdefghijkl\n         \n")]
    [InlineData("-E1", "a:1\n界界界界:2\n", "a        1\n界界界界\n         2\n")]
    [InlineData("-K -W2", "A:B\nq:abcdefgh\nbb\n", "A   B\nq   abcdef\n    gh\nbb  \n")]
    [InlineData("-K -W2", "A:B\nq:界界界界界界界\nb:éé🙃éééé\n", "A  B\nq  界界界\n   界界界\n   界\nb  éé🙃ééé\n   é\n")]
    [InlineData("-K -W2 --wrap-separator=-", "A:B\nq:ab-cd-ef\nbb:1\n", "A   B\nq   ab\n    cd\n    ef\nbb  1\n")]
    [InlineData("-K -W1,2", "A:B\nabcdefgh:123456789012\nz:2\n", "A      B\nabcde  123\nfgh    456\n       789\n       012\nz      2\n")]
    [InlineData("-K -W2,1", "A:B\nabcdefgh:123456789012\nz:2\n", "A      B\nabcde  123\nfgh    456\n       789\n       012\nz      2\n")]
    [InlineData("-K -T2 -d", "LONGNAME:VALUE\na:abcdefgh\n", "a  abcdefg\n")]
    [InlineData("-W2 -c4", "a:界b\n", "a  界\n   b\n")]
    [InlineData("-T2 -c4", "a:界b\n", "a  \n")]
    [InlineData("-W2 -c4", "a:éé\n", "a  é\n   é\n")]
    [InlineData("-K -W2 -J", "A:B\nq:abcdefghijkl\n", "{\n   \"table\": [\n      {\n         \"a\": \"q\",\n         \"b\": \"abcdefghijkl\"\n      }\n   ]\n}\n")]
    public Task WidthsPreserveCellsAndRowBoundaries(string flags, string input, string expected) =>
        CheckAsync(flags, input, expected);

    private static async Task CheckAsync(string flags, string input, string expected)
    {
        var governor = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = governor };
        host.SetStandardInput(input);
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column",
            ["-ts:", "-c10", .. flags.Split(' ')])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, governor.ReservedBytes);
    }
}
