using System.Buffers;
using System.Reflection;
using System.Text;
using Lokad.Cli;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal static partial class TextToolIO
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

    // Unsupported GNU options still participate in ambiguity checks. For
    // example, cp --re cannot select --recursive over --reflink.
    internal static string[] GnuOptionNames<TArgs>(params string[] unsupported) =>
        typeof(TArgs).GetProperties().Select(p => p.GetCustomAttribute<ArgumentAttribute>())
            .OfType<ArgumentAttribute>()
            .SelectMany(static a => a.Long is { } name ? new[] { name } : a.LongNames)
            .Concat(unsupported).Append("version").Append("help").Distinct(StringComparer.Ordinal).ToArray();

    // Raw arguments can contain arbitrary bytes. Expand only a parsed option
    // name, borrowing the original value and leaving operands untouched.
    internal static ShellValue[] ByteOptionNames(params string[] names) =>
        Array.ConvertAll(names, static name => ShellValue.FromText(name));

    internal static ShellValue ExpandName(ReadOnlySpan<byte> prefix, ShellValue[] names)
    {
        if (prefix.IsEmpty)
            return ShellValue.Empty;
        var found = ShellValue.Empty;
        foreach (var name in names)
        {
            if (!name.Bytes.Span.StartsWith(prefix))
                continue;
            if (name.Bytes.Length == prefix.Length || !found.IsEmpty)
                return ShellValue.Empty;
            found = name;
        }
        return found;
    }

    internal static void ExpandLongOption(ref CommandLineOptionItem item, ShellValue[] names)
    {
        if (item.Kind == CommandLineOptionKind.LongOption && ExpandName(item.LongName.Bytes.Span, names) is { IsEmpty: false } full)
            item = CommandLineOptionItem.LongOption(full, item.Value, item.HasValue);
    }

    private static class FlagNames<TArgs>
    {
        internal static readonly string[] Names = GnuOptionNames<TArgs>();
    }

    internal static bool TryGetGnuArguments(CommandInvocation invocation, IReadOnlyList<string> longNames,
        IReadOnlyList<(char? Short, string? Long)> valueOptions,
        out IReadOnlyList<string> decoded, out ReadOnlyMemory<byte> error) =>
        invocation.TryGetTextArguments(out decoded, out error) &&
        TryNormalizeOptions(invocation, decoded, valueOptions, null, longNames, out decoded, out error, out _);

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
        TryNormalizeOptions(invocation, words, valueOptions, plusCountOption: null, [], out decoded, out error, out _);

    /// <summary>Normalize attached values and historical +N before tokenization removes --.</summary>
    internal static bool TryNormalizeOptions(CommandInvocation invocation, IReadOnlyList<string> words,
        IReadOnlyList<(char? Short, string? Long)> valueOptions, char? plusCountOption,
        IReadOnlyList<string> longNames, out IReadOnlyList<string> decoded, out ReadOnlyMemory<byte> error,
        out bool help)
    {
        help = false;
        decoded = words;
        error = default;
        // Lokad.Cli consumes an optional '=' after an attached short
        // option. Unix tools keep it as the first byte of the value.
        if (valueOptions.Count != 0 || longNames.Count != 0)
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
                    var equals = word.IndexOf('=');
                    var name = word.AsSpan(2, (equals < 0 ? word.Length : equals) - 2);
                    if (longNames.Count > 0 && !name.IsEmpty && Expand(name) is { } full)
                    {
                        if (!invocation.TryChargeArgumentCopies(word.Length - name.Length + (long)full.Length, out error))
                            return false;
                        normalized ??= decoded.ToArray();
                        normalized[index] = string.Concat("--", full, word.AsSpan(2 + name.Length));
                        name = full;
                    }
                    // Help ends GNU option processing. Earlier options still
                    // go through the ordinary parser, including value checks.
                    if (longNames.Count > 0 && equals < 0 && name.SequenceEqual("help"))
                    {
                        help = true;
                        decoded = normalized ?? decoded;
                        if (index + 1 < decoded.Count)
                            decoded = decoded.Take(index + 1).ToArray();
                        return true;
                    }
                    if (equals < 0 && TakesValue(valueOptions, null, name))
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

        string? Expand(ReadOnlySpan<char> prefix)
        {
            string? found = null;
            foreach (var name in longNames)
            {
                if (!name.AsSpan().StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                if (found != null || name.Length == prefix.Length)
                    return null; // Leave ambiguous, unknown and exact names to the parser.
                found = name;
            }
            return found;
        }
    }

    // Empty names are missing operands for rm and file. Keep their place
    // without relaxing RawShellPath or touching empty option values.
    internal static TArgs ParsePathArguments<TArgs>(IReadOnlyList<ITokenizedArguments> tokens,
        Func<TArgs, RawShellPath[]> getPaths, out IReadOnlyList<RawShellPath?> paths)
        where TArgs : ICliParsed<TArgs>
    {
        if (!tokens.Any(token => token is ValueArg { Value.Length: 0 }))
        {
            var parsed = Parser.ParseTokenized<TArgs>(new TokenizedArguments(tokens));
            paths = getPaths(parsed);
            return parsed;
        }

        var nonempty = tokens.Where(token => token is not ValueArg { Value.Length: 0 }).ToList();
        var args = Parser.ParseTokenized<TArgs>(new TokenizedArguments(nonempty));
        var names = getPaths(args);
        var index = 0;
        paths = tokens.OfType<ValueArg>().Select(token => token.Value.Length == 0 ? null : names[index++]).ToArray();
        return args;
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

        var longNames = valueOptions.Count == 0 ? FlagNames<TArgs>.Names : [];
        if (!TryGetGnuArguments(invocation, longNames, valueOptions, out var decoded, out var decodeError))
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
}
