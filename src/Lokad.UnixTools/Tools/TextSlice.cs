using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Processes the opened operands of head or tail in order, borrowing every stdin occurrence.</summary>
internal sealed partial class TextSlice : IShellTool
{
    private const int BufferSize = 64 * 1024;
    private static readonly ReadOnlyMemory<byte> StandardInputName = "standard input"u8.ToArray();
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly IReadOnlyList<TextInputOperand?> _inputs;
    private readonly Selection _selection;
    private readonly Unit _unit;
    private readonly long _count;
    private readonly byte _delimiter;
    private readonly bool _headers;

    private TextSlice(CommandInvocation invocation, IReadOnlyList<TextInputOperand?> inputs,
        Selection selection, Unit unit, long count, byte delimiter, bool headers)
    {
        _stdIn = invocation.StdIn;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _inputs = inputs;
        _selection = selection;
        _unit = unit;
        _count = count;
        _delimiter = delimiter;
        _headers = headers;
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A final zero suffix count suppresses even opens and verbose
        // headers. A +0 origin and head's zero prefix still process inputs.
        if (_selection == Selection.Suffix && _count == 0)
            return 0;

        var head = _selection is Selection.Prefix or Selection.ExceptLast;
        var command = head ? "head" : "tail";
        var hadError = false;
        var firstHeader = true;
        var output = DescriptorWriteResult.Open;
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        byte[] buffer = [];
        using var bufferMemory = host.MemoryBudget.Reserve(0);
        for (var index = 0; index < Math.Max(1, _inputs.Count); index++)
        {
            if (!output.CanAcceptMore || !diagnostics.CanWriteTo(_stdOut))
                break;
            cancellationToken.ThrowIfCancellationRequested();
            if ((_inputs.Count == 0 ? TextInputOperand.StandardInput : _inputs[index]) is not { } input)
            {
                hadError = true;
                await diagnostics.WriteAsync($"{command}: invalid input path\n", cancellationToken).ConfigureAwait(false);
                continue;
            }
            var descriptor = _stdIn;
            var name = head || _inputs.Count > 0 ? StandardInputName : ReadOnlyMemory<byte>.Empty;
            long? size = null;
            if (input.Path is { } path)
            {
                name = path.Display;
                var opened = await host.OpenFileAsync(path.Lookup, cancellationToken).ConfigureAwait(false);
                if (opened.FileDescriptor is not { } openedDescriptor)
                {
                    hadError = true;
                    await diagnostics.WriteAsync(head
                        ? FormatInputError("head: cannot open "u8, name, " for reading: "u8,
                            opened.Error?.Message ?? "No such file or directory\n")
                        : ShellToolErrors.FormatPathError(command, name, opened.Error), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                descriptor = openedDescriptor;
                size = opened.ReadSize;
            }

            var failed = false;
            try
            {
                if (_headers)
                {
                    var header = ByteMemoryBuilder.CreateUnaccounted(0);
                    if (!firstHeader)
                        header.Append((byte)'\n');
                    header.Append("==> "u8).Append(input.IsStandardInput ? StandardInputName : name).Append(" <==\n"u8);
                    output = await host.WriteAsync(_stdOut, header.ToMemory(), cancellationToken).ConfigureAwait(false);
                    firstHeader = false;
                    diagnostics.Observe(_stdOut, output);
                    if (!output.CanAcceptMore)
                    {
                        failed = output.IsError;
                        break;
                    }
                }

                ByteReadResult read;
                try
                {
                    if (_selection == Selection.Prefix)
                        read = await CopyPrefixAsync(descriptor, _count).ConfigureAwait(false);
                    else if (_selection == Selection.ExceptLast && _unit == Unit.Bytes && size is { } length)
                        read = await CopyPrefixAsync(descriptor, Math.Max(0, length - _count)).ConfigureAwait(false);
                    else
                    {
                        // A previous known-size prefix may have used a staging buffer.
                        buffer = [];
                        bufferMemory.Resize(0);
                        using var buffered = new ShellOutputBuffer(host, _stdOut, cancellationToken);
                        var result = await ProcessSuffixAsync(host, descriptor, !input.IsStandardInput,
                            buffered, cancellationToken).ConfigureAwait(false);
                        // Preserve selected bytes before a diagnostic, even on a failed last read.
                        await buffered.FlushAsync().ConfigureAwait(false);
                        output = buffered.Result;
                        diagnostics.Observe(_stdOut, output);
                        if (result.MemoryLimitExceeded)
                            return await MemoryFailureAsync().ConfigureAwait(false);
                        read = result.Read;
                    }
                }
                catch (ShellDescriptorReadException exception)
                {
                    read = ByteReadResult.Failure(0, exception.Error, reachedEoF: true);
                }
                catch (MemoryBudgetExceededException)
                {
                    return await MemoryFailureAsync().ConfigureAwait(false);
                }
                failed = read.IsError || output.IsError;
                diagnostics.Observe(_stdOut, output);
                if (read.Error is { } error)
                {
                    hadError = true;
                    await diagnostics.WriteAsync(head
                        ? FormatInputError("head: error reading "u8, name, ": "u8, error.Message)
                        : ShellToolErrors.FormatReadError(command, name, error), cancellationToken).ConfigureAwait(false);
                }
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
                    var closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: failed || hadError).ConfigureAwait(false);
                    if (closeError is { } error)
                    {
                        hadError = true;
                        await diagnostics.WriteAsync(ShellToolErrors.FormatReadError(command, name, error), cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
            }
        }
        return output.IsError || hadError ? 1 : 0;

        async ValueTask<int> MemoryFailureAsync()
        {
            hadError = true;
            await diagnostics.WriteAsync($"{command}: shared memory budget exhausted\n", cancellationToken).ConfigureAwait(false);
            return 1;
        }

        async Task<ByteReadResult> CopyPrefixAsync(FileDescriptor descriptor, long remaining)
        {
            if (remaining == 0)
                return ByteReadResult.EndOfFile;
            var capacity = _unit == Unit.Bytes ? (int)Math.Min(BufferSize, remaining) : BufferSize;
            if (buffer.Length < capacity)
            {
                bufferMemory.Resize(capacity);
                buffer = new byte[capacity];
            }
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ByteReadResult result;
                int length;
                var maximumBytes = _unit == Unit.Bytes ? (int)Math.Min(buffer.Length, remaining) : buffer.Length;
                using (var read = await host.ReadAsync(descriptor, DescriptorReadRequest.UpTo(maximumBytes), cancellationToken).ConfigureAwait(false))
                {
                    result = read.Result;
                    length = read.Content.Length;
                    if (_unit == Unit.Bytes)
                    {
                        remaining -= length;
                    }
                    else
                    {
                        // Scan a bounded prefix without retaining whole lines or allocating line offsets.
                        for (var index = 0; index < length; index++)
                        {
                            if (read.Content.Span[index] == _delimiter && --remaining == 0)
                            {
                                length = index + 1;
                                break;
                            }
                        }
                    }
                    read.Content[..length].CopyTo(buffer);
                    read.Consume(length);
                }
                // Release the input borrow before writing, including when stdin and stdout alias.
                if (length > 0)
                    output = await host.WriteAsync(_stdOut, buffer.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
                if (result.IsError || result.ReachedEoF || remaining == 0 || !output.CanAcceptMore)
                    return result;
            }
        }

        static ReadOnlyMemory<byte> FormatInputError(
            ReadOnlySpan<byte> prefix, ReadOnlyMemory<byte> name, ReadOnlySpan<byte> suffix, string message)
        {
            // Prefer double quotes only when an apostrophe needs no other shell escaping.
            var quoteStyle = name.Span.Contains((byte)'\'') && name.Span.IndexOfAny("\"$`\\"u8) < 0
                ? ShellQuoteStyle.DoubleQuoted : ShellQuoteStyle.SingleQuoted;
            var diagnostic = BoundedByteMemoryBuilder.CreateUnaccounted(128, ByteMemoryBuilder.MaxMemoryBuilderBytes - 1);
            if (!diagnostic.TryAppend(prefix)
                || !ShellArgumentEscaping.TryAppendQuoted(diagnostic, name.Span, quoteStyle)
                || !diagnostic.TryAppend(suffix)
                || !diagnostic.TryAppend(Utf8Text.Encode(message).Span))
                throw new NotSupportedException("Head diagnostic exceeds 64 MiB.");
            return diagnostic.ToMemory();
        }
    }
}
