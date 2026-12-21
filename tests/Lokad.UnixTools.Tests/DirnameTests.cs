using System.Threading;
using System.Threading.Tasks;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class DirnameTests
{
    [Fact]
    public async Task Dirname_HandlesRelativeAbsoluteAndTrailingSeparators()
    {
        var fileSystem = new MockFileSystem();
        var tool = Assert.IsType<Dirname>(Dirname.TryParse(
            BuildInvocation("dirname", "alpha", "a/b", "/a/b/", "/", "///")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(".\na\n/a\n/\n/\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Dirname_RequiresAPath()
    {
        var fileSystem = new MockFileSystem();
        var tool = Assert.IsType<Error>(Dirname.TryParse(BuildInvocation("dirname")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("dirname: missing operand\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }
}
