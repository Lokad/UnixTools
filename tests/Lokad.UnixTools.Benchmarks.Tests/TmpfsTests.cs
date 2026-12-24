using Lokad.ContentAddr;

namespace Lokad.UnixTools.Benchmarks.Tests;

public sealed class TmpfsTests
{
    [Theory]
    [InlineData("archive")]
    [InlineData("extract-selected")]
    [InlineData("split")]
    public async Task Control_matches_Linux_and_CAS(string id)
    {
        if (!OperatingSystem.IsLinux()) return;
        var job = Catalog.Jobs.Single(j => j.Id == id);
        Assert.True(Catalog.WritesFileContents(job));
        var fixture = await new Fixtures(Scale.Small).CreateAsync(job.Input);
        using var cas = new Execution(job, fixture, OutputStorage.Cas);
        using var control = new Execution(job, fixture, OutputStorage.Tmpfs);
        var expected = await control.VerifyAsync();
        Assert.Equal(expected, (await cas.ManagedAsync()).Result);
    }

    [Fact]
    public async Task Control_owns_independent_files_until_verification_finishes()
    {
        if (!OperatingSystem.IsLinux()) return;
        var token = CancellationToken.None;
        string path;
        using (var files = new TmpfsOutputs())
        {
            var output = files.Open();
            var bytes = new byte[] { 0, 255, 10 };
            Assert.True((await output.WriteAsync(bytes, token)).CanAcceptMore);
            Array.Clear(bytes);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await output.CloseAsync(new CancellationToken(true)));
            Assert.True((await output.WriteAsync(bytes, token)).CanAcceptMore);
            Assert.True(await output.CloseAsync(token));
            Assert.False(await output.CloseAsync(token));
            Assert.False((await output.WriteAsync(bytes, token)).CanAcceptMore);
            var first = Assert.IsAssignableFrom<IReadBlobRef>((await output.GetFinalValue(token)).Blob);

            var empty = files.Open();
            Assert.True(await empty.CloseAsync(token));
            var second = Assert.IsAssignableFrom<IReadBlobRef>((await empty.GetFinalValue(token)).Blob);
            using var stream = Assert.IsType<FileStream>(await first.OpenAsync(token));
            path = stream.Name;
            Assert.StartsWith("/dev/shm/", path);
            Assert.Equal(new byte[] { 0, 255, 10, 0, 0, 0 }, await File.ReadAllBytesAsync(path, token));
            using var other = await second.OpenAsync(token);
            Assert.Equal(0, other.Length);
        }
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Control_rejects_jobs_without_file_writes_and_unknown_modes()
    {
        Assert.Equal(2, await Driver.RunAsync(["verify", "--storage", "tmpfs", "--case", "copy"]));
        Assert.Equal(2, await Driver.RunAsync(["verify", "--storage", "other", "--case", "split"]));
    }
}
