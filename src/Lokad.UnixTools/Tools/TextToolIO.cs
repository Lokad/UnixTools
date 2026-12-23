using Lokad.UnixTools.Hosting.Memory;
using System;
using System.Buffers;
using System.IO;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Cli;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Controls which ASCII whitespace differences a line comparison ignores.</summary>
internal enum TextWhitespaceComparison
{
    Exact,
    IgnoreTabExpansion,
    IgnoreTrailing,
    IgnoreChange,
    IgnoreAll
}

/// <summary>Compares text records in place. Case and tab comparisons decode UTF-8.</summary>
internal sealed class DelimitedRecordEqualityComparer(
    TextWhitespaceComparison whitespaceComparison,
    bool stripTrailingCr,
    bool ignoreCase,
    int tabSize) : IEqualityComparer<DelimitedRecord>
{
    public static DelimitedRecordEqualityComparer Instance { get; } =
        new(TextWhitespaceComparison.Exact, stripTrailingCr: false, ignoreCase: false, tabSize: 8);

    public bool Equals(DelimitedRecord left, DelimitedRecord right)
    {
        // GNU diff's whitespace options also ignore a missing final LF when the
        // line contents match. Actual changes still retain newline diagnostics.
        if (whitespaceComparison is TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTabExpansion
            && left.HasTerminator != right.HasTerminator)
            return false;

        var leftContent = GetComparisonContent(left);
        var rightContent = GetComparisonContent(right);
        if (!ignoreCase && whitespaceComparison is TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTrailing)
            return leftContent.SequenceEqual(rightContent);

        var leftIndex = new Cursor();
        var rightIndex = new Cursor();
        while (true)
        {
            var leftValue = ReadComparisonValue(leftContent, ref leftIndex);
            var rightValue = ReadComparisonValue(rightContent, ref rightIndex);
            if (leftValue != rightValue)
                return false;
            if (leftValue < 0)
                return true;
        }
    }

    public int GetHashCode(DelimitedRecord record)
    {
        var hash = new HashCode();
        var content = GetComparisonContent(record);
        if (whitespaceComparison is TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTabExpansion)
            hash.Add(record.HasTerminator);
        if (!ignoreCase && whitespaceComparison is TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTrailing)
        {
            hash.AddBytes(content);
        }
        else
        {
            var index = new Cursor();
            long value;
            while ((value = ReadComparisonValue(content, ref index)) >= 0)
                hash.Add(value);
        }
        return hash.ToHashCode();
    }

    /// <summary>Returns the line as displayed, stripping one CR only before an input LF.</summary>
    public ReadOnlyMemory<byte> GetLineContent(DelimitedRecord record) =>
        stripTrailingCr && record.HasTerminator && !record.Content.IsEmpty
        && record.Content.Span[^1] == (byte)'\r'
            ? record.Content[..^1]
            : record.Content;

    private ReadOnlySpan<byte> GetComparisonContent(DelimitedRecord record)
    {
        var content = GetLineContent(record).Span;
        if (whitespaceComparison is not (TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTabExpansion))
        {
            while (!content.IsEmpty && AsciiByte.IsPosixWhitespace(content[^1]))
                content = content[..^1];
        }
        return content;
    }

    public bool IsBlank(DelimitedRecord record) => GetComparisonContent(record).IsEmpty;

    private struct Cursor
    {
        public int Index;
        public long Column;
    }

    private long ReadComparisonValue(ReadOnlySpan<byte> content, ref Cursor cursor)
    {
        if (whitespaceComparison == TextWhitespaceComparison.IgnoreTabExpansion)
        {
            if (cursor.Index == content.Length)
                return -1;
            var next = content[cursor.Index];
            if (next is (byte)' ' or (byte)'\t')
            {
                // A run compares and hashes as a single width, even for very
                // large tab stops. Keep it outside the range of scalar/byte tokens.
                var start = cursor.Column;
                do
                {
                    cursor.Column += content[cursor.Index++] == '\t' ? tabSize - cursor.Column % tabSize : 1;
                } while (cursor.Index < content.Length && content[cursor.Index] is (byte)' ' or (byte)'\t');
                return 0x110100L + cursor.Column - start;
            }
            if (next >= 0x80)
            {
                if (Rune.DecodeFromUtf8(content[cursor.Index..], out var scalar, out var length) == OperationStatus.Done)
                {
                    cursor.Column += TextDisplayWidth.GetWidth(scalar);
                    cursor.Index += length;
                    return ignoreCase ? Rune.ToLowerInvariant(scalar).Value : scalar.Value;
                }
                cursor.Column++;
                cursor.Index++;
                return 0x110000 + next;
            }
            cursor.Column = next switch
            {
                (byte)'\r' => 0,
                (byte)'\b' => Math.Max(0, cursor.Column - 1),
                _ => cursor.Column + 1
            };
        }
        ref var index = ref cursor.Index;
        while (index < content.Length)
        {
            var value = content[index++];
            if (ignoreCase && value >= 0x80)
            {
                if (Rune.DecodeFromUtf8(content[(index - 1)..], out var rune, out var length) != OperationStatus.Done)
                    return 0x110000 + value; // Malformed bytes are distinct from every scalar.
                index += length - 1;
                return Rune.ToLowerInvariant(rune).Value;
            }
            if (whitespaceComparison is TextWhitespaceComparison.Exact or TextWhitespaceComparison.IgnoreTrailing or TextWhitespaceComparison.IgnoreTabExpansion
                || !AsciiByte.IsPosixWhitespace(value))
                return ignoreCase ? AsciiByte.ToLowerAscii(value) : value;
            if (whitespaceComparison == TextWhitespaceComparison.IgnoreAll)
                continue;

            while (index < content.Length && AsciiByte.IsPosixWhitespace(content[index]))
                index++;
            return (byte)' ';
        }
        return -1;
    }
}

internal enum DiffInputMode
{
    DetectBinary,
    ForceText,
    CompareBytes
}

internal enum ComparisonMessage
{
    Identical,
    Different,
    BinaryDifference
}

/// <summary>Controls whether an input-opening failure is written to standard error.</summary>
internal enum TextInputErrorMode
{
    Report,
    // diff -N accepts one confirmed absent path in a pair of operands.
    EmptyMissing,
    Suppress
}

/// <summary>Identifies the relation between two byte streams, or an incomplete comparison.</summary>
internal enum ByteComparisonKind
{
    Incomplete,
    Equal,
    Different,
    LeftEndOfFile,
    RightEndOfFile
}

/// <summary>Retains a provider failure and the input it concerns.</summary>
internal readonly record struct TextInputFailure(TextInput Input, OperationError Error);

