namespace Lokad.UnixTools.Benchmarks.Tests;

public sealed class VerificationTests
{
    [Theory]
    [InlineData("-o", "", "x\ty\trow\n141 141 0\n")]
    [InlineData("+o", "", "x\ty\trow\n0 141 0\n")]
    [InlineData("-o", " | cut -f3", "row\n141 141 141 0\n")]
    [InlineData("+o", " | cut -f3", "row\n0 141 141 0\n")]
    public async Task Linux_pipelines_start_with_default_sigpipe(string option, string filter, string expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var root = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "input"), string.Concat(Enumerable.Repeat("x\ty\trow\n", 500_000)));
            var script = $"set {option} pipefail; grep -F x input{filter} | head -n1; "
                + "echo \"$?\" \"${PIPESTATUS[*]}\"";
            var result = await Linux.RunAsync(new Command.Pipeline(script), root.FullName, timeout.Token);
            Assert.Equal(0, result.Status);
            Assert.True(result.Stderr.IsEmpty);
            Assert.Equal(expected, System.Text.Encoding.UTF8.GetString(result.Stdout.Span));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void Detects_changed_raw_bytes_even_when_length_and_status_match()
    {
        var reference = Outcome.Verify(Output.Text, 0, new byte[] { 0, 0xff, 10 }, default, false, Effects.None, 0).Result;
        var managed = Outcome.Verify(Output.Text, 0, new byte[] { 0, 0xfe, 10 }, default, false, Effects.None, 0).Result;
        Assert.Contains("stdout", reference.Difference(managed));
    }

    [Fact]
    public void Truncated_capture_is_invalid_even_when_the_prefix_matches()
    {
        Assert.Throws<InvalidDataException>(() => Outcome.Verify(Output.Text, 0, "ok"u8.ToArray(), default, true, Effects.None, 0));
    }

    [Fact]
    public void Detects_unexpected_exit_with_empty_streams()
    {
        var reference = new Outcome(1, Digest.Empty, Digest.Empty, Effects.None);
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
