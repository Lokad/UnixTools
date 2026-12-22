using System;
using System.Numerics;

namespace Lokad.UnixTools.Helpers;

/// <summary>Counts syntactic capture slots even when the subject did not match.</summary>
internal static class UnixRegexGroups
{
    // Delimiters are ASCII in both UTF-8 command arguments and UTF-16 scripts.
    public static int Count<T>(ReadOnlySpan<T> pattern, UnixRegexSyntax syntax) where T : IBinaryInteger<T>
    {
        var count = 0;
        var bracket = false;
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = int.CreateChecked(pattern[i]);
            if (c == '\\' && i + 1 < pattern.Length)
            {
                var next = int.CreateChecked(pattern[++i]);
                if (!bracket && syntax == UnixRegexSyntax.Basic && next == '(')
                    count++;
            }
            else if (bracket)
            {
                if (c == ']')
                    bracket = false;
                else if (c == '[' && i + 1 < pattern.Length && int.CreateChecked(pattern[i + 1]) is ':' or '.' or '=')
                {
                    var delimiter = int.CreateChecked(pattern[++i]);
                    while (i + 1 < pattern.Length && (int.CreateChecked(pattern[i]) != delimiter
                        || int.CreateChecked(pattern[i + 1]) != ']'))
                        i++;
                    i++;
                }
            }
            else if (c == '[')
            {
                bracket = true;
                if (i + 1 < pattern.Length && int.CreateChecked(pattern[i + 1]) == '^')
                    i++;
                if (i + 1 < pattern.Length && int.CreateChecked(pattern[i + 1]) == ']')
                    i++;
            }
            else if (syntax == UnixRegexSyntax.Extended && c == '(')
                count++;
        }
        return count;
    }
}