/// <summary>
/// Describes a byte comparison independently of read errors and output closure or failure.
/// Positions are used for first-difference and EOF diagnostics; line numbers are tracked
/// only in first-difference mode. A read error makes the comparison incomplete.
/// </summary>
internal readonly record struct ByteComparisonResult(
    ByteComparisonKind Kind,
    long ByteOffset,
    long LineNumber,
    TextInputFailure? ReadError,
    DescriptorWriteResult Output)
{
    internal (byte Left, byte Right)? FirstDifference { get; init; }
    internal bool EndsWithNewline { get; init; }
}

internal readonly record struct ByteComparisonRange(long SkipLeft, long SkipRight, long Limit)
{
    public static ByteComparisonRange Entire => new(0, 0, long.MaxValue);
}

/// <summary>Shared input and byte-formatting helpers for Unix text-relation tools.</summary>
internal static class TextToolIO
{
    /// <summary>Reads a complete Unicode scalar from a byte-valued unknown short option.</summary>
    public static bool TryReadUnicodeShortOption(CommandLineOptionItem item, CommandLineOptionParser parser, out Rune rune)
    {
        rune = default;
        if (item.Kind != CommandLineOptionKind.ShortOption || item.ShortName < 0x80)
            return false;
        parser.TryReadShortGroupRemainder(out var remainder);
        Span<byte> bytes = stackalloc byte[4];
        bytes[0] = item.ShortName;
        var length = Math.Min(3, remainder.Bytes.Length);
        remainder.Bytes.Span[..length].CopyTo(bytes[1..]);
        return Rune.DecodeFromUtf8(bytes[..(length + 1)], out rune, out _) == OperationStatus.Done;
    }

    private static bool TakesValue(IReadOnlyList<(char? Short, string? Long)> valueOptions, char? shortName, ReadOnlySpan<char> longName)
    {
        // Called for every letter in a short option group. Enumerating
        // through the interface would allocate one enumerator per letter.
        for (var index = 0; index < valueOptions.Count; index++)
        {
            var option = valueOptions[index];
            if (shortName.HasValue ? option.Short == shortName : option.Long != null && longName.SequenceEqual(option.Long))
                return true;
        }
        return false;
    }

    /// <summary>Preserves an attached '=' for options with required arguments.</summary>
    internal static bool TryGetUnixArguments(CommandInvocation invocation,
        IReadOnlyList<(char? Short, string? Long)> valueOptions,
        out IReadOnlyList<string> decoded, out ReadOnlyMemory<byte> error)
    {
        if (!invocation.TryGetTextArguments(out decoded, out error))
            return false;
        return TryPreserveAttachedEquals(invocation, decoded, valueOptions, out decoded, out error);
    }

    /// <summary>Apply after command-specific expansion and only to words eligible for option parsing.</summary>
    internal static bool TryPreserveAttachedEquals(CommandInvocation invocation, IReadOnlyList<string> words,
        IReadOnlyList<(char? Short, string? Long)> valueOptions,
        out IReadOnlyList<string> decoded, out ReadOnlyMemory<byte> error) =>
        TryNormalizeOptions(invocation, words, valueOptions, plusCountOption: null, out decoded, out error);

    /// <summary>Normalize attached values and historical +N before tokenization removes --.</summary>
    internal static bool TryNormalizeOptions(CommandInvocation invocation, IReadOnlyList<string> words,
        IReadOnlyList<(char? Short, string? Long)> valueOptions, char? plusCountOption,
        out IReadOnlyList<string> decoded, out ReadOnlyMemory<byte> error)
    {
        decoded = words;
        error = default;
        // Lokad.Cli consumes an optional '=' after an attached short
        // option. Unix tools keep it as the first byte of the value.
        if (valueOptions.Count != 0)
        {
            string[]? normalized = null;
            for (var index = 0; index < decoded.Count; index++)
            {
                var word = decoded[index];
                if (word == "--")
                    break;
                if (plusCountOption is { } option && word is ['+', _, ..]
                    && word.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0)
                {
                    if (!invocation.TryChargeArgumentCopies(word.Length + 2L, out error))
                        return false;
                    normalized ??= System.Linq.Enumerable.ToArray(decoded);
                    normalized[index] = $"-{option}{word}";
                    continue;
                }
                if (word.StartsWith("--", StringComparison.Ordinal))
                {
                    if (!word.Contains('=') && TakesValue(valueOptions, null, word.AsSpan(2)))
                        index++;
                    continue;
                }
                if (!word.StartsWith('-'))
                    continue;
                for (var offset = 1; offset < word.Length; offset++)
                {
                    if (!TakesValue(valueOptions, word[offset], null))
                        continue;
                    if (++offset == word.Length)
                        index++;
                    else if (word[offset] == '=')
                    {
                        if (!invocation.TryChargeArgumentCopies(word.Length + 1L, out error))
                            return false;
                        normalized ??= System.Linq.Enumerable.ToArray(decoded);
                        normalized[index] = word.Insert(offset, "=");
                    }
                    break;
                }
            }
            if (normalized != null)
                decoded = normalized;
        }

        return true;
    }

    /// <summary>Tokenizes once, retaining complete Unicode option names in lexical errors.</summary>
    public static TokenizedArguments TokenizeArguments<TArgs>(IReadOnlyList<string> arguments)
        where TArgs : ICliParsed<TArgs>
    {
        var tracked = new TokenizerArguments(arguments);
        try
        {
            return Parser.Tokenize<TArgs>(tracked);
        }
        catch (ParseException ex)
        {
            var message = ex.Message;
            for (var index = 0; index < message.Length; index++)
            {
                if (!char.IsHighSurrogate(message[index]))
                    continue;
                if (index + 1 < message.Length && char.IsLowSurrogate(message[index + 1]))
                {
                    index++;
                    continue;
                }

                // Lokad.Cli 1.1 truncates unknown supplementary short names to
                // their high surrogate. The tokenizer identifies the failing raw
                // argument; preceding values and literal boundaries stay its concern.
                foreach (var rune in tracked.CurrentArgument.EnumerateRunes())
                {
                    if (rune.IsBmp)
                        continue;
                    var name = rune.ToString();
                    if (name[0] == message[index])
                        throw new ParseException(
                            string.Concat(message.AsSpan(0, index), name, message.AsSpan(index + 1)), ex);
                }
                break;
            }
            throw;
        }
    }

    // Ordered policies consume their own flags. Send only the remainder of
    // mixed groups to generated binding, preserving unknown-option diagnostics.
    internal static void ReduceFlags(ShortArgSet flags, List<ITokenizedArguments> remaining, Predicate<char> consume)
    {
        var text = flags.Options;
        var start = 0;
        StringBuilder? kept = null;
        for (var index = 0; index < text.Length; index++)
        {
            if (!consume(text[index]))
                continue;
            if (index > start)
                (kept ??= new StringBuilder()).Append(text, start, index - start);
            start = index + 1;
        }
        if (start == 0)
            remaining.Add(flags);
        else if (kept != null)
            remaining.Add(new ShortArgSet(kept.Append(text, start, text.Length - start).ToString()));
        else if (start < text.Length)
            remaining.Add(new ShortArgSet(text[start..]));
    }

