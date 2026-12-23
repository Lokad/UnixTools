using Lokad.UnixTools;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tests;
using Lokad.UnixTools.Benchmarks;

if (args.Length != 0)
{
    Environment.ExitCode = await Driver.RunAsync(args);
    return;
}

// Run separately from the test runner so process-wide allocation counts include
// continuations on any thread and exclude other tests. Prepare the host before
// each sample. Discard one warmup, then report the median of five invocations.
foreach (var selection in new[] { "-c8388608", "-f8388609" })
{
    var content = new byte[8 * 1024 * 1024 + 1];
    content.AsSpan().Fill(selection[1] == 'c' ? (byte)'x' : (byte)'\t');
    content[^1] = (byte)'\n';
    await MeasureAsync("cut", [selection, "/input"], () =>
    {
        var host = new MockFileSystem();
        host.AddFile("/input", content);
        return host;
    });
}

foreach (var options in new[] { "-n 2147483647", "-n 1", "-c 1" })
{
    await MeasureAsync("tail", options.Split(' '), () =>
    {
        var host = new TestOperationVisitor([]);
        var newline = "\n"u8.ToArray();
        for (var index = 0; index < 10_000; index++)
            host.EnqueueByteReadResult(newline, ByteReadResult.Success(1, reachedEoF: index == 9_999));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        return host;
    });
}

static async Task MeasureAsync(string command, string[] arguments, Func<IShellHost> prepare)
{
    var samples = new long[5];
    for (var i = -1; i < samples.Length; i++)
    {
        var host = prepare();
        var invocation = new CommandInvocation(command, Array.ConvertAll(arguments, ShellValue.FromText),
            ShellPath.Root, [], null, null, null);
        var tool = UnixToolRegistry.All.Factories[command](invocation);
        var before = GC.GetTotalAllocatedBytes(precise: true);
        var status = await tool.ExecuteAsync(host, CancellationToken.None);
        var bytes = GC.GetTotalAllocatedBytes(precise: true) - before;
        if (status != 0)
            throw new InvalidOperationException($"{command} exited with status {status}");
        if (i >= 0)
            samples[i] = bytes;
    }
    Array.Sort(samples);
    Console.WriteLine($"{command} {string.Join(' ', arguments)} allocated {samples[samples.Length / 2]:N0} bytes");
}
