using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class GzipTests
{
    [Fact]
    public async Task Gzip_CompressFile_CreatesGzFile()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/data.txt", "hello world\n");

        var tool = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "/data.txt")));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(fs.FileExists("/data.txt.gz"));
        Assert.False(fs.FileExists("/data.txt"));
    }

    [Fact]
    public async Task Gzip_CompressAndDecompress_RoundTrip()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/data.txt", "hello world\n");

        var compress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "/data.txt")));
        Assert.Equal(0, await compress.ExecuteAsync(fs, CancellationToken.None));

        var decompress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gunzip", "/data.txt.gz")));
        Assert.Equal(0, await decompress.ExecuteAsync(fs, CancellationToken.None));

        Assert.Equal("hello world\n", fs.ReadFile("/data.txt"));
        Assert.False(fs.FileExists("/data.txt.gz"));
    }

    [Fact]
    public async Task Gzip_KeepOriginal_PreservesSourceFile()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/data.txt", "keep me\n");

        var tool = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "-k", "/data.txt")));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(fs.FileExists("/data.txt.gz"));
        Assert.True(fs.FileExists("/data.txt"));
        Assert.Equal("keep me\n", fs.ReadFile("/data.txt"));
    }

    [Fact]
    public async Task Gzip_DecompressKeepOriginal_PreservesGzFile()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/data.txt", "keep gz\n");

        var compress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "/data.txt")));
        Assert.Equal(0, await compress.ExecuteAsync(fs, CancellationToken.None));

        var decompress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "-dk", "/data.txt.gz")));
        Assert.Equal(0, await decompress.ExecuteAsync(fs, CancellationToken.None));

        Assert.True(fs.FileExists("/data.txt.gz"));
        Assert.Equal("keep gz\n", fs.ReadFile("/data.txt"));
    }

    [Fact]
    public async Task Gzip_ToStdout_WritesToOutput()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/data.txt", "write to stdout\n");

        var tool = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "-c", "/data.txt")));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(fs.FileExists("/data.txt"));
        Assert.True(fs.GetOutputBytes(FileDescriptor.StdOut).Length > 0);
    }

    [Fact]
    public async Task Gzip_DecompressFromKnownBytes_ReturnsOriginal()
    {
        var original = new byte[] { 0x68, 0x65, 0x6C, 0x6C, 0x6F, 0x0A }; // "hello\n"
        var compressed = CompressBytes(original);

        var fs = new MockFileSystem();
        fs.AddFile("/data.gz", compressed);

        var tool = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "-dc", "/data.gz")));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(original, fs.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Gzip_StdoutRoundTrip_ViaStdin()
    {
        var content = "stdin roundtrip\n";
        var original = System.Text.Encoding.UTF8.GetBytes(content);
        var compressed = CompressBytes(original);

        var fs = new MockFileSystem();
        fs.AddFile("/compressed.gz", compressed);
        fs.SetStandardInputBytes(compressed);

        var tool = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "-dc")));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(original, fs.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Gzip_MultipleFiles_CompressesAll()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/a.txt", "file a\n");
        fs.AddFile("/b.txt", "file b\n");

        var tool = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "/a.txt", "/b.txt")));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(fs.FileExists("/a.txt.gz"));
        Assert.True(fs.FileExists("/b.txt.gz"));
        Assert.False(fs.FileExists("/a.txt"));
        Assert.False(fs.FileExists("/b.txt"));
    }

    [Fact]
    public async Task Gzip_FastLevel_CompressesSuccessfully()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/data.txt", "fast compression\n");

        var compress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "-1", "/data.txt")));
        Assert.Equal(0, await compress.ExecuteAsync(fs, CancellationToken.None));

        var decompress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gunzip", "/data.txt.gz")));
        Assert.Equal(0, await decompress.ExecuteAsync(fs, CancellationToken.None));

        Assert.Equal("fast compression\n", fs.ReadFile("/data.txt"));
    }

    [Fact]
    public async Task Gzip_BestLevel_CompressesSuccessfully()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/data.txt", "best compression\n");

        var compress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "-9", "/data.txt")));
        Assert.Equal(0, await compress.ExecuteAsync(fs, CancellationToken.None));

        var decompress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gunzip", "/data.txt.gz")));
        Assert.Equal(0, await decompress.ExecuteAsync(fs, CancellationToken.None));

        Assert.Equal("best compression\n", fs.ReadFile("/data.txt"));
    }

    [Fact]
    public async Task Gzip_FastLongOption_CompressesSuccessfully()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/data.txt", "fast long option\n");

        var compress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "--fast", "/data.txt")));
        Assert.Equal(0, await compress.ExecuteAsync(fs, CancellationToken.None));

        var decompress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gunzip", "/data.txt.gz")));
        Assert.Equal(0, await decompress.ExecuteAsync(fs, CancellationToken.None));

        Assert.Equal("fast long option\n", fs.ReadFile("/data.txt"));
    }

    [Fact]
    public async Task Gzip_BestLongOption_CompressesSuccessfully()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/data.txt", "best long option\n");

        var compress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "--best", "/data.txt")));
        Assert.Equal(0, await compress.ExecuteAsync(fs, CancellationToken.None));

        var decompress = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gunzip", "/data.txt.gz")));
        Assert.Equal(0, await decompress.ExecuteAsync(fs, CancellationToken.None));

        Assert.Equal("best long option\n", fs.ReadFile("/data.txt"));
    }

    [Fact]
    public async Task Gzip_GunzipAlias_SameAsGzipD()
    {
        var fs1 = new MockFileSystem();
        fs1.AddFile("/data.txt", "alias test\n");

        var compress1 = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "/data.txt")));
        await compress1.ExecuteAsync(fs1, CancellationToken.None);

        var fs2 = new MockFileSystem();
        fs2.AddFile("/data.txt", "alias test\n");

        var compress2 = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "/data.txt")));
        await compress2.ExecuteAsync(fs2, CancellationToken.None);

        var gunzip = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gunzip", "/data.txt.gz")));
        Assert.Equal(0, await gunzip.ExecuteAsync(fs1, CancellationToken.None));

        var gzipD = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "-d", "/data.txt.gz")));
        Assert.Equal(0, await gzipD.ExecuteAsync(fs2, CancellationToken.None));

        Assert.Equal("alias test\n", fs1.ReadFile("/data.txt"));
        Assert.Equal("alias test\n", fs2.ReadFile("/data.txt"));
    }

    [Theory]
    [InlineData("gzip", "/missing.txt")]
    [InlineData("gunzip", "/missing/.gz")]
    public async Task Gzip_MissingFile_ReturnsError(string command, string path)
    {
        var fs = new MockFileSystem();

        var tool = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation(command, path)));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Contains("No such file", fs.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Gzip_DecompressWithoutGzExtension_ReturnsError()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/data.txt", "not compressed\n");

        var tool = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "-d", "/data.txt")));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Contains("unknown suffix", fs.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public void Gzip_IgnoresUndecodableAssignedFlagValues()
    {
        byte[] bytes = [.. "--keep="u8, 0xff];
        var assigned = ShellValue.FromBytes(bytes);
        var invocation = new CommandInvocation("gzip", [assigned, ShellValue.FromText("-c")],
            ShellPath.Root, [], null, null, null);

        Assert.True(Gzip.TryParseArguments(invocation, false, out var parsed, out var error));
        Assert.True(error.IsEmpty);
        Assert.True(parsed.KeepOriginal);
        Assert.True(parsed.Stdout);
    }

    [Theory]
    [InlineData("--decompress=ignored")]
    [InlineData("--uncompress=ignored")]
    public void Gzip_LongFlagAssignmentsRetainTheirExistingMeaning(string decompress)
    {
        Assert.True(Gzip.TryParseArguments(BuildInvocation("gzip", decompress, "--keep=ignored",
            "--stdout=ignored", "--fast=ignored", "--best=ignored"), false, out var parsed, out var error));

        Assert.Empty(error.ToArray());
        Assert.True(parsed.Decompress);
        Assert.True(parsed.KeepOriginal);
        Assert.True(parsed.Stdout);
        Assert.Equal(System.IO.Compression.CompressionLevel.Optimal, parsed.CompressionLevel);
    }

    [Fact]
    public async Task Gzip_InvalidOption_ReturnsError()
    {
        var fs = new MockFileSystem();

        var tool = Assert.IsType<Error>(Gzip.TryParse(BuildInvocation("gzip", "-Z")));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Contains("invalid option", fs.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Gzip_InvalidLongOption_ReturnsError()
    {
        var fs = new MockFileSystem();

        var tool = Assert.IsType<Error>(Gzip.TryParse(BuildInvocation("gzip", "--unknown-option")));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Contains("invalid option", fs.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Gzip_NoFilesNoC_ReturnsError()
    {
        var fs = new MockFileSystem();

        var tool = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip")));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.False(string.IsNullOrEmpty(fs.GetOutput(FileDescriptor.StdErr)));
    }

    [Fact]
    public async Task Gzip_ResolvesRelativePathsUsingWorkingDirectory()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/work/data.txt", "relative path\n");

        var currentDirectory = new ShellPath("/work");
        var tool = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", currentDirectory, "data.txt")));
        var exitCode = await tool.ExecuteAsync(fs, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(fs.FileExists("/work/data.txt.gz"));
        Assert.False(fs.FileExists("/work/data.txt"));
    }

    [Fact]
    public async Task Gzip_Returns_Null_For_Other_Commands()
    {
        Assert.Null(Gzip.TryParse(BuildInvocation("cat")));
        Assert.Null(Gzip.TryParse(BuildInvocation("ls")));
    }

    /// <summary> Compresses bytes using GZipStream for test fixture setup. </summary>
    private static byte[] CompressBytes(byte[] input)
    {
        using var output = new MemoryStream();
        using (var gz = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.Write(input);
        }

        return output.ToArray();
    }

    private static CommandInvocation BuildInvocation(string command, params string[] arguments)
    {
        return new CommandInvocation(command, new List<string>(arguments).Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
    }

    private static CommandInvocation BuildInvocation(
        string command,
        ShellPath currentDirectory,
        params string[] arguments)
    {
        return new CommandInvocation(command, new List<string>(arguments).Select(ShellValue.FromText).ToArray(), currentDirectory, [], stdIn: null, stdOut: null, stdErr: null);
    }
}
