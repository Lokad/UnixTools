using System;
using System.Text;

namespace Lokad.UnixTools.Examples;

internal static class PosixRegexDialect
{
    /// <summary>
    /// Translates a GNU BRE pattern to a PCRE pattern.
    /// </summary>
    internal static string TranslateBreToNet(string brePattern, bool gnuEscapes) =>
        TranslateBreToNet(brePattern, gnuEscapes, out _);

    internal static string TranslateBreToNet(string brePattern, bool gnuEscapes, out bool alternatives)
    {
        alternatives = false;
        var sb = new StringBuilder(brePattern.Length + brePattern.Length / 2);
        var openGroupCount = 0;
        var canQuantify = false;
        var afterGroupOpen = false;
        var i = 0;

        while (i < brePattern.Length)
        {
            var c = brePattern[i];

            if (c == '\\' && i + 1 < brePattern.Length)
            {
                var next = brePattern[i + 1];

                if (next == '(')
                {
                    openGroupCount++;
                    sb.Append('(');
                    canQuantify = false;
                    afterGroupOpen = true;
                    i += 2;
                    continue;
                }

                if (next == ')')
                {
                    if (openGroupCount > 0)
                    {
                        openGroupCount--;
                    }

                    sb.Append(')');
                    canQuantify = true;
                    afterGroupOpen = false;
                    i += 2;
                    continue;
                }

                if (next == '{')
                {
                    if (TryParseBreQuantifier(brePattern, i, out var end, out var netQuantifier))
                    {
                        sb.Append(netQuantifier);
                        canQuantify = false;
                    }
                    else
                    {
                        sb.Append("\\\\\\{");
                        canQuantify = true;
                        end = i + 2;
                    }

                    afterGroupOpen = false;
                    i = end;
                    continue;
                }

                if (next == '}')
                {
                    sb.Append("\\\\\\}");
                    canQuantify = true;
                    afterGroupOpen = false;
                    i += 2;
                    continue;
                }

                if (next >= '1' && next <= '9')
                {
                    sb.Append('\\');
                    sb.Append(next);
                    canQuantify = true;
                    afterGroupOpen = false;
                    i += 2;
                    continue;
                }

                alternatives |= next == '|';
                // In BRE, a star after a zero-width assertion is a literal star.
                canQuantify = !gnuEscapes || !IsGnuAssertion(next);
                if (gnuEscapes && TranslateGnuEscape(next) is { } translated)
                {
                    sb.Append(translated);
                }
                else if (IsBreEscapedMetaChar(next))
                {
                    sb.Append('\\');
                    sb.Append(next);
                }
                else
                {
                    sb.Append(next);
                }

                afterGroupOpen = false;
                i += 2;
                continue;
            }

            if (c == '\\')
            {
                sb.Append("\\\\");
                canQuantify = true;
                afterGroupOpen = false;
                i++;
                continue;
            }

            if (c == '^')
            {
                if (i == 0 || afterGroupOpen)
                {
                    sb.Append('^');
                    canQuantify = false;
                }
                else
                {
                    sb.Append("\\^");
                    canQuantify = true;
                }

                afterGroupOpen = false;
                i++;
                continue;
            }

            afterGroupOpen = false;

            if (c == '$')
            {
                if (IsBreDollarAnchor(brePattern, i))
                {
                    sb.Append('$');
                    canQuantify = false;
                }
                else
                {
                    sb.Append("\\$");
                    canQuantify = true;
                }

                i++;
                continue;
            }

            if (c == '*')
            {
                if (canQuantify)
                {
                    sb.Append('*');
                    canQuantify = false;
                }
                else
                {
                    sb.Append("\\*");
                    canQuantify = true;
                }

                i++;
                continue;
            }

            if (c == '[')
            {
                i = ScanBracketExpression(brePattern, i, sb, gnuEscapes);
                canQuantify = true;
                continue;
            }

            if (c == '.')
            {
                sb.Append('.');
                canQuantify = true;
                i++;
                continue;
            }

            if (c is '(' or ')' or '+' or '?' or '{' or '|')
            {
                sb.Append('\\');
                sb.Append(c);
                canQuantify = true;
                i++;
                continue;
            }

            sb.Append(c);
            canQuantify = true;
            i++;
        }

        return sb.ToString();
    }

    /// <summary>
    /// Translates a GNU ERE pattern to a PCRE pattern.
    /// </summary>
    internal static string TranslateEreToNet(string erePattern, bool gnuEscapes) =>
        TranslateEreToNet(erePattern, gnuEscapes, out _);

