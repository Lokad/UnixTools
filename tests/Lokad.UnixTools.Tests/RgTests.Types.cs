using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(".f.cs a.cs", "-tcs")]
    [InlineData(".f.cs a.cs b.txt", "-tcs -ttxt")]
    [InlineData("", "-tcs -Tcs")]
    [InlineData(".f.cs a.cs", "--type-not=cs --type=cs")]
    [InlineData("", "-tc -Tcpp")]
    [InlineData("g.h", "-Tcpp -tc")]
    [InlineData("b.txt", "-tcs -gb.txt")]
    [InlineData(".f.cs", "-tcs -g!a.cs")]
    [InlineData(".f.cs a.cs z.cs", "-tcs -g*.cs")]
    [InlineData("b.txt", "-tcs --type-clear=cs --type-add=cs:*.txt")]
    [InlineData(".f.cs a.cs b.txt", "-tfoo --type-add=foo:include:cs,txt")]
    [InlineData(".f.cs a.cs b.txt", "--type-add=foo:*.txt --type-add=foo:*.cs -tfoo")]
    [InlineData(".f.cs a.cs b.txt", "--type-add=foo:*.{cs,txt} -tfoo")]
    [InlineData("", "--type-add=foo:dir/*.cs -tfoo")]
    [InlineData("b.txt", "--type-add=foo:include:txt --type-clear=txt -tfoo")]
    [InlineData("h.rs", "--type-add=foo:*.txt --type-clear=foo --type-clear=foo --type-add=foo:*.rs -tfoo")]
    [InlineData(".f.cs a.cs b.txt c.log e.py g.h h.rs", "-tall")]
    [InlineData("d", "-Tall")]
    public async Task TypeDefinitionsAndSelectorsFollowRipgrepPriority(string files, string flags)
    {
        var memory = new MemoryGovernor(4 * 1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = memory };
        foreach (var name in new[] { "a.cs", "b.txt", "c.log", "d", "e.py", ".f.cs", "g.h", "h.rs", "z.cs" })
            host.AddFile("/dir/" + name, "hit\n");
        host.AddFile("/dir/.ignore", "z.cs\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--files", "--sort=path", .. flags.Split(' '), "dir"])));
        Assert.Equal(files.Length == 0 ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(string.Concat(files.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(name => $"dir/{name}\n")),
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Fact]
    public async Task TypeFiltersDoNotExcludeExplicitOperands()
    {
        var host = new MockFileSystem();
        host.AddFile("/a.cs", "hit\n");
        host.AddFile("/b.txt", "hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-tcs", "-F", "hit", "b.txt", ".")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("b.txt:hit\n./a.cs:hit\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-tunknown")]
    [InlineData("--type-add=all:*.cs")]
    [InlineData("--type-add=bad-name:*.cs")]
    [InlineData("--type-add=bad:")]
    [InlineData("--type-add=bad:include:unknown")]
    [InlineData("--type-clear=cs -tcs")]
    [InlineData("--type-add=bad:[ -tbad")]
    [InlineData("--type-add=bad:*.{a,b -tbad")]
    public async Task InvalidTypeSelectionFailsBeforeHostDiscovery(string options)
    {
        var host = new MockFileSystem { BeforeGetPathInfo = _ => Assert.Fail("Unexpected file lookup") };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--files", .. options.Split(' '), "dir"])));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task TypeListReportsOnlyThisInvocationsDefinitions()
    {
        var host = new MockFileSystem { BeforeGetPathInfo = _ => Assert.Fail("Unexpected file lookup") };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--type-list", "--type-clear=cs",
            "--type-add=sample:*.txt", "--type-add=sample:*.rs")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var lines = host.GetOutput(FileDescriptor.StdOut).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.DoesNotContain("cs: *.cs", lines);
        Assert.Contains("sample: *.rs, *.txt", lines);
        Assert.Contains("csharp: *.cs", lines);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Fact]
    public async Task TypeIncludesCannotExpandWithoutBound()
    {
        var memory = new MemoryGovernor(2 * 1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = memory };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--files", .. Enumerable.Repeat("--type-add=cs:include:cs", 20), "-tcs", "dir"])));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("limit", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, memory.ReservedBytes);
    }
}
