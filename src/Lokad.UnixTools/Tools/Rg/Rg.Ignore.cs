using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using static Lokad.UnixTools.Tools.IgnoreFiles;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    // Each directory owns its compiled additions until all descendants return.
    // Separate chains give file type priority over depth, then nearest rule first.
    private readonly record struct IgnoreRules(IgnoreList? Ripgrep, IgnoreList? Dot, IgnoreList? Git,
        IgnoreList? Exclude, bool Repository)
    {
        public bool HasRules => Ripgrep != null || Dot != null || Git != null || Exclude != null;
    }

    private async Task<(IgnoreRules? Rules, bool CanContinue)> ReadIgnoreRulesAsync(
        IShellHost host, ResolvedPath directory, IReadOnlyList<DirectoryEntry> entries, IgnoreRules inherited,
        IMemoryBudget memory, Func<Task<bool>> flushFiles, Func<ResolvedPath, OperationError?, Task<bool>> onError,
        CancellationToken cancellationToken)
    {
        var rules = inherited;
        var readExclude = false;
        DirectoryEntry? ripgrep = null, dot = null, git = null;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (entry.Name)
            {
                case ".git" when entry.Kind is FilePathKind.File or FilePathKind.Directory:
                    rules = rules with { Repository = true };
                    readExclude = entry.Kind == FilePathKind.Directory && !_args.NoIgnoreVcs && !_args.NoIgnoreExclude;
                    break;
                case ".gitignore" when !_args.NoIgnoreVcs: git = entry; break;
                case ".ignore" when !_args.NoIgnoreDot: dot = entry; break;
                case ".rgignore" when !_args.NoIgnoreDot: ripgrep = entry; break;
            }
        }
        if (!rules.Repository && !_args.NoRequireGit)
            git = null;
        if (ripgrep == null && dot == null && git == null && !readExclude)
            return (rules, true);
        if (!await flushFiles().ConfigureAwait(false))
            return (null, false);

        var start = IgnoreList.RelativeStart(directory);
        foreach (var candidate in new[] { ripgrep, dot, git })
        {
            if (candidate is not { Kind: FilePathKind.File } file || HasBinaryExtension(file.Name))
                continue;
            if (!directory.TryChild(file.Name, FileLinkFollowing.NoFollow, out var path))
                return (null, await onError(directory, DirectoryEntry.InvalidName).ConfigureAwait(false));

            // Consume only regular snapshots. A replacement FIFO cannot turn an
            // implicit control file into a blocking read.
            var captured = file.Snapshot is { } snapshot ? FileSnapshotResult.Success(snapshot) : null;
            var (compiled, failure) = await LoadIgnoreFileAsync(host, path, captured, _args.IgnoreFileCaseInsensitive, memory, cancellationToken)
                .ConfigureAwait(false);
            // Incomplete rules could expose excluded paths. Skip this subtree and
            // resume at its next sibling if the diagnostic channel is still usable.
            if (failure.HasValue)
                return (null, await onError(path, failure).ConfigureAwait(false));
            if (compiled.Count == 0)
                continue;
            rules = file.Name switch
            {
                ".rgignore" => rules with { Ripgrep = new IgnoreList(start, compiled, rules.Ripgrep) },
                ".ignore" => rules with { Dot = new IgnoreList(start, compiled, rules.Dot) },
                _ => rules with { Git = new IgnoreList(start, compiled, rules.Git) }
            };
        }
        if (readExclude)
        {
            var (path, compiled, failure) = await LoadRepositoryExcludeAsync(host, directory,
                _args.IgnoreFileCaseInsensitive, memory, cancellationToken).ConfigureAwait(false);
            if (failure.HasValue)
                return (null, await onError(path, failure).ConfigureAwait(false));
            if (compiled.Count != 0)
                rules = rules with { Exclude = new IgnoreList(start, compiled, rules.Exclude) };
        }
        return (rules, true);
    }
}
