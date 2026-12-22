using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using static Lokad.UnixTools.Tools.IgnoreFiles;

namespace Lokad.UnixTools.Tools;

public sealed partial class Tree
{
    private async Task<(IgnoreList? Rules, ResolvedPath Path, OperationError? Error)> ReadTreeRulesAsync(
        IShellHost host, ResolvedPath directory, IReadOnlyList<DirectoryEntry> entries, IgnoreList? inherited,
        IMemoryBudget memory, CancellationToken token)
    {
        var rules = inherited;
        var start = IgnoreList.RelativeStart(directory);
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry is { Name: ".git", Kind: FilePathKind.Directory })
            {
                var (path, compiled, failure) = await LoadRepositoryExcludeAsync(host, directory,
                    _args.IgnoreCase, memory, token).ConfigureAwait(false);
                if (failure.HasValue)
                    return (null, path, failure);
                if (compiled.Count != 0)
                    rules = new IgnoreList(start, compiled, rules);
            }
            if (entry is { Name: ".gitignore", Kind: FilePathKind.File })
            {
                if (!directory.TryChild(entry.Name, FileLinkFollowing.NoFollow, out var path))
                    return (null, directory, DirectoryEntry.InvalidName);
                var captured = entry.Snapshot is { } snapshot ? FileSnapshotResult.Success(snapshot) : null;
                var (compiled, failure) = await LoadIgnoreFileAsync(host, path, captured,
                    _args.IgnoreCase, memory, token).ConfigureAwait(false);
                if (failure.HasValue)
                    return (null, path, failure);
                if (compiled.Count != 0)
                    rules = new IgnoreList(start, compiled, rules);
            }
        }
        return (rules, directory, null);
    }

    private static bool Ignored(IgnoreList? list, bool directory, ReadOnlySpan<byte> name,
        ReadOnlySpan<byte> full, CancellationToken token)
    {
        // In tree, any matching negation wins, even before a later exclusion.
        var excluded = false;
        for (; list != null; list = list.Parent)
        {
            foreach (var rule in list.Rules)
            {
                if (!directory && rule.Scope == GlobScope.DirectoriesOnly)
                    continue;
                if (!rule.Matches(name, full[list.Start..], token))
                    continue;
                if (rule.Action == GlobAction.Include)
                    return false;
                excluded = true;
            }
        }
        return excluded;
    }
}
