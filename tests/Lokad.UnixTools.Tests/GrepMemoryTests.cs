using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests;

public sealed class GrepMemoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GrepAdmitsAndReleasesOnlyMatchOutput(bool sufficientMemory)
    {
        const int InputBytes = 32 * 1024;
        const int AcceptedBudgetBytes = 256 * 1024;
        const int RefusedBudgetBytes = 80 * 1024;
        const int InvocationCount = 3;
        var governor = new MemoryGovernor(sufficientMemory ? AcceptedBudgetBytes : RefusedBudgetBytes);
        await using var host = new BasicShellHost(TreeSource.Source(TreeSource.File("input", new string('x', InputBytes - 1) + "\n")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor);
        await host.FileTree.ListDirectoryAsync("/", CancellationToken.None);
        var baseline = governor.ReservedBytes;

        for (var index = 0; index < InvocationCount; index++)
        {
            var result = await host.RunAsync("grep -Fo x /input >/dev/null", CancellationToken.None);
            Assert.Equal(sufficientMemory ? 0 : 2, result.ExitCode);
            Assert.Equal(baseline, governor.ReservedBytes);
        }
    }

    [Theory]
    [InlineData("-q", 2)]
    [InlineData("-P -q", 2)]
    [InlineData("-P -o", 2)]
    public async Task GrepHandlesMalformedInputUnderMemoryPressure(string options, int limitedMalformedStatus)
    {
        const int InputBytes = 8 * 1024;
        const long AllowanceBytes = 2 * 1024 * 1024;
        const long AvailableBytes = 8 * 1024;
        var governor = new MemoryGovernor(AllowanceBytes);
        // The host reserves memory on the first read, after pattern compilation.
        // Leave too little room for grep to retain its input window.
        foreach (var (value, limited, expectedStatus) in new[]
            { ((byte)'x', true, 2), ((byte)0xff, true, limitedMalformedStatus), ((byte)0xff, false, 1) })
        {
            var input = new byte[InputBytes + 1];
            input.AsSpan().Fill(value);
            input[^1] = (byte)'\n';
            var host = new MockFileSystem { MemoryBudget = governor };
            host.SetStandardInputBytes(input);
            using var pressure = governor.Reserve(0);
            host.BeforeRead = () =>
            {
                if (limited && host.ReadCallCount == 1)
                    pressure.Resize(AllowanceBytes - governor.ReservedBytes - AvailableBytes);
            };
            var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation("grep",
                options.Split(' ').Append("z").Select(ShellValue.FromText).ToArray(),
                ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.DevNull, FileDescriptor.StdErr)));

            Assert.Equal(expectedStatus, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.True(host.ReadCallCount > 0);
            Assert.Equal(pressure.Bytes, governor.ReservedBytes);
            if (expectedStatus == 2)
                Assert.Contains("memory budget", host.GetOutput(FileDescriptor.StdErr));
            else
                Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }
}
