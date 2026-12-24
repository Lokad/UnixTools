using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    // ripgrep 16, redirected output. Options in a cluster take effect from left to right.
    [Theory]
    [InlineData("1:red red\n2:red\n", "-Npp", "--color=never")]
    [InlineData("red red\nred\n", "--pretty", "-N", "--no-heading", "--color=never")]
    [InlineData("red red\nred\n", "-j0", "--threads=1", "-j2", "-j1")]
    [InlineData("red red\nred\n", "--no-stats")]
    [InlineData("red red\nred\n", "--stats", "--no-stats")]
    [InlineData("red red\nred\n", "--no-ignore-global", "--no-ignore-global")]
    [InlineData("red red\nred\n", "--no-config", "--no-config", "--color=never", "--color", "auto")]
    [InlineData("red red\nred\n", "--color=auto", "--color=never", "--color=never")]
    [InlineData("red red\nred\n", "--color=always", "--color=never")]
    [InlineData("red red\nred\n", "--color=auto", "--color", "always", "--color=auto")]
    [InlineData("red red\nred\n", "--color=ansi", "--color=never")]
    [InlineData("red red\nred\n", "-FFnNN")]
    [InlineData("1:red red\n2:red\n", "-FnNn")]
    [InlineData("1:red red\n2:red\n", "--no-line-number", "-Fn")]
    [InlineData("red red\nred\n", "-Fn", "--no-line-number")]
    [InlineData("blue\n", "-Fvvww")]
    [InlineData("red red\nred\n", "-Fv", "--no-invert-match")]
    [InlineData("blue\n", "--no-invert-match", "--invert-match", "-F")]
    [InlineData("2\n", "-Fllcc")]
    [InlineData("<stdin>\0", "-Fccll00")]
    [InlineData("2\n", "--json", "-Fc")]
    [InlineData("2\n", "-Fc", "--no-json")]
    [InlineData("red red\nred\n", "-Fc", "--json", "--no-json")]
    [InlineData("red red\nred\n", "-Fc", "--json-flat", "--no-json")]
    [InlineData("2\n", "-F", "--count-matches", "--count")]
    [InlineData("3\n", "-Fc", "--count-matches", "--count-matches")]
    [InlineData("red\nred\nred\n", "-Foozz")]
    [InlineData("", "-Fqq")]
    [InlineData("red red\nred\n", "-F", "--no-heading", "--no-heading", "--no-messages", "--no-messages")]
    public async Task RepeatedSwitchesAndOrderedOutputModes(string output, params string[] options)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("red red\nred\nblue\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. options, "red", "-"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--engine=invalid", "--engine=default", "red", "-")]
    [InlineData("--color=invalid", "--color=auto", "red", "-")]
    [InlineData("--unrestricted", "-uu", "--unrestricted", "red", "-")]
    [InlineData("-F", "red", "-", "-")]
    [InlineData("--files", "-", "-")]
    [InlineData("-F", "-f", "-", "--file=-", "/file")]
    [InlineData("-F", "-f", "-", "-")]
    [InlineData("-F", "-m-1", "-m1", "red", "-")]
    [InlineData("-F", "-M-1", "-M10", "red", "-")]
    [InlineData("--files", "-d-1", "--max-depth=1")]
    [InlineData("--files", "--sort=no", "--sortr=path")]
    [InlineData("-F", "-A-1", "-A0", "red", "-")]
    [InlineData("-jbad", "--threads=1", "red", "-")]
    [InlineData("--threads=-1", "-j1", "red", "-")]
    [InlineData("--max-filesize=bad", "--max-filesize=10", "red", "-")]
    public async Task RejectsStdinReuseAndInvalidOverridesBeforeIo(params string[] arguments)
    {
        var host = new MockFileSystem { BeforeGetPathInfo = _ => Assert.Fail("Unexpected file lookup") };
        var tool = Assert.IsType<Error>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(true, "--messages")]
    [InlineData(false, "--no-messages")]
    [InlineData(true, "--no-messages", "--messages")]
    [InlineData(false, "--messages", "--no-messages")]
    [InlineData(true, "--messages", "--no-messages", "--messages")]
    public async Task MessageSwitchesLeaveFileErrorStatusAlone(bool visible, params string[] options)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. options, "-F", "x", "missing"])));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(visible, host.GetOutput(FileDescriptor.StdErr).Contains("missing", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("-F --no-fixed-strings", "a.b", "a.b\naXb\n")]
    [InlineData("--no-fixed-strings --fixed-strings", "a.b", "a.b\n")]
    [InlineData("--no-multiline --multiline", "a.b\naXb", "a.b\naXb\n")]
    public async Task LastFixedAndMultilineSwitchSelectsTheMatcher(string flags, string pattern, string output)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a.b\naXb\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. flags.Split(' '), pattern, "-"])));
        var status = await tool.ExecuteAsync(host, CancellationToken.None);
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, status);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--engine=pcre2")]
    [InlineData("--engine=default")]
    public async Task EngineOptionRequiresTheConfiguredSearchProvider(string option)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Rg>(Rg.TryParse(BuildInvocation("rg", option, "x", "-"), UnixToolOptions.Default));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal("rg: a regular expression engine is required\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-P --engine=default", "regex parse error")]
    [InlineData("--engine=pcre2 --no-pcre2", "regex parse error")]
    [InlineData("--engine=default -P", "PCRE2")]
    [InlineData("--engine=pcre2 --engine=pcre2", "PCRE2")]
    [InlineData("--engine=pcre2 --engine default --engine=pcre2", "PCRE2")]
    [InlineData("-P --no-pcre2", "regex parse error")]
    [InlineData("--no-pcre2 --pcre2", "PCRE2")]
    public async Task LastPcreSwitchSelectsTheProviderMode(string flags, string engine)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. flags.Split(' '), "(", "-"])));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.StartsWith($"rg: {engine}:", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-z --no-search-zip", 1)]
    [InlineData("--no-search-zip --search-zip", 0)]
    public async Task LastSearchZipSwitchControlsDecompression(string flags, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/input.gz", GzipBytes("some searchable text\n"u8.ToArray()));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            [.. flags.Split(' '), "-F", "searchable", "input.gz"])));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(status == 0 ? "some searchable text\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task FileListingIncludesStdinInOperandOrderWithoutReadingIt()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a");
        host.AddFile("/b", "b");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "--files", "--files", "--hidden", "--hidden", "--no-ignore", "--no-ignore", "a", "-", "b")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\n<stdin>\nb\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }
}