    /// <summary>Retains the raw argument being classified without copying or replaying the input.</summary>
    private sealed class TokenizerArguments(IReadOnlyList<string> arguments) : IReadOnlyList<string>
    {
        public string CurrentArgument { get; private set; } = "";
        public int Count => arguments.Count;
        public string this[int index] => CurrentArgument = arguments[index];

        public IEnumerator<string> GetEnumerator()
        {
            for (var index = 0; index < Count; index++)
                yield return this[index];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Separates a command option error from a shell decoding or copy failure.</summary>
    internal readonly record struct FlagError(ReadOnlyMemory<byte> Message, bool InvalidOption);

    /// <summary>Tokenizes an ASCII flag-only schema, retaining legacy byte-valued errors.</summary>
    public static bool TryTokenizeFlags<TArgs>(CommandInvocation invocation, string commandName,
        out IReadOnlyList<ITokenizedArguments> arguments, out FlagError error)
        where TArgs : ICliParsed<TArgs> =>
        TryTokenizeOptions<TArgs>(invocation, commandName, [], out arguments, out error);

    /// <summary>Tokenizes flags and required values while retaining byte-valued option errors.
    /// Value options use attached short syntax and consume the next word verbatim.</summary>
    internal static bool TryTokenizeOptions<TArgs>(CommandInvocation invocation, string commandName,
        IReadOnlyList<(char? Short, string? Long)> valueOptions,
        out IReadOnlyList<ITokenizedArguments> arguments, out FlagError error)
        where TArgs : ICliParsed<TArgs>
    {
        arguments = [];
        error = default;

        foreach (var value in invocation.Arguments)
        {
            var bytes = value.Bytes.Span;
            if (!System.Text.Unicode.Utf8.IsValid(bytes))
            {
                error = FindFlagError();
                return false;
            }
        }

        if (!TryGetUnixArguments(invocation, valueOptions, out var decoded, out var decodeError))
        {
            error = new FlagError(decodeError, InvalidOption: false);
            return false;
        }

        try
        {
            var cursor = Parser.Tokenize<TArgs>(decoded);
            var tokens = new List<ITokenizedArguments>(decoded.Count);
            while (cursor.Shift() is { } token)
            {
                // The CLI tokenizer accepts --flag=value even for switches.
                if (token is ShortArgWithValue shortValue && !TakesValue(valueOptions, shortValue.Name, null)
                    || token is LongArgWithValue longValue && !TakesValue(valueOptions, null, longValue.Name))
                {
                    error = FindFlagError();
                    return false;
                }
                tokens.Add(token);
            }
            arguments = tokens;
            return true;
        }
        catch (ParseException)
        {
            error = FindFlagError();
            return false;
        }

        FlagError FindFlagError()
        {
            var knownShort = new HashSet<byte>();
            var knownLong = new HashSet<ShellValue>();
            var parser = new CommandLineOptionParser(invocation.Arguments, false);
            while (parser.TryRead(out var item))
            {
                if (item.Kind == CommandLineOptionKind.Argument)
                {
                    if (!System.Text.Unicode.Utf8.IsValid(item.ArgumentValue.Bytes.Span))
                    {
                        invocation.TryDecodeArgument(item.ArgumentValue, out _, out var decodeError);
                        return new FlagError(decodeError, InvalidOption: false);
                    }
                    continue;
                }

                var shortOption = item.Kind == CommandLineOptionKind.ShortOption;
                if (valueOptions.Count > 0 && (shortOption
                    ? TakesValue(valueOptions, (char)item.ShortName, null)
                    : item.LongName.TryGetUtf8Text(out var longName) && TakesValue(valueOptions, null, longName)))
                {
                    var value = item.Value;
                    if (!item.HasValue && !parser.TryReadShortGroupRemainder(out value) && !parser.TryReadRaw(out value))
                        return new FlagError(Utf8Text.Encode($"{commandName}: missing option argument\n"), InvalidOption: true);
                    if (!System.Text.Unicode.Utf8.IsValid(value.Bytes.Span))
                    {
                        invocation.TryDecodeArgument(value, out _, out var decodeError);
                        return new FlagError(decodeError, InvalidOption: false);
                    }
                    continue;
                }
                var valid = shortOption ? knownShort.Contains(item.ShortName)
                    : !item.HasValue && knownLong.Contains(item.LongName);
                if (!valid && !item.HasValue)
                {
                    if (!invocation.TryChargeArgumentCopies(shortOption ? 2 : item.LongName.Bytes.Length * 2L + 3, out var copyError))
                        return new FlagError(copyError, InvalidOption: false);
                    var name = shortOption ? ((char)item.ShortName).ToString()
                        : Encoding.Latin1.GetString(item.LongName.Bytes.Span);
                    try
                    {
                        var candidate = Parser.Tokenize<TArgs>(new[] { (shortOption ? "-" : "--") + name });
                        valid = shortOption ? candidate.HasShortOption((char)item.ShortName) : candidate.HasLongOption(name);
                        if (valid)
                        {
                            if (shortOption) knownShort.Add(item.ShortName);
                            else knownLong.Add(item.LongName);
                        }
                    }
                    catch (ParseException)
                    {
                        // Preserve the original option bytes below.
                    }
                }
                if (valid)
                    continue;

                var message = ByteMemoryBuilder.CreateUnaccounted(0).Append(Utf8Text.Encode(commandName))
                    .Append(shortOption ? ": invalid option -- -"u8 : ": invalid option -- --"u8);
                if (shortOption) message.Append(item.ShortName);
                else message.Append(item.LongName.Bytes);
                return new FlagError(message.Append((byte)'\n').ToMemory(), InvalidOption: true);
            }
            throw new InvalidOperationException("The tokenizer failed without an invalid option or operand.");
        }
    }

    private const int ByteComparisonBufferSize = 64 * 1024;

    private enum ByteComparisonMode
    {
        EqualityOnly,
        FirstDifferencePosition,
        AllDifferences
    }

    public static IReadOnlyList<TextInputOperand> ResolveOperands(
        IReadOnlyList<RawShellPath> paths,
        ShellPath currentDirectory)
    {
        var operands = new List<TextInputOperand>(paths.Count);
        for (var index = 0; index < paths.Count; index++)
        {
            var raw = paths[index].Raw;
            operands.Add(raw == "-"
                ? TextInputOperand.StandardInput
                : new TextInputOperand(PathResolution.ResolveReadArgument(raw, currentDirectory)));
        }

        return operands;
    }

    public static bool ReferToSameStandardInput(IReadOnlyList<TextInputOperand> operands) =>
        operands.Count == 2 && operands[0].IsStandardInput && operands[1].IsStandardInput;

    public static Task<IReadOnlyList<TextInput>?> OpenInputsAsync(
        IShellHost host,
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor standardInput,
        FileDescriptor standardOutput,
        FileDescriptor standardError,
        string toolName,
        TextInputErrorMode errorMode,
        Action<long> reserveRecordMemory,
        CancellationToken cancellationToken) =>
        OpenInputsAsync(host, operands, standardInput, standardOutput, standardError, toolName,
            errorMode, reserveRecordMemory, (byte)'\n', cancellationToken);

    public static async Task<IReadOnlyList<TextInput>?> OpenInputsAsync(
        IShellHost host,
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor standardInput,
        FileDescriptor standardOutput,
        FileDescriptor standardError,
        string toolName,
        TextInputErrorMode errorMode,
        Action<long> reserveRecordMemory,
        byte terminator,
        CancellationToken cancellationToken)
    {
        var inputs = new List<TextInput>(operands.Count);
        TextInput? openedStandardInput = null;
        TextInput? absent = null;
        try
        {
            for (var index = 0; index < operands.Count; index++)
            {
                var operand = operands[index];
                if (operand.Path is not { } path)
                {
                    openedStandardInput ??= new TextInput(
                        standardInput,
                        Utf8Text.Encode("-"),
                        ownsDescriptor: false,
                        host,
                        reserveRecordMemory,
                        terminator,
                        keepBorrow: standardInput != standardOutput && standardInput != standardError,
                        cancellationToken);
                    inputs.Add(openedStandardInput);
                    continue;
                }

                FileSnapshotResult? captured = null;
                var allowFifo = true;
                DateTimeOffset? modifiedAt = null;
                if (operand.Resolution is { } result)
                {
                    // Only a lookup can establish absence. Reuse its capture so a later
                    // open or read failure cannot turn into a successful empty comparison.
                    if (errorMode == TextInputErrorMode.EmptyMissing &&
                        (result.Error?.Kind == OperationErrorKind.NotFound ||
                         result.Error == null && result.Info.Kind == FilePathKind.Missing))
                    {
                        if (absent != null)
                        {
                            var missing = new OperationError("No such file or directory\n") { Kind = OperationErrorKind.NotFound };
                            await ShellToolErrors.WritePathErrorAsync(host, standardError, toolName,
                                absent.DisplayName, missing, cancellationToken).ConfigureAwait(false);
                            await ReportFailureAsync(path, missing).ConfigureAwait(false);
                            return null;
                        }
                        absent = new TextInput(FileDescriptor.ForDevNull(FileOpenMode.Read), path.Display,
                            ownsDescriptor: false, host, reserveRecordMemory, terminator, keepBorrow: true, cancellationToken)
                            { ReadSize = 0, IsAbsent = true, ModifiedAt = DateTimeOffset.UnixEpoch };
                        inputs.Add(absent);
                        continue;
                    }
                    if (result.Error is { } failure)
                    {
                        await ReportFailureAsync(path, failure).ConfigureAwait(false);
                        return null;
                    }
                    if (result.Info.HasMetadata)
                        modifiedAt = result.Info.Metadata.ModifiedAt;
                    captured = result.File;
                    allowFifo = result.Info.Kind == FilePathKind.Fifo;
                }
                var openedFile = await host.OpenInputAsync(path.Lookup, captured, allowFifo, cancellationToken)
                    .ConfigureAwait(false);
                if (openedFile.FileDescriptor is not { } openedDescriptor)
                {
                    await ReportFailureAsync(path, openedFile.Error).ConfigureAwait(false);
                    return null;
                }

                inputs.Add(new TextInput(
                    openedDescriptor,
                    path.Display,
                    ownsDescriptor: true,
                    host,
                    reserveRecordMemory,
                    terminator,
                    keepBorrow: openedDescriptor != standardOutput && openedDescriptor != standardError,
                    cancellationToken) { ReadSize = openedFile.ReadSize, ModifiedAt = modifiedAt });
            }

            return inputs;
        }
        catch
        {
            await CloseInputsAsync(host, inputs, operationFailed: true).ConfigureAwait(false);
            throw;
        }

        async Task ReportFailureAsync(ResolvedPath path, OperationError? error)
        {
            await CloseInputsAsync(host, inputs, operationFailed: true).ConfigureAwait(false);
            inputs.Clear();
            if (errorMode != TextInputErrorMode.Suppress)
                await ShellToolErrors.WritePathErrorAsync(host, standardError, toolName, path.Display, error, cancellationToken)
                    .ConfigureAwait(false);
        }
    }

    public static async Task<TextInputFailure?> CloseInputsAsync(
        IShellHost host,
        IReadOnlyList<TextInput> inputs,
        bool operationFailed)
    {
        ExceptionDispatchInfo? failure = null;
        TextInputFailure? error = null;
        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            try { input.Dispose(); }
            catch (Exception exception) { failure ??= ExceptionDispatchInfo.Capture(exception); }
            if (!input.OwnsDescriptor)
            {
                continue;
            }

            var close = await ShellDescriptorCleanup.CloseAsync(host, input.Descriptor, failure).ConfigureAwait(false);
            if (error == null && failure == null && close.Error is { } closeError)
                error = new TextInputFailure(input, closeError);
            failure = close.Exception;
        }
        if (operationFailed)
            return null;
        if (error != null)
            return error;
        failure?.Throw();
        return null;
    }

