using System.Security.Cryptography;

namespace Lokad.UnixTools.Benchmarks.Tests;

public sealed class FixtureTests
{
    [Fact]
    public void Pilot_matches_the_original_generator_byte_for_byte()
    {
        var fixture = new Fixtures(Scale.Pilot).Create(Input.Events);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            fixture.Populate(directory.FullName);
            var events = File.ReadAllBytes(Path.Combine(directory.FullName, "events.tsv"));
            Assert.Equal(11_509_724, events.Length);
            Assert.Equal("9E06D7EC57AC0669403B45B242C6C9307CFD637FDB0660574CC41139C37A2E31",
                Convert.ToHexString(SHA256.HashData(events)));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void Density_presets_count_overlapping_severities_once()
    {
        var fixtures = new Fixtures(Scale.Small with { ErrorInterval = 5 });
        var log = fixtures.Create(Input.Events);
        var literal = fixtures.Describe(Catalog.Jobs.Single(job => job.Id == "error-count"), log);
        var regex = fixtures.Describe(Catalog.Jobs.Single(job => job.Id == "regexp"), log);
        Assert.Equal(150, literal.Matches);
        Assert.Equal(185, regex.Matches);
    }

    [Fact]
    public void Independent_resets_restore_the_original_files_and_timestamp()
    {
        var fixture = new Fixtures(Scale.Small).Create(Input.Events);
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var a = root.CreateSubdirectory("a").FullName;
            var b = root.CreateSubdirectory("b").FullName;
            fixture.Populate(a);
            var initial = Path.Combine(a, "events.tsv");
            var stamp = File.GetLastWriteTimeUtc(initial);
            var bytes = File.ReadAllBytes(initial);
            File.WriteAllText(initial, "changed");
            File.WriteAllText(Path.Combine(a, "extra"), "unexpected");
            fixture.Populate(b);
            var restored = Assert.Single(Directory.GetFiles(b));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(restored));
            Assert.Equal(bytes, File.ReadAllBytes(restored));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task Each_job_has_one_stable_id_and_a_reproducible_input()
    {
        Assert.Equal(40, Catalog.Jobs.Select(job => job.Id).Distinct().Count());
        Assert.Equal(40, Catalog.Jobs.Count);
        Assert.Equal(13, Catalog.Jobs.Count(Catalog.IsPilot));
        foreach (var input in Enum.GetValues<Input>())
        {
            Assert.Contains(Catalog.Jobs, job => job.Input == input);
            if (OperatingSystem.IsLinux())
            {
                var first = await new Fixtures(Scale.Small).CreateAsync(input);
                var second = await new Fixtures(Scale.Small).CreateAsync(input);
                Assert.Equal(first.Volume, second.Volume);
            }
        }
    }
}
