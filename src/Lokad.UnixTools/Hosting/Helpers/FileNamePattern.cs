using System.Text;

namespace Lokad.UnixTools.Hosting.Helpers;

/// <summary>GNU filename predicates use backslash quoting and include leading dots and separators.</summary>
internal sealed class FileNamePattern
{
    private readonly ReadOnlyMemory<byte> _pattern;
    private readonly ReadOnlyMemory<byte> _mask;
    private readonly bool _ignoreCase;
    private readonly bool _danglingEscape;
    private readonly bool _literalSuffix;

    internal FileNamePattern(string pattern, bool ignoreCase) : this(Encoding.UTF8.GetBytes(pattern), ignoreCase) { }

    internal FileNamePattern(ReadOnlySpan<byte> pattern, bool ignoreCase) : this(pattern.ToArray(), ignoreCase) { }

    internal static FileNamePattern Literal(string text, bool ignoreCase) =>
        new(Encoding.UTF8.GetBytes(text), ignoreCase, literal: true);

    private FileNamePattern(byte[] bytes, bool ignoreCase) : this(bytes, ignoreCase, literal: false) { }

    private FileNamePattern(byte[] bytes, bool ignoreCase, bool literal)
    {
        _ignoreCase = ignoreCase;
        if (literal)
        {
            _pattern = bytes;
            _mask = new byte[bytes.Length];
            return;
        }
        if (!bytes.AsSpan().Contains((byte)'\\'))
        {
            _pattern = bytes;
            _literalSuffix = !ignoreCase && bytes.Length > 0 && bytes[0] == '*' &&
                Ascii.IsValid(bytes) && bytes.AsSpan(1).IndexOfAny("*?["u8) < 0;
            return;
        }

        var mask = new byte[bytes.Length];
        var length = 0;
        for (var index = 0; index < bytes.Length; index++)
        {
            if (bytes[index] == '\\')
            {
                if (++index == bytes.Length)
                {
                    _danglingEscape = true;
                    return;
                }
            }
            else
                mask[length] = GlobMask.Active;
            bytes[length++] = bytes[index];
        }
        _pattern = bytes.AsMemory(0, length);
        _mask = mask.AsMemory(0, length);
    }

    internal bool MatchSlash { get; init; } = true;

    internal bool StartsWithDot => !_pattern.IsEmpty && _pattern.Span[0] == '.';

    /// <summary>GNU exclusion rules may start at any component and may span separators.</summary>
    internal bool MatchesPathSuffix(ReadOnlySpan<byte> path, CancellationToken token)
    {
        while (!path.IsEmpty)
        {
            if (IsMatch(path, token))
                return true;
            var separator = path.IndexOf((byte)'/');
            if (separator < 0)
                break;
            path = path[(separator + 1)..];
        }
        return false;
    }

    internal bool IsMatch(ReadOnlySpan<byte> name, CancellationToken token)
    {
        if (_literalSuffix && MatchSlash)
        {
            token.ThrowIfCancellationRequested();
            return name.EndsWith(_pattern.Span[1..]);
        }
        return !_danglingEscape && TextGlobMatcher.MatchFileName(_pattern.Span, new GlobMaskSpan(_mask.Span),
            name, _ignoreCase, MatchSlash, token);
    }
}
