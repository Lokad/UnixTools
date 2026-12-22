using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class DiffFormattingTests
{
    private const string Unified = "--- a\n+++ b\n@@ -1,3 +1,3 @@\n";
    private const string Context = "*** a\n--- b\n***************\n*** 1,3 ****\n";

    [Theory]
    [InlineData("-U1", Unified + " \n-\n+new\n  \n")]
    [InlineData("-U1 --suppress-blank-empty", Unified + "\n-\n+new\n  \n")]
    [InlineData("--suppress-blank-empty -U1 --suppress-blank-empty", Unified + "\n-\n+new\n  \n")]
    [InlineData("-Tu --suppress-blank-empty", Unified + "\n-\n+\tnew\n\t \n")]
    [InlineData("-c --suppress-blank-empty", Context + "\n!\n   \n--- 1,3 ----\n\n! new\n   \n")]
    [InlineData("-cT --suppress-blank-empty", Context + "\n!\n \t \n--- 1,3 ----\n\n!\tnew\n \t \n")]
    [InlineData("--suppress-blank-empty", "2c2\n<\n---\n> new\n")]
    [InlineData("-T --suppress-blank-empty", "2c2\n<\n---\n>\tnew\n")]
    public async Task SuppressBlankEmptyKeepsChangeMarkersAndNonemptyWhitespace(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "\n\n \n");
        host.AddFile("/b", "\nnew\n \n");
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff",
            [.. flags.Split(' '), "-La", "-Lb", "a", "b"])));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