    public static async Task ReadRemainingRecordsAsync(
        TextInput leftInput,
        TextInput rightInput,
        DelimitedRecord? left,
        DelimitedRecord? right,
        List<DelimitedRecord> leftRecords,
        List<DelimitedRecord> rightRecords,
        TextDiffMemoryBudget budget)
    {
        while (left.HasValue || right.HasValue)
        {
            if (left is { } leftRecord)
            {
                budget.ReserveRecords(1);
                leftRecords.Add(leftRecord);
            }
            if (right is { } rightRecord)
            {
                budget.ReserveRecords(1);
                rightRecords.Add(rightRecord);
            }

            left = left.HasValue
                ? await leftInput.ReadRecordAsync().ConfigureAwait(false)
                : null;
            right = right.HasValue
                ? await rightInput.ReadRecordAsync().ConfigureAwait(false)
                : null;
        }
    }

    public static bool HasReadFailure(IReadOnlyList<TextInput> inputs)
    {
        for (var index = 0; index < inputs.Count; index++)
        {
            if (inputs[index].RecordReadFailure.IsError)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Reports observed record-read failures once per input and returns whether any occurred.
    /// Does not read more data; stops diagnostics when standard error closes or fails.
    /// </summary>
    public static async ValueTask<bool> ReportRecordReadFailuresAsync(
        IShellHost host,
        IReadOnlyList<TextInput> inputs,
        FileDescriptor standardError,
        string commandName,
        CancellationToken cancellationToken)
    {
        HashSet<TextInput>? reportedInputs = null;
        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            if (input.RecordReadFailure.Error is not { } error)
                continue;
            reportedInputs ??= [];
            if (!reportedInputs.Add(input))
                continue;

            var output = await host.WriteAsync(standardError,
                    ShellToolErrors.FormatPathError(commandName, input.DisplayName, error), cancellationToken)
                .ConfigureAwait(false);
            if (!output.CanAcceptMore)
                return true;
        }
        return reportedInputs is not null;
    }

    /// <summary>Retains read failures without writing diagnostics to a stopped merged output.</summary>
    public static ValueTask<bool> ReportRecordReadFailuresAsync(
        IShellHost host,
        IReadOnlyList<TextInput> inputs,
        FileDescriptor standardOutput,
        DescriptorWriteResult output,
        FileDescriptor standardError,
        string commandName,
        CancellationToken cancellationToken) =>
        standardError == standardOutput && !output.CanAcceptMore
            ? ValueTask.FromResult(HasReadFailure(inputs))
            : ReportRecordReadFailuresAsync(host, inputs, standardError, commandName, cancellationToken);

    public static ValueTask<ByteComparisonResult> CompareBytesAsync(
        TextInput left, TextInput right, IMemoryBudget memoryBudget, ByteComparisonRange range) =>
        CompareBytesCoreAsync(left, right, memoryBudget, range, ByteComparisonMode.FirstDifferencePosition, reportDifferences: null);

    /// <summary>Returns null when the caller must compare records. Diagnoses a byte read error once.</summary>
    public static async ValueTask<ByteComparisonKind?> TryCompareAsBytesAsync(
        IShellHost host, IReadOnlyList<TextInput> inputs, DiffInputMode mode, FileDescriptor standardError,
        string command, CancellationToken cancellationToken)
    {
        var left = inputs[0];
        var right = inputs[1];
        if (mode == DiffInputMode.ForceText || mode == DiffInputMode.DetectBinary
            && !await left.StartsWithBinaryDataAsync().ConfigureAwait(false)
            && !await right.StartsWithBinaryDataAsync().ConfigureAwait(false))
            return null;

        TextInputFailure failure;
        if (left == right)
        {
            if (left.RecordReadFailure.Error is not { } error)
                return ByteComparisonKind.Equal;
            failure = new TextInputFailure(left, error);
        }
        else
        {
            var comparison = await CompareByteEqualityAsync(left, right, host.MemoryBudget).ConfigureAwait(false);
            if (comparison.ReadError is not { } readError)
                return comparison.Kind;
            failure = readError;
        }
        await ShellToolErrors.WritePathErrorAsync(
            host, standardError, command, failure.Input.DisplayName, failure.Error, cancellationToken).ConfigureAwait(false);
        return ByteComparisonKind.Incomplete;
    }

    public static async ValueTask<int> ReportComparisonAsync(
        ShellOutputBuffer output, ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right, ComparisonMessage message)
    {
        var equal = message == ComparisonMessage.Identical;
        await output.WriteAsync(message == ComparisonMessage.BinaryDifference ? "Binary files "u8.ToArray() : "Files "u8.ToArray()).ConfigureAwait(false);
        await output.WriteAsync(left).ConfigureAwait(false);
        await output.WriteAsync(" and "u8.ToArray()).ConfigureAwait(false);
        await output.WriteAsync(right).ConfigureAwait(false);
        await output.WriteAsync(equal ? " are identical\n"u8.ToArray() : " differ\n"u8.ToArray()).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
        return output.Result.IsError ? 2 : equal ? 0 : 1;
    }

    public static ValueTask<ByteComparisonResult> CompareByteEqualityAsync(TextInput left, TextInput right, IMemoryBudget memoryBudget) =>
        CompareBytesCoreAsync(left, right, memoryBudget, ByteComparisonRange.Entire, ByteComparisonMode.EqualityOnly, reportDifferences: null);

    /// <summary>
    /// Reports unequal blocks at their zero-based byte offsets. Block memory is borrowed until
    /// the callback completes; its result stops comparison when the output closes or fails.
    /// </summary>
    public static ValueTask<ByteComparisonResult> CompareAllBytesAsync(
        TextInput left,
        TextInput right,
        IMemoryBudget memoryBudget,
        ByteComparisonRange range,
        Func<long, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, ValueTask<DescriptorWriteResult>> reportDifferences) =>
        CompareBytesCoreAsync(left, right, memoryBudget, range, ByteComparisonMode.AllDifferences, reportDifferences);

    private static async ValueTask<ByteComparisonResult> CompareBytesCoreAsync(
        TextInput left,
        TextInput right,
        IMemoryBudget memoryBudget,
        ByteComparisonRange range,
        ByteComparisonMode mode,
        Func<long, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, ValueTask<DescriptorWriteResult>>? reportDifferences)
    {
        if (range.Limit == 0)
            return new ByteComparisonResult(ByteComparisonKind.Equal, 0, 1, null, DescriptorWriteResult.Open);
        var capacity = (int)Math.Min(ByteComparisonBufferSize, Math.Max(range.Limit, Math.Max(range.SkipLeft, range.SkipRight)));
        using var memory = memoryBudget.Reserve(2L * capacity);
        var leftBuffer = new byte[capacity];
        var rightBuffer = new byte[capacity];
        var endsWithNewline = false;
        long byteOffset = 0;
        long lineNumber = 1;
        var leftLength = 0;
        var rightLength = 0;
        var leftIndex = 0;
        var rightIndex = 0;
        var leftReachedEnd = false;
        var rightReachedEnd = false;
        var hasDifferences = false;
        while (true)
        {
            var request = (int)Math.Min(capacity, range.Limit - byteOffset);
            if (request == 0)
                return new ByteComparisonResult(hasDifferences ? ByteComparisonKind.Different : ByteComparisonKind.Equal,
                    byteOffset, lineNumber, null, DescriptorWriteResult.Open);

            if (leftIndex >= leftLength && !leftReachedEnd)
            {
                var result = await ReadBlockAsync(left, leftBuffer, request, byteOffset == 0 ? range.SkipLeft : 0)
                    .ConfigureAwait(false);
                if (result.Error is { } error)
                {
                    return new ByteComparisonResult(
                        ByteComparisonKind.Incomplete,
                        byteOffset,
                        lineNumber,
                        new TextInputFailure(left, error),
                        DescriptorWriteResult.Open);
                }

                leftLength = result.BytesRead;
                leftIndex = 0;
                leftReachedEnd = result.ReachedEoF;
            }

            if (rightIndex >= rightLength && !rightReachedEnd)
            {
                var result = await ReadBlockAsync(right, rightBuffer, request, byteOffset == 0 ? range.SkipRight : 0)
                    .ConfigureAwait(false);
                if (result.Error is { } error)
                {
                    return new ByteComparisonResult(
                        ByteComparisonKind.Incomplete,
                        byteOffset,
                        lineNumber,
                        new TextInputFailure(right, error),
                        DescriptorWriteResult.Open);
                }

                rightLength = result.BytesRead;
                rightIndex = 0;
                rightReachedEnd = result.ReachedEoF;
            }

            var leftHasBytes = leftIndex < leftLength;
            var rightHasBytes = rightIndex < rightLength;
            if (!leftHasBytes && !rightHasBytes)
            {
                return new ByteComparisonResult(
                    hasDifferences ? ByteComparisonKind.Different : ByteComparisonKind.Equal,
                    byteOffset, lineNumber, ReadError: null, DescriptorWriteResult.Open);
            }

            if (!leftHasBytes || !rightHasBytes)
            {
                return new ByteComparisonResult(
                    leftHasBytes ? ByteComparisonKind.RightEndOfFile : ByteComparisonKind.LeftEndOfFile,
                    byteOffset,
                    lineNumber,
                    ReadError: null,
                    DescriptorWriteResult.Open) { EndsWithNewline = endsWithNewline };
            }

            var commonLength = Math.Min(
                leftLength - leftIndex,
                rightLength - rightIndex);
            var leftBlock = leftBuffer.AsMemory(leftIndex, commonLength);
            var rightBlock = rightBuffer.AsMemory(rightIndex, commonLength);
            if (!leftBlock.Span.SequenceEqual(rightBlock.Span))
            {
                if (mode == ByteComparisonMode.EqualityOnly)
                {
                    return new ByteComparisonResult(
                        ByteComparisonKind.Different,
                        ByteOffset: 0,
                        LineNumber: 0,
                        ReadError: null,
                        DescriptorWriteResult.Open);
                }

                if (reportDifferences is not null)
                {
                    hasDifferences = true;
                    var result = await reportDifferences(byteOffset, leftBlock, rightBlock).ConfigureAwait(false);
                    if (!result.CanAcceptMore)
                    {
                        return new ByteComparisonResult(
                            ByteComparisonKind.Different,
                            byteOffset, lineNumber, ReadError: null, result);
                    }
                }
                else
                {
                    for (var index = 0; index < commonLength; index++)
                    {
                        if (leftBlock.Span[index] == rightBlock.Span[index])
                            continue;

                        lineNumber += leftBlock.Span[..index].Count((byte)'\n');
                        return new ByteComparisonResult(
                            ByteComparisonKind.Different,
                            byteOffset + index,
                            lineNumber,
                            ReadError: null,
                            DescriptorWriteResult.Open) { FirstDifference = (leftBlock.Span[index], rightBlock.Span[index]) };
                    }
                }
            }

            if (mode == ByteComparisonMode.FirstDifferencePosition)
            {
                lineNumber += leftBlock.Span.Count((byte)'\n');
                endsWithNewline = leftBlock.Span[^1] == '\n';
            }
            byteOffset += commonLength;
            leftIndex += commonLength;
            rightIndex += commonLength;
        }

        static async ValueTask<ByteReadResult> ReadBlockAsync(TextInput input, byte[] buffer, int request, long skip)
        {
            while (skip > 0)
            {
                var skipped = await input.ReadBytesAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, skip)))
                    .ConfigureAwait(false);
                if (skipped.IsError)
                    return skipped;
                if (skipped.ReachedEoF)
                    return ByteReadResult.EndOfFile;
                skip -= skipped.BytesRead;
            }
            return await input.ReadBytesAsync(buffer.AsMemory(0, request)).ConfigureAwait(false);
        }
    }

    public static bool TryDecodeDelimiterList(
        string delimiters,
        out ReadOnlyMemory<byte> decoded)
    {
        var encoded = ByteMemoryBuilder.CreateUnaccounted(delimiters.Length);
        var index = 0;
        while (index < delimiters.Length)
        {
            var value = delimiters[index];
            if (value != '\\')
            {
                index += AppendScalar(delimiters, index, encoded);
                continue;
            }

            if (index + 1 >= delimiters.Length)
            {
                decoded = ReadOnlyMemory<byte>.Empty;
                return false;
            }

            switch (delimiters[index + 1])
            {
                case '0':
                    encoded.Append(EmptyDelimiterSentinel);
                    index += 2;
                    break;
                case 'b':
                    encoded.Append((byte)'\b');
                    index += 2;
                    break;
                case 'v':
                    encoded.Append((byte)'\v');
                    index += 2;
                    break;
                case 'r':
                    encoded.Append((byte)'\r');
                    index += 2;
                    break;
                case 'f':
                    encoded.Append((byte)'\f');
                    index += 2;
                    break;
                case 'n':
                    encoded.Append((byte)'\n');
                    index += 2;
                    break;
                case 't':
                    encoded.Append((byte)'\t');
                    index += 2;
                    break;
                case '\\':
                    encoded.Append((byte)'\\');
                    index += 2;
                    break;
                default:
                    index++;
                    index += AppendScalar(delimiters, index, encoded);
                    break;
            }
        }

        decoded = encoded.ToMemory();
        return true;

        static int AppendScalar(string value, int scalarIndex, ByteMemoryBuilder destination)
        {
            var status = Rune.DecodeFromUtf16(
                value.AsSpan(scalarIndex),
                out var rune,
                out var charactersConsumed);
            if (status != OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                charactersConsumed = 1;
            }

            rune.EncodeToUtf8(destination.AppendSpan(rune.Utf8SequenceLength));
            return charactersConsumed;
        }
    }

    public static bool IsEmptyDelimiter(byte value) => value == EmptyDelimiterSentinel;

    private const byte EmptyDelimiterSentinel = byte.MaxValue;
}

