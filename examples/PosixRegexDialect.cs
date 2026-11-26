using System;
using System.Text;

namespace Lokad.UnixTools.Examples;

internal static class PosixRegexDialect
{
    /// <summary>
    /// Translates a GNU BRE pattern to a .NET regex pattern.
    /// </summary>
    internal static string TranslateBreToNet(string brePattern)
    {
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

                if (IsBreEscapedMetaChar(next))
                {
                    sb.Append('\\');
                    sb.Append(next);
                }
                else
                {
                    sb.Append(next);
                }

                canQuantify = true;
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
                i = ScanBracketExpression(brePattern, i, sb);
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
    /// Translates a GNU ERE pattern to a .NET regex pattern.
    /// </summary>
    internal static string TranslateEreToNet(string erePattern)
    {
        var sb = new StringBuilder(erePattern.Length + erePattern.Length / 2);
        var openParenCount = 0;
        var i = 0;

        while (i < erePattern.Length)
        {
            var c = erePattern[i];

            if (c == '\\' && i + 1 < erePattern.Length)
            {
                var next = erePattern[i + 1];
                if (IsEreMetaChar(next))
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
                i = ScanBracketExpression(erePattern, i, sb);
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

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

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
    /// Translates supported POSIX character classes and leaves other syntax to the engine.
    /// </summary>
    private static int ScanBracketExpression(string pattern, int start, StringBuilder output)
    {
        output.Append('[');
        var i = start + 1;

        if (i < pattern.Length && pattern[i] == '^')
        {
            output.Append('^');
            i++;
        }

        if (i < pattern.Length && pattern[i] == ']')
        {
            output.Append(']');
            i++;
        }

        while (i < pattern.Length)
        {
            if (pattern[i] == ']')
            {
                output.Append(']');
                return i + 1;
            }

            if (pattern[i] == '[' && i + 1 < pattern.Length && pattern[i + 1] == ':')
            {
                var classEnd = pattern.IndexOf(":]", i + 2, StringComparison.Ordinal);
                if (classEnd >= 0)
                {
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

            output.Append(pattern[i]);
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
