using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Wraps long lines to a specified width.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record FoldArgs
{
    [Argument("Maximum line width; defaults to 80.", Short = 'w', Long = "width", ConsumeNextValueVerbatim = true)]
    public int? Width { get; init; }

    [Argument("Width in the form -NUMBER.", ShortNumeric = true)]
    public string? NumericWidth { get; init; }

    [Argument("Count bytes.", Short = 'b', Long = "bytes", AllowRepeated = true)]
    public bool Bytes { get; init; }

    [Argument("Count characters.", Short = 'c', Long = "characters", AllowRepeated = true)]
    public bool Characters { get; init; }

    [Argument("Break after blanks when possible.", Short = 's', Long = "spaces", AllowRepeated = true)]
    public bool Spaces { get; init; }

    [Argument("Display help.", Long = "help", AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Input files; '-' reads standard input.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Wraps UTF-8 text using bounded reads and the shared buffered output writer.</summary>
public sealed class Fold : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<FoldArgs>();

    private const int DefaultWidth = 80;
    // Keep at most three unfinished UTF-8 bytes between reads. Word wrapping separately
    // charges any undecided suffix that crosses the read boundary.
    private const int ReadBufferSize = 64 * 1024;
    private static readonly ReadOnlyMemory<byte> StandardInputDisplay = "-"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> HelpText = Utf8Text.Encode("""
        Usage: fold [OPTION]... [FILE]...
        Wrap long lines; with no FILE, or FILE '-', read standard input.
          -b, --bytes        count bytes
          -c, --characters   count characters
          -s, --spaces       break after blanks when possible
          -w, --width WIDTH  maximum line width (default 80)
              --help         display this help and exit
        Combining marks have zero width; wide Unicode characters have width two.
        Tabs advance to eight-column stops; backspaces move back one column.
        A single wide character or tab is kept whole even if it exceeds the width.
        Only LF ends a line. CR resets the column except in byte mode.

        """);

    private readonly CommandInvocation _invocation;
    private readonly IReadOnlyList<TextInputOperand> _inputs;
    private enum Units { Columns, Characters, Bytes }
    private readonly long _width;
    private readonly Units _units;
    private readonly bool _spaces;

    private Fold(CommandInvocation invocation, IReadOnlyList<TextInputOperand> inputs,
        long width, Units units, bool spaces)
    {
        _invocation = invocation;
        _inputs = inputs;
        _width = width;
        _units = units;
        _spaces = spaces;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not ("fold" or "/usr/bin/fold"))
            return null;

        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames,
                [('w', "width")],
                out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<FoldArgs>(textArguments);
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            var units = Units.Columns;
            long width = DefaultWidth;
            while (tokens.Shift() is { } token)
            {
                var value = token switch
                {
                    ShortArgWithValue { Name: 'w' } option => option.Value,
                    LongArgWithValue { Name: "width" } option => option.Value,
                    NumericShortArg option => option.Value,
                    _ => null
                };
                if (value != null)
                {
                    // A width need not fit a buffer. Preserve the existing public Int32 argument
                    // property while accepting large widths at the command boundary.
                    if (!Integers.TryParseNumber(value.AsSpan(), out width) || width <= 0)
                        return new Error("fold: width must be a positive integer\n"u8.ToArray(), invocation, 1);
                    continue;
                }

                if (token is ShortArgSet flags)
                {
                    foreach (var flag in flags.Options)
                        units = flag switch { 'b' => Units.Bytes, 'c' => Units.Characters, _ => units };
                }
                else if (token is LongArg option)
                    units = option.Name switch { "bytes" => Units.Bytes, "characters" => Units.Characters, _ => units };
                arguments.Add(token);
            }
            var args = Parser.ParseTokenized<FoldArgs>(new TokenizedArguments(arguments));
            if (args.Help)
                return new TextToolHelp(HelpText, invocation.StdOut, failureExitCode: 1);

            var inputs = args.Files.Length == 0
                ? [TextInputOperand.StandardInput]
                : TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
            return new Fold(invocation, inputs, width, units, args.Spaces);
        }
        catch (Exception ex) when (ex is ParseException or ShellPathException)
        {
            return new Error(Utf8Text.Encode($"fold: {ex.Message}\n"), invocation, 1);
        }
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var output = new ShellOutputBuffer(host, _invocation.StdOut, cancellationToken);
        using var scratch = host.MemoryBudget.Reserve(ReadBufferSize);
        var buffer = new byte[ReadBufferSize];
        var hadError = false;
        var diagnostics = new ShellDiagnosticWriter(host, _invocation.StdErr);
        foreach (var input in _inputs)
        {
            if (!output.IsOpen)
                break;
            cancellationToken.ThrowIfCancellationRequested();
            var display = input.Path is { } path ? path.Display : StandardInputDisplay;
            var descriptor = _invocation.StdIn;
            if (input.Path is { } inputPath)
            {
                var opened = await host.OpenFileAsync(inputPath.Lookup, cancellationToken)
                    .ConfigureAwait(false);
                if (opened.FileDescriptor is not { } openedDescriptor)
                {
                    await ReportErrorAsync(ShellToolErrors.FormatPathError("fold", display, opened.Error))
                        .ConfigureAwait(false);
                    hadError = true;
                    continue;
                }
                descriptor = openedDescriptor;
            }

            ByteReadResult read;
            var failed = false;
            try
            {
                read = await ProcessInputAsync(descriptor).ConfigureAwait(false);
                hadError |= read.IsError;
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                if (!input.IsStandardInput)
                {
                    var closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: failed || hadError || output.Result.IsError).ConfigureAwait(false);
                    if (closeError is { } closeFailure)
                    {
                        hadError = true;
                        await ReportErrorAsync(ShellToolErrors.FormatReadError("fold", display, closeFailure)).ConfigureAwait(false);
                    }
                }
            }

            if (read.Error is { } error)
            {
                await ReportErrorAsync(ShellToolErrors.FormatReadError("fold", display, error))
                    .ConfigureAwait(false);
            }
        }

        if (output.Result.IsError)
        {
            await diagnostics.ReportOutputFailureAsync("fold", _invocation.StdOut, output.Result, cancellationToken)
                .ConfigureAwait(false);
            return 1;
        }
        return hadError ? 1 : 0;

        ValueTask<DescriptorWriteResult> ReportErrorAsync(ReadOnlyMemory<byte> message) =>
            diagnostics.WriteAsync(message, output, cancellationToken);

        async ValueTask<ByteReadResult> ProcessInputAsync(FileDescriptor descriptor)
        {
            long column = 0, suffixColumn = 0;
            var previousWidth = 1;
            // A blank is safe to publish immediately. Only bytes after the most recent
            // candidate break can move to the next line, including across reads.
            using var suffix = _spaces ? new ByteMemoryBuilder(0, host.MemoryBudget) : null;
            var breakAfterBlank = false;
            var hasLineContent = false;
            var pending = 0;
            while (output.IsOpen)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await host.ReadBytesAsync(descriptor, buffer.AsMemory(pending), cancellationToken)
                    .ConfigureAwait(false);
                var length = pending + read.BytesRead;
                var terminal = read.ReachedEoF || read.IsError;
                var index = 0;
                var start = 0;
                while (index < length && output.IsOpen)
                {
                    var value = buffer[index];
                    var consumed = 1;
                    var width = value == 0 && _units == Units.Columns ? 0 : 1;
                    var blank = value is (byte)' ' or (byte)'\t';
                    if (value >= 0x80)
                    {
                        var status = Rune.DecodeFromUtf8(buffer.AsSpan(index, length - index), out var rune, out consumed);
                        if (status == OperationStatus.NeedMoreData && !terminal)
                            break;
                        if (status != OperationStatus.Done)
                            consumed = 1;
                        else
                        {
                            width = _units switch
                            {
                                Units.Bytes => consumed,
                                Units.Characters => 1,
                                _ => TextDisplayWidth.GetWidth(rune)
                            };
                            blank = TextDisplayWidth.IsBlank(rune);
                        }
                    }

                    var next = Advance(column, value, width);
                    if (next > _width && breakAfterBlank)
                    {
                        await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                        hasLineContent = index != start || suffix is { Length: > 0 };
                        await PublishSuffixAsync().ConfigureAwait(false);
                        column = suffixColumn;
                        next = Advance(column, value, width);
                        breakAfterBlank = false;
                    }
                    // Blanks may leave a word that still does not fit, for instance before a tab.
                    if (next > _width && hasLineContent)
                    {
                        await output.WriteAsync(buffer.AsMemory(start, index - start)).ConfigureAwait(false);
                        await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                        start = index;
                        next = Advance(0, value, width);
                    }

                    column = next;
                    hasLineContent = value != (byte)'\n';
                    index += consumed;
                    if (_spaces && (blank || !hasLineContent))
                    {
                        await PublishSuffixAsync().ConfigureAwait(false);
                        await output.WriteAsync(buffer.AsMemory(start, index - start)).ConfigureAwait(false);
                        start = index;
                        breakAfterBlank = blank;
                        suffixColumn = 0;
                    }
                    else if (breakAfterBlank)
                        suffixColumn = Advance(suffixColumn, value, width);
                    if (value != (byte)'\b')
                        previousWidth = width;
                }

                if (breakAfterBlank && !terminal && suffix != null)
                    suffix.Append(buffer.AsSpan(start, index - start));
                else
                {
                    await PublishSuffixAsync().ConfigureAwait(false);
                    await output.WriteAsync(buffer.AsMemory(start, index - start)).ConfigureAwait(false);
                }
                await output.FlushAsync().ConfigureAwait(false);
                if (terminal)
                    return read;
                pending = length - index;
                buffer.AsSpan(index, pending).CopyTo(buffer);
            }
            return default;

            long Advance(long current, byte value, int width) => value switch
            {
                (byte)'\n' => 0,
                (byte)'\r' when _units != Units.Bytes => 0,
                (byte)'\b' when _units != Units.Bytes => Math.Max(0, current - previousWidth),
                (byte)'\t' when _units != Units.Bytes => current + 8 - current % 8,
                _ => current + width
            };

            async ValueTask PublishSuffixAsync()
            {
                if (suffix is not { Length: > 0 })
                    return;
                await output.WriteAsync(suffix.ToMemory()).ConfigureAwait(false);
                suffix.Truncate(0);
            }
        }
    }
}
