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

        Assert.Equal(2, exitCode);
        Assert.Contains("unknown suffix", fs.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public void Gzip_RejectsUndecodableAssignedFlagValues()
    {
        byte[] bytes = [.. "--keep="u8, 0xff];
        var invocation = new CommandInvocation("gzip", [ShellValue.FromBytes(bytes), ShellValue.FromText("-c")],
            ShellPath.Root, [], null, null, null);

        Assert.False(Gzip.TryParseArguments(invocation, false, out _, out var error));
        Assert.Equal("gzip: invalid option -- --keep\n"u8.ToArray(), error.ToArray());
    }

    [Theory]
    [InlineData("gzip", "--best=bad")]
    [InlineData("gzip", "--keep=")]
    [InlineData("gzip", "--stdout=ignored")]
    [InlineData("gzip", "--fast=ignored")]
    [InlineData("gzip", "-Z")]
    [InlineData("gzip", "--unknown-option")]
    [InlineData("gunzip", "--decompress=bad")]
    [InlineData("gunzip", "--uncompress=")]
    public async Task Gzip_InvalidFlagsAreRejectedBeforeOpeningInput(string command, string flag)
    {
        var decompress = command == "gunzip";
        var path = decompress ? "/a.gz" : "/a";
        var data = decompress ? CompressBytes("hi"u8.ToArray()) : "hi"u8.ToArray();
        var host = new MockFileSystem();
        host.AddFile(path, data);
        var invocation = BuildInvocation(command, flag, path);

        Assert.False(Gzip.TryParseArguments(invocation, decompress, out _, out var error));
        Assert.False(error.IsEmpty);
        var tool = Assert.IsType<Error>(Gzip.TryParse(invocation));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("invalid option", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(data, host.ReadFileBytes(path));
        Assert.False(host.FileExists(decompress ? "/a" : "/a.gz"));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-19", "--fast", CompressionLevel.Fastest)]
    [InlineData("--fast", "-19", CompressionLevel.Optimal)]
    [InlineData("--best", "-91", CompressionLevel.Fastest)]
    public void Gzip_LastLevelWinsAndDoubleDashPreservesAssignments(string first, string second, CompressionLevel level)
    {
        var invocation = BuildInvocation("gzip", first, second, "--", "--keep=bad");
        Assert.True(Gzip.TryParseArguments(invocation, false, out var parsed, out var error));

        Assert.True(error.IsEmpty);
        Assert.Equal(level, parsed.CompressionLevel);
        Assert.False(parsed.KeepOriginal);
        Assert.Equal("--keep=bad", Assert.Single(parsed.Paths));
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("gzip", "-c", "-")]
    [InlineData("gunzip")]
    [InlineData("gunzip", "-c", "-")]
    public async Task Gzip_ReadsStdinAndWritesStdout(string command, params string[] args)
    {
        var host = new MockFileSystem();
        byte[] content = [65, 0, 0xff, 13, 10];
        host.SetStandardInputBytes(command == "gzip" ? content : CompressBytes(content));
        host.AddFile("/-", "untouched");

        Assert.Equal(0, await RunAsync(host, command, args));
        var output = host.GetOutputBytes(FileDescriptor.StdOut);
        if (command == "gzip")
            AssertMember(output, content);
        else
            Assert.Equal(content, output);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("untouched", host.ReadFile("/-"));
        Assert.False(host.FileExists("/-.gz"));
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
        // The .NET 10 compressor can emit zero bytes for an empty write.
        if (input.Length == 0)
            return Convert.FromHexString("1F8B080000000000000303000000000000000000");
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
