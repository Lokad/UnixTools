using System.Text;

namespace Lokad.UnixTools.Hosting.Helpers;

/// <summary>GNU filename predicates use backslash quoting and include leading dots and separators.</summary>
internal sealed class FileNamePattern
{
    private readonly ReadOnlyMemory<byte> _pattern;
    private readonly ReadOnlyMemory<byte> _mask;
    private readonly bool _ignoreCase;
    private readonly bool _danglingEscape;

    internal FileNamePattern(string pattern, bool ignoreCase)
    {
        _ignoreCase = ignoreCase;
        var bytes = Encoding.UTF8.GetBytes(pattern);
        if (!pattern.Contains('\\'))
        {
            _pattern = bytes;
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

    internal bool StartsWithDot => !_pattern.IsEmpty && _pattern.Span[0] == '.';

    internal bool IsMatch(ReadOnlySpan<byte> name, CancellationToken token) =>
        !_danglingEscape && TextGlobMatcher.MatchFileName(_pattern.Span, new GlobMaskSpan(_mask.Span),
            name, _ignoreCase, token);
}
