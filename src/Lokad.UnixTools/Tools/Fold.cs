using System;
using System.Linq;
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
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Wraps long lines to a specified width.")]
public partial record FoldArgs
{
    [Argument("Maximum line width; defaults to 80.", Short = 'w', Long = "width")]
    public int? Width { get; init; }

    [Argument("Display help.", Long = "help")]
    public bool Help { get; init; }

    [Argument("Input files; '-' reads standard input.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Wraps UTF-8 text using bounded reads and the shared buffered output writer.</summary>
public sealed class Fold : IShellTool
{
    private const int DefaultWidth = 80;
    // Independent of the requested width and line length. Up to three trailing UTF-8
    // bytes remain in this buffer between reads; output uses the shared 64 KiB buffer.
    private const int ReadBufferSize = 64 * 1024;
    private static readonly ReadOnlyMemory<byte> StandardInputDisplay = "-"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> HelpText = Utf8Text.Encode("""
        Usage: fold [OPTION]... [FILE]...
        Wrap long lines; with no FILE, or FILE '-', read standard input.
          -w, --width WIDTH  maximum line width (default 80)
              --help         display this help and exit
        Combining marks have zero width; wide Unicode characters have width two.
        Tabs advance to eight-column stops; backspaces move back one column.
        A single wide character or tab is kept whole even if it exceeds the width.
        Only LF ends a line; CR is preserved and counts as one column.
        Byte-count and word-boundary wrapping are not supported.

        """);

    private readonly CommandInvocation _invocation;
    private readonly IReadOnlyList<TextInputOperand> _inputs;
    private readonly int _width;

    private Fold(CommandInvocation invocation, IReadOnlyList<TextInputOperand> inputs, int width)
    {
        _invocation = invocation;
        _inputs = inputs;
        _width = width;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not ("fold" or "/usr/bin/fold"))
            return null;

        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var args = Parser.Parse<FoldArgs>(textArguments);
            if (args.Help)
                return new TextToolHelp(HelpText, invocation.StdOut, failureExitCode: 1);
            var width = args.Width ?? DefaultWidth;
            if (width <= 0)
                return new Error(Utf8Text.Encode("fold: width must be greater than zero\n"), invocation, 1);

            var inputs = args.Files.Length == 0
                ? [TextInputOperand.StandardInput]
                : TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
            return new Fold(invocation, inputs, width);
        }
        catch (Exception ex) when (ex is ParseException or ShellPathException)
        {
            return new Error(Utf8Text.Encode($"fold: {ex.Message}\n"), invocation, 1);
        }
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var output = new ShellOutputBuffer(host, _invocation.StdOut, cancellationToken);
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
            var column = 0;
            // Backspaces can return to column zero without emptying the line.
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
                    var width = 1;
                    if (value >= 0x80)
                    {
                        var status = Rune.DecodeFromUtf8(buffer.AsSpan(index, length - index), out var rune, out consumed);
                        if (status == OperationStatus.NeedMoreData && !terminal)
                            break;
                        // Preserve malformed bytes, counting each as one column like sdiff.
                        if (status != OperationStatus.Done)
                            consumed = 1;
                        else
                            width = TextDisplayWidth.GetWidth(rune);
                    }

                    long nextColumn = value switch
                    {
                        (byte)'\n' => 0,
                        (byte)'\b' => Math.Max(0, column - 1),
                        (byte)'\t' => (long)column + 8 - column % 8,
                        _ => (long)column + width
                    };
                    // Keep zero-width marks with the preceding character, even when
                    // that character is wider than the requested line width.
                    if (nextColumn > _width && hasLineContent && width > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(start, index - start)).ConfigureAwait(false);
                        await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                        start = index;
                        nextColumn = value switch
                        {
                            (byte)'\t' => 8,
                            (byte)'\b' => 0,
                            _ => width
                        };
                    }
                    column = (int)nextColumn;
                    hasLineContent = value != (byte)'\n';
                    index += consumed;
                }

                await output.WriteAsync(buffer.AsMemory(start, index - start)).ConfigureAwait(false);
                // Publish each bounded input batch before further reads or file opens, so a
                // closed downstream consumer stops input work even on newline-free streams.
                await output.FlushAsync().ConfigureAwait(false);
                if (terminal)
                    return read;
                pending = length - index;
                buffer.AsSpan(index, pending).CopyTo(buffer);
            }
            return default;
        }
    }
}
