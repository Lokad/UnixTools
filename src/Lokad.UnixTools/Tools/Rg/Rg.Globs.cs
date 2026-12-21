using System;
using System.Threading;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private bool ShouldIncludeEntry(ReadOnlyMemory<byte> directory, DirectoryEntry entry, CancellationToken cancellationToken)
    {
        if (entry.Kind is not (FilePathKind.File or FilePathKind.Directory))
            return false;
        var hidden = !_args.IncludeHidden && entry.Name.StartsWith('.');
        if (hidden && !_hasIncludeGlobs)
            return false;
        // Listing names never requires opening files or checking binary extensions.
        if (entry.Kind == FilePathKind.File && !_args.ListFiles
            && _binaryMode == RgBinaryMode.Automatic && HasBinaryExtension(entry.Name))
            return false;
        if (_globs.Count == 0)
            return true;

        var name = Utf8Text.Encode(entry.Name);
        ReadOnlyMemory<byte> path = default;
        // Pruning wins over a rule for a descendant: a later rule must select
        // the excluded directory itself before traversal can reach its children.
        for (var index = _globs.Count - 1; index >= 0; index--)
        {
            var glob = _globs[index];
            if (glob.Scope == RgGlobScope.DirectoriesOnly && entry.Kind != FilePathKind.Directory)
                continue;
            if (glob.Target == RgGlobTarget.Path && path.IsEmpty)
                path = CombinePath(directory, name);
            if (MatchesGlob(glob, glob.Target == RgGlobTarget.Path ? path.Span : name.Span, cancellationToken))
                return glob.Action == RgGlobAction.Include;
        }
        return !hidden && (entry.Kind == FilePathKind.Directory || !_hasIncludeGlobs);

        static bool MatchesGlob(RgGlob glob, ReadOnlySpan<byte> text, CancellationToken cancellationToken)
        {
            var mask = default(GlobMaskSpan);
            var remainingSteps = long.MaxValue;
            if (glob.Target == RgGlobTarget.Basename)
                return TextGlobMatcher.MatchUtf8(glob.Segments[0].Span, in mask, text,
                    requireEnd: true, ref remainingSteps, cancellationToken, out _) == GlobMatchResult.Match;

            var segmentIndex = 0;
            var textPosition = 0;
            var globStarSegmentIndex = -1;
            var globStarTextPosition = -1;
            while (textPosition <= text.Length)
            {
                if (segmentIndex < glob.Segments.Length)
                {
                    var segment = glob.Segments[segmentIndex].Span;
                    if (segment.SequenceEqual("**"u8))
                    {
                        globStarSegmentIndex = segmentIndex + 1;
                        globStarTextPosition = textPosition;
                        segmentIndex++;
                        continue;
                    }

                    ReadTextSegment(text, textPosition, out var textSegment, out var nextTextPosition);
                    if (TextGlobMatcher.MatchUtf8(segment, in mask, textSegment,
                            requireEnd: true, ref remainingSteps, cancellationToken, out _) == GlobMatchResult.Match)
                    {
                        segmentIndex++;
                        textPosition = nextTextPosition;
                        continue;
                    }
                }

                if (globStarSegmentIndex < 0 || globStarTextPosition > text.Length)
                    return false;

                ReadTextSegment(text, globStarTextPosition, out _, out globStarTextPosition);
                segmentIndex = globStarSegmentIndex;
                textPosition = globStarTextPosition;
            }

            while (segmentIndex < glob.Segments.Length)
            {
                if (!glob.Segments[segmentIndex++].Span.SequenceEqual("**"u8))
                    return false;
            }
            return true;

            static void ReadTextSegment(ReadOnlySpan<byte> value, int position,
                out ReadOnlySpan<byte> segment, out int nextPosition)
            {
                var separator = value[position..].IndexOf((byte)'/');
                if (separator < 0)
                {
                    segment = value[position..];
                    nextPosition = value.Length + 1;
                    return;
                }

                segment = value.Slice(position, separator);
                nextPosition = position + separator + 1;
            }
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
        ReadOnlyMemory<byte>[] Segments, RgGlobTarget Target, RgGlobAction Action, RgGlobScope Scope);
}
