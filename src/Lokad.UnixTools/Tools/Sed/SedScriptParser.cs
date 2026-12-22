using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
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
        SedProgramBuilder commands,
        CancellationToken cancellationToken,
        out SedScriptError errorMessage)
    {
        errorMessage = default;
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
                    cancellationToken,
                    out errorMessage))
            {
                continue;
            }

            if (errorMessage.Message.IsEmpty)
            {
                errorMessage = SedScriptError.Syntax(SedMessages.ErrorMissingScript);
            }

            return false;
        }

        return true;
    }

    private static bool TryParseCommand(
        SedScriptNode node,
        UnixRegexSyntax regexMode,
        SedRegexCache regexCache,
        SedProgramBuilder commands,
        CancellationToken cancellationToken,
        out SedScriptError errorMessage)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool TryParseTextCommand(
            string commandScript,
            SedSelector commandSelector,
            [NotNullWhen(true)] out SedCommand? parsedCommand)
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
            var action = commandScript[0] switch
            {
                'a' => SedTextAction.Append,
                'c' => SedTextAction.Change,
                _ => SedTextAction.Insert,
            };
            parsedCommand = new SedCommand.Text(commandSelector, action, text);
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

        errorMessage = default;
        var script = node.Script;
        var index = 0;
        var address = SedAddress.None;

        if (!TryParseAddress(script, ref index, out address))
        {
            return false;
        }

        SedRegex? startRegex = null;
        SedRegex? endRegex = null;
        if (address.Start.Kind == SedAddressTermKind.Regex
            && !regexCache.TryGet(address.Start.Pattern, regexMode, address.Start.Options, out startRegex, out errorMessage))
            return false;

        if (address.End.Kind == SedAddressTermKind.Regex
            && !regexCache.TryGet(address.End.Pattern, regexMode, address.End.Options, out endRegex, out errorMessage))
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
        if (commandText.Length > 0 && commandText[0] is not ('a' or 'c' or 'i' or 'w' or 'W' or 'r' or 'R' or 's'))
        {
            commandText = commandText.TrimEnd(ScriptWhitespace);
        }

        if (commandText.Length == 0)
        {
            errorMessage = SedScriptError.Syntax(SedMessages.ErrorMissingScript);
            return false;
        }

        var selector = new SedSelector(address, startRegex, endRegex, negated);
        if (node.IsGroup)
        {
            if (commandText != "{")
            {
                errorMessage = SedScriptError.Syntax(SedMessages.FormatUnsupportedCommand(commandText[0]));
                return false;
            }

            var groupIndex = commands.BeginGroup();
            foreach (var child in node.Children)
            {
                if (!TryParseCommand(
                        child,
                        regexMode,
                        regexCache,
                        commands,
                        cancellationToken,
                        out errorMessage))
                {
                    return false;
                }
            }
            commands.EndGroup(groupIndex, selector);

            return true;
        }

        if (commandText[0] is ':' or 'b' or 't' or 'T')
        {
            var label = commandText[1..].Trim(ScriptWhitespace);
            if (commandText[0] == ':' && (address.HasStart || negated || label.Length == 0))
            {
                errorMessage = SedScriptError.Syntax(Utf8Text.Encode("sed: invalid label\n"));
                return false;
            }
            if (commandText[0] == ':')
                commands.DefineLabel(label);
            else
                commands.Branch(selector, commandText[0] switch
                {
                    'b' => SedBranch.Always,
                    't' => SedBranch.IfSubstituted,
                    _ => SedBranch.IfNotSubstituted
                }, label);
            return true;
        }

        if (commandText[0] == 'l')
        {
            var offset = 1;
            while (offset < commandText.Length && IsScriptWhitespace(commandText[offset]))
                offset++;
            long? width = null;
            if (offset < commandText.Length)
            {
                if (!TryReadNumber(commandText, ref offset, out var length) || offset != commandText.Length)
                {
                    errorMessage = SedScriptError.Syntax(SedMessages.ErrorExtraCharactersAfterCommand);
                    return false;
                }
                width = length;
            }
            commands.Add(new SedCommand.ListLine(selector, width));
            return true;
        }

        if (commandText is "p" or "d" or "F" or "n" or "N" or "P" or "D" or "=" or "h" or "H" or "g" or "G" or "x" or "z")
        {
            var kind = commandText[0] switch
            {
                'p' => SedCommandKind.Print,
                'd' => SedCommandKind.Delete,
                'F' => SedCommandKind.FileName,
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
            commands.Add(new SedCommand.Simple(selector, kind));
            return true;
        }

        if (TryParseQuit(commandText, selector, out var quitCommand))
        {
            commands.Add(quitCommand);
            return true;
        }

        if (TryParseTextCommand(commandText, selector, out var command))
        {
            commands.Add(command);
            return true;
        }

        if (commandText[0] == 'y')
        {
            var offset = 2;
            if (commandText.Length < 4 || commandText[1] is '\\' or '\n' or > '\x7f'
                || !TryReadDelimitedSection(commandText, commandText[1], ref offset, false, out var from)
                || !TryReadDelimitedSection(commandText, commandText[1], ref offset, false, out var to)
                || offset != commandText.Length
                || !SedTranslation.TryCreate(from, to, regexCache.TextMode, commands.Memory, cancellationToken, out var translation))
            {
                errorMessage = SedScriptError.Syntax("sed: invalid transliteration or unequal string lengths\n"u8.ToArray());
                return false;
            }
            commands.Add(new SedCommand.Translate(selector, translation));
            return true;
        }

        if (commandText[0] is 'r' or 'R')
        {
            if (!commands.TryFile(commandText[1..], out var source, out errorMessage))
                return false;
            var action = commandText[0] == 'R' ? SedReadAction.AppendRecord : SedReadAction.AppendFile;
            if (address.Start is { Kind: SedAddressTermKind.LineNumber, Number: 0 } && !address.HasEnd)
            {
                action = SedReadAction.PrependFile;
                selector = selector with { Address = SedAddress.Single(SedAddressTerm.LineNumber(1, 0)) };
            }
            commands.Add(new SedCommand.Read(selector, source, action));
            return true;
        }

        if (commandText[0] is 'w' or 'W')
        {
            if (!commands.TryFile(commandText[1..], out var destination, out errorMessage))
                return false;
            commands.Add(new SedCommand.Write(selector, NamedOutput.BySpelling(destination), commandText[0] == 'W'));
            return true;
        }

        if (TryParseSubstitute(
                commandText,
                selector,
                commands,
                regexMode,
                regexCache,
                out command,
                out errorMessage))
        {
            commands.Add(command);
            return true;
        }

        if (errorMessage.Message.IsEmpty)
        {
            errorMessage = SedScriptError.Syntax(SedMessages.FormatUnsupportedCommand(commandText[0]));
        }

        return false;
    }

    private static bool TrySplitScript(
        string script,
        SedScriptBudget budget,
        CancellationToken cancellationToken,
        out IReadOnlyList<SedScriptNode> parsedSegments,
        out SedScriptError errorMessage)
    {
        errorMessage = default;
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

                return commandIndex < candidate.Length && candidate[commandIndex] is 'a' or 'c' or 'i' or 'w' or 'W' or 'r' or 'R' or 's';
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

        bool TrySkipDelimitedCommand(ref int index)
        {
            if (index + 1 >= script.Length)
            {
                return false;
            }

            var delimiter = script[index + 1];
            if (delimiter is '\\' or '\n')
            {
                return false;
            }

            var scan = index + 2;
            if (!TryScanDelimitedSection(script, delimiter, ref scan, isRegex: script[index] == 's', content: null))
            {
                return false;
            }

            if (!TryScanDelimitedSection(script, delimiter, ref scan, isRegex: false, content: null))
            {
                return false;
            }

            while (scan < script.Length && script[scan] != ';' && script[scan] != '\n')
            {
                if (script[index] == 's' && script[scan] == 'w')
                {
                    // A filename extends through the rest of the physical script line.
                    while (scan < script.Length && script[scan] != '\n')
                        scan++;
                    break;
                }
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

            if (c is 's' or 'y' && IsTextCommandPosition(index))
            {
                var scan = index;
                if (TrySkipDelimitedCommand(ref scan))
                {
                    index = scan;
                    continue;
                }
            }

            if (c is 'w' or 'W' or 'r' or 'R' && IsTextCommandPosition(index))
            {
                while (index + 1 < script.Length && script[index + 1] != '\n')
                    index++;
                continue;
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
                    errorMessage = SedScriptError.Failure(SedMessages.ErrorGroupNestingLimit);
                    return false;
                }
                if (!budget.TryReserveNode())
                {
                    errorMessage = SedScriptError.Failure(SedMessages.ErrorScriptComplexityLimit);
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
                    errorMessage = SedScriptError.Failure(SedMessages.ErrorScriptComplexityLimit);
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
                    errorMessage = SedScriptError.Syntax(SedMessages.ErrorExtraCharactersAfterCommand);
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
                errorMessage = SedScriptError.Failure(SedMessages.ErrorScriptComplexityLimit);
                return false;
            }
            start = index + 1;
        }

        if (!TryAddSegment(start, script.Length))
        {
            errorMessage = SedScriptError.Failure(SedMessages.ErrorScriptComplexityLimit);
            return false;
        }
        if (parentSegments.Count == 0)
        {
            return true;
        }

        errorMessage = SedScriptError.Syntax(SedMessages.ErrorUnterminatedGroup);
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

        if (zero && (index == script.Length || script[index] != 'r'))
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

            var ignoreCase = false;
            var multiline = false;
            while (index < script.Length && (script[index] is 'I' or 'M' || IsScriptWhitespace(script[index])))
            {
                ignoreCase |= script[index] == 'I';
                multiline |= script[index++] == 'M';
            }
            term = SedAddressTerm.Regex(pattern, new(ignoreCase, multiline));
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
        SedProgramBuilder commands,
        UnixRegexSyntax regexMode,
        SedRegexCache regexCache,
        [NotNullWhen(true)] out SedCommand? command,
        out SedScriptError errorMessage)
    {
        errorMessage = default;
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
        var ignoreCase = false;
        var multiline = false;
        var print = false;
        NamedOutput? target = null;
        long first = 0;
        while (index < script.Length)
        {
            var flag = script[index];
            if (first == 0 && char.IsAsciiDigit(flag))
            {
                if (!TryReadNumber(script, ref index, out first) || first == 0)
                {
                    errorMessage = SedScriptError.Syntax(Utf8Text.Encode("sed: invalid substitution occurrence\n"));
                    return false;
                }
                continue;
            }
            index++;
            if (flag == 'w')
            {
                if (!commands.TryFile(script[index..], out var file, out errorMessage))
                    return false;
                target = NamedOutput.BySpelling(file);
                break;
            }
            if (flag is 'i' or 'I')
                ignoreCase = true;
            else if (flag is 'm' or 'M')
                multiline = true;
            else if (flag == 'g' && !global)
                global = true;
            else if (flag == 'p' && !print)
                print = true;
            else if (!IsScriptWhitespace(flag))
            {
                errorMessage = SedScriptError.Syntax(Encoding.Latin1.GetBytes($"sed: unsupported substitution flag: {flag}\n"));
                return false;
            }
        }

        if (!regexCache.TryGet(pattern, regexMode, new(ignoreCase, multiline), out var regex, out errorMessage))
            return false;

        var maxBackreference = regex?.Captures ?? 9;
        if (!SedReplacement.TryParse(replacement, maxBackreference, regexCache.TextMode, out var template))
        {
            errorMessage = SedScriptError.Syntax(SedMessages.ErrorInvalidBackreference);
            return false;
        }

        command = new SedCommand.Substitute(
            selector,
            regex,
            template,
            new SubstitutionFlags(first == 0 ? 1 : first, global, print), target);
        return true;
    }

    private static bool TryParseQuit(string script, SedSelector selector, [NotNullWhen(true)] out SedCommand? command)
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
            command = new SedCommand.Quit(selector, silent, 0);
            return true;
        }

        if (!int.TryParse(rest, out var exitCode) || exitCode < 0)
        {
            return false;
        }

        command = new SedCommand.Quit(selector, silent, exitCode);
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
        if (!isRegex || !content.Contains('\\'))
            return success;

        // Work on the delimited script bytes (stored as Latin-1), before counting
        // groups. A decoded byte can itself be regex syntax, e.g. \x2e is dot.
        sb.Clear();
        for (var offset = 0; offset < content.Length; offset++)
        {
            if (content[offset] != '\\' || offset + 1 == content.Length)
            {
                sb.Append(content[offset]);
                continue;
            }

            var escape = content[++offset];
            if (escape == 'c' && offset + 1 == content.Length)
                return false;
            if (escape is 'a' or 'f' or 'n' or 'r' or 't' or 'v' or 'c' or 'x' or 'd' or 'o' or '\n')
                sb.Append((char)SedByteEscape.Decode(content, ref offset));
            else
                sb.Append('\\').Append(escape); // Keep regex escapes and doubled backslashes intact.
        }
        content = sb.ToString();
        return true;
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
                    // An escaped ampersand in a replacement remains literal,
                    // even when it also serves as the command delimiter.
                    if (!isRegex && delimiter == '&')
                        content?.Append('\\');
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
