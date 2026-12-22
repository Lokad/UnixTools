using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class UnixToolRegistryTests
{
    [Fact]
    public void SelectRegistersOnlyTheRequestedNames()
    {
        var selected = UnixToolRegistry.All.Select("gzip", "file", "sed");

        Assert.Equal(51, UnixToolRegistry.All.Factories.Count);
        Assert.Equal(new[] { "file", "gzip", "sed" }, selected.Factories.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("gunzip", UnixToolRegistry.All.Factories.Keys);
        Assert.Throws<ArgumentException>(() => UnixToolRegistry.All.Select("gzip", "gzip"));
        Assert.Throws<ArgumentException>(() => UnixToolRegistry.All.Select("missing"));
    }

    [Theory]
    [InlineData("tar", "-cf", ".REF")]
    [InlineData("tar", "-cf", ".index")]
    [InlineData("zip", "-r", ".REF")]
    [InlineData("zip", "-r", ".index")]
    public async Task ArchiveRejectsConfiguredExtensionsAndAllowsThemByDefault(
        string command, string flags, string extension)
    {
        var extensions = new List<string> { ".ref", ".index" };
        var options = new UnixToolOptions(extensions, new Dictionary<string, string>());
        var factory = UnixToolRegistry.CreateAll(options).Select(command).Factories[command];
        extensions.Clear();

        var path = "/input/member" + extension;
        var invocation = Invoke(command, flags, "/archive", "/input");
        var host = new MockFileSystem();
        host.AddFile(path, "payload");

        Assert.NotEqual(0, await factory(invocation).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains($"file excluded from archive: {path}", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);

        host = new MockFileSystem();
        host.AddFile(path, "payload");
        Assert.Equal(0, await UnixToolRegistry.All.Factories[command](invocation)
            .ExecuteAsync(host, CancellationToken.None));
    }

    [Theory]
    [InlineData("tar", "-cf")]
    [InlineData("zip", "-r")]
    public async Task ArchiveReportsHostPolicyInHelpAndRejection(string command, string flags)
    {
        var options = new UnixToolOptions([".ref"], new Dictionary<string, string>())
            .WithArchiveRejectionText("reference requires separate export", "Export references separately.")
            .WithRegexEngine(Examples.PcreNetUnixRegexEngine.Instance);
        var factory = UnixToolRegistry.CreateAll(options).Factories[command];
        var host = new MockFileSystem();
        host.AddFile("/input/member.ref", "payload");

        Assert.Equal(0, await factory(Invoke(command, "--help")).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("Export references separately.\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.NotEqual(0, await factory(Invoke(command, flags, "/archive", "/input")).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("reference requires separate export: /input/member.ref", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Fact]
    public async Task FileUsesHintOnlyForUnrecognizedBinaryData()
    {
        var hints = new Dictionary<string, string> { [".ref"] = "external reference" };
        var options = new UnixToolOptions([], hints);
        var invocation = Invoke("file", "-N", "/binary.REF", "/text.ref", "/pdf.ref", "/other.bin");
        var tool = UnixToolRegistry.CreateAll(options).Select("file").Factories["file"](invocation);
        hints.Clear();

        var host = new MockFileSystem();
        host.AddFile("/binary.REF", [0x00, 0x01]);
        host.AddFile("/text.ref", "plain text");
        host.AddFile("/pdf.ref", "%PDF-1.7\n");
        host.AddFile("/other.bin", [0xff, 0x00]);

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(
            "/binary.REF: data, external reference\n" +
            "/text.ref: ASCII text\n" +
            "/pdf.ref: PDF document\n" +
            "/other.bin: data\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("sed", "s/input/output/")]
    [InlineData("nl", "-bpinput")]
    [InlineData("expr", "a", ":", "a")]
    [InlineData("diff", "-Ia", "a", "b")]
    [InlineData("sdiff", "-Ia", "a", "b")]
    public async Task RegexOperationsRequireAnEngine(string name, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("input\n");
        var tool = UnixToolRegistry.All.Factories[name](Invoke(name, arguments));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal($"{name}: a regular expression engine is required\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Fact]
    public async Task SedCanRunWithoutAnEngineWhenScriptHasNoRegex()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("first\nsecond\n");
        var tool = UnixToolRegistry.All.Factories["sed"](Invoke("sed", "-n", "2p"));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("second\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(UnixRegexTextMode.Utf8, "FF780A")]
    [InlineData(UnixRegexTextMode.Bytes, "7878780A")]
    public async Task SedMatchesInTheConfiguredMode(UnixRegexTextMode mode, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([0xff, 0xc3, 0xa9, (byte)'\n']);
        var factory = UnixToolRegistry.CreateAll(RegexOptions(mode)).Factories["sed"];

        Assert.Equal(0, await factory(Invoke("sed", "s/./x/g")).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(expected), host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task SedCopiesUnmatchedBytesAndMultibyteCapturesVerbatim()
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([.. "α"u8, 0xff, .. "é💡\n"u8]);
        var factory = UnixToolRegistry.CreateAll(RegexOptions(UnixRegexTextMode.Utf8)).Factories["sed"];

        Assert.Equal(0, await factory(Invoke("sed", "-E", @"s/(é)(💡)/\2[\1]/"))
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal<byte>([.. "α"u8, 0xff, .. "💡[é]\n"u8], host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("operand")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("file")]
    public async Task SedPassesRawPatternAndReplacementBytesFromTheScript(string form)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([(byte)'a', 0xff, (byte)'b', (byte)'\n']);
        byte[] script = [.. "s/"u8, 0xff, (byte)'/', 0xfe, (byte)'/'];
        var raw = ShellValue.FromBytes(script);
        host.AddFile("/script", script);
        ShellValue[] args = form switch
        {
            "operand" => [raw],
            "short" => [ShellValue.FromText("-e"), raw],
            "long" => [ShellValue.FromBytes((byte[])[.. "--expression="u8, .. script])],
            _ => [ShellValue.FromText("-f"), ShellValue.FromText("/script")],
        };
        var invocation = new CommandInvocation("sed", args, ShellPath.Root, [], null, null, null);
        var factory = UnixToolRegistry.CreateAll(RegexOptions(UnixRegexTextMode.Bytes)).Factories["sed"];

        Assert.Equal(0, await factory(invocation).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal<byte>([(byte)'a', 0xfe, (byte)'b', (byte)'\n'], host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(UnixRegexTextMode.Utf8, "20202020202020FF0A20202020203109C3A90A")]
    [InlineData(UnixRegexTextMode.Bytes, "20202020203109FF0A20202020202020C3A90A")]
    public async Task NlMatchesAndOutputsTheOriginalRecordBytes(UnixRegexTextMode mode, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([0xff, (byte)'\n', 0xc3, 0xa9, (byte)'\n']);
        var factory = UnixToolRegistry.CreateAll(RegexOptions(mode)).Factories["nl"];

        Assert.Equal(0, await factory(Invoke("nl", "-bp^.$")).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(expected), host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("grep", "-IF")]
    [InlineData("rg", "-F")]
    public async Task SearchBinaryExtensionsAreOptionalAndCopied(string command, string flags)
    {
        var extensions = new List<string> { ".bin" };
        var options = UnixToolOptions.Default.WithSearchBinaryExtensions(extensions)
            .WithRgMaxSearchFiles(1).WithRegexEngine(Examples.PcreNetUnixRegexEngine.Instance);
        extensions.Clear();
        var invocation = Invoke(command, flags, "match", command == "grep" ? "/sample.BIN" : "/");
        var host = new MockFileSystem();
        host.AddFile("/sample.BIN", "match\n");

        Assert.Equal(1, await UnixToolRegistry.CreateAll(options).Factories[command](invocation)
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, await UnixToolRegistry.All.Factories[command](invocation)
            .ExecuteAsync(host, CancellationToken.None));
    }

    [Theory]
    [InlineData("grep")]
    [InlineData("rg")]
    public async Task SearchReportsMissingRegexProvider(string command)
    {
        var host = new MockFileSystem();
        var tool = UnixToolRegistry.All.Factories[command](Invoke(command, "a.*", "-"));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("regular expression engine", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task RgFileLimitIsInclusiveAndDoesNotRestrictListings()
    {
        var options = UnixToolOptions.Default.WithRgMaxSearchFiles(1);
        var factory = UnixToolRegistry.CreateAll(options).Factories["rg"];
        var host = new MockFileSystem();
        host.AddFile("/a", "match\n");
        var search = Invoke("rg", "-F", "match", "/");
        Assert.Equal(0, await factory(search).ExecuteAsync(host, CancellationToken.None));
        host.AddFile("/b", "match\n");
        Assert.Equal(2, await factory(search).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, await factory(Invoke("rg", "--files", "/")).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, await UnixToolRegistry.All.Factories["rg"](search).ExecuteAsync(host, CancellationToken.None));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnixToolOptions.Default.WithRgMaxSearchFiles(0));
    }

    private static UnixToolOptions RegexOptions(UnixRegexTextMode mode) =>
        UnixToolOptions.Default.WithRegexEngine(Examples.PcreNetUnixRegexEngine.Instance, mode);

    private static CommandInvocation Invoke(string command, params string[] arguments) =>
        new(command, arguments.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [], null, null, null);
}
