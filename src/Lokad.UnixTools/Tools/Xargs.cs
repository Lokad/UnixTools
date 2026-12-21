using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary> Builds commands from byte-valued stdin items and argument templates. </summary>
/// <remarks>
/// Commands run in input order. The current reader buffers input; -n bounds item counts, not the
/// host's command-line capacity. Replacement mode uses logical lines, or literal items with -0/-d.
/// </remarks>
public sealed class Xargs : IShellTool
{
    // ShellValue slots, list capacity/growth overlap, and each parsed token's array header.
    private const int ParsedArgumentOverheadBytes = 96;
    private const int ArgumentListOverheadBytes = 64;
    private const int ArgumentSlotBytes = 16;
    private const int ReplacementBufferOverheadBytes = 32;

    private const string DefaultCommandName = "echo";
    private static readonly ReadOnlyMemory<byte> HelpHint =
        "Try 'xargs --help' for more information.\n"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode(
        "Usage: xargs [OPTION]... [COMMAND [INITIAL-ARGUMENT]...]\n" +
        "Read items from standard input and run COMMAND with those items appended.\n" +
        "\n" +
        "  -a FILE, --arg-file=FILE  take items from FILE, preserving stdin for COMMAND\n" +
        "  -E END, --eof[=END]     stop at END in ordinary quoted input\n" +
        "  -0, --null              items are separated by NUL bytes\n" +
        "  -d DELIM, --delimiter=DELIM\n" +
        "                          separate items with one byte; quotes and backslashes are literal\n" +
        "                          DELIM accepts a character, C escape (e.g. \\n), octal or hex escape\n" +
        "  -I REPLSTR              replace REPLSTR in initial arguments, one command per input line\n" +
        "  -i[REPLSTR], --replace[=REPLSTR]\n" +
        "                          like -I, with REPLSTR defaulting to {}\n" +
        "  -n MAX-ARGS, --max-args=MAX-ARGS\n" +
        "                          use at most MAX-ARGS input items per command\n" +
        "  -r, --no-run-if-empty   do not run COMMAND if input is empty\n" +
        "      --help              display this help and exit\n" +
        "      --                  end xargs option parsing\n");

    private readonly CommandInvocation _invocation;
    private readonly string _commandName;
    private readonly IReadOnlyList<ShellValue> _initialArguments;
    private readonly ReadOnlyMemory<byte> _warnings;
    private readonly byte? _delimiter;
    private readonly ResolvedPath? _argumentFile;
    private readonly ShellValue? _endMarker;
    private readonly bool _runIfEmpty;
    private readonly bool _printHelp;
    private readonly ShellValue? _replacement;
    private readonly int _maxArguments;

    private Xargs(
        CommandInvocation invocation,
        string commandName,
        IReadOnlyList<ShellValue> initialArguments,
        ReadOnlyMemory<byte> warnings,
        byte? delimiter,
        ResolvedPath? argumentFile,
        ShellValue? endMarker,
        bool runIfEmpty,
        bool printHelp,
        ShellValue? replacement,
        int maxArguments)
    {
        _invocation = invocation;
        _commandName = commandName;
        _initialArguments = initialArguments;
        _warnings = warnings;
        _delimiter = delimiter;
        _argumentFile = argumentFile;
        _endMarker = endMarker;
        _runIfEmpty = runIfEmpty;
        _printHelp = printHelp;
        _replacement = replacement;
        _maxArguments = maxArguments;
    }

