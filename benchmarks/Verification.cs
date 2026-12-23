using System.Security.Cryptography;
using System.Text;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Benchmarks;

internal sealed record Digest(long Length, string Sha256)
{
    internal static Digest Of(ReadOnlySpan<byte> bytes) => new(bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
}

internal sealed record OutputCheck(Outcome Result, long EncodedBytes);

internal sealed record Outcome(int Exit, Digest Stdout, Digest Stderr, Digest Effects)
{
    internal static OutputCheck Verify(Output kind, int status, ReadOnlyMemory<byte> stdout,
        ReadOnlyMemory<byte> stderr, bool truncated, Digest effects, long tarBytes)
    {
        var result = Capture(status, stdout.Span, stderr.Span, truncated, effects);
        if (kind == Output.Gzip)
            return new(result with { Stdout = ArchiveContent.Gzip(stdout) }, stdout.Length);
        return new(result, tarBytes);
    }

    internal static Outcome Capture(int status, ReadOnlySpan<byte> stdout, ReadOnlySpan<byte> stderr,
        bool truncated, Digest effects)
    {
        if (truncated)
            throw new InvalidDataException("Host discarded captured output.");
        if (!stderr.IsEmpty)
            throw new InvalidDataException($"Exit {status}, stderr {Digest.Of(stderr)}: " +
                Encoding.UTF8.GetString(stderr[..Math.Min(256, stderr.Length)]));
        return new(status, Digest.Of(stdout), Digest.Of(stderr), effects);
    }

    internal string? Difference(Outcome actual)
    {
        if (actual.Exit != Exit) return $"expected status {Exit}, got {actual.Exit}";
        if (actual.Stdout != Stdout) return $"expected stdout {Stdout}, got {actual.Stdout}";
        if (actual.Stderr != Stderr) return $"expected stderr {Stderr}, got {actual.Stderr}";
        if (actual.Effects != Effects) return $"expected filesystem changes {Effects}, got {actual.Effects}";
        return null;
    }
}

/// <summary>Compare the final tree to the input. All catalog inputs are regular files in implicit directories.</summary>
internal static class Effects
{
    internal static Digest None { get; } = Digest.Of([]);

    internal static Digest Native(string root, Fixture fixture)
    {
        var changes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var remaining = new HashSet<string>(fixture.Entries.Keys, StringComparer.Ordinal);
        long written = 0;
        foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path);
            remaining.Remove(relative);
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Unexpected link {relative}");
            Digest? content = null;
            if ((attributes & FileAttributes.Directory) == 0)
            {
                using var stream = File.OpenRead(path);
                content = relative == "bundle.tar" ? ArchiveContent.Tar(stream) :
                    new Digest(stream.Length, Convert.ToHexString(SHA256.HashData(stream)));
            }
            if (fixture.Entries.TryGetValue(relative, out var initial) && initial == content)
                continue;
            changes.Add(relative, content?.Sha256 ?? "directory");
            written += content?.Length ?? 0;
        }
        foreach (var missing in remaining)
            changes.Add(missing, "removed");
        return Summarize(changes, written);
    }

    internal static async Task<(Digest Digest, long TarBytes)> ManagedAsync(BasicShellHost host, Fixture fixture)
    {
        var diff = host.FileTree.GetDiff();
        if (diff.Changes.Count == 0) return (None, 0);
        long tarBytes = 0;

        var changes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        long written = 0;
        foreach (var change in diff.Changes)
        {
            var name = change.Path.Path[1..];
            switch (change.Kind)
            {
                case TreeChangeKind.DirectoryCreated:
                case TreeChangeKind.DirectoryReplaced:
                    changes.Add(name, "directory");
                    break;
                case TreeChangeKind.DirectoryDeleted:
                case TreeChangeKind.FileDeleted:
                    changes.Add(name, "removed");
                    break;
                case TreeChangeKind.FileCreated:
                case TreeChangeKind.FileModified:
                    var source = change.ContentSource;
                    Digest digest;
                    if (name == "bundle.tar")
                    {
                        ReadOnlyMemory<byte> archive = source.HasInlineContent ? source.InlineContent :
                            await EndToEndHarness.ReadFileBytesAsync(host, change.Path.Path);
                        tarBytes = archive.Length;
                        digest = ArchiveContent.Tar(archive);
                    }
                    else if (source.HasInlineContent)
                        digest = Digest.Of(source.InlineContent.Span);
                    else if (source.Kind == DiffContentSourceKind.InitialPath &&
                        fixture.Entries.TryGetValue(source.InitialPath[1..], out var original) && original != null)
                        digest = original;
                    else
                        digest = Digest.Of(await EndToEndHarness.ReadFileBytesAsync(host, change.Path.Path));
                    changes.Add(name, digest.Sha256);
                    written += digest.Length;
                    break;
                default:
                    throw new InvalidDataException($"Unrecognized change to {name}");
            }
        }
        return (Summarize(changes, written), tarBytes);
    }

    private static Digest Summarize(SortedDictionary<string, string> changes, long written)
    {
        if (changes.Count == 0) return None;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (name, action) in changes)
            hash.AppendData(Encoding.UTF8.GetBytes($"{name}\0{action}\0"));
        return new(written, Convert.ToHexString(hash.GetHashAndReset()));
    }
}
