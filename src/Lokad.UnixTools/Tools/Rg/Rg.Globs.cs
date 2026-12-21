using System;
using System.Threading;
using System.Linq;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private sealed class GlobRules
    {
        public RgGlob[] Rules { get; }
        public bool HasIncludes { get; }
        public bool HasPaths { get; }

        public GlobRules(RgArgs args, CancellationToken cancellationToken)
        {
            // ripgrep applies the entire --iglob group after --glob, in group order.
            Rules = new RgGlob[args.Globs.Length + args.IgnoreCaseGlobs.Length];
            for (var index = 0; index < Rules.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Rules[index] = index < args.Globs.Length
                    ? ParseGlob(args.Globs[index], args.GlobCaseInsensitive)
                    : ParseGlob(args.IgnoreCaseGlobs[index - args.Globs.Length], true);
            }
            HasIncludes = Rules.Any(glob => glob.Action == RgGlobAction.Include);
            HasPaths = Rules.Any(glob => glob.Target == RgGlobTarget.Path);
        }

        private static RgGlob ParseGlob(string value, bool ignoreCase)
        {
            var action = value.StartsWith('!') ? RgGlobAction.Exclude : RgGlobAction.Include;
            var pattern = action == RgGlobAction.Exclude ? value[1..] : value;
            var scope = pattern.EndsWith('/') ? RgGlobScope.DirectoriesOnly : RgGlobScope.FilesAndDirectories;
            if (scope == RgGlobScope.DirectoriesOnly)
                pattern = pattern[..^1];
            var target = pattern.Contains('/') ? RgGlobTarget.Path : RgGlobTarget.Basename;
            // rg's trailing /** requires a descendant; the shared matcher allows zero segments.
            if (pattern.EndsWith("/**", StringComparison.Ordinal))
                pattern += "/*";
            if (pattern.StartsWith('/'))
                pattern = pattern[1..];
            var compiled = ByteGlobMatcher.Compile(Utf8Text.Encode(pattern), ByteGlobSeparatorMode.RequireGlobStar);
            return new RgGlob(compiled, target, action, scope,
                ignoreCase ? ByteGlobCaseSensitivity.AsciiInsensitive : ByteGlobCaseSensitivity.Sensitive);
        }
    }

    private bool ShouldIncludeEntry(GlobRules globs, ReadOnlyMemory<byte> directory,
        DirectoryEntry entry, CancellationToken cancellationToken)
    {
        if (entry.Kind is not (FilePathKind.File or FilePathKind.Directory))
            return false;
        var hidden = !_args.IncludeHidden && entry.Name.StartsWith('.');
        if (hidden && !globs.HasIncludes)
            return false;
        // Listing names never requires opening files or checking binary extensions.
        if (entry.Kind == FilePathKind.File && !_args.ListFiles
            && _binaryMode == RgBinaryMode.Automatic && HasBinaryExtension(entry.Name))
            return false;
        if (globs.Rules.Length == 0)
            return true;

        var name = Utf8Text.Encode(entry.Name);
        ReadOnlyMemory<byte> path = default;
        // Pruning wins over a rule for a descendant: a later rule must select
        // the excluded directory itself before traversal can reach its children.
        for (var index = globs.Rules.Length - 1; index >= 0; index--)
        {
            var glob = globs.Rules[index];
            if (glob.Scope == RgGlobScope.DirectoriesOnly && entry.Kind != FilePathKind.Directory)
                continue;
            if (glob.Target == RgGlobTarget.Path && path.IsEmpty)
                path = CombinePath(directory, name);
            if (ByteGlobMatcher.IsMatch(glob.Pattern, glob.Target == RgGlobTarget.Path ? path.Span : name.Span,
                    glob.Sensitivity, ByteGlobSeparatorMode.RequireGlobStar, cancellationToken))
                return glob.Action == RgGlobAction.Include;
        }
        return !hidden && (entry.Kind == FilePathKind.Directory || !globs.HasIncludes);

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
