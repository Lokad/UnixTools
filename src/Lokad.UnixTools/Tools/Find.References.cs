using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Find
{
    private static readonly OperationError UnknownIdentity = new("File identity unavailable for -samefile\n");

    private sealed class SearchFacts(DateTimeOffset startTime)
    {
        public DateTimeOffset StartTime { get; } = startTime;
        public Dictionary<TimestampTerm, DateTimeOffset> Timestamps { get; } = [];
        public Dictionary<FilePathLookup, FileMetadata> References { get; } = [];
    }

    // Reference operands are statted before traversal, even for predicates
    // hidden behind a short circuit. Their values remain fixed across -exec.
    private async Task<bool> ReadReferencesAsync(IShellHost host, SearchFacts facts,
        ShellOutputBuffer output, ShellDiagnosticWriter diagnostics, CancellationToken token)
    {
        if (_references.Count == 0)
            return true;
        foreach (var batch in _references.DistinctBy(reference => reference.Path.Lookup).Chunk(128))
        {
            var results = await host.ResolvePathsAsync(batch.Select(reference => reference.Path.Lookup).ToArray(),
                FilePathInfoRequest.Metadata, FileSnapshotRequest.None, token).ConfigureAwait(false);
            for (var index = 0; index < batch.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var path = batch[index].Path;
                var result = results[index];
                if (result.Error == null && result.Info.Kind == FilePathKind.Missing
                    && path.Lookup.LinkFollowing == FileLinkFollowing.Follow)
                {
                    // A dangling reference still denotes the link itself.
                    var link = path.WithLinkFollowing(FileLinkFollowing.NoFollow);
                    result = (await host.ResolvePathsAsync([link.Lookup], FilePathInfoRequest.Metadata,
                        FileSnapshotRequest.None, token).ConfigureAwait(false))[0];
                }
                if (result.Error != null || !result.Info.HasMetadata)
                {
                    await ReportPathErrorAsync(diagnostics, output, path.Display, result.Error, token).ConfigureAwait(false);
                    return false;
                }
                facts.References.Add(path.Lookup, result.Info.Metadata);
            }
        }
        foreach (var reference in _references)
        {
            if (reference.Test == ReferenceTest.SameFile && facts.References[reference.Path.Lookup].Identity == null)
            {
                await ReportPathErrorAsync(diagnostics, output, reference.Path.Display, UnknownIdentity, token)
                    .ConfigureAwait(false);
                return false;
            }
        }
        return true;
    }
}
