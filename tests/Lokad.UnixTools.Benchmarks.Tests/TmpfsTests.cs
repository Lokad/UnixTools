using Lokad.ContentAddr;

namespace Lokad.UnixTools.Benchmarks.Tests;

public sealed class TmpfsTests
{
    private sealed class LinuxTheoryAttribute : TheoryAttribute
    {
        public LinuxTheoryAttribute()
        {
            if (!OperatingSystem.IsLinux()) Skip = "Requires Linux tools and /dev/shm.";
        }
    }

    private sealed class LinuxFactAttribute : FactAttribute
    {
        public LinuxFactAttribute()
        {
            if (!OperatingSystem.IsLinux()) Skip = "Requires Linux /dev/shm.";
        }
    }

    [LinuxTheory]
    [InlineData("archive")]
    [InlineData("extract-selected")]
    [InlineData("split")]
    public async Task Control_matches_Linux_and_CAS(string id)
    {
        var job = Catalog.Jobs.Single(j => j.Id == id);
        Assert.True(Catalog.WritesFileContents(job));
        var fixture = await new Fixtures(Scale.Small).CreateAsync(job.Input);
        using var cas = new Execution(job, fixture, OutputStorage.Cas);
        using var control = new Execution(job, fixture, OutputStorage.Tmpfs);
        var expected = await control.VerifyAsync();
        Assert.Equal(expected, (await cas.ManagedAsync()).Result);
    }

    [LinuxFact]
    public async Task Control_counts_only_successfully_closed_files()
    {
        using var files = new TmpfsOutputs();
        var token = CancellationToken.None;
        var empty = files.Open();
        Assert.True((await empty.WriteAsync(ReadOnlyMemory<byte>.Empty, token)).CanAcceptMore);
        Assert.Equal(0, files.ClosedFileCount);

        var output = files.Open();
        Assert.True((await output.WriteAsync(new byte[] { 1 }, token)).CanAcceptMore);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await output.CloseAsync(new CancellationToken(true)));
        Assert.Equal(0, files.ClosedFileCount);
        Assert.True(await empty.CloseAsync(token));
        Assert.False(await empty.CloseAsync(token));
        Assert.Equal(1, files.ClosedFileCount);
        Assert.True(await output.CloseAsync(token));
        Assert.Equal(2, files.ClosedFileCount);
    }

    [LinuxFact]
    public async Task Control_owns_independent_files_until_verification_finishes()
    {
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
    public void Control_selects_only_file_writers()
    {
        Assert.Empty(Driver.SelectJobs(OutputStorage.Tmpfs, "small", "copy"));
        Assert.Single(Driver.SelectJobs(OutputStorage.Cas, "small", "copy"));
        Assert.Equal(["archive", "extract-selected", "split"],
            Driver.SelectJobs(OutputStorage.Tmpfs, "small", null).Select(job => job.Id).Order());
    }

    [Fact]
    public void Storage_mode_is_explicit()
    {
        Assert.Equal(OutputStorage.Cas, Driver.ParseStorage("cas"));
        Assert.Equal(OutputStorage.Tmpfs, Driver.ParseStorage("tmpfs"));
        Assert.Null(Driver.ParseStorage("other"));
    }
}
