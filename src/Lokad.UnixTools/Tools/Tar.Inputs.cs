using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Tar
{
    private abstract record Source;
    // By default exclusion patterns are globs and requested member names are literal.
    private readonly record struct Matching(bool? Wildcards, bool IgnoreCase, bool? Anchored, bool RestrictSlash)
    {
        public ExclusionPattern Exclusion(string name) => new(Wildcards == false
            ? FileNamePattern.Literal(name, IgnoreCase) : Glob(name), Anchored == true);

        public FileNamePattern Glob(string name) => new(name, IgnoreCase) { MatchSlash = !RestrictSlash };
    }

    private sealed record MatchingOption(string Name) : Source;
    private readonly record struct ExclusionPattern(FileNamePattern Pattern, bool Anchored)
    {
        internal bool Matches(ReadOnlySpan<byte> path, CancellationToken token) =>
            Anchored ? Pattern.IsMatch(path, token) : Pattern.MatchesPathSuffix(path, token);
    }

    private sealed record Literal(string Name, Matching Matching) : Source;
    // GNU's built-in patterns keep their own wildcard and case rules.
    private sealed record Preset(string Option, IReadOnlyList<FileNamePattern> Patterns) : Source
    {
        public static readonly Preset Verbatim = new("--verbatim-files-from", []);
        public static readonly Preset Backups = new("--exclude-backups",
            [new("*~", false), new(".#*", false), new("#*#", false)]);
        public static readonly Preset Vcs = new("--exclude-vcs", new[]
        {
            "CVS", "RCS", "SCCS", ".cvsignore", ".svn", ".git", ".gitattributes", ".gitignore", ".gitmodules",
            ".hg", ".hgignore", ".hgtags", ".bzr", ".bzrignore", ".bzrtags", "_darcs", "{arch}", ".arch-ids",
            "=RELEASE-ID", "=meta-update", "=update"
        }.Select(name => FileNamePattern.Literal(name, false)).ToArray());
    }
    private sealed record ExclusionFile(TextInputOperand Input, Matching Matching) : Source;
    private sealed record Exclusion(ExclusionPattern Pattern) : Source;
    private enum TagMode { KeepMarker, KeepDirectory, OmitDirectory }
    private sealed record Tag(string Name, TagMode Mode) : Source;
    private readonly record struct Tags(IReadOnlyList<Tag> Items, int Count);

    private sealed record Recursion(bool Enabled) : Source;
    private sealed record ChangeDirectory(string Path) : Source;
    private sealed record FileListDelimiter(bool Nul) : Source;
    private sealed record FileList(TextInputOperand Input, Matching Matching) : Source;

    private sealed record InputGroup(
        ResolvedPath Directory, List<ResolvedPath> Paths, bool Recursive, Exclusions Excludes, Tags Tags);
    private sealed record MemberRequest(string Name, ResolvedPath Directory, bool Recursive, Matching Matching)
    {
        private readonly FileNamePattern? _pattern = Matching.Wildcards == true
            ? Matching.Glob(Name.TrimEnd('/')) : null;

        public bool Matches(ReadOnlySpan<char> member, ReadOnlySpan<byte> bytes, CancellationToken token,
            out bool descendant)
        {
            descendant = false;
            if (_pattern == null)
            {
                var filter = Name.AsSpan().TrimEnd('/');
                var comparison = Matching.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                while (true)
                {
                    if (member.Equals(filter, comparison))
                        return true;
                    if (Recursive && member.Length > filter.Length && member[filter.Length] == '/' &&
                        member.StartsWith(filter, comparison))
                    {
                        descendant = true;
                        return true;
                    }
                    var separator = member.IndexOf('/');
                    if (Matching.Anchored != false || separator < 0)
                        return false;
                    member = member[(separator + 1)..];
                }
            }
            while (true)
            {
                if (Matching.Anchored == false ? _pattern.MatchesPathSuffix(bytes, token) : _pattern.IsMatch(bytes, token))
                    return true;
                var slash = bytes.LastIndexOf((byte)'/');
                if (!Recursive || slash < 0)
                    return false;
                descendant = true;
                bytes = bytes[..slash];
            }
        }
    }

    private sealed record ReadSelection(
        ResolvedPath DefaultDirectory, IReadOnlyList<MemberRequest> Requests, Exclusions Excludes);

    // All groups share one append-only list. A group's count freezes its prefix
    // without copying every earlier pattern each time an option changes.
    private readonly record struct Exclusions(IReadOnlyList<ExclusionPattern> Patterns, int Count)
    {
        public bool Matches(ReadOnlySpan<char> name, bool includeAncestors, CancellationToken token)
        {
            name = name.TrimEnd('/');
            var length = Encoding.UTF8.GetByteCount(name);
            Span<byte> bytes = length <= 512 ? stackalloc byte[length] : new byte[length];
            Encoding.UTF8.GetBytes(name, bytes);
            return Matches(bytes, includeAncestors, token);
        }

        public bool Matches(ReadOnlySpan<byte> bytes, bool includeAncestors, CancellationToken token)
        {
            bytes = bytes.TrimEnd((byte)'/');
            while (!bytes.IsEmpty)
            {
                for (var index = 0; index < Count; index++)
                    if (Patterns[index].Matches(bytes, token))
                        return true;
                var slash = bytes.LastIndexOf((byte)'/');
                if (!includeAncestors || slash < 0)
                    break;
                bytes = bytes[..slash];
            }
            return false;
        }
    }

    /// <summary>Validates all lists in argument order before opening an archive or writing any member.</summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var directory = ResolvedPath.FromDirectory(_currentDirectory);
        var writingSources = _mode is Mode.Create or Mode.Append or Mode.Update;
        var groups = new List<InputGroup>();
        InputGroup? group = null;
        var filters = new List<MemberRequest>();
        var lists = new HashSet<string>(StringComparer.Ordinal);
        var duplicate = false;
        var recursive = true;
        var separator = (byte)'\n';
        var patterns = new List<ExclusionPattern>();
        var tags = new List<Tag>();
        var applied = new HashSet<Preset>();
        foreach (var source in _sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source is MatchingOption)
                continue;
            if (source is FileListDelimiter delimiter)
            {
                separator = delimiter.Nul ? (byte)0 : (byte)'\n';
                continue;
            }
            if (source is Tag tag)
            {
                tags.Add(tag);
                group = null;
                continue;
            }
            if (source is Preset preset)
            {
                if (applied.Add(preset) && preset.Patterns.Count != 0)
                {
                    foreach (var pattern in preset.Patterns)
                        patterns.Add(new ExclusionPattern(pattern, false));
                    group = null;
                }
                continue;
            }
            if (source is Exclusion exclusion)
            {
                patterns.Add(exclusion.Pattern);
                group = null;
                continue;
            }
            if (source is ExclusionFile filePatterns)
            {
                if (await ArchiveFileLists.ReadRecordsAsync(host, filePatterns.Input, (byte)'\n', AddExclusion,
                        0, _stdIn, _stdOut, _stdErr, "tar", memory, cancellationToken).ConfigureAwait(false)
                    != ArchiveListResult.Completed)
                    return 2;
                group = null;
                continue;

                string? AddExclusion(string pattern)
                {
                    var nul = pattern.IndexOf('\0');
                    patterns.Add(filePatterns.Matching.Exclusion(nul < 0 ? pattern : pattern[..nul]));
                    return null;
                }
            }
            if (source is Recursion recurse)
            {
                recursive = recurse.Enabled;
                group = null;
                continue;
            }
            if (source is ChangeDirectory change)
            {
                var prefix = change.Path.StartsWith('/') ? "" : directory.Lookup.Path;
                if (!PathResolution.FitsPathLimits(prefix, change.Path))
                    return await ErrorAsync(diagnostics, $"tar: {PathResolution.PathLimitMessage}\n", cancellationToken).ConfigureAwait(false);
                if (!PathResolution.TryResolveReadArgument(change.Path, directory, out var next))
                    return await ErrorAsync(diagnostics, "tar: invalid directory\n", cancellationToken).ConfigureAwait(false);
                var info = (await host.ResolvePathsAsync([next.Lookup], FilePathInfoRequest.KindOnly,
                    FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
                if (info.Error != null || info.Info.Kind != FilePathKind.Directory)
                {
                    var detail = info.Error?.Message ?? (info.Info.Kind == FilePathKind.Missing
                        ? "No such file or directory\n" : "Not a directory\n");
                    await diagnostics.WriteAsync($"tar: {change.Path}: Cannot open: {detail}", cancellationToken)
                        .ConfigureAwait(false);
                    return 2;
                }
                directory = next;
                group = null;
                continue;
            }

            if (source is Literal literal)
            {
                if (!writingSources)
                    filters.Add(new MemberRequest(literal.Name, directory, recursive, literal.Matching));
                else if (PathResolution.TryResolveArgument(literal.Name, directory, out var resolved))
                    Append(resolved);
                else
                    return await ErrorAsync(diagnostics, $"tar: invalid path '{literal.Name}'\n", cancellationToken)
                        .ConfigureAwait(false);
                continue;
            }

            var list = (FileList)source;
            if (list.Input.Path is { } file && !lists.Add(PathResolution.GetTraversalKey(file.Lookup, file.Absolute)))
            {
                await diagnostics.WriteAsync($"tar: {Utf8Text.Decode(file.Display)}: file list requested from command line already read from command line\n",
                    cancellationToken).ConfigureAwait(false);
                duplicate = true;
                continue;
            }
            var result = await ArchiveFileLists.VisitAsync(host, list.Input, separator, (name, path) =>
                {
                    if (writingSources)
                        Append(path);
                    else
                        filters.Add(new MemberRequest(name, directory, recursive, list.Matching));
                },
                    directory, _stdIn, _stdOut, _stdErr, "tar", memory, cancellationToken).ConfigureAwait(false);
            if (result != ArchiveListResult.Completed)
                return result == ArchiveListResult.OpenFailed ? 2 : 1;
        }

        var selection = new ReadSelection(directory, filters, new Exclusions(patterns, patterns.Count));
        var status = _mode switch
        {
            Mode.Create => await CreateAsync(host, groups, diagnostics, cancellationToken).ConfigureAwait(false),
            Mode.Append or Mode.Update or Mode.Delete => duplicate ? 2 :
                await RewriteAsync(host, groups, selection, diagnostics, cancellationToken).ConfigureAwait(false),
            _ => await ReadArchiveAsync(host, selection, diagnostics, cancellationToken).ConfigureAwait(false)
        };
        if (status == 0 && _mode == Mode.Create && _sources[^1] is not (Literal or FileList))
        {
            var option = _sources[^1] switch
            {
                MatchingOption flag => "--" + flag.Name,
                FileListDelimiter delimiter => delimiter.Nul ? "--null" : "--no-null",
                ChangeDirectory => "-C",
                Preset preset => preset.Option,
                Tag => "--exclude-tag",
                ExclusionFile => "-X",
                Recursion recursion => recursion.Enabled ? "--recursion" : "--no-recursion",
                _ => "--exclude"
            };
            await diagnostics.WriteAsync($"tar: {option} has no effect after the last input path\n", cancellationToken)
                .ConfigureAwait(false);
            return 2;
        }
        return duplicate && status == 0 ? 2 : status;

        void Append(ResolvedPath path)
        {
            var excludes = new Exclusions(patterns, patterns.Count);
            if (excludes.Count > 0 && excludes.Matches(path.Display.Span, includeAncestors: true, cancellationToken))
                return;
            if (group == null)
            {
                group = new InputGroup(directory, [], recursive, excludes, new Tags(tags, tags.Count));
                groups.Add(group);
            }
            group.Paths.Add(path);
        }
    }
}
