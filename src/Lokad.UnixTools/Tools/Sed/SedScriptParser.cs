using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal static class SedScriptParser
{
    private const int MaxGroupNestingDepth = 64;
    private static readonly char[] ScriptWhitespace = [' ', '\t', '\n', '\r', '\v', '\f'];

    private static bool IsScriptWhitespace(char value) => char.IsAscii(value) && char.IsWhiteSpace(value);

    internal static bool TryParseScript(
        string script,
        UnixRegexSyntax regexMode,
        SedRegexCache regexCache,
        SedScriptBudget budget,
        List<SedCommand> commands,
        ref int selectorStateCount,
        CancellationToken cancellationToken,
        out ReadOnlyMemory<byte> errorMessage)
    {
        errorMessage = ReadOnlyMemory<byte>.Empty;
        if (!TrySplitScript(script, budget, cancellationToken, out var segments, out errorMessage))
        {
            return false;
        }

        foreach (var segment in segments)
        {
            if (TryParseCommand(
                    segment,
                    regexMode,
                    regexCache,
                    commands,
                    ref selectorStateCount,
                    cancellationToken,
                    out errorMessage))
            {
                continue;
            }

            if (errorMessage.IsEmpty)
            {
                errorMessage = SedMessages.ErrorMissingScript;
            }

            return false;
        }

        return true;
    }

    private static bool TryParseCommand(
        SedScriptNode node,
        UnixRegexSyntax regexMode,
        SedRegexCache regexCache,
        List<SedCommand> commands,
        ref int selectorStateCount,
        CancellationToken cancellationToken,
        out ReadOnlyMemory<byte> errorMessage)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool TryParseTextCommand(
            string commandScript,
            SedSelector commandSelector,
            out SedCommand parsedCommand)
        {
            parsedCommand = default;
            if (commandScript[0] is not ('a' or 'c' or 'i'))
            {
                return false;
            }

            if (commandScript.Length == 1)
            {
                return false;
            }

            var text = ParseTextCommandArgument(commandScript[1..]);
            parsedCommand = commandScript[0] switch
            {
                'a' => SedCommand.Append(commandSelector, text),
                'c' => SedCommand.Change(commandSelector, text),
                _ => SedCommand.Insert(commandSelector, text),
            };
            return true;
        }

        ReadOnlyMemory<byte> ParseTextCommandArgument(string argument)
        {
            var trimmed = argument.TrimStart(ScriptWhitespace);
            var explicitPosixLine = trimmed.StartsWith("\\\n", StringComparison.Ordinal);
            var text = explicitPosixLine
                ? trimmed[2..]
                : argument.Length > 0 && argument[0] == '\\'
                    ? argument[1..]
                    : trimmed;

            var decoded = DecodeTextCommandEscapes(text);
            return decoded.Length > 0 || explicitPosixLine
                ? Encoding.Latin1.GetBytes(decoded + "\n")
                : ReadOnlyMemory<byte>.Empty;
        }

        string DecodeTextCommandEscapes(string text)
        {
            var sb = new StringBuilder(text.Length);
            for (var textIndex = 0; textIndex < text.Length; textIndex++)
            {
                var c = text[textIndex];
                if (c == '\\'
                    && textIndex + 1 < text.Length
                    && text[textIndex + 1] is 'n' or '\n')
                {
                    sb.Append('\n');
                    textIndex++;
                    continue;
                }

                sb.Append(c);
            }

            return sb.ToString();
        }

        errorMessage = ReadOnlyMemory<byte>.Empty;
        var script = node.Script;
        var index = 0;
        var address = SedAddress.None;

        if (!TryParseAddress(script, ref index, out address))
        {
            return false;
        }

        IUnixCompiledRegex? startRegex = null;
        IUnixCompiledRegex? endRegex = null;
        if (address.Start.Kind == SedAddressTermKind.Regex
            && !regexCache.TryGet(address.Start.Pattern, regexMode, out startRegex, out errorMessage))
            return false;

        if (address.End.Kind == SedAddressTermKind.Regex
            && !regexCache.TryGet(address.End.Pattern, regexMode, out endRegex, out errorMessage))
            return false;

        while (index < script.Length && IsScriptWhitespace(script[index]))
        {
            index++;
        }

        var negated = false;
        if (index < script.Length && script[index] == '!')
        {
            negated = true;
            index++;
            while (index < script.Length && IsScriptWhitespace(script[index]))
            {
                index++;
            }
        }

        var commandText = script[index..].TrimStart(ScriptWhitespace);
        if (commandText.Length > 0 && commandText[0] is not ('a' or 'c' or 'i'))
        {
            commandText = commandText.TrimEnd(ScriptWhitespace);
        }

        if (commandText.Length == 0)
        {
            errorMessage = SedMessages.ErrorMissingScript;
            return false;
        }

        if (node.IsGroup)
        {
            if (commandText != "{")
            {
                errorMessage = SedMessages.FormatUnsupportedCommand(commandText[0]);
                return false;
            }

            var groupIndex = commands.Count;
            commands.Add(SedCommand.Control(SedCommandKind.Group, new SedSelector(
                address,
                startRegex,
                endRegex,
                negated,
                selectorStateCount++), string.Empty));
            foreach (var child in node.Children)
            {
                if (!TryParseCommand(
                        child,
                        regexMode,
                        regexCache,
                        commands,
                        ref selectorStateCount,
                        cancellationToken,
                        out errorMessage))
                {
                    return false;
                }
            }
            commands[groupIndex] = commands[groupIndex].WithTarget(commands.Count);

            return true;
        }

        var selector = new SedSelector(
            address,
            startRegex,
            endRegex,
            negated,
            selectorStateCount++);

        if (commandText[0] is ':' or 'b' or 't' or 'T')
        {
            var label = commandText[1..].Trim(ScriptWhitespace);
            if (commandText[0] == ':' && (address.HasStart || negated || label.Length == 0))
            {
                errorMessage = Utf8Text.Encode("sed: invalid label\n");
                return false;
            }
            var kind = commandText[0] switch
            {
                ':' => SedCommandKind.Label,
                'b' => SedCommandKind.Branch,
                't' => SedCommandKind.BranchIfSubstituted,
                _ => SedCommandKind.BranchIfNotSubstituted
            };
            commands.Add(SedCommand.Control(kind, selector, label));
            return true;
        }

        if (commandText is "n" or "N" or "P" or "D" or "=" or "h" or "H" or "g" or "G" or "x" or "z")
        {
            var kind = commandText[0] switch
            {
                '=' => SedCommandKind.LineNumber,
                'h' => SedCommandKind.Hold,
                'H' => SedCommandKind.AppendHold,
                'g' => SedCommandKind.Get,
                'G' => SedCommandKind.AppendGet,
                'x' => SedCommandKind.Exchange,
                'z' => SedCommandKind.Clear,
                'n' => SedCommandKind.Next,
                'N' => SedCommandKind.AppendNext,
                'P' => SedCommandKind.PrintFirst,
                _ => SedCommandKind.DeleteFirst
            };
            commands.Add(SedCommand.Control(kind, selector, string.Empty));
            return true;
        }

        if (commandText == "p")
        {
            commands.Add(SedCommand.Print(selector));
            return true;
        }

        if (commandText == "d")
        {
            commands.Add(SedCommand.Delete(selector));
            return true;
        }

        if (commandText == "l")
        {
            commands.Add(SedCommand.List(selector));
            return true;
        }

        if (TryParseQuit(commandText, selector, out var quitCommand))
        {
            commands.Add(quitCommand);
            return true;
        }

        SedCommand command;
        if (TryParseTextCommand(commandText, selector, out command))
        {
            commands.Add(command);
            return true;
        }

        if (TryParseSubstitute(
                commandText,
                selector,
                regexMode,
                regexCache,
                out command,
                out errorMessage))
        {
            commands.Add(command);
            return true;
        }

        if (errorMessage.IsEmpty)
        {
            errorMessage = SedMessages.FormatUnsupportedCommand(commandText[0]);
        }

        return false;
    }

    private static bool TrySplitScript(
        string script,
        SedScriptBudget budget,
        CancellationToken cancellationToken,
        out IReadOnlyList<SedScriptNode> parsedSegments,
        out ReadOnlyMemory<byte> errorMessage)
    {
        errorMessage = ReadOnlyMemory<byte>.Empty;
        var rootSegments = new List<SedScriptNode>();
        parsedSegments = rootSegments;
        var currentSegments = rootSegments;
        var parentSegments = new Stack<List<SedScriptNode>>();
        var start = 0;

        bool TryAddSegment(int segmentStart, int segmentEnd)
        {
            // Empty separators consume no node allowance. Reserve before copying text
            // or building nodes and their command selectors.
            if (script.AsSpan(segmentStart, segmentEnd - segmentStart).Trim(ScriptWhitespace).IsEmpty)
                return true;
            if (!budget.TryReserveNode())
                return false;
            var segment = script[segmentStart..segmentEnd].TrimStart(ScriptWhitespace);
            if (!IsTextCommandSegment(segment))
            {
                segment = segment.TrimEnd(ScriptWhitespace);
            }

            if (segment.Length > 0)
            {
                currentSegments.Add(new SedScriptNode(
                    segment,
                    isGroup: false,
                    Array.Empty<SedScriptNode>()));
            }
            return true;

            bool IsTextCommandSegment(string candidate)
            {
                var commandIndex = 0;
                if (!TryParseAddress(candidate, ref commandIndex, out _))
                {
                    return false;
                }

                while (commandIndex < candidate.Length && IsScriptWhitespace(candidate[commandIndex]))
                {
                    commandIndex++;
                }

                if (commandIndex < candidate.Length && candidate[commandIndex] == '!')
                {
                    commandIndex++;
                    while (commandIndex < candidate.Length && IsScriptWhitespace(candidate[commandIndex]))
                    {
                        commandIndex++;
                    }
                }

                return commandIndex < candidate.Length && candidate[commandIndex] is 'a' or 'c' or 'i';
            }
        }

        void StartGroup(int segmentStart, int segmentEnd)
        {
            var segment = script[segmentStart..segmentEnd].Trim(ScriptWhitespace);
            var children = new List<SedScriptNode>();
            currentSegments.Add(new SedScriptNode(segment, isGroup: true, children));
            parentSegments.Push(currentSegments);
            currentSegments = children;
        }

        bool IsRegexAddressPosition(int index)
        {
            var scan = index - 1;
            while (scan >= start && IsScriptWhitespace(script[scan]))
            {
                scan--;
            }

            return scan < start || script[scan] == ',';
        }

        bool TrySkipSubstitute(ref int index)
        {
            if (index + 1 >= script.Length)
            {
                return false;
            }

            var delimiter = script[index + 1];
            if (delimiter == '\\' || delimiter == ';' || delimiter == '\n' || IsScriptWhitespace(delimiter))
            {
                return false;
            }

            var scan = index + 2;
            if (!TryScanDelimitedSection(script, delimiter, ref scan, isRegex: true, content: null))
            {
                return false;
            }

            if (!TryScanDelimitedSection(script, delimiter, ref scan, isRegex: false, content: null))
            {
                return false;
            }

            while (scan < script.Length && script[scan] != ';' && script[scan] != '\n')
            {
                scan++;
            }

            index = scan - 1;
            return true;
        }

        var commandPositionSegmentStart = -1;
        var commandPosition = -1;

        bool IsTextCommandPosition(int index) => GetCommandPosition() == index;

        int GetCommandPosition()
        {
            if (commandPositionSegmentStart == start)
            {
                return commandPosition;
            }

            commandPositionSegmentStart = start;
            var scan = start;
            if (!TryParseAddress(script, ref scan, out _))
            {
                commandPosition = -1;
                return commandPosition;
            }

            while (scan < script.Length && IsScriptWhitespace(script[scan]))
            {
                scan++;
            }

            if (scan < script.Length && script[scan] == '!')
            {
                scan++;
                while (scan < script.Length && IsScriptWhitespace(script[scan]))
                {
                    scan++;
                }
            }

            commandPosition = scan;
            return commandPosition;
        }

        for (var index = 0; index < script.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var c = script[index];
            // An address may use \delimiter...delimiter; its punctuation is not script syntax.
            if (c is '/' or '\\' && IsRegexAddressPosition(index))
            {
                var scan = index;
                if (TryReadRegexAddressDelimiter(script, ref scan, out var delimiter)
                    && TryScanDelimitedSection(script, delimiter, ref scan, isRegex: true, content: null))
                {
                    index = scan - 1;
                    continue;
                }
            }

            if (c == '\\' && index + 1 < script.Length)
            {
                index++;
                continue;
            }

            if (c == 's' && IsTextCommandPosition(index))
            {
                var scan = index;
                if (TrySkipSubstitute(ref scan))
                {
                    index = scan;
                    continue;
                }
            }

            if ((c == 'a' || c == 'c' || c == 'i') && IsTextCommandPosition(index))
            {
                var scan = index + 1;
                while (scan < script.Length && script[scan] != '\n')
                {
                    scan++;
                }

                while (scan < script.Length && scan > index && script[scan - 1] == '\\')
                {
                    scan++;
                    while (scan < script.Length && script[scan] != '\n')
                    {
                        scan++;
                    }
                }

                index = scan - 1;
                continue;
            }

            if (c == '{')
            {
                if (parentSegments.Count >= MaxGroupNestingDepth)
                {
                    errorMessage = SedMessages.ErrorGroupNestingLimit;
                    return false;
                }
                if (!budget.TryReserveNode())
                {
                    errorMessage = SedMessages.ErrorScriptComplexityLimit;
                    return false;
                }
                StartGroup(start, index + 1);
                start = index + 1;
                continue;
            }

            if (c == '}' && parentSegments.Count > 0)
            {
                if (!TryAddSegment(start, index))
                {
                    errorMessage = SedMessages.ErrorScriptComplexityLimit;
                    return false;
                }
                currentSegments = parentSegments.Pop();
                start = index + 1;

                var next = start;
                while (next < script.Length && script[next] is ' ' or '\t')
                {
                    next++;
                }

                if (next < script.Length && script[next] is not ('}' or ';' or '\n'))
                {
                    errorMessage = SedMessages.ErrorExtraCharactersAfterCommand;
                    return false;
                }

                continue;
            }

            if (c != ';' && c != '\n')
            {
                continue;
            }

            if (!TryAddSegment(start, index))
            {
                errorMessage = SedMessages.ErrorScriptComplexityLimit;
                return false;
            }
            start = index + 1;
        }

        if (!TryAddSegment(start, script.Length))
        {
            errorMessage = SedMessages.ErrorScriptComplexityLimit;
            return false;
        }
        if (parentSegments.Count == 0)
        {
            return true;
        }

        errorMessage = SedMessages.ErrorUnterminatedGroup;
        return false;
    }

    private static bool TryParseAddress(string script, ref int index, out SedAddress address)
    {
        address = SedAddress.None;
        if (index >= script.Length)
        {
            return true;
        }

        if (!TryParseAddressTerm(script, ref index, out var startTerm))
        {
            return false;
        }

        if (startTerm.Kind == SedAddressTermKind.None)
        {
            return true;
        }

        var zero = startTerm is { Kind: SedAddressTermKind.LineNumber, Number: 0 };
        while (index < script.Length && IsScriptWhitespace(script[index]))
            index++;
        if (index < script.Length && script[index] == ',')
        {
            index++;
            while (index < script.Length && IsScriptWhitespace(script[index]))
                index++;
            SedAddressTerm endTerm;
            if (index < script.Length && script[index] is '+' or '~')
            {
                var relative = script[index++] == '+';
                if (!TryReadNumber(script, ref index, out var count) || !relative && count == 0)
                    return false;
                endTerm = relative ? SedAddressTerm.Relative(count) : SedAddressTerm.NextMultiple(count);
            }
            else if (!TryParseAddressTerm(script, ref index, out endTerm) ||
                     endTerm.Kind == SedAddressTermKind.None)
                return false;
            if (zero && endTerm.Kind != SedAddressTermKind.Regex)
                return false;

            address = SedAddress.Range(startTerm, endTerm);
            return true;
        }

        if (zero)
            return false;
        address = SedAddress.Single(startTerm);
        return true;
    }

    private static bool TryParseAddressTerm(string script, ref int index, out SedAddressTerm term)
    {
        term = SedAddressTerm.None;
        if (index >= script.Length)
        {
            return true;
        }

        if (script[index] is '/' or '\\')
        {
            if (!TryReadRegexAddressDelimiter(script, ref index, out var delimiter)
                || !TryReadDelimitedSection(script, delimiter, ref index, isRegex: true, out var pattern))
            {
                return false;
            }

            term = SedAddressTerm.Regex(pattern);
            return true;
        }

        if (script[index] == '$')
        {
            index++;
            term = SedAddressTerm.LastLine();
            return true;
        }

        if (!char.IsAsciiDigit(script[index]))
            return true;
        if (!TryReadNumber(script, ref index, out var number))
            return false;
        long step = 0;
        if (index < script.Length && script[index] == '~')
        {
            index++;
            if (!TryReadNumber(script, ref index, out step))
                return false;
        }
        term = SedAddressTerm.LineNumber(number, step);
        return true;
    }

    private static bool TryReadNumber(string script, ref int index, out long value)
    {
        var start = index;
        while (index < script.Length && char.IsAsciiDigit(script[index]))
            index++;
        return long.TryParse(script.AsSpan(start, index - start), out value);
    }

    private static bool TryParseSubstitute(
        string script,
        SedSelector selector,
        UnixRegexSyntax regexMode,
        SedRegexCache regexCache,
        out SedCommand command,
        out ReadOnlyMemory<byte> errorMessage)
    {
        errorMessage = ReadOnlyMemory<byte>.Empty;
        command = default;
        if (script.Length < 3 || script[0] != 's')
        {
            return false;
        }

        var index = 1;
        var delimiter = script[index];
        if (delimiter == '\\')
        {
            return false;
        }

        index++;
        if (!TryReadDelimitedSection(script, delimiter, ref index, isRegex: true, out var pattern))
        {
            return false;
        }

        if (!TryReadDelimitedSection(script, delimiter, ref index, isRegex: false, out var replacement))
        {
            return false;
        }

        var global = false;
        var print = false;
        long first = 0;
        while (index < script.Length)
        {
            var flag = script[index];
            if (first == 0 && char.IsAsciiDigit(flag))
            {
                if (!TryReadNumber(script, ref index, out first) || first == 0)
                {
                    errorMessage = Utf8Text.Encode("sed: invalid substitution occurrence\n");
                    return false;
                }
                continue;
            }
            index++;
            if (flag == 'g' && !global)
                global = true;
            else if (flag == 'p' && !print)
                print = true;
            else if (!IsScriptWhitespace(flag))
            {
                errorMessage = Encoding.Latin1.GetBytes($"sed: unsupported substitution flag: {flag}\n");
                return false;
            }
        }

        if (!regexCache.TryGet(pattern, regexMode, out var regex, out errorMessage))
            return false;

        var maxBackreference = CountCaptureGroups(pattern, regexMode);
        if (!TryNormalizeReplacement(replacement, maxBackreference, out var normalizedReplacement))
        {
            errorMessage = SedMessages.ErrorInvalidBackreference;
            return false;
        }

        command = SedCommand.Substitute(
            selector,
            regex,
            Encoding.Latin1.GetBytes(normalizedReplacement),
            new SubstitutionFlags(first == 0 ? 1 : first, global, print));
        return true;
    }

    private static bool TryParseQuit(string script, SedSelector selector, out SedCommand command)
    {
        command = default;
        if (script[0] is not ('q' or 'Q'))
        {
            return false;
        }

        var silent = script[0] == 'Q';
        var rest = script[1..].Trim(ScriptWhitespace);
        if (rest.Length == 0)
        {
            command = SedCommand.Quit(selector, silent, 0);
            return true;
        }

        if (!int.TryParse(rest, out var exitCode) || exitCode < 0)
        {
            return false;
        }

        command = SedCommand.Quit(selector, silent, exitCode);
        return true;
    }

    private static int CountCaptureGroups(string pattern, UnixRegexSyntax regexMode)
    {
        var count = 0;
        var inBracket = false;

        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];

            if (c == '\\' && i + 1 < pattern.Length)
            {
                var next = pattern[i + 1];
                if (!inBracket && regexMode == UnixRegexSyntax.Basic && next == '(')
                {
                    count++;
                }

                i++;
                continue;
            }

            if (c == '[' && !inBracket)
            {
                inBracket = true;
                continue;
            }

            if (c == ']' && inBracket)
            {
                inBracket = false;
                continue;
            }

            if (!inBracket && regexMode == UnixRegexSyntax.Extended && c == '(')
            {
                count++;
            }
        }

        return count;
    }

    private static bool TryNormalizeReplacement(string replacement, int maxBackreference, out string normalizedReplacement)
    {
        var sb = new StringBuilder(replacement.Length);

        for (var i = 0; i < replacement.Length; i++)
        {
            var c = replacement[i];
            if (c == '\\' && i + 1 < replacement.Length)
            {
                var next = replacement[i + 1];
                if (next >= '1' && next <= '9')
                {
                    var reference = next - '0';
                    if (reference > maxBackreference)
                    {
                        normalizedReplacement = string.Empty;
                        return false;
                    }

                    sb.Append('$');
                    sb.Append(next);
                    i++;
                    continue;
                }

                if (next == '$')
                {
                    sb.Append("$$");
                    i++;
                    continue;
                }

                if (next == 'n')
                {
                    sb.Append('\n');
                    i++;
                    continue;
                }

                sb.Append(next);
                i++;
                continue;
            }

            if (c == '$')
            {
                sb.Append("$$");
                continue;
            }

            if (c == '&')
            {
                sb.Append("$0");
                continue;
            }

            sb.Append(c);
        }

        normalizedReplacement = sb.ToString();
        return true;
    }

    private static bool TryReadRegexAddressDelimiter(string script, ref int index, out char delimiter)
    {
        delimiter = script[index];
        if (delimiter == '/')
        {
            index++;
            return true;
        }

        if (delimiter != '\\' || index + 1 >= script.Length || script[index + 1] == '\n')
        {
            return false;
        }

        delimiter = script[index + 1];
        index += 2;
        return true;
    }

    private static bool TryReadDelimitedSection(
        string script, char delimiter, ref int index, bool isRegex, out string content)
    {
        var sb = new StringBuilder();
        var success = TryScanDelimitedSection(script, delimiter, ref index, isRegex, sb);
        content = success ? sb.ToString() : string.Empty;
        return success;
    }

    private static bool TryScanDelimitedSection(
        string script, char delimiter, ref int index, bool isRegex, StringBuilder? content)
    {
        // Script splitting scans without allocating output. Pattern reading uses the same boundaries.
        var bracketEnd = index;
        while (index < script.Length)
        {
            var c = script[index];
            if (index >= bracketEnd)
            {
                if (c == delimiter)
                {
                    index++;
                    return true;
                }

                if (isRegex && c == '[')
                {
                    bracketEnd = ScanBracketExpression(script, index);
                    if (content == null)
                    {
                        index = bracketEnd;
                        continue;
                    }

                    // Ignore delimiters inside brackets, but still decode their escapes below.
                }
            }

            if (c == '\\' && index + 1 < script.Length)
            {
                var next = script[index + 1];
                if (next == delimiter)
                {
                    content?.Append(delimiter);
                    index += 2;
                    continue;
                }

                content?.Append(c);
                content?.Append(next);
                index += 2;
                continue;
            }

            content?.Append(c);
            index++;
        }

        return false;

        static int ScanBracketExpression(string pattern, int start)
        {
            var index = start + 1;
            if (index < pattern.Length && pattern[index] == '^')
                index++;
            if (index < pattern.Length && pattern[index] == ']')
                index++;

            for (; index < pattern.Length; index++)
            {
                if (pattern[index] == ']')
                    return index + 1;
                if (pattern[index] == '[' && index + 1 < pattern.Length && pattern[index + 1] == ':')
                {
                    var classEnd = pattern.IndexOf(":]", index + 2, StringComparison.Ordinal);
                    if (classEnd >= 0)
                        index = classEnd + 1;
                }
            }
            return index;
        }
    }

    private sealed class SedScriptNode(
        string script,
        bool isGroup,
        IReadOnlyList<SedScriptNode> children)
    {
        internal string Script { get; } = script;

        internal bool IsGroup { get; } = isGroup;

        internal IReadOnlyList<SedScriptNode> Children { get; } = children;
    }
}
