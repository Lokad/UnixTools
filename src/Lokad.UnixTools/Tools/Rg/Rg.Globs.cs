using System;
using System.Threading;
using System.Linq;
using System.Text;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private sealed class GlobRules
    {
        public IReadOnlyList<RgGlob> Rules { get; }
        public IReadOnlyList<RgGlob> ExplicitIgnores { get; }
        public IReadOnlyList<RgGlob> Types { get; }
        public bool HasPositiveType { get; }
        public bool HasIncludes { get; }
        public bool HasPaths { get; }

        public GlobRules(IReadOnlyList<RgGlob> rules, IReadOnlyList<RgGlob> extra, IReadOnlyList<RgGlob> types)
        {
            ExplicitIgnores = extra;
            Types = types;
            HasPositiveType = types.Any(glob => glob.Action == RgGlobAction.Include);
            Rules = rules;
            HasIncludes = Rules.Any(glob => glob.Action == RgGlobAction.Include);
            HasPaths = Rules.Any(glob => glob.Target == RgGlobTarget.Path) ||
                extra.Any(glob => glob.Target == RgGlobTarget.Path);
        }
    }

    private readonly record struct GlobOption(string Value, bool Reverse);

    private string? BuildGlobs(SearchBudget budget, List<RgGlob> rules, CancellationToken token)
    {
        if (_globs.Count == 0 && _args.IgnoreCaseGlobs.Length == 0)
            return null;
        var compiler = new GlobCompiler(budget, rules, GlobSource.CommandLine, token);
        foreach (var option in _globs)
            if (Add(option, _args.GlobCaseInsensitive) is { } problem)
                return problem;
        // ripgrep applies the entire --iglob group after --glob, in group order.
        foreach (var value in _args.IgnoreCaseGlobs)
            if (Add(new(value, false), true) is { } problem)
                return problem;
        return null;

        string? Add(GlobOption option, bool ignoreCase)
        {
            var negated = option.Value.StartsWith('!');
            var action = negated ^ option.Reverse ? RgGlobAction.Exclude : RgGlobAction.Include;
            return compiler.Add(negated ? option.Value[1..] : option.Value, action, ignoreCase);
        }
    }

    private enum GlobSource { CommandLine, FileType }

    // Debit intermediate expansions as well as leaves. Even deeply nested braces
    // use bounded heap storage and cannot exhaust the call stack.
    private sealed class GlobCompiler(SearchBudget budget, List<RgGlob> selected, GlobSource source, CancellationToken token)
    {
        private readonly Stack<string> _pending = new();
        private readonly List<Range> _alternatives = new();
        private int _remaining = SearchPatternLoader.MaximumCount;
        private int _bytes = SearchPatternLoader.MaximumBytes;

        public string? Add(string pattern, RgGlobAction action, bool ignoreCase)
        {
            var kind = source == GlobSource.FileType ? "type" : "glob";
            var length = Encoding.UTF8.GetByteCount(pattern);
            if (!Reserve(length))
                return Limit();
            _pending.Push(pattern);
            while (_pending.TryPop(out var glob))
            {
                token.ThrowIfCancellationRequested();
                var depth = 0;
                var open = -1;
                var start = 0;
                _alternatives.Clear();
                for (var i = 0; i < glob.Length; i++)
                {
                    switch (glob[i])
                    {
                        case '\\':
                            if (++i == glob.Length)
                                return Invalid();
                            break;
                        case '[':
                            i++;
                            if (i < glob.Length && glob[i] is '!' or '^')
                                i++;
                            if (i < glob.Length && glob[i] == ']')
                                i++;
                            i = glob.IndexOf(']', i);
                            if (i < 0)
                                return Invalid();
                            break;
                        case '{':
                            if (depth++ == 0)
                            {
                                open = i;
                                start = i + 1;
                            }
                            break;
                        case '}' when depth == 0:
                            return Invalid();
                        case '}' when depth > 1:
                            depth--;
                            break;
                        case ',' when depth == 1:
                        case '}':
                            if (glob[i] == '}')
                                depth--;
                            // Empty alternatives are dropped unless all are empty.
                            if (i > start || (depth == 0 && _alternatives.Count == 0))
                            {
                                if (_alternatives.Count >= _remaining)
                                    return Limit();
                                _alternatives.Add(start..i);
                            }
                            start = i + 1;
                            break;
                    }
                    if (open >= 0 && depth == 0)
                        break;
                }
                if (depth != 0)
                    return Invalid();
                if (open < 0)
                {
                    var rule = CompileGlob(glob, action, ignoreCase);
                    selected.Add(source == GlobSource.FileType ? rule with { Target = RgGlobTarget.Basename } : rule);
                    continue;
                }

                var prefix = glob.AsSpan(0, open);
                var suffix = glob.AsSpan(start);
                var shared = Encoding.UTF8.GetByteCount(prefix) + Encoding.UTF8.GetByteCount(suffix);
                foreach (var range in _alternatives)
                {
                    var part = glob.AsSpan(range);
                    if (!Reserve(shared + Encoding.UTF8.GetByteCount(part)))
                        return Limit();
                    _pending.Push(string.Concat(prefix, part, suffix));
                }
            }
            return null;

            string Invalid() => $"invalid {kind} pattern '{pattern}'";
            string Limit() => $"{kind} patterns exceed the limit of 1MiB or 4096 patterns";
        }

        private bool Reserve(int bytes)
        {
            if (--_remaining < 0 || (_bytes -= bytes) < 0)
                return false;
            // Include stack entries, alternative ranges, token/segment copies and compiler scratch space.
            budget.Charge(320L + 96L * bytes);
            return true;
        }
    }

    private static RgGlob CompileGlob(string pattern, RgGlobAction action, bool ignoreCase)
    {
        var scope = pattern.EndsWith('/') ? RgGlobScope.DirectoriesOnly : RgGlobScope.FilesAndDirectories;
        if (scope == RgGlobScope.DirectoriesOnly)
            pattern = pattern[..^1];
        var target = pattern.Contains('/') ? RgGlobTarget.Path : RgGlobTarget.Basename;
        // rg's trailing /** requires a descendant; the shared matcher allows zero segments.
        if (pattern.EndsWith("/**", StringComparison.Ordinal))
            pattern += "/*";
        if (pattern.StartsWith('/'))
            pattern = pattern[1..];
        var compiled = ByteGlobMatcher.CompileRipgrep(Utf8Text.Encode(pattern));
        return new RgGlob(compiled, target, action, scope,
            ignoreCase ? ByteGlobCaseSensitivity.AsciiInsensitive : ByteGlobCaseSensitivity.Sensitive);
    }

    private bool ShouldIncludeEntry(GlobRules globs, ReadOnlyMemory<byte> directory, IgnoreRules ignore,
        ReadOnlyMemory<byte> display, DirectoryEntry entry, CancellationToken cancellationToken)
    {
        if (entry.Kind is not (FilePathKind.File or FilePathKind.Directory))
            return false;
        var hidden = !_args.IncludeHidden && entry.Name.StartsWith('.');
        var hasIgnores = ignore.HasRules || globs.ExplicitIgnores.Count != 0;
        if (hidden && !globs.HasIncludes && !hasIgnores && !globs.HasPositiveType)
            return false;
        // Listing names never requires opening files or checking binary extensions.
        if (entry.Kind == FilePathKind.File && !_args.ListFiles
            && _binaryMode == RgBinaryMode.Automatic && HasBinaryExtension(entry.Name))
            return false;
        if (globs.Rules.Count == 0 && !hasIgnores && globs.Types.Count == 0)
            return true;

        var name = Utf8Text.Encode(entry.Name);
        // A matching command-line glob takes priority over local ignore rules.
        if (Match(globs.Rules, directory, 0) is { } action)
            return action == RgGlobAction.Include;
        if (!entry.IsDirectory && globs.HasIncludes)
            return false;
        var local = MatchLocal(ignore.Ripgrep) ?? MatchLocal(ignore.Dot) ?? MatchLocal(ignore.Git)
            ?? MatchLocal(ignore.Exclude) ?? Match(globs.ExplicitIgnores, directory, 0);
        if (local == RgGlobAction.Exclude)
            return false;
        if (!entry.IsDirectory && globs.Types.Count > 0)
        {
            if (Match(globs.Types, ReadOnlyMemory<byte>.Empty, 0) is { } selection)
                return selection == RgGlobAction.Include;
            if (globs.HasPositiveType)
                return false;
        }
        return local == RgGlobAction.Include || !hidden;

        RgGlobAction? MatchLocal(IgnoreList? list)
        {
            for (; list != null; list = list.Parent)
                if (Match(list.Rules, display, list.Start) is { } found)
                    return found;
            return null;
        }

        RgGlobAction? Match(IReadOnlyList<RgGlob> rules, ReadOnlyMemory<byte> parent, int start)
        {
            ReadOnlyMemory<byte> path = default;
            for (var index = rules.Count - 1; index >= 0; index--)
            {
                var glob = rules[index];
                if (glob.Scope == RgGlobScope.DirectoriesOnly && !entry.IsDirectory)
                    continue;
                if (glob.Target == RgGlobTarget.Path && path.IsEmpty)
                    path = CombinePath(parent, name)[start..];
                if (ByteGlobMatcher.IsMatch(glob.Pattern, glob.Target == RgGlobTarget.Path ? path.Span : name.Span,
                        glob.Sensitivity, ByteGlobSeparatorMode.RequireGlobStar, cancellationToken))
                    return glob.Action;
            }
            return null;
        }

        static ReadOnlyMemory<byte> CombinePath(ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right)
        {
            if (left.IsEmpty)
                return right;

            var needsSeparator = left.Span[^1] != (byte)'/';
            var buffer = new byte[left.Length + right.Length + (needsSeparator ? 1 : 0)];
            left.CopyTo(buffer.AsMemory());
            var offset = left.Length;
            if (needsSeparator)
            {
                buffer[offset++] = (byte)'/';
            }

            right.CopyTo(buffer.AsMemory(offset));
            return buffer;
        }
    }

    private enum RgGlobTarget { Basename, Path }
    private enum RgGlobAction { Include, Exclude }
    private enum RgGlobScope { FilesAndDirectories, DirectoriesOnly }
    private readonly record struct RgGlob(
        ByteGlobPattern Pattern, RgGlobTarget Target, RgGlobAction Action, RgGlobScope Scope, ByteGlobCaseSensitivity Sensitivity);
}
