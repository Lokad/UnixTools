using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Looks up the literal operand before trying archive suffixes in order.</summary>
internal static class ArchiveInputNames
{
    internal static bool CanAppendSuffix(ResolvedPath path) =>
        !path.Lookup.Path.EndsWith('/') && !path.Lookup.HasFinalDotComponent &&
        !path.Absolute.Equals(FileDescriptor.DevNullPath);

    internal static bool IsMissing(FilePathResolutionResult result) =>
        result.File?.Outcome != FileSnapshotOutcome.Failed &&
        (result.Error is { } error ? error.Kind == OperationErrorKind.NotFound : result.Info.Kind == FilePathKind.Missing);

    // Return the first alternative for diagnostics if no candidate exists.
    // Access errors and failed snapshots belong to the selected name and are terminal.
    internal static async Task<(ResolvedPath Path, FilePathResolutionResult Resolution)> ResolveAsync(
        IShellHost host, ResolvedPath original, IReadOnlyList<string> suffixes,
        FilePathInfoRequest request, CancellationToken token)
    {
        var resolved = await host.ResolveFileAsync(original.Lookup, request, token).ConfigureAwait(false);
        var selected = original;
        if (IsMissing(resolved) && CanAppendSuffix(original))
        {
            for (var index = 0; index < suffixes.Count; index++)
            {
                var suffix = suffixes[index];
                if (!PathResolution.TryResolveReadArgument(original.Lookup.Path + suffix, ShellPath.Root, out var candidate))
                    continue;
                candidate = candidate.WithLinkFollowing(original.Lookup.LinkFollowing)
                    .WithDisplay(Utf8Text.Encode(Utf8Text.Decode(original.Display) + suffix));
                var alternative = await host.ResolveFileAsync(candidate.Lookup, request, token).ConfigureAwait(false);
                if (!IsMissing(alternative))
                    return (candidate, alternative);
                if (index == 0)
                    (selected, resolved) = (candidate, alternative);
            }
        }
        return (selected, resolved);
    }
}