/// <summary>Batches shell output while allowing an arbitrarily large logical stream.</summary>
internal sealed class ShellOutputBuffer : IDisposable
{
    public const int TargetBufferSize = 64 * 1024;

    private readonly IShellHost _host;
    private readonly FileDescriptor _descriptor;
    private readonly CancellationToken _cancellationToken;
    private byte[] _buffer;
    private readonly IMemoryReservation? _memory;
    private int _bufferLength;
    private bool _isOpen = true;

    public ShellOutputBuffer(
        IShellHost host,
        FileDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        _host = host;
        _descriptor = descriptor;
        _cancellationToken = cancellationToken;
        _memory = host.MemoryBudget.Reserve(TargetBufferSize);
        try { _buffer = new byte[TargetBufferSize]; }
        catch { _memory.Dispose(); throw; }
    }

    /// <summary>The caller keeps the pre-admitted buffer reserved and exclusive until disposal.</summary>
    internal ShellOutputBuffer(IShellHost host, FileDescriptor descriptor, byte[] storage, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(storage.Length, TargetBufferSize);
        _host = host;
        _descriptor = descriptor;
        _cancellationToken = cancellationToken;
        _buffer = storage;
    }

    public bool IsOpen => _isOpen;

    /// <summary>Bytes successfully published through this buffer, excluding pending writes.</summary>
    internal long BytesWritten { get; private set; }