    /// <summary> Parses xargs invocations, leaving generated command arguments byte-valued. </summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "xargs"
            && !invocation.CommandName.EndsWith("/xargs", StringComparison.Ordinal))
            return null;

        long characters = 0;
        if (invocation.Arguments.Count <= CommandArgumentLimits.MaximumCount)
            foreach (var argument in invocation.Arguments)
                characters += System.Text.Encoding.UTF8.GetCharCount(argument.Bytes.Span);
        if (!TryCheckArgumentLimits(invocation.Arguments.Count, characters, out var limitError))
            return new Error(Utf8Text.Encode(limitError + "\n"), invocation, 2);

        if (!invocation.TryChargeArgumentCopies(out var copyError))
            return new Error(copyError, invocation, 2);

        var parser = new CommandLineOptionParser(invocation.Arguments, allowSingleDashLongOptions: false);
        byte? delimiter = null;
        ResolvedPath? argumentFile = null;
        ShellValue? endMarker = null;
        var runIfEmpty = true;
        ShellValue? replacement = null;
        int? maxArguments = null;
        var diagnostics = ByteMemoryBuilder.CreateUnaccounted(0);

        while (parser.TryRead(out var option))
        {
            if (option.Kind == CommandLineOptionKind.Argument)
            {
                var arguments = new List<ShellValue>();
                while (parser.TryReadRaw(out var argument))
                    arguments.Add(argument);
                // Command names still cross a text-only host boundary.
                if (!option.ArgumentValue.TryGetUtf8Text(out var commandName))
                    return new Error("shell: text argument must be valid UTF-8\n"u8.ToArray(), invocation, 2);
                return Create(commandName, arguments, printHelp: false);
            }

            var isShortOption = option.Kind == CommandLineOptionKind.ShortOption;
            if (isShortOption ? option.ShortName == 'a' : option.LongName.Bytes.Span.SequenceEqual("arg-file"u8))
            {
                var value = option.Value;
                var attached = isShortOption ? parser.TryReadShortGroupRemainder(out value) : option.HasValue;
                if (!TryReadRequiredValue(attached, value, out var file))
                    return Fail("xargs: option requires an argument -- 'a'\n"u8.ToArray());
                if (!invocation.TryDecodeArgument(file, out var pathText, out var error))
                    return new Error(error, invocation, 2);
                if (pathText == "-")
                    argumentFile = null;
                else if (PathResolution.TryResolveReadArgument(pathText, invocation.CurrentDirectory, out var path))
                    argumentFile = path;
                else
                    return Fail("xargs: invalid input path\n"u8.ToArray());
                continue;
            }

            if (isShortOption ? option.ShortName is (byte)'E' or (byte)'e' : option.LongName.Bytes.Span.SequenceEqual("eof"u8))
            {
                var value = option.Value;
                var attached = isShortOption ? parser.TryReadShortGroupRemainder(out value) : option.HasValue;
                if (!attached && option.ShortName == 'E' && !parser.TryReadRaw(out value))
                    return Fail("xargs: option requires an argument -- 'E'\n"u8.ToArray());
                endMarker = value.IsEmpty ? null : value;
                continue;
            }

            if (isShortOption ? option.ShortName == 'd' : option.LongName.Bytes.Span.SequenceEqual("delimiter"u8))
            {
                var optionName = isShortOption ? "-d" : "--delimiter";
                var attached = option.Value;
                var hasAttached = isShortOption
                    ? parser.TryReadShortGroupRemainder(out attached)
                    : option.HasValue;
                // Preserve delimiter errors' status 2 and lack of the option-help hint.
                if (!TryReadRequiredValue(hasAttached, attached, out var value))
                    return new Error(diagnostics.Append(Utf8Text.Encode(
                        $"xargs: option requires an argument -- {optionName}\n")).ToMemory(), invocation, 2);
                if (!TryParseDelimiter(value.Bytes.Span, out var parsedDelimiter))
                    return new Error(diagnostics.Append(Utf8Text.Encode(
                        $"xargs: invalid argument for {optionName} -- ")).Append(value.Bytes)
                        .Append((byte)'\n').ToMemory(), invocation, 2);
                delimiter = parsedDelimiter;
                continue;
            }

            if (option.Kind == CommandLineOptionKind.ShortOption)
            {
                switch (option.ShortName)
                {
                    case (byte)'0':
                        delimiter = 0;
                        break;
                    case (byte)'r':
                        runIfEmpty = false;
                        break;
                    case (byte)'i':
                        SetReplacement(parser.TryReadShortGroupRemainder(out var marker)
                            ? marker : ShellValue.FromText("{}"));
                        break;
                    case (byte)'I':
                    case (byte)'n':
                        if (!TryReadRequiredValue(parser.TryReadShortGroupRemainder(out var attached), attached, out var value))
                            return Fail(ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: option requires an argument -- '"u8)
                                .Append(option.ShortName).Append("'\n"u8).ToMemory());
                        if (option.ShortName == 'n')
                        {
                            var error = SetMaxArguments(value);
                            if (!error.IsEmpty)
                                return Fail(error);
                        }
                        else
                            SetReplacement(value);
                        break;
                    default:
                        return Fail(ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: invalid option -- '"u8)
                            .Append(option.ShortName).Append("'\n"u8).ToMemory());
                }
                continue;
            }

            var name = option.LongName.Bytes.Span;
            if (name.SequenceEqual("null"u8) || name.SequenceEqual("no-run-if-empty"u8)
                || name.SequenceEqual("help"u8))
            {
                if (option.HasValue)
                    return Fail(ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: option '--"u8)
                        .Append(option.LongName.Bytes).Append("' doesn't allow an argument\n"u8).ToMemory());
                if (name.SequenceEqual("help"u8))
                    return Create(DefaultCommandName, [], printHelp: true);
                if (name.SequenceEqual("null"u8))
                    delimiter = 0;
                else
                    runIfEmpty = false;
            }
            else if (name.SequenceEqual("replace"u8))
                SetReplacement(option.HasValue ? option.Value : ShellValue.FromText("{}"));
            else if (name.SequenceEqual("max-args"u8))
            {
                if (!TryReadRequiredValue(option.HasValue, option.Value, out var value))
                    return Fail("xargs: option '--max-args' requires an argument\n"u8.ToArray());
                var error = SetMaxArguments(value);
                if (!error.IsEmpty)
                    return Fail(error);
            }
            else
            {
                var error = ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: unrecognized option '--"u8)
                    .Append(option.LongName.Bytes);
                if (option.HasValue)
                    error.Append((byte)'=').Append(option.Value.Bytes);
                return Fail(error.Append("'\n"u8).ToMemory());
            }
        }
        return Create(DefaultCommandName, [], printHelp: false);

        Xargs Create(string name, IReadOnlyList<ShellValue> initialArguments, bool printHelp)
        {
            if (!printHelp && endMarker != null && delimiter != null)
                diagnostics.Append("xargs: warning: the -E option has no effect if -0 or -d is used.\n\n"u8);
            return new Xargs(invocation, name, initialArguments, diagnostics.ToMemory(), delimiter,
                argumentFile, endMarker, runIfEmpty, printHelp, replacement, maxArguments ?? int.MaxValue);
        }

        Error Fail(ReadOnlyMemory<byte> message) =>
            new(diagnostics.Append(message).Append(HelpHint).ToMemory(), invocation, 1);

        bool TryReadRequiredValue(bool hasAttached, ShellValue attached, out ShellValue value)
        {
            if (hasAttached)
            {
                value = attached;
                return true;
            }
            return parser.TryReadRaw(out value);
        }

        static bool TryParseDelimiter(ReadOnlySpan<byte> value, out byte delimiter)
        {
            delimiter = 0;
            // Literal delimiters are bytes; escapes retain the existing one-byte range.
            if (value.Length == 1)
            {
                delimiter = value[0];
                return true;
            }

            if (value.Length < 2 || value[0] != '\\')
                return false;

            var decoded = value.Length == 2 ? value[1] switch
            {
                (byte)'a' => '\a',
                (byte)'b' => '\b',
                (byte)'f' => '\f',
                (byte)'n' => '\n',
                (byte)'r' => '\r',
                (byte)'t' => '\t',
                (byte)'v' => '\v',
                (byte)'\\' => '\\',
                _ => -1
            } : -1;
            if (decoded >= 0)
            {
                delimiter = (byte)decoded;
                return true;
            }

            var hexadecimal = value[1] == 'x';
            var digits = value[(hexadecimal ? 2 : 1)..];
            if (digits.IsEmpty)
                return false;

            var radix = hexadecimal ? 16 : 8;
            var number = 0;
            foreach (var character in digits)
            {
                var digit = character switch
                {
                    >= (byte)'0' and <= (byte)'9' => character - '0',
                    >= (byte)'a' and <= (byte)'f' => character - 'a' + 10,
                    >= (byte)'A' and <= (byte)'F' => character - 'A' + 10,
                    _ => -1
                };
                if (digit < 0 || digit >= radix)
                    return false;
                number = number * radix + digit;
                if (number > byte.MaxValue)
                    return false;
            }

            delimiter = (byte)number;
            return true;
        }

        void SetReplacement(ShellValue value)
        {
            if (maxArguments != null)
                diagnostics.Append("xargs: warning: options --max-args and --replace/-I/-i are mutually exclusive, ignoring previous --max-args value\n"u8);
            maxArguments = null;
            replacement = value;
        }

        ReadOnlyMemory<byte> SetMaxArguments(ShellValue value)
        {
            var bytes = value.Bytes.Span;
            var cursor = 0;
            while (cursor < bytes.Length && AsciiByte.IsPosixWhitespace(bytes[cursor]))
                cursor++;
            var negative = cursor < bytes.Length && bytes[cursor] == '-';
            if (cursor < bytes.Length && bytes[cursor] is (byte)'+' or (byte)'-')
                cursor++;

            var digitStart = cursor;
            var count = 0;
            while (cursor < bytes.Length && char.IsAsciiDigit((char)bytes[cursor]))
            {
                var digit = bytes[cursor++] - '0';
                // Larger valid limits are equivalent for an int-indexed input list; keep checking all digits.
                count = count > (int.MaxValue - digit) / 10 ? int.MaxValue : count * 10 + digit;
            }
            if (cursor != bytes.Length || cursor == digitStart)
                return ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: invalid number \""u8).Append(value.Bytes)
                    .Append("\" for -n option\n"u8).ToMemory();
            if (negative || count == 0)
                return ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: value "u8).Append(value.Bytes)
                    .Append(" for -n option should be >= 1\n"u8).ToMemory();

            if (replacement != null)
            {
                if (count == 1)
                    return ReadOnlyMemory<byte>.Empty;
                diagnostics.Append("xargs: warning: options --replace and --max-args/-n are mutually exclusive, ignoring previous --replace value\n"u8);
                replacement = null;
            }
            maxArguments = count;
            return ReadOnlyMemory<byte>.Empty;
        }
    }

    /// <summary> Executes generated commands in order, stopping after a launch failure or child status 255. </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _invocation.StdErr);
        try
        {
            return await ExecuteCoreAsync().ConfigureAwait(false);
        }
        catch (XargsException ex)
        {
            return await ReportAsync(Utf8Text.Encode(ex.Message + "\n"), 1).ConfigureAwait(false);
        }

        async Task<int> ReportAsync(ReadOnlyMemory<byte> message, int code)
        {
            await diagnostics.WriteAsync(message, cancellationToken).ConfigureAwait(false);
            return code;
        }

        async Task<int> ExecuteCoreAsync()
        {
            if (!_warnings.IsEmpty)
            {
                var warning = await diagnostics.WriteAsync(_warnings, cancellationToken).ConfigureAwait(false);
                if (warning.IsError || !diagnostics.CanWriteTo(_invocation.StdOut))
                    return warning.IsError ? 1 : 0;
            }
            if (_printHelp)
                return (await host.WriteAsync(_invocation.StdOut, HelpMessage, cancellationToken).ConfigureAwait(false)).IsError ? 1 : 0;

            using var memory = host.MemoryBudget.CreateScope();
            using var argumentMemory = new MemoryCapacity(memory, ArgumentListOverheadBytes);
            var descriptor = _invocation.StdIn;
            var display = ReadOnlyMemory<byte>.Empty;
            if (_argumentFile is { } path)
            {
                display = path.Display;
                var opened = await host.OpenFileAsync(path.Lookup, cancellationToken).ConfigureAwait(false);
                if (opened.FileDescriptor is not { } owned)
                    return await ReportAsync(ShellToolErrors.FormatPathError("xargs", display, opened.Error), 1)
                        .ConfigureAwait(false);
                descriptor = owned;
            }

            BoundedReadResult read;
            var readFailed = true;
            OperationError? closeError = null;
            try
            {
                read = await host.TryReadAllBytesAsync(descriptor, ByteMemoryBuilder.MaxMemoryBuilderBytes - 1,
                    static _ => { }, memory, cancellationToken).ConfigureAwait(false);
                readFailed = read is not BoundedReadResult.Complete;
            }
            finally
            {
                if (_argumentFile != null)
                    closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: readFailed).ConfigureAwait(false);
            }
            if (read is BoundedReadResult.Failed failed)
                return await ReportAsync(ShellToolErrors.FormatReadError("xargs", display,
                    failed.Failure.Error ?? OperationError.BadFileDescriptor), 1).ConfigureAwait(false);
            if (closeError is { } error)
                return await ReportAsync(ShellToolErrors.FormatReadError("xargs", display, error), 1).ConfigureAwait(false);
            var input = read switch
            {
                BoundedReadResult.Complete complete => complete.Content,
                BoundedReadResult.TooLarge => throw new XargsException("xargs: input exceeds the CLR array length limit"),
                _ => throw new InvalidOperationException("Unknown bounded read result.")
            };
            var sawNul = false;
            var parsed = _delimiter is byte delimiter
                ? ParseDelimitedInput(input, delimiter) : ParseQuotedInput(input);
            if (sawNul)
            {
                var warning = await diagnostics.WriteAsync(
                    "xargs: WARNING: a NUL character occurred in the input.  It cannot be passed through in the argument list.  Did you mean to use the --null option?\n",
                    cancellationToken).ConfigureAwait(false);
                if (warning.IsError || !diagnostics.CanWriteTo(_invocation.StdOut))
                    return warning.IsError ? 1 : 0;
            }
            var exitCode = 0;
            if (!parsed.ErrorMessage.IsEmpty)
                exitCode = await ReportAsync(parsed.ErrorMessage, 1).ConfigureAwait(false);

            if (parsed.Arguments.Count > 0 && _replacement is { IsEmpty: true })
            {
                // An empty marker cannot advance through a nonempty template. Reject it instead of looping.
                foreach (var argument in _initialArguments)
                    if (!argument.IsEmpty)
                        return await ReportAsync("xargs: command too long\n"u8.ToArray(), 1).ConfigureAwait(false);
            }

            foreach (var arguments in GenerateArguments())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!diagnostics.CanWriteTo(_invocation.StdOut))
                    break;
                var command = _invocation.CreateChild(
                    _commandName, arguments, _invocation.Environment,
                    _argumentFile == null ? FileDescriptor.DevNull : _invocation.StdIn,
                    _invocation.StdOut, _invocation.StdErr);
                var result = await host.RunCommandAsync(
                        command, CommandLaunchFailureReporting.Caller, cancellationToken)
                    .ConfigureAwait(false);
                switch (result)
                {
                    case CommandExecutionResult.NotFound:
                        return await ReportCommandErrorAsync("No such file or directory", 127).ConfigureAwait(false);
                    case CommandExecutionResult.NotExecutable failure:
                        return await ReportCommandErrorAsync(failure.Error.MessageWithoutTerminator, 126).ConfigureAwait(false);
                    case CommandExecutionResult.Completed { ExitCode: 255 }:
                        return await ReportCommandErrorAsync("exited with status 255; aborting", 124).ConfigureAwait(false);
                    case CommandExecutionResult.Completed { ExitCode: not 0 }:
                        exitCode = 123;
                        break;
                }
            }
            return exitCode;

            Task<int> ReportCommandErrorAsync(string reason, int code) =>
                ReportAsync(Utf8Text.Encode($"xargs: {_commandName}: {reason}\n"), code);

            void AddInputArgument(List<ShellValue> arguments, ReadOnlyMemory<byte> input)
            {
                if (arguments.Count >= CommandArgumentLimits.MaximumCount)
                    throw new XargsException("xargs: input exceeds the 65536-item limit");
                // External argument strings end at their first NUL. Only ordinary quoted mode warns.
                var nul = input.Span.IndexOf((byte)0);
                if (nul >= 0)
                {
                    sawNul |= _delimiter == null;
                    input = input[..nul];
                }
                argumentMemory.Grow(ParsedArgumentOverheadBytes);
                arguments.Add(ShellValue.FromBytes(input));
            }

            IEnumerable<IReadOnlyList<ShellValue>> GenerateArguments()
            {
                if (_replacement is { } replacement)
                {
                    // Preflight the complete command before allocating any replacement values.
                    long occurrences = 0;
                    long literalCharacters = _commandName.Length;
                    foreach (var argument in _initialArguments)
                    {
                        if (replacement.IsEmpty)
                        {
                            occurrences++;
                            continue;
                        }
                        var remaining = argument.Bytes;
                        int offset;
                        while ((offset = remaining.Span.IndexOf(replacement.Bytes.Span)) >= 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            occurrences++;
                            literalCharacters += System.Text.Encoding.UTF8.GetCharCount(remaining.Span[..offset]);
                            remaining = remaining[(offset + replacement.Bytes.Length)..];
                        }
                        literalCharacters += System.Text.Encoding.UTF8.GetCharCount(remaining.Span);
                    }
                    foreach (var value in parsed.Arguments)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        CheckArgumentLimits(_initialArguments.Count, literalCharacters
                            + occurrences * System.Text.Encoding.UTF8.GetCharCount(value.Bytes.Span));
                        // The yielded arguments remain owned until the child command completes.
                        using var commandMemory = memory.CreateScope();
                        var arguments = CreateArguments(_initialArguments.Count, commandMemory);
                        foreach (var argument in _initialArguments)
                            arguments.Add(Replace(argument, value, commandMemory));
                        yield return arguments;
                    }
                    yield break;

                    ShellValue Replace(ShellValue argument, ShellValue value, IMemoryBudget commandMemory)
                    {
                        if (replacement.IsEmpty)
                            return value;
                        var remaining = argument.Bytes;
                        var offset = remaining.Span.IndexOf(replacement.Bytes.Span);
                        if (offset < 0)
                            return argument;

                        commandMemory.Reserve(ReplacementBufferOverheadBytes);
                        using var output = new ByteMemoryBuilder(0, commandMemory);
                        do
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            output.Append(remaining[..offset]).Append(value.Bytes);
                            remaining = remaining[(offset + replacement.Bytes.Length)..];
                            offset = remaining.Span.IndexOf(replacement.Bytes.Span);
                        }
                        while (offset >= 0);
                        output.Append(remaining);
                        return ShellValue.FromBytes(output.DetachSnapshot());
                    }
                }

                if (parsed.Arguments.Count == 0)
                {
                    if (_runIfEmpty && parsed.ErrorMessage.IsEmpty)
                    {
                        CheckArgumentLimits(_initialArguments.Count, InitialCharacters());
                        yield return _initialArguments;
                    }
                    yield break;
                }
                var initialCharacters = InitialCharacters();
                for (var start = 0; start < parsed.Arguments.Count;)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var count = Math.Min(_maxArguments, parsed.Arguments.Count - start);
                    var characters = initialCharacters;
                    for (var index = 0; index < count; index++)
                        characters += System.Text.Encoding.UTF8.GetCharCount(parsed.Arguments[start + index].Bytes.Span);
                    CheckArgumentLimits((long)_initialArguments.Count + count, characters);
                    using var commandMemory = memory.CreateScope();
                    var arguments = CreateArguments(_initialArguments.Count + count, commandMemory);
                    arguments.AddRange(_initialArguments);
                    for (var index = 0; index < count; index++)
                        arguments.Add(parsed.Arguments[start + index]);
                    yield return arguments;
                    start += count;
                }

                static List<ShellValue> CreateArguments(int count, IMemoryBudget commandMemory)
                {
                    commandMemory.Reserve(ArgumentListOverheadBytes + (long)ArgumentSlotBytes * count);
                    return new List<ShellValue>(count);
                }

                long InitialCharacters()
                {
                    long characters = _commandName.Length;
                    foreach (var argument in _initialArguments)
                        characters += System.Text.Encoding.UTF8.GetCharCount(argument.Bytes.Span);
                    return characters;
                }
            }

            InputParseResult ParseDelimitedInput(ReadOnlyMemory<byte> bytes, byte delimiter)
            {
                var arguments = new List<ShellValue>();
                var start = 0;
                for (var index = 0; index < bytes.Length; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (bytes.Span[index] != delimiter)
                        continue;
                    AddInputArgument(arguments, bytes.Slice(start, index - start));
                    start = index + 1;
                }
                if (start < bytes.Length)
                    AddInputArgument(arguments, bytes[start..]);
                return new InputParseResult(arguments, ReadOnlyMemory<byte>.Empty);
            }

            InputParseResult ParseQuotedInput(ReadOnlyMemory<byte> bytes)
            {
                var arguments = new List<ShellValue>();
                // Removing quotes and escapes cannot enlarge input. All tokens share one arena.
                var arena = ScopedMemory.Allocate(bytes.Length, memory);
                var tokenStart = 0;
                var written = 0;
                var hasToken = false;
                byte quote = 0;
                var escaped = false;
                foreach (var value in bytes.Span)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (escaped)
                    {
                        arena[written++] = value;
                        hasToken = true;
                        escaped = false;
                        continue;
                    }
                    if (quote != 0)
                    {
                        if (value == '\n')
                            return QuoteError();
                        if (value == quote)
                            quote = 0;
                        else
                            arena[written++] = value;
                        continue;
                    }
                    if (value == '\n' || (value is (byte)' ' or (byte)'\t' && (_replacement == null || !hasToken)))
                    {
                        if (!FinishArgument())
                            return new InputParseResult(arguments, ReadOnlyMemory<byte>.Empty);
                        continue;
                    }
                    if (value is (byte)'\'' or (byte)'"')
                    {
                        quote = value;
                        hasToken = true;
                    }
                    else if (value == '\\')
                        escaped = true;
                    else
                    {
                        arena[written++] = value;
                        hasToken = true;
                    }
                }
                if (quote != 0)
                    return QuoteError();
                FinishArgument();
                return new InputParseResult(arguments, ReadOnlyMemory<byte>.Empty);

                InputParseResult QuoteError() =>
                    new(arguments, Utf8Text.Encode($"xargs: unmatched {(quote == '\'' ? "single" : "double")} quote; by default quotes are special to xargs unless you use the -0 option\n"));

                bool FinishArgument()
                {
                    if (!hasToken)
                        return true;
                    var token = arena.AsMemory(tokenStart, written - tokenStart);
                    if (_endMarker is { } end && token.Span.SequenceEqual(end.Bytes.Span))
                        return false;
                    AddInputArgument(arguments, token);
                    tokenStart = written;
                    hasToken = false;
                    return true;
                }
            }
        }
    }

    private static void CheckArgumentLimits(long count, long characters)
    {
        if (!TryCheckArgumentLimits(count, characters, out var error))
            throw new XargsException(error);
    }

    private static bool TryCheckArgumentLimits(long count, long characters, out string error)
    {
        error = count > CommandArgumentLimits.MaximumCount
            ? "xargs: command exceeds the 65536-argument limit"
            : characters > CommandArgumentLimits.MaximumCharacters
                ? "xargs: command exceeds the 16 MiB UTF-16 argument limit"
                : "";
        return error.Length == 0;
    }

    private sealed class XargsException(string message) : Exception(message);

    private readonly record struct InputParseResult(
        IReadOnlyList<ShellValue> Arguments,
        ReadOnlyMemory<byte> ErrorMessage);
}
