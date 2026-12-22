using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class DiffScriptTests
{
    [Theory]
    [InlineData("-nn", "d2 2\na3 1\nA\nd6 1\na6 2\nZ\nY\n")]
    [InlineData("--rcs", "d2 2\na3 1\nA\nd6 1\na6 2\nZ\nY\n")]
    [InlineData("-e -e", "6c\nZ\nY\n.\n2,3c\nA\n.\n")]
    [InlineData("--ed", "6c\nZ\nY\n.\n2,3c\nA\n.\n")]
    [InlineData("-D NAME --ifdef=NAME", "same\n#ifndef NAME\na\nb\n#else /* NAME */\nA\n#endif /* NAME */\nc\nd\n#ifndef NAME\ne\n#else /* NAME */\nZ\nY\n#endif /* NAME */\n")]
    public Task ScriptsAddressOriginalLinesAcrossSeparatedHunks(string options, string output) =>
        CheckAsync(options, "same\na\nb\nc\nd\ne\n", "same\nA\nc\nd\nZ\nY\n", 1, output);

    [Theory]
    [InlineData("-n", "", "a\nb", 1, "a0 2\na\nb")]
    [InlineData("-n", "a\nb\n", "", 1, "d1 2\n")]
    [InlineData("-e", "a\nb\n", "", 1, "1,2d\n")]
    [InlineData("-e", "", "x\n.\ny\n.\n", 1, "0a\nx\n..\n.\ns/.//\na\ny\n..\n.\ns/.//\n")]
    [InlineData("-e", "x", "y", 2, "1c\ny\n.\n")]
    [InlineData("-e", "x\n", "x", 2, "")]
    [InlineData("-en", "x\n", "y\n", 2, "")]
    [InlineData("-e -u", "x\n", "y\n", 2, "")]
    [InlineData("-D X -DY", "x\n", "y\n", 2, "")]
    [InlineData("-DX -q", "x\n", "y\n", 1, "Files a and b differ\n")]
    [InlineData("-DX", "x\n", "", 1, "#ifndef X\nx\n#endif /* ! X */\n")]
    [InlineData("-D=X", "", "x\n", 1, "#ifdef =X\nx\n#endif /* =X */\n")]
    [InlineData("--ifdef X -i", "same\nx\n", "same\nX\n", 0, "same\nx\n")]
    [InlineData("-DX -B", "x\n\n", "x\n", 0, "x\n\n")]
    [InlineData("-DX -s", "x", "x", 0, "x\nFiles a and b are identical\n")]
    [InlineData("-nt --tabsize=4", "x\n", "a\tb\n", 1, "d1 1\na1 1\na   b\n")]
    public Task ScriptsHandleTerminatorsFiltersAndConflicts(string options, string left, string right, int status, string output) =>
        CheckAsync(options, left, right, status, output);

    [Theory]
    [InlineData("--line-format=%L", 1, "A\nb\nB\nc")]
    [InlineData("--line-format=%L --line-format=%L", 1, "A\nb\nB\nc")]
    [InlineData("--line-format=%L --old-line-format=%L", 1, "A\nb\nB\nc")]
    [InlineData("--old-line-format=-%L --old-line-format=-%L", 1, "A\n-b\nB\nc")]
    [InlineData("--old-line-format=-%L --new-line-format=+%L --unchanged-line-format=", 1, "-b\n+B\n")]
    [InlineData("--old-line-format -%L --new-line-format +%L --unchanged-line-format=", 1, "-b\n+B\n")]
    [InlineData("--line-format=", 1, "")]
    [InlineData("--line-format=[%l]%%", 1, "[A]%[b]%[B]%[c]%")]
    [InlineData("--line-format=%03dn:%L", 1, "001:A\n002:b\n002:B\n003:c")]
    [InlineData("--line-format=%L -i", 0, "A\nb\nc")]
    [InlineData("--line-format=%L -q", 1, "Files a and b differ\n")]
    [InlineData("--line-format=%L --line-format=+%L", 2, "")]
    [InlineData("--line-format=%L --old-line-format=-%L", 2, "")]
    [InlineData("--old-line-format=-%L --line-format=%L", 2, "")]
    [InlineData("--old-line-format=%L --old-line-format=-%L", 2, "")]
    [InlineData("--line-format=%L -u", 2, "")]
    [InlineData("-y --new-line-format=%l", 2, "")]
    [InlineData("--line-format=%q", 2, "")]
    [InlineData("--line-format=%1025dn", 2, "")]
    public Task FormatsPreserveLineTerminatorsAndRejectConflictingStyles(string options, int status, string output) =>
        CheckAsync(options, "A\nb\nc", "A\nB\nc", status, output);

    [Fact]
    public Task LineNumbersUseTheSourceOfEachOperation() =>
        CheckAsync("--line-format=%dn:%L", "a\nb\nc", "z\na\nB\nc", 1, "1:z\n1:a\n2:b\n3:B\n3:c");

    [Fact]
    public async Task LineFormatsPreserveRawDataAndCanMergeBorrowedInputWithItself()
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([0xff, 13, 10, 0, 0xee]);
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff",
            "-a", "--line-format=%L", "--strip-trailing-cr", "-", "-")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 0xff, 10, 0, 0xee }, host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task RefusedComparisonWorkspaceReportsTroubleBeforeOpeningInputs()
    {
        var governor = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = governor };
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", "-DX", "a", "b")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("memory budget", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.PathInfoBatches);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task ConditionalMergeOfStdinWithItselfReadsItOnce()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("x\ny\n");
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", "-DX", "-", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("x\ny\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    private static async Task CheckAsync(string options, string left, string right, int status, string output)
    {
        var governor = new MemoryGovernor(4 * 1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = governor };
        host.AddFile("/a", left);
        host.AddFile("/b", right);
        var tool = Assert.IsAssignableFrom<IShellTool>(Diff.TryParse(BuildInvocation("diff",
            [.. options.Split(' '), "a", "b"])));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status == 2, host.GetOutputBytes(FileDescriptor.StdErr).Length != 0);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, governor.ReservedBytes);
    }
}
