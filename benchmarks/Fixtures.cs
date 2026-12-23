using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Benchmarks;

internal sealed record Scale(string Name, int Rows, int Files)
{
    internal static readonly Scale Pilot = new("pilot", 131_072, 100);
    internal static readonly Scale Small = new("small", 746, 100);
    internal static readonly Scale Medium = new("medium", 191_000, 5_000);
    internal static readonly Scale Large = new("large", 3_057_000, 50_000);
    internal static IReadOnlyList<Scale> Standard { get; } = [Small, Medium, Large];
}

internal sealed record Volume(long Bytes, long ExpandedBytes, int Files, int Rows, int Matches, string Identity);

/// <summary>Immutable input bytes shared by independent host instances and native working directories.</summary>
internal sealed class Fixture
{
    private static readonly DateTimeOffset Stamp = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
    private readonly IReadOnlyDictionary<string, byte[]> _files;
    internal IReadOnlyDictionary<string, Digest?> Entries { get; }
    internal Volume Volume { get; }
    internal IFileTreeSource Source { get; }

    internal Fixture(IReadOnlyDictionary<string, byte[]> files, int rows, int matches, long expandedBytes)
    {
        _files = files;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var tree = new TreeSourceBuilder();
        var entries = new Dictionary<string, Digest?>(StringComparer.Ordinal);
        Entries = entries;
        long bytes = 0;
        foreach (var (name, data) in files.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            tree.AddFile("/" + name, data, Stamp);
            bytes += data.Length;
            hash.AppendData(Encoding.UTF8.GetBytes(name + "\0"));
            var digest = SHA256.HashData(data);
            hash.AppendData(digest);
            entries.Add(name, new Digest(data.Length, Convert.ToHexString(digest)));
            for (var dir = Path.GetDirectoryName(name); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                if (!entries.TryAdd(dir, null)) break;
        }
        Source = tree.BuildSource();
        Volume = new Volume(bytes, expandedBytes, files.Count, rows, matches, Convert.ToHexString(hash.GetHashAndReset()));
    }

    internal void Populate(string root)
    {
        foreach (var (name, data) in _files)
        {
            var path = Path.Combine(root, name);
            if (Path.GetDirectoryName(path) is { } parent)
                Directory.CreateDirectory(parent);
            File.WriteAllBytes(path, data);
            File.SetLastWriteTimeUtc(path, Stamp.UtcDateTime);
        }
    }
}

internal sealed partial class Fixtures(Scale scale)
{
    private readonly Lazy<byte[]> _events = new(() => Events(scale.Rows));

    internal Task<Fixture> CreateAsync(Input input) => input switch
    {
        Input.Join or Input.Columns or Input.Services or Input.SortedServices or Input.Requests =>
            ProjectionAsync(input),
        Input.SourceTree or Input.Wide or Input.Usage => Task.FromResult(Tree(input)),
        Input.Archive or Input.Selection or Input.Reports => Task.FromResult(Reports(input)),
        _ => Task.FromResult(Create(input))
    };

    internal Fixture Create(Input input)
    {
        var events = _events.Value;
        var errors = (scale.Rows + 102) / 103;
        return input switch
        {
            Input.Events => new Fixture(new Dictionary<string, byte[]> { ["events.tsv"] = events },
                scale.Rows, errors, events.Length),
            Input.Compressed => new Fixture(new Dictionary<string, byte[]> { ["events.tsv.gz"] = Compress(events) },
                scale.Rows, errors, events.Length),
            Input.Pending => Data(new() { ["pending.tsv"] = events }, scale.Rows),
            Input.Parts => Parts(events),
            Input.Equal => Data(new() { ["old.tsv"] = events, ["same.tsv"] = events }, scale.Rows * 2),
            Input.LastEdit or Input.SparseEdits => Edited(input, events),
            Input.Keys => Keys(),
            _ => throw new ArgumentOutOfRangeException(nameof(input))
        };
    }

    private static byte[] Compress(byte[] input)
    {
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.SmallestSize, leaveOpen: true))
            gzip.Write(input);
        return bytes.ToArray();
    }

    // Three events per second. Keep intermediate arithmetic wide across the large fixture.
    private static byte[] Events(int rows)
    {
        var result = new byte[checked(96 * rows)];
        var length = 0;
        for (long i = 0; i < rows; i++)
        {
            var t = i / 3;
            var level = i % 103 == 0 ? "ERROR" : i % 17 == 0 ? "WARN" : "INFO";
            if (!Utf8.TryWrite(result.AsSpan(length), CultureInfo.InvariantCulture,
                $"2026-01-{10 + t / 86400:00}T{t / 3600 % 24:00}:{t / 60 % 60:00}:{t % 60:00}.{i % 3 * 333:000}Z\t{level}\tsvc-{(i * 7919 + i / 47) % 37:00}\tworker-{i % 173:000}\t{(i * 179 + 633) % 82903:000000}\trequest-{(i * 859 + 157) % 30007:00000}\tcompleted in {317 * i % 557}ms\n", out var written))
                throw new InvalidOperationException("The generated log exceeded its size estimate.");
            length += written;
        }
        Array.Resize(ref result, length);
        return result;
    }
}