    internal FileDescriptor Descriptor => _descriptor;

    /// <summary>Last write outcome, retaining the failure diagnostic for the command to interpret.</summary>
    public DescriptorWriteResult Result { get; private set; } = DescriptorWriteResult.Open;

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> content)
    {
        if (!_isOpen || content.IsEmpty)
            return;

        if (content.Length >= TargetBufferSize)
        {
            await FlushAsync().ConfigureAwait(false);
            if (!_isOpen)
                return;

            var result = await _host.WriteAsync(_descriptor, content, _cancellationToken)
                .ConfigureAwait(false);
            if (result.CanAcceptMore)
                BytesWritten += content.Length;
            ObserveResult(result);
            return;
        }

        if (_bufferLength + content.Length > TargetBufferSize)
            await FlushAsync().ConfigureAwait(false);

        if (_isOpen)
        {
            content.Span.CopyTo(_buffer.AsSpan(_bufferLength));
            _bufferLength += content.Length;
        }
    }

    /// <summary>Encodes text incrementally without allocating an array for the complete value.</summary>
    public async ValueTask WriteUtf8Async(ReadOnlyMemory<char> value)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        while (_isOpen && !value.IsEmpty)
        {
            var available = TargetBufferSize - _bufferLength;
            if (available < 4)
            {
                await FlushAsync().ConfigureAwait(false);
                if (!_isOpen)
                    return;
                available = TargetBufferSize;
            }

            var charsUsed = EncodeUtf8Prefix(
                value.Span, _buffer.AsSpan(_bufferLength, available), out var bytesWritten);
            _bufferLength += bytesWritten;
            value = value[charsUsed..];
        }

        static int EncodeUtf8Prefix(
            ReadOnlySpan<char> value,
            Span<byte> destination,
            out int bytesWritten)
        {
            var charsUsed = 0;
            bytesWritten = 0;
            while (charsUsed < value.Length)
            {
                var status = Rune.DecodeFromUtf16(value[charsUsed..], out var rune, out var charsConsumed);
                if (status != OperationStatus.Done)
                {
                    rune = Rune.ReplacementChar;
                    charsConsumed = 1;
                }

                if (rune.Utf8SequenceLength > destination.Length - bytesWritten)
                    break;

                bytesWritten += rune.EncodeToUtf8(destination[bytesWritten..]);
                charsUsed += charsConsumed;
            }

            return charsUsed;
        }
    }

    public async ValueTask WriteByteAsync(byte value)
    {
        if (!_isOpen)
            return;

        if (_bufferLength == TargetBufferSize)
            await FlushAsync().ConfigureAwait(false);

        if (_isOpen)
            _buffer[_bufferLength++] = value;
    }

    /// <summary>Writes quoted JSON from decoded text, preserving printable UTF-8 bytes.</summary>
    internal async ValueTask WriteJsonStringAsync(ReadOnlyMemory<char> value)
    {
        await WriteByteAsync((byte)'"').ConfigureAwait(false);
        var start = 0;
        for (var i = 0; i < value.Length && _isOpen; i++)
        {
            if ((i & 0x3fff) == 0)
                _cancellationToken.ThrowIfCancellationRequested();
            var c = value.Span[i];
            if (c >= ' ' && c is not ('"' or '\\'))
                continue;
            await WriteUtf8Async(value[start..i]).ConfigureAwait(false);
            var escape = c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => $"\\u{(int)c:x4}"
            };
            await WriteUtf8Async(escape.AsMemory()).ConfigureAwait(false);
            start = i + 1;
        }
        await WriteUtf8Async(value[start..]).ConfigureAwait(false);
        await WriteByteAsync((byte)'"').ConfigureAwait(false);
    }

    /// <summary>Escapes UTF-8 JSON string content without surrounding quotes or a whole-value allocation.</summary>
    /// <remarks>Uses the default JSON escaping and malformed-byte replacement rules.</remarks>
    public async ValueTask WriteJsonStringContentAsync(ReadOnlyMemory<byte> value)
    {
        while (_isOpen && !value.IsEmpty)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var status = JavaScriptEncoder.Default.EncodeUtf8(value.Span,
                _buffer.AsSpan(_bufferLength, TargetBufferSize - _bufferLength),
                out var consumed, out var written, isFinalBlock: true);
            _bufferLength += written;
            value = value[consumed..];
            if (status == OperationStatus.Done)
                break;
            if (status != OperationStatus.DestinationTooSmall)
                throw new InvalidOperationException($"Unexpected JSON encoding status: {status}.");
            await FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Base64 encodes directly into the output buffer, padding only the last chunk.</summary>
    internal async ValueTask WriteBase64Async(ReadOnlyMemory<byte> value)
    {
        while (_isOpen && !value.IsEmpty)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(value.Length, (TargetBufferSize - _bufferLength) / 4 * 3);
            if (length == 0)
            {
                await FlushAsync().ConfigureAwait(false);
                continue;
            }
            var status = Base64.EncodeToUtf8(value.Span[..length], _buffer.AsSpan(_bufferLength),
                out var consumed, out var written);
            if (status != OperationStatus.Done)
                throw new InvalidOperationException($"Unexpected Base64 encoding status: {status}.");
            _bufferLength += written;
            value = value[consumed..];
        }
    }

    public async ValueTask WriteRepeatedByteAsync(byte value, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        while (_isOpen && count > 0)
        {
            if (_bufferLength == TargetBufferSize)
                await FlushAsync().ConfigureAwait(false);
            if (!_isOpen)
                break;

            var batchCount = Math.Min(count, TargetBufferSize - _bufferLength);
            _buffer.AsSpan(_bufferLength, batchCount).Fill(value);
            _bufferLength += batchCount;
            count -= batchCount;
        }
    }

    public async ValueTask WriteIntegerAsync(long value)
    {
        const int MaximumFormattedLength = 20;
        if (!_isOpen)
            return;

        if (_bufferLength > TargetBufferSize - MaximumFormattedLength)
            await FlushAsync().ConfigureAwait(false);
        if (!_isOpen)
            return;

        if (!Utf8Formatter.TryFormat(value, _buffer.AsSpan(_bufferLength), out var bytesWritten))
            throw new InvalidOperationException("The output buffer could not format a 64-bit integer.");

        _bufferLength += bytesWritten;
    }

    /// <summary>Publishes a full buffer before the caller performs further input effects.</summary>
    public ValueTask FlushIfFullAsync() =>
        _bufferLength == TargetBufferSize ? FlushAsync() : ValueTask.CompletedTask;

    public async ValueTask FlushAsync()
    {
        if (!_isOpen || _bufferLength == 0)
            return;

        var result = await _host.WriteAsync(
                _descriptor,
                _buffer.AsMemory(0, _bufferLength),
                _cancellationToken)
            .ConfigureAwait(false);
        if (result.CanAcceptMore)
            BytesWritten += _bufferLength;
        ObserveResult(result);
        _bufferLength = 0;
    }

    /// <summary>Shares the outcome of a write through this buffer's host handle.</summary>
    internal void ObserveResult(DescriptorWriteResult result)
    {
        if (!_isOpen)
            return;
        _isOpen = result.CanAcceptMore;
        Result = result;
    }

    public void Dispose()
    {
        _buffer = Array.Empty<byte>();
        _bufferLength = 0;
        _isOpen = false;
        _memory?.Dispose();
    }
}

