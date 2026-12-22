using System;
using System.Collections.Generic;
using System.Text;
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
public sealed partial class Xargs : IShellTool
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
        "  -L MAX-LINES, --max-lines[=MAX-LINES]\n" +
        "                          use at most MAX-LINES logical lines per command\n" +
        "  -P 1, --max-procs=1     run one command at a time (only serial dispatch is supported)\n" +
        "  -n MAX-ARGS, --max-args=MAX-ARGS\n" +
        "                          use at most MAX-ARGS input items per command\n" +
        "  -s MAX-CHARS, --max-chars=MAX-CHARS\n" +
        "                          limit command bytes including each string terminator\n" +
        "  -x, --exit              fail if a requested group exceeds the byte limit\n" +
        "  -t, --verbose           print each command on stderr before running it\n" +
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
    private readonly DispatchOptions _dispatch;

    private sealed record DispatchOptions(Grouping? Grouping, int? MaxBytes, bool ExitOnOverflow, bool Trace);

    private abstract record Grouping(string Name);
    private sealed record ByArguments(int Count) : Grouping("--max-args");
    private sealed record ByLines(int Count) : Grouping("--max-lines");
    private sealed record ByReplacement(ShellValue Marker) : Grouping("--replace");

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
        DispatchOptions dispatch)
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
        _dispatch = dispatch;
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

            // The GNU size limit counts encoded bytes including the command and each NUL.
            // Host admission still independently bounds argument count and decoded characters.
            long commandBytes = Encoding.UTF8.GetByteCount(_commandName) + 1L;
            var initialBytes = commandBytes;
            if (_dispatch.Grouping is not ByReplacement)
                foreach (var argument in _initialArguments)
                    initialBytes += argument.Bytes.Length + 1L;
            if (initialBytes > _dispatch.MaxBytes)
                return await ReportAsync("xargs: cannot fit single argument within argument list size limit\n"u8.ToArray(), 1)
                    .ConfigureAwait(false);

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
            if (parsed.Arguments.Count > 0 && _dispatch.Grouping is ByReplacement { Marker.IsEmpty: true })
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
                if (_dispatch.Trace)
                {
                    using var trace = new BoundedByteMemoryBuilder(128, ByteMemoryBuilder.MaxMemoryBuilderBytes - 1, memory);
                    if (!TryFormatTrace(trace, arguments))
                        return await ReportAsync("xargs: command too long\n"u8.ToArray(), 1).ConfigureAwait(false);
                    var status = await diagnostics.WriteAsync(trace.ToMemory(), cancellationToken).ConfigureAwait(false);
                    if (status.IsError || !diagnostics.CanWriteTo(_invocation.StdOut))
                        return status.IsError ? 1 : exitCode;
                }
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
                        if (!parsed.ErrorMessage.IsEmpty)
                            await diagnostics.WriteAsync(parsed.ErrorMessage, cancellationToken).ConfigureAwait(false);
                        return await ReportCommandErrorAsync("exited with status 255; aborting", 124).ConfigureAwait(false);
                    case CommandExecutionResult.Completed { ExitCode: not 0 }:
                        exitCode = 123;
                        break;
                }
            }
            // Earlier batches have already run by the time the reader discovers a bad quote.
            if (!parsed.ErrorMessage.IsEmpty)
                return await ReportAsync(parsed.ErrorMessage, exitCode == 0 ? 1 : exitCode).ConfigureAwait(false);
            return exitCode;

            Task<int> ReportCommandErrorAsync(string reason, int code) =>
                ReportAsync(Utf8Text.Encode($"xargs: {_commandName}: {reason}\n"), code);

            bool TryFormatTrace(IByteMemoryWriter trace, IReadOnlyList<ShellValue> arguments)
            {
                if (!AppendWord(Utf8Text.Encode(_commandName).Span))
                    return false;
                foreach (var argument in arguments)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!trace.TryAppend((byte)' ') || !AppendWord(argument.Bytes.Span))
                        return false;
                }
                return trace.TryAppend((byte)'\n');

                bool AppendWord(ReadOnlySpan<byte> word)
                {
                    var style = word.IsEmpty || word.Contains((byte)'=')
                        ? ShellQuoteStyle.SingleQuoted
                        : word.Contains((byte)'\'') && word.IndexOfAny("\"$\x60\\"u8) < 0
                            ? ShellQuoteStyle.DoubleQuoted : ShellQuoteStyle.AssignmentValue;
                    return ShellArgumentEscaping.TryAppendQuoted(trace, word, style);
                }
            }

            void AddInputArgument(List<InputItem> arguments, ReadOnlyMemory<byte> input, bool endsLine)
            {
                if (arguments.Count >= CommandArgumentLimits.MaximumCount)
                    throw new XargsException("xargs: input exceeds the 65536-item limit");
                // External argument strings end at their first NUL. Only ordinary quoted mode warns.
                // The command-size limit still charges the complete input item.
                var byteCount = input.Length;
                var nul = input.Span.IndexOf((byte)0);
                if (nul >= 0)
                {
                    sawNul |= _delimiter == null;
                    input = input[..nul];
                }
                argumentMemory.Grow(ParsedArgumentOverheadBytes);
                arguments.Add(new InputItem(ShellValue.FromBytes(input), byteCount, endsLine));
            }

            IEnumerable<IReadOnlyList<ShellValue>> GenerateArguments()
            {
                if (_dispatch.Grouping is ByReplacement { Marker: var replacement })
                {
                    // Preflight the complete command before allocating any replacement values.
                    long occurrences = 0;
                    long literalCharacters = _commandName.Length;
                    var literalBytes = commandBytes + _initialArguments.Count;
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
                            literalBytes += offset;
                            literalCharacters += Encoding.UTF8.GetCharCount(remaining.Span[..offset]);
                            remaining = remaining[(offset + replacement.Bytes.Length)..];
                        }
                        literalBytes += remaining.Length;
                        literalCharacters += Encoding.UTF8.GetCharCount(remaining.Span);
                    }
                    foreach (var item in parsed.Arguments)
                    {
                        var value = item.Value;
                        cancellationToken.ThrowIfCancellationRequested();
                        if (item.ByteCount >= _dispatch.MaxBytes)
                            throw new XargsException("xargs: argument line too long");
                        if (literalBytes + occurrences * item.ByteCount > _dispatch.MaxBytes)
                            throw new XargsException("xargs: argument list too long");
                        CheckArgumentLimits(_initialArguments.Count, literalCharacters
                            + occurrences * Encoding.UTF8.GetCharCount(value.Bytes.Span));
                        // The yielded arguments remain owned until the child command completes.
                        using var commandMemory = memory.CreateScope();
                        var arguments = CreateArguments(_initialArguments.Count, commandMemory);
                        foreach (var argument in _initialArguments)
                            arguments.Add(Replace(argument, item, commandMemory));
                        yield return arguments;
                    }
                    yield break;

                    ShellValue Replace(ShellValue argument, InputItem item, IMemoryBudget commandMemory)
                    {
                        var value = item.Value;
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
                            if (value.Bytes.Length < item.ByteCount)
                                return ShellValue.FromBytes(output.DetachSnapshot());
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
                var strict = _dispatch.ExitOnOverflow || _dispatch.Grouping is ByLines;
                for (var start = 0; start < parsed.Arguments.Count;)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var count = 0;
                    var lines = 0;
                    var characters = initialCharacters;
                    var bytes = initialBytes;
                    var complete = false;
                    while (start + count < parsed.Arguments.Count)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var item = parsed.Arguments[start + count];
                        var size = item.ByteCount + 1L;
                        if (bytes + size > _dispatch.MaxBytes)
                        {
                            if (count == 0 || (strict && initialBytes + size > _dispatch.MaxBytes))
                                throw new XargsException("xargs: argument line too long");
                            if (strict && _dispatch.Grouping != null)
                                throw new XargsException("xargs: argument list too long");
                            complete = true;
                            break;
                        }
                        bytes += size;
                        characters += Encoding.UTF8.GetCharCount(item.Value.Bytes.Span);
                        count++;
                        if (item.EndsLine)
                            lines++;
                        if ((_dispatch.Grouping is ByArguments items && count == items.Count)
                            || (_dispatch.Grouping is ByLines limit && lines == limit.Count))
                        {
                            complete = true;
                            break;
                        }
                    }
                    // A clean EOF flushes a short final group. A syntax error only does so
                    // in ordinary argument mode, without -x or the implicit -x of -L.
                    if (strict && !complete && !parsed.ErrorMessage.IsEmpty)
                        yield break;
                    CheckArgumentLimits((long)_initialArguments.Count + count, characters);
                    using var commandMemory = memory.CreateScope();
                    var arguments = CreateArguments(_initialArguments.Count + count, commandMemory);
                    arguments.AddRange(_initialArguments);
                    for (var index = 0; index < count; index++)
                        arguments.Add(parsed.Arguments[start + index].Value);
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
                        characters += Encoding.UTF8.GetCharCount(argument.Bytes.Span);
                    return characters;
                }
            }

            InputParseResult ParseDelimitedInput(ReadOnlyMemory<byte> bytes, byte delimiter)
            {
                var arguments = new List<InputItem>();
                var start = 0;
                for (var index = 0; index < bytes.Length; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (bytes.Span[index] != delimiter)
                        continue;
                    AddInputArgument(arguments, bytes.Slice(start, index - start), endsLine: true);
                    start = index + 1;
                }
                if (start < bytes.Length)
                    AddInputArgument(arguments, bytes[start..], endsLine: true);
                return new InputParseResult(arguments, ReadOnlyMemory<byte>.Empty);
            }

            InputParseResult ParseQuotedInput(ReadOnlyMemory<byte> bytes)
            {
                var arguments = new List<InputItem>();
                // Removing quotes and escapes cannot enlarge input. All tokens share one arena.
                var arena = ScopedMemory.Allocate(bytes.Length, memory);
                var tokenStart = 0;
                var written = 0;
                var hasToken = false;
                byte quote = 0;
                var escaped = false;
                for (var index = 0; index < bytes.Length; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var value = bytes.Span[index];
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
                    if (value == '\n' || (value is (byte)' ' or (byte)'\t' && (_dispatch.Grouping is not ByReplacement || !hasToken)))
                    {
                        // Empty lines are skipped. A trailing blank leaves the logical line open.
                        var endsLine = value == '\n'
                            && (index == 0 || bytes.Span[index - 1] is not ((byte)' ' or (byte)'\t'));
                        if (!FinishArgument(endsLine))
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
                FinishArgument(endsLine: true);
                return new InputParseResult(arguments, ReadOnlyMemory<byte>.Empty);

                InputParseResult QuoteError() =>
                    new(arguments, Utf8Text.Encode($"xargs: unmatched {(quote == '\'' ? "single" : "double")} quote; by default quotes are special to xargs unless you use the -0 option\n"));

                bool FinishArgument(bool endsLine)
                {
                    if (!hasToken)
                        return true;
                    var token = arena.AsMemory(tokenStart, written - tokenStart);
                    if (_endMarker is { } end && token.Span.SequenceEqual(end.Bytes.Span))
                        return false;
                    AddInputArgument(arguments, token, endsLine);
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

    private readonly record struct InputItem(ShellValue Value, int ByteCount, bool EndsLine);

    private readonly record struct InputParseResult(
        IReadOnlyList<InputItem> Arguments,
        ReadOnlyMemory<byte> ErrorMessage);
}
