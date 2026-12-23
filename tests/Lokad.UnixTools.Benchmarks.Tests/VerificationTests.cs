namespace Lokad.UnixTools.Benchmarks.Tests;

public sealed class VerificationTests
{
    [Fact]
    public void Detects_changed_raw_bytes_even_when_length_and_status_match()
    {
        var reference = Outcome.Capture(0, [0, 0xff, 10], [], false, Effects.None);
        var managed = Outcome.Capture(0, [0, 0xfe, 10], [], false, Effects.None);
        Assert.Contains("stdout", reference.Difference(managed));
    }

    [Fact]
    public void Truncated_capture_is_invalid_even_when_the_prefix_matches()
    {
        Assert.Throws<InvalidDataException>(() => Outcome.Capture(0, "ok"u8, [], true, Effects.None));
    }

    [Fact]
    public void Detects_unexpected_exit_with_empty_streams()
    {
        var reference = Outcome.Capture(1, [], [], false, Effects.None);
        Assert.Contains("status", reference.Difference(reference with { Exit = 0 }));
    }

    [Fact]
    public void Detects_an_unexpected_empty_file_and_a_removed_input()
    {
        var fixture = new Fixtures(Scale.Small).Create(Input.Events);
        var root = Directory.CreateTempSubdirectory();
        try
        {
            fixture.Populate(root.FullName);
            Assert.Equal(Effects.None, Effects.Native(root.FullName, fixture));
            var extra = Path.Combine(root.FullName, "extra");
            File.WriteAllBytes(extra, []);
            var changed = Effects.Native(root.FullName, fixture);
            Assert.NotEqual(Effects.None, changed);
            File.Delete(extra);
            File.Delete(Path.Combine(root.FullName, "events.tsv"));
            var removed = Effects.Native(root.FullName, fixture);
            Assert.NotEqual(Effects.None, removed);
            Assert.NotEqual(changed, removed);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task Reference_process_drains_large_stderr_while_reading_stdout()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await Linux.RunAsync(new Command.Pipeline("head -c 262144 /dev/zero >&2 && printf done"),
            Environment.CurrentDirectory, timeout.Token);
        Assert.Equal(262144, result.Stderr.Length);
        Assert.Equal("done"u8.ToArray(), result.Stdout.ToArray());
        Assert.Equal(0, result.Status);
    }
}
