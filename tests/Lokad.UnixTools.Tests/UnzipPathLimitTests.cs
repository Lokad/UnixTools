using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class UnzipPathLimitTests
{
    [Theory]
    [InlineData(64, 0)]
    [InlineData(65, 1)]
    [InlineData(512, 1)]
    public async Task Extraction_BoundsMemberDepthBeforeCreatingDirectories(int depth, int expectedStatus)
    {
        var name = string.Concat(Enumerable.Repeat("a/", depth));
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive(name));
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "/archive.zip")));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        if (expectedStatus == 0)
        {
            var info = await host.GetPathInfoAsync(new FilePathLookup(new ShellPath("/" + name.TrimEnd('/')), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None);
            Assert.Equal(FilePathKind.Directory, info.Kind);
        }
        else
        {
            Assert.Contains("64-component limit", host.GetOutput(FileDescriptor.StdErr));
            var info = await host.GetPathInfoAsync(new FilePathLookup(new ShellPath("/a"), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None);
            Assert.Equal(FilePathKind.Missing, info.Kind);
        }
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData('x', 4095, 0)]
    [InlineData('x', 4096, 1)]
    [InlineData('\u754c', 4095, 0)]
    [InlineData('\u754c', 4096, 1)]
    public async Task Extraction_BoundsAbsolutePathCharacters(char character, int length, int expectedStatus)
    {
        var name = new string(character, length);
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive(name));
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "/archive.zip")));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        if (expectedStatus == 0)
            Assert.Equal("payload", host.ReadFile("/" + name));
        else
        {
            Assert.Contains("4096-character", host.GetOutput(FileDescriptor.StdErr));
            Assert.False(host.FileExists("/" + name));
        }
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true, 4091, 0)]
    [InlineData(true, 4092, 1)]
    [InlineData(false, 4091, 0)]
    [InlineData(false, 4092, 1)]
    public async Task DestinationPrefix_CountsTowardPathLength(bool explicitDestination, int nameLength, int expectedStatus)
    {
        var name = new string('x', nameLength);
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive(name));
        var invocation = new CommandInvocation("unzip",
            ((string[])(explicitDestination ? ["-d", "/out", "/archive.zip"] : ["/archive.zip"])).Select(ShellValue.FromText).ToArray(),
            currentDirectory: new ShellPath("/out"), [new EnvironmentVariable("PWD", ShellValue.FromText("/out"))], stdIn: null, stdOut: null, stdErr: null);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(invocation));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        if (expectedStatus == 0)
            Assert.Equal("payload", host.ReadFile("/out/" + name));
        else
        {
            Assert.Contains("path exceeds", host.GetOutput(FileDescriptor.StdErr));
            Assert.False(host.FileExists("/out/" + name));
        }
    }

    [Theory]
    [InlineData(true, 62, 0)]
    [InlineData(true, 63, 1)]
    [InlineData(false, 63, 0)]
    [InlineData(false, 64, 1)]
    public async Task RelativeDestinationAndWorkingDirectory_CountTowardDepth(bool explicitDestination, int memberDepth, int expectedStatus)
    {
        var name = string.Concat(Enumerable.Repeat("a/", memberDepth));
        var host = new MockFileSystem();
        host.AddDirectory("/work");
        host.AddFile("/archive.zip", CreateArchive(name));
        var invocation = new CommandInvocation("unzip",
            ((string[])(explicitDestination ? ["-d", "out", "/archive.zip"] : ["/archive.zip"])).Select(ShellValue.FromText).ToArray(),
            currentDirectory: new ShellPath("/work"), [new EnvironmentVariable("PWD", ShellValue.FromText("/work"))], stdIn: null, stdOut: null, stdErr: null);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(invocation));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        var info = await host.GetPathInfoAsync(new FilePathLookup(new ShellPath(explicitDestination ? "/work/out/a" : "/work/a"), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None);
        Assert.Equal(expectedStatus == 0 ? FilePathKind.Directory : FilePathKind.Missing, info.Kind);
        if (expectedStatus != 0)
            Assert.Contains("path exceeds", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(4096, 1)]
    [InlineData(1, 65)]
    public async Task ExcessiveDestination_IsRejectedDuringParsing(int componentLength, int depth)
    {
        var directory = string.Join('/', Enumerable.Repeat(new string('x', componentLength), depth));
        var errorDescriptor = new FileDescriptor(9);
        var invocation = new CommandInvocation("unzip", [ShellValue.FromText("-d"), ShellValue.FromText(directory), ShellValue.FromText("/archive.zip")], currentDirectory: ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, errorDescriptor);
        var command = Assert.IsType<Error>(Unzip.TryParse(invocation));
        var host = new MockFileSystem();

        Assert.Equal(2, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("destination path exceeds", host.GetOutput(errorDescriptor));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-p")]
    [InlineData("-qqt")]
    [InlineData("-l")]
    public async Task Inspection_DoesNotIncludeWorkingDirectoryInMemberLimits(string mode)
    {
        var host = new MockFileSystem();
        var name = new string('x', 4095);
        host.AddFile("/archive.zip", CreateArchive(name));
        var invocation = new CommandInvocation("unzip", [ShellValue.FromText(mode), ShellValue.FromText("/archive.zip")],
            currentDirectory: new ShellPath("/work"), [new EnvironmentVariable("PWD", ShellValue.FromText("/work"))], stdIn: null, stdOut: null, stdErr: null);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(invocation));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        if (mode == "-l")
            Assert.Contains("   " + name + "\n", host.GetOutput(FileDescriptor.StdOut));
        else
            Assert.Equal(mode == "-p" ? "payload" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(FilePathKind.Missing, (await host.GetPathInfoAsync(new FilePathLookup(new ShellPath("/work"), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None)).Kind);
    }

    [Theory]
    [InlineData(4097, 1)]
    [InlineData(1, 65)]
    public async Task ExcessiveWorkingDirectory_IsRejectedBeforeCreatingDirectories(int componentLength, int depth)
    {
        var directory = "/" + string.Join('/', Enumerable.Repeat(new string('x', componentLength), depth));
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());
        var invocation = new CommandInvocation("unzip", [ShellValue.FromText("/archive.zip")],
            currentDirectory: new ShellPath(directory), [new EnvironmentVariable("PWD", ShellValue.FromText(directory))], stdIn: null, stdOut: null, stdErr: null);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(invocation));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("destination path exceeds", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(FilePathKind.Missing, (await host.GetPathInfoAsync(new FilePathLookup(new ShellPath(directory), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None)).Kind);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-p")]
    [InlineData("-qqt")]
    public async Task SelectedMembers_AreBoundedInPipeAndTestModes(string mode)
    {
        var name = string.Concat(Enumerable.Repeat("a/", 65)) + "file";
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive(name));
        var errorDescriptor = new FileDescriptor(9);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(new CommandInvocation(
            "unzip", [ShellValue.FromText(mode), ShellValue.FromText("/archive.zip")], currentDirectory: ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, errorDescriptor)));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("member path exceeds", host.GetOutput(errorDescriptor));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task UnselectedDeepMember_DoesNotPreventExtraction()
    {
        var deepName = string.Concat(Enumerable.Repeat("a/", 512)) + "file";
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive(deepName, "good.txt"));
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation(
            "unzip", "/archive.zip", "good.txt")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("payload", host.ReadFile("/good.txt"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Listing_DoesNotConstructMemberPaths()
    {
        var deepName = string.Concat(Enumerable.Repeat("a/", 512));
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive(deepName));
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-l", "/archive.zip")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("   " + deepName + "\n", host.GetOutput(FileDescriptor.StdOut));
    }

    private static byte[] CreateArchive(params string[] names)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        {
            foreach (var name in names)
            {
                var entry = archive.CreateEntry(name);
                if (!name.EndsWith('/'))
                {
                    using var output = entry.Open();
                    output.Write("payload"u8);
                }
            }
        }
        return bytes.ToArray();
    }
}
