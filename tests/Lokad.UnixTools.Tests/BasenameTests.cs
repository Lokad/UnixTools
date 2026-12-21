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

    [Theory]
    [InlineData("basename")]
    [InlineData("dirname")]
    public async Task PathsAndSuffixesStayByteValued(string command)
    {
        ShellValue[] args = command == "basename"
            ? [ShellValue.FromText("-zs"), ShellValue.FromBytes(new byte[] { 0xfe }),
                ShellValue.FromBytes(new byte[] { (byte)'x', (byte)'/', 0xff, 0xfe })]
            : [ShellValue.FromText("-z"), ShellValue.FromBytes(new byte[] { 0xff, (byte)'/', (byte)'x' })];
        var invocation = new CommandInvocation(command, args, ShellPath.Root, [], null, null, null);
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(Basename.TryParse(invocation) ?? Dirname.TryParse(invocation));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 0xff, 0 }, host.GetOutputBytes(FileDescriptor.StdOut));
    }
}
