using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class TeeTestsEndToEnd
{
    [Theory]
    [InlineData("tee --unknown", "tee")]
    public async Task InvalidOperands_ReturnCommandDiagnostics(string script, string command)
    {
        var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.NotEqual(0, result.ExitCode);
        Assert.StartsWith(command + ":", result.StdErr);
    }

    [Fact]
    public async Task Tee_CopiesBinaryInputWithoutWaitingForNewlines()
    {
        var input = new byte[] { 0, 1, 2, (byte)'x', (byte)'\n', 0xFF, 0x80 };
        var result = await EndToEndHarness.RunScriptAsync(
            "tee /copy > /mirror",
            EndToEndHarness.BuildTree([]),
            input);

        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(input, await ReadBytesAsync(result.Host, "/copy"));
        Assert.Equal(input, await ReadBytesAsync(result.Host, "/mirror"));

        static async Task<byte[]> ReadBytesAsync(BasicShellHost host, string path)
        {
            var descriptor = await host.FileTree.OpenFileAsync(path, FileOpenMode.Read, CancellationToken.None)
                .ConfigureAwait(false);
            Assert.NotNull(descriptor);

            var output = ByteMemoryBuilder.CreateUnaccounted(256);
            var buffer = new byte[3];
            while (true)
            {
                var read = await descriptor.ReadBytes(buffer, CancellationToken.None).ConfigureAwait(false);
                output.Append(buffer.AsSpan(0, read.BytesRead));
                if (read.ReachedEoF)
                    break;
            }

            await descriptor.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            return output.ToMemory().ToArray();
        }
    }

    [Fact]
    public async Task Tee_AppendsAndStreamsThroughAPipeline()
    {
        var content = new string('x', 400_000) + "\n";
        var tree = EndToEndHarness.BuildTree([("/source", content)]);

        var result = await EndToEndHarness.RunScriptAsync(
            "cat /source | tee /copy > /mirror",
            tree);

        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(content, await EndToEndHarness.ReadFileAsync(result.Host, "/copy"));
        Assert.Equal(content, await EndToEndHarness.ReadFileAsync(result.Host, "/mirror"));

        var appended = await EndToEndHarness.RunScriptAsync(
            "echo tail | tee -a /copy > /dev/null; tail -n 1 /copy",
            result.Host);
        Assert.Equal("tail\n", appended.StdOut);
        Assert.Equal(0, appended.ExitCode);
    }

    [Fact]
    public async Task Tee_AppendsOncePerRepeatedDestinationOperand()
    {
        var result = await EndToEndHarness.RunScriptAsync(
            "echo copy | tee -a /output ./output > /dev/null; cat /output",
            EndToEndHarness.BuildTree([("/output", "start\n")]));

        Assert.Equal("start\ncopy\ncopy\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
    }
}
