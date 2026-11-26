using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests.EndToEnd;

internal static class EvaluationTestHelper
{
    public static async Task<FileDescriptor> ReadTerminalTestDescriptorAsync(global::Lokad.Bash.Evaluation.Evaluation evaluation)
    {
        var operation = Assert.IsType<TerminalStatusesOperation>(await evaluation.GetNextStep(CancellationToken.None));
        var descriptor = Assert.Single(operation.Descriptors);
        operation.SetResult([false]);
        Assert.Null(await evaluation.GetNextStep(CancellationToken.None));
        return new FileDescriptor(descriptor.Id);
    }

    public static Task<EndToEndHarness.ExecutionResult> RunAsync(
        string script,
        string? standardInput = "value\n",
        IFileTreeSource? tree = null)
    {
        var actualTree = tree ?? BuildDefaultTree();
        var inputBytes = standardInput is null
            ? ReadOnlyMemory<byte>.Empty
            : Encoding.UTF8.GetBytes(standardInput);
        return EndToEndHarness.RunScriptAsync(script, actualTree, inputBytes);
    }

    public static IFileTreeSource BuildDefaultTree()
    {
        return EndToEndHarness.BuildTree(
            ["/target", "/dir", "/src", "/dest", "/docs"],
            [
                ("/file", "content\n"),
                ("/input", "input\n"),
                ("/old.txt", "old\n"),
                ("/source.txt", "source\n"),
                ("/dir/file.txt", "dir\n")
            ]);
    }
}