/// <summary>Writes one tool's help text.</summary>
internal sealed class TextToolHelp(ReadOnlyMemory<byte> message, FileDescriptor standardOutput, int failureExitCode) : IShellTool
{
    /// <summary>Generates help from argument metadata with LF line endings.</summary>
    public static TextToolHelp FromArguments<TArgs>(string commandName, FileDescriptor standardOutput, int failureExitCode)
        where TArgs : ICliParsed<TArgs>
        => FromArgumentsWithNotes<TArgs>(commandName, string.Empty, standardOutput, failureExitCode);

    /// <summary>Appends command-specific syntax and behavior notes to generated argument help.</summary>
    public static TextToolHelp FromArgumentsWithNotes<TArgs>(
        string commandName, string notes, FileDescriptor standardOutput, int failureExitCode)
        where TArgs : ICliParsed<TArgs>
    {
        var documentation = Parser.Document<TArgs>(commandName).Replace(Environment.NewLine, "\n", StringComparison.Ordinal);
        return new TextToolHelp(Utf8Text.EncodeLine(notes.Length == 0 ? documentation : documentation + "\n\n" + notes),
            standardOutput, failureExitCode);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        return (await host.WriteAsync(standardOutput, message, cancellationToken).ConfigureAwait(false)).IsError ? failureExitCode : 0;
    }
}

