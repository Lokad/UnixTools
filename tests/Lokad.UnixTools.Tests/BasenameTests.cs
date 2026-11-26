using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class BasenameTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("///", "/")]
    [InlineData("file", "file")]
    [InlineData("a/b///", "b")]
    [InlineData("dir/.", ".")]
    [InlineData("dir/sub/..//", "..")]
    [InlineData("dir/é", "é")]
    [InlineData("dir/.hidden", ".hidden")]
    public void Basename_PreservesLexicalComponents(string path, string expected)
    {
        Assert.Equal(ShellValue.FromText(expected), ShellPathText.GetBaseName(ShellValue.FromText(path)));
    }

    [Fact]
    public void Basename_DoesNotDecodeRawBytes()
    {
        var path = ShellValue.FromBytes(new byte[] { (byte)'/', (byte)'x', (byte)'/', 0xff, (byte)'/' });

        Assert.Equal(new byte[] { 0xff }, ShellPathText.GetBaseName(path).Bytes.ToArray());
    }

    [Fact]
    public async Task Basename_RemovesSuffixWhenProvided()
    {
        var fileSystem = new MockFileSystem();

        var invocation = new CommandInvocation("basename",
            [ShellValue.FromText("/foo/bar.baz.csv"), ShellValue.FromText(".csv")],
            currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Basename>(Basename.TryParse(invocation));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("bar.baz\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

}
