using System.Text;
using System.Text.Unicode;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    // Each directory owns its compiled additions until all descendants return.
    // The three chains give file type priority over depth, then nearest rule first.
    private sealed record IgnoreList(int Start, IReadOnlyList<RgGlob> Rules, IgnoreList? Parent);
    private readonly record struct IgnoreRules(IgnoreList? Ripgrep, IgnoreList? Dot, IgnoreList? Git, bool Repository)
    {
        public bool HasRules => Ripgrep != null || Dot != null || Git != null;
    }

    private async Task<(IgnoreRules? Rules, bool CanContinue)> ReadIgnoreRulesAsync(
        IShellHost host, ResolvedPath directory, IReadOnlyList<DirectoryEntry> entries, IgnoreRules inherited,
        IMemoryBudget memory, Func<Task<bool>> flushFiles, Func<ResolvedPath, OperationError?, Task<bool>> onError,
        CancellationToken cancellationToken)
    {
        var rules = inherited;
        DirectoryEntry? ripgrep = null, dot = null, git = null;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (entry.Name)
            {
                case ".git" when entry.Kind is FilePathKind.File or FilePathKind.Directory:
                    rules = rules with { Repository = true };
                    break;
                case ".gitignore" when !_args.NoIgnoreVcs: git = entry; break;
                case ".ignore" when !_args.NoIgnoreDot: dot = entry; break;
                case ".rgignore" when !_args.NoIgnoreDot: ripgrep = entry; break;
            }
        }
        if (!rules.Repository && !_args.NoRequireGit)
            git = null;
        if (ripgrep == null && dot == null && git == null)
            return (rules, true);
        if (!await flushFiles().ConfigureAwait(false))
            return (null, false);

        var start = directory.Display.Length;
        if (start > 0 && directory.Display.Span[^1] != (byte)'/')
            start++;
        foreach (var candidate in new[] { ripgrep, dot, git })
        {
            if (candidate is not { Kind: FilePathKind.File } file || HasBinaryExtension(file.Name))
                continue;
            if (!directory.TryChild(file.Name, FileLinkFollowing.NoFollow, out var path))
                return (null, await onError(directory, DirectoryEntry.InvalidName).ConfigureAwait(false));

            // Consume only regular snapshots. A replacement FIFO cannot turn an
            // implicit control file into a blocking read.
            var captured = file.Snapshot is { } snapshot ? FileSnapshotResult.Success(snapshot) : null;
            var (compiled, failure) = await LoadIgnoreFileAsync(host, path, captured, memory, cancellationToken)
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
        return (rules, true);
    }

    private static async Task<(IReadOnlyList<RgGlob> Rules, OperationError? Error)> LoadIgnoreFileAsync(
        IShellHost host, ResolvedPath path, FileSnapshotResult? captured, IMemoryBudget memory, CancellationToken token)
    {
        var loader = new SearchPatternLoader(memory);
        var opened = await host.OpenFileAsync(path.Lookup, captured, token).ConfigureAwait(false);
        try
        {
            if (await loader.LoadOwnedAsync(host, opened, token).ConfigureAwait(false) is { } failure)
                return ([], failure);
        }
        catch (SearchPatternLoader.LimitExceededException)
        {
            return ([], new OperationError("ignore file exceeds the limit of 1MiB or 4096 lines\n"));
        }
        var lines = loader.ReserveCompilation();
        var compiled = new List<RgGlob>(lines.Count);
        foreach (var line in lines)
        {
            token.ThrowIfCancellationRequested();
            if (TryParseIgnore(line.Span, out var glob))
                compiled.Add(glob);
        }
        return (compiled, null);
    }

    private static bool TryParseIgnore(ReadOnlySpan<byte> line, out RgGlob glob)
    {
        glob = default;
        if (line.EndsWith("\r"u8))
            line = line[..^1];
        while (line.EndsWith(" "u8) && !line.EndsWith("\\ "u8))
            line = line[..^1];
        if (line.IsEmpty || line[0] == '#' || !Utf8.IsValid(line))
            return false;
        var negate = line[0] == '!';
        if (negate)
            line = line[1..];
        if (line.IsEmpty || line.SequenceEqual("/"u8))
            return false;

        var text = Encoding.UTF8.GetString(line);
        if (text.Contains('\\'))
        {
            // Escaped wildcard characters must remain literal in the byte matcher.
            var unescaped = new StringBuilder(text.Length);
            for (var index = 0; index < text.Length; index++)
            {
                if (text[index] != '\\' || index == text.Length - 1)
                    unescaped.Append(text[index]);
                else if (text[++index] is '*' or '?' or '[')
                    unescaped.Append('[').Append(text[index]).Append(']');
                else
                    unescaped.Append(text[index]);
            }
            text = unescaped.ToString();
        }
        glob = CompileGlob(text, negate ? RgGlobAction.Include : RgGlobAction.Exclude, ignoreCase: false);
        return true;
    }
}