/// <summary>A resolved file or standard-input operand.</summary>
internal readonly record struct TextInputOperand(ResolvedPath? Path)
{
    // Only comparisons pre-inspect both sides. Keep the full metadata and
    // snapshot result out of every other command's operand array.
    private sealed record Capture(FilePathResolutionResult Result);
    private readonly Capture? _capture;
    internal FilePathResolutionResult? Resolution => _capture?.Result;

    internal TextInputOperand(ResolvedPath path, FilePathResolutionResult resolution) : this(path) =>
        _capture = new Capture(resolution);

    public static TextInputOperand StandardInput { get; } = default;

    /// <summary>Resolve an explicit read operand where a lone dash borrows stdin.</summary>
    internal static bool TryResolve(string name, ShellPath directory, out TextInputOperand operand)
    {
        operand = StandardInput;
        if (name == "-")
            return true;
        if (!PathResolution.TryResolveReadArgument(name, directory, out var path))
            return false;
        operand = new TextInputOperand(path);
        return true;
    }

    public bool IsStandardInput => Path == null;
}

/// <summary>An opened byte-oriented input.</summary>
internal sealed class TextInput : IDisposable
{
    private readonly IShellHost _host;
    private readonly Action<long> _reserveRecordMemory;
    private readonly byte _terminator;
    private readonly bool _keepBorrow;
    private readonly CancellationToken _cancellationToken;
    private DelimitedRecordReader? _recordReader;
    private DescriptorReadBuffer? _prefix;

    public TextInput(
        FileDescriptor descriptor,
        ReadOnlyMemory<byte> displayName,
        bool ownsDescriptor,
        IShellHost host,
        Action<long> reserveRecordMemory,
        byte terminator,
        bool keepBorrow,
        CancellationToken cancellationToken)
    {
        Descriptor = descriptor;
        DisplayName = displayName;
        OwnsDescriptor = ownsDescriptor;
        _host = host;
        _reserveRecordMemory = reserveRecordMemory;
        _terminator = terminator;
        _keepBorrow = keepBorrow;
        _cancellationToken = cancellationToken;
    }

    public FileDescriptor Descriptor { get; }

    public ReadOnlyMemory<byte> DisplayName { get; }

    public bool OwnsDescriptor { get; }

    /// <summary>Size supplied by the open, if known without additional I/O.</summary>
    public long? ReadSize { get; init; }

    /// <summary>Modification time from the resolution that captured this input, when requested and available.</summary>
    public DateTimeOffset? ModifiedAt { get; init; }
    public bool IsAbsent { get; init; }

    /// <summary>The record reader's failure, or default if none; raw reads return their own outcome.</summary>
    public ByteReadResult RecordReadFailure => _recordReader?.ReadFailure
        ?? (_prefix is { Result.IsError: true } prefix ? prefix.Result : default);

    /// <summary>Probe the first block once. The next record or raw read takes ownership of that same block.</summary>
    public async ValueTask<bool> StartsWithBinaryDataAsync()
    {
        _prefix ??= await _host.ReadAsync(Descriptor, DescriptorReadRequest.UpTo(DelimitedRecordReader.RawReadBufferSize),
            _cancellationToken).ConfigureAwait(false);
        var bytes = _prefix.Value.Content;
        return bytes.Span[..Math.Min(bytes.Length, 4096)].Contains((byte)0);
    }

    public ValueTask<DelimitedRecord?> ReadRecordAsync()
    {
        _recordReader ??= new DelimitedRecordReader(
            _host,
            Descriptor,
            _terminator,
            DelimitedRecordStorage.Retained,
            _reserveRecordMemory,
            _keepBorrow,
            _cancellationToken) { InitialBorrow = _prefix };
        _prefix = null;
        return _recordReader.ReadNextAsync();
    }

    public ValueTask<ByteReadResult> ReadBytesAsync(Memory<byte> buffer)
    {
        if (_prefix is { } prefix)
        {
            _prefix = null;
            using (prefix)
            {
                var count = Math.Min(prefix.Content.Length, buffer.Length);
                prefix.Content[..count].CopyTo(buffer);
                prefix.Consume(count);
                return ValueTask.FromResult(count == prefix.Content.Length
                    ? prefix.Result
                    : ByteReadResult.Success(count, reachedEoF: false));
            }
        }
        _recordReader?.ReleaseBorrow();
        return _host.ReadBytesAsync(Descriptor, buffer, _cancellationToken);
    }

    public void Dispose()
    {
        _prefix?.Dispose();
        _recordReader?.Dispose();
    }
}