    internal static string TranslateEreToNet(string erePattern, bool gnuEscapes, out bool alternatives)
    {
        alternatives = false;
        var sb = new StringBuilder(erePattern.Length + erePattern.Length / 2);
        var openParenCount = 0;
        var i = 0;

        while (i < erePattern.Length)
        {
            var c = erePattern[i];

            if (c == '\\' && i + 1 < erePattern.Length)
            {
                var next = erePattern[i + 1];
                if (gnuEscapes && TranslateGnuEscape(next) is { } translated)
                {
                    sb.Append(translated);
                    // GNU ERE ignores stray repetition operators after an assertion.
                    if (IsGnuAssertion(next))
                    {
                        while (i + 2 < erePattern.Length && erePattern[i + 2] is '*' or '+' or '?')
                            i++;
                    }
                }
                else if (IsEreMetaChar(next))
                {
                    sb.Append('\\');
                    sb.Append(next);
                }
                else
                {
                    sb.Append(next);
                }

                i += 2;
                continue;
            }

            if (c == '\\')
            {
                sb.Append("\\\\");
                i++;
                continue;
            }

            if (c == '[')
            {
                i = ScanBracketExpression(erePattern, i, sb, gnuEscapes);
                continue;
            }

            if (c == '{')
            {
                if (TryParseEreQuantifier(erePattern, i, out var end))
                {
                    sb.Append(erePattern, i, end - i);
                    i = end;
                }
                else
                {
                    sb.Append("\\{");
                    i++;
                }

                continue;
            }

            if (c == '(')
            {
                openParenCount++;
                sb.Append('(');
                i++;
                continue;
            }

            if (c == ')')
            {
                if (openParenCount > 0)
                {
                    openParenCount--;
                    sb.Append(')');
                }
                else
                {
                    sb.Append("\\)");
                }

                i++;
                continue;
            }

            alternatives |= c == '|';
            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    // GNU grep in C.UTF-8 uses alphabetic characters, decimal digits and underscore
    // for words. Its whitespace excludes non-breaking spaces and U+0085. Spell out
    // these classes locally so other POSIX expressions keep their existing semantics.
    private const string WordCharacters = @"\p{Alphabetic}\p{Nd}_";
    private const string SpaceCharacters =
        @"\x09-\x0D\x20\x{1680}\x{2000}-\x{2006}\x{2008}-\x{200A}\x{2028}\x{2029}\x{205F}\x{3000}";
    private const string Word = "[" + WordCharacters + "]";
    private const string WordStart = "(?<!" + Word + ")(?=" + Word + ")";
    private const string WordEnd = "(?<=" + Word + ")(?!" + Word + ")";

    // Only the GNU extensions have special meaning here. Other PCRE escapes
    // such as \d must still match the literal letter.
    private static string? TranslateGnuEscape(char escape) => escape switch
    {
        'b' => "(?:" + WordStart + "|" + WordEnd + ")",
        'B' => "(?!" + WordStart + "|" + WordEnd + ")",
        'w' => Word,
        'W' => "[^" + WordCharacters + "]",
        's' => "[" + SpaceCharacters + "]",
        'S' => "[^" + SpaceCharacters + "]",
        '<' => WordStart,
        '>' => WordEnd,
        '`' => @"\A",
        '\'' => @"\z",
        _ => null
    };

    private static bool IsGnuAssertion(char escape) => escape is 'b' or 'B' or '<' or '>' or '`' or '\'';

    private static bool IsBreEscapedMetaChar(char c)
    {
        return c is '.' or '*' or '[' or '^' or '$' or '\\';
    }

    private static bool IsBreDollarAnchor(string pattern, int pos)
    {
        if (pos == pattern.Length - 1)
        {
            return true;
        }

        if (pos + 2 < pattern.Length && pattern[pos + 1] == '\\' && pattern[pos + 2] == ')')
        {
            return true;
        }

        return false;
    }

    private static bool TryParseBreQuantifier(string pattern, int start, out int end, out string netQuantifier)
    {
        end = start;
        netQuantifier = string.Empty;
        var i = start + 2;

        if (i >= pattern.Length || !char.IsAsciiDigit(pattern[i]))
        {
            return false;
        }

        var contentStart = i;

        while (i < pattern.Length && char.IsAsciiDigit(pattern[i]))
        {
            i++;
        }

        if (i >= pattern.Length)
        {
            return false;
        }

        if (pattern[i] == '\\' && i + 1 < pattern.Length && pattern[i + 1] == '}')
        {
            netQuantifier = "{" + pattern.Substring(contentStart, i - contentStart) + "}";
            end = i + 2;
            return true;
        }

        if (pattern[i] != ',')
        {
            return false;
        }

        i++;

        if (i >= pattern.Length)
        {
            return false;
        }

        if (pattern[i] == '\\' && i + 1 < pattern.Length && pattern[i + 1] == '}')
        {
            netQuantifier = "{" + pattern.Substring(contentStart, i - contentStart) + "}";
            end = i + 2;
            return true;
        }

        if (!char.IsAsciiDigit(pattern[i]))
        {
            return false;
        }

        while (i < pattern.Length && char.IsAsciiDigit(pattern[i]))
        {
            i++;
        }

        if (i >= pattern.Length)
        {
            return false;
        }

        if (pattern[i] != '\\' || i + 1 >= pattern.Length || pattern[i + 1] != '}')
        {
            return false;
        }

        netQuantifier = "{" + pattern.Substring(contentStart, i - contentStart) + "}";
        end = i + 2;
        return true;
    }

    private static bool IsEreMetaChar(char c)
    {
        return c is '.' or '*' or '+' or '?' or '(' or ')' or '[' or '{' or '|' or '^' or '$' or '\\';
    }

    private static bool TryParseEreQuantifier(string pattern, int start, out int end)
    {
        end = start;
        var i = start + 1;

        if (i >= pattern.Length || !char.IsAsciiDigit(pattern[i]))
        {
            return false;
        }

        while (i < pattern.Length && char.IsAsciiDigit(pattern[i]))
        {
            i++;
        }

        if (i >= pattern.Length)
        {
            return false;
        }

        if (pattern[i] == '}')
        {
            end = i + 1;
            return true;
        }

        if (pattern[i] != ',')
        {
            return false;
        }

        i++;

        if (i >= pattern.Length)
        {
            return false;
        }

        if (pattern[i] == '}')
        {
            end = i + 1;
            return true;
        }

        if (!char.IsAsciiDigit(pattern[i]))
        {
            return false;
        }

        while (i < pattern.Length && char.IsAsciiDigit(pattern[i]))
        {
            i++;
        }

        if (i >= pattern.Length || pattern[i] != '}')
        {
            return false;
        }

        end = i + 1;
        return true;
    }

    /// <summary>
    /// With no output, scans the full bracket expression without allocating.
    /// Translation preserves the existing fallback for classes not expanded here,
    /// which can return before the outer bracket closes. Unterminated scans reach the end.
    /// </summary>
    internal static int ScanBracketExpression(string pattern, int start, StringBuilder? output, bool gnuEscapes)
    {
        output?.Append('[');
        var i = start + 1;

        if (i < pattern.Length && pattern[i] == '^')
        {
            output?.Append('^');
            i++;
        }

        if (i < pattern.Length && pattern[i] == ']')
        {
            output?.Append(']');
            i++;
        }

        while (i < pattern.Length)
        {
            if (pattern[i] == ']')
            {
                output?.Append(']');
                return i + 1;
            }

            if (pattern[i] == '[' && i + 1 < pattern.Length && pattern[i + 1] == ':')
            {
                var classEnd = pattern.IndexOf(":]", i + 2, StringComparison.Ordinal);
                if (classEnd >= 0)
                {
                    // Delimiter scanning must skip even classes left to the regex backend.
                    if (output == null)
                    {
                        i = classEnd + 2;
                        continue;
                    }

                    var className = pattern.Substring(i + 2, classEnd - (i + 2));
                    var replacement = GetPosixClassExpansion(className);
                    if (replacement != null)
                    {
                        output.Append(replacement);
                        i = classEnd + 2;
                        continue;
                    }
                }
            }

            // GNU grep treats a backslash inside brackets as a literal character.
            if (gnuEscapes && pattern[i] == '\\')
                output?.Append('\\');
            output?.Append(pattern[i]);
            i++;
        }

        return i;
    }

    private static string? GetPosixClassExpansion(string className)
    {
        return className switch
        {
            "alpha" => "a-zA-Z",
            "digit" => "0-9",
            "lower" => "a-z",
            "upper" => "A-Z",
            "xdigit" => "0-9a-fA-F",
            "alnum" => "a-zA-Z0-9",
            "space" => " \\t\\n\\r\\f\\v",
            "blank" => " \\t",
            _ => null,
        };
    }
}
