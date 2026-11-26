using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Emits an input suffix or streams from an offset with bounded retained memory.</summary>
/// <remarks>
/// Follow modes (-f/-F) are not supported by the current operation model.
/// </remarks>
public sealed class Tail : IShellTool
{
    private const int BufferSize = 64 * 1024;
    // Charge full arrays, including unused ends, plus array and linked-list node overhead.
    private const int BlockOverheadBytes = 128;
    private static readonly ReadOnlyMemory<byte> ErrorMemoryLimit =
        Utf8Text.Encode("tail: shared memory budget exhausted\n");

    /// <summary> Error prefix for invalid option messages. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorInvalidOptionPrefix = Utf8Text.Encode("tail: invalid option -- ");
    /// <summary> Error message for missing option values. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorMissingValue = Utf8Text.Encode("tail: missing option value\n");
    private static readonly ReadOnlyMemory<byte> ErrorInvalidCount = Utf8Text.Encode("tail: invalid count\n");
    /// <summary> Error message for unsupported follow mode. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorFollowNotSupported = Utf8Text.Encode("tail: follow mode is not supported\n");

    /// <summary> Gets the input file paths to read. </summary>
    private readonly IReadOnlyList<ResolvedPath> _paths;
    /// <summary> Gets the error message emitted when parsing fails or arguments are invalid. </summary>
    private readonly ReadOnlyMemory<byte> _errorMessage;
    /// <summary> Gets the stdin descriptor used for input. </summary>
    private readonly FileDescriptor _stdIn;
    /// <summary> Gets the stdout descriptor used for output. </summary>
    private readonly FileDescriptor _stdOut;
    /// <summary> Gets the stderr descriptor used for errors. </summary>
    private readonly FileDescriptor _stdErr;
    /// <summary> Gets the output mode used to limit lines or bytes. </summary>
    private readonly TailMode _mode;
    /// <summary> Gets whether the count is measured from the beginning or the end of the input. </summary>
    private readonly TailOrigin _origin;
    /// <summary> Gets the line or byte count limit. </summary>
    private readonly long _count;

    private Tail(
        IReadOnlyList<ResolvedPath> paths,
        ReadOnlyMemory<byte> errorMessage,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        TailMode mode,
        TailOrigin origin,
        long count)
    {
        _paths = paths;
        _errorMessage = errorMessage;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _mode = mode;
        _origin = origin;
        _count = count;
    }

    /// <summary>
    ///     If the provided command invocation is a 'tail' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'tail' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsTailName(invocation.CommandName))
        {
            return null;
        }

        var parser = new Parser(invocation);
        return parser.Parse();
    }

    /// <summary>
    /// Executes the tail tool using the provided host.
    /// </summary>
    /// <remarks>
    /// Read failures preserve selected bytes before their diagnostic and do not skip later files.
    /// Stopped diagnostics stop later inputs only when merged with stdout. Memory-limit rejection
    /// fails the command, discards the current suffix and takes precedence over a read error from the same batch.
    /// Input cleanup preserves earlier failures; stdin remains borrowed.
    /// </remarks>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        if (!_errorMessage.IsEmpty)
        {
            await host.WriteAsync(_stdErr, _errorMessage, cancellationToken).ConfigureAwait(false);
            return 2;
        }

        var hadError = false;
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        for (var index = 0; index < Math.Max(1, _paths.Count); index++)
        {
            if (!output.IsOpen || !diagnostics.CanWriteTo(_stdOut))
                break;

            var descriptor = _stdIn;
            var display = ReadOnlyMemory<byte>.Empty;
            var ownsInput = _paths.Count > 0;
            if (ownsInput)
            {
                var path = _paths[index];
                display = path.Display;
                if (_paths.Count > 1)
                {
                    await output.WriteAsync(FormatHeader(path.Display)).ConfigureAwait(false);
                    await output.FlushAsync().ConfigureAwait(false);
                    if (!output.IsOpen)
                        break;
                }

                var opened = await host.OpenFileAsync(path.Lookup, cancellationToken).ConfigureAwait(false);
                if (opened.FileDescriptor is not { } openedDescriptor)
                {
                    await ReportErrorAsync(ShellToolErrors.FormatPathError("tail", display, opened.Error))
                        .ConfigureAwait(false);
                    hadError = true;
                    continue;
                }
                descriptor = openedDescriptor;
            }

            var failed = false;
            try
            {
                InputProcessingResult result;
                try { result = await ProcessDescriptorAsync(descriptor, ownsInput).ConfigureAwait(false); }
                catch (ShellDescriptorReadException exception)
                {
                    result = new InputProcessingResult(ByteReadResult.Failure(0, exception.Error, reachedEoF: true), MemoryLimitExceeded: false);
                }
                catch (MemoryBudgetExceededException)
                {
                    result = new InputProcessingResult(ByteReadResult.EndOfFile, MemoryLimitExceeded: true);
                }
                failed = result.Read.IsError || result.MemoryLimitExceeded;
                // Preserve data-before-diagnostic ordering when stdout and stderr share a descriptor.
                await output.FlushAsync().ConfigureAwait(false);
                failed |= output.Result.IsError;
                hadError |= failed;
                if (result.MemoryLimitExceeded)
                {
                    await ReportErrorAsync(ErrorMemoryLimit).ConfigureAwait(false);
                    return 1;
                }
                else if (result.Read.Error is { } error)
                    await ReportErrorAsync(ShellToolErrors.FormatReadError("tail", display, error)).ConfigureAwait(false);
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                if (ownsInput)
                {
                    var closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: failed || hadError).ConfigureAwait(false);
                    if (closeError is { } error)
                    {
                        hadError = true;
                        await ReportErrorAsync(ShellToolErrors.FormatReadError("tail", display, error)).ConfigureAwait(false);
                    }
                }
            }
        }

        return output.Result.IsError || hadError ? 1 : 0;

        ValueTask<DescriptorWriteResult> ReportErrorAsync(ReadOnlyMemory<byte> message) =>
            diagnostics.WriteAsync(message, output, cancellationToken);

        async ValueTask<InputProcessingResult> ProcessDescriptorAsync(FileDescriptor descriptor, bool allowSeeking)
        {
            if (_origin == TailOrigin.End && _count == 0)
                return default;

            using var source = new HostDescriptorReadStream(host, descriptor, cancellationToken);
            if (allowSeeking && _mode == TailMode.Bytes)
                await source.EnableRandomAccessAsync(host.MemoryBudget, cancellationToken).ConfigureAwait(false);
            if (source.CanSeek)
                source.Position = _origin == TailOrigin.End
                    ? Math.Max(0, source.Length - _count) : Math.Min(source.Length, Math.Max(0, _count - 1));

            // Whole-record readers would still materialize arbitrarily long lines in byte
            // mode and while skipping lines. Pack short reads into fixed-size blocks instead.
            using var memory = host.MemoryBudget.Reserve(BufferSize);
            var buffer = new byte[BufferSize];
            var blocks = new LinkedList<byte[]>();
            // Keep at most one removed node and reuse it before allocating another.
            // Active blocks and the cached spare share the session allowance.
            LinkedListNode<byte[]>? spareBlock = null;
            var headOffset = 0;
            var tailLength = 0;
            var retainedLength = 0;
            var terminators = 0L;
            var skip = Math.Max(0, _count - 1);
            var read = ByteReadResult.EndOfFile;
            try
            {
                while (output.IsOpen)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ByteReadResult result;
                    if (source.CanSeek)
                    {
                        var count = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                        result = source.ReadFailure.Error is { } error
                            ? ByteReadResult.Failure(count, error, reachedEoF: true)
                            : count == 0 ? ByteReadResult.EndOfFile
                            : ByteReadResult.Success(count, source.Position >= source.Length);
                    }
                    else
                        result = await host.ReadBytesAsync(descriptor, buffer.AsMemory(0, BufferSize), cancellationToken)
                            .ConfigureAwait(false);
                    ReadOnlyMemory<byte> content = buffer.AsMemory(0, result.BytesRead);
                    if (source.CanSeek)
                        await output.WriteAsync(content).ConfigureAwait(false);
                    else if (_origin == TailOrigin.Start)
                    {
                        if (_mode == TailMode.Lines)
                        {
                            content = SkipLines(content, ref skip);
                        }
                        else
                        {
                            var skippedBytes = (int)Math.Min(skip, content.Length);
                            skip -= skippedBytes;
                            content = content[skippedBytes..];
                        }
                        await output.WriteAsync(content).ConfigureAwait(false);
                    }
                    else if (!content.IsEmpty && !TryRetain(content))
                    {
                        return new InputProcessingResult(result, MemoryLimitExceeded: true);
                    }

                    if (result.IsError || result.ReachedEoF)
                    {
                        read = result;
                        break;
                    }
                }

                while (blocks.Count > 0 && output.IsOpen)
                {
                    var content = HeadContent();
                    await output.WriteAsync(content).ConfigureAwait(false);
                    DiscardBytes(content.Length);
                }
                return new InputProcessingResult(read, MemoryLimitExceeded: false);
            }
            finally
            {
                blocks.Clear();
                spareBlock = null;
            }

            bool TryRetain(ReadOnlyMemory<byte> content)
            {
                if (_mode == TailMode.Lines)
                {
                    terminators += content.Span.Count((byte)'\n');
                    // A nonempty, unterminated suffix counts as a line too.
                    var excessLines = Math.Max(0, terminators - _count + (content.Span[^1] == '\n' ? 0 : 1));
                    terminators -= excessLines;
                    while (excessLines > 0 && blocks.Count > 0)
                    {
                        var head = HeadContent();
                        var remainder = SkipLines(head, ref excessLines);
                        DiscardBytes(head.Length - remainder.Length);
                    }
                    content = SkipLines(content, ref excessLines);
                }
                else
                {
                    // Excess bytes cannot exceed the retained data plus this fixed-size read.
                    var excessBytes = (int)Math.Max(0, retainedLength + content.Length - _count);
                    var discardedBytes = Math.Min(excessBytes, retainedLength);
                    DiscardBytes(discardedBytes);
                    content = content[(excessBytes - discardedBytes)..];
                }

                while (!content.IsEmpty)
                {
                    if (blocks.Last is not { } last || tailLength == BufferSize)
                    {
                        if (spareBlock == null && !memory.TryResize(memory.Bytes + BufferSize + BlockOverheadBytes))
                            return false;
                        last = spareBlock ?? new LinkedListNode<byte[]>(new byte[BufferSize]);
                        spareBlock = null;
                        blocks.AddLast(last);
                        tailLength = 0;
                    }
                    var copied = Math.Min(BufferSize - tailLength, content.Length);
                    content[..copied].CopyTo(last.Value.AsMemory(tailLength));
                    tailLength += copied;
                    retainedLength += copied;
                    content = content[copied..];
                }
                return true;
            }

            ReadOnlyMemory<byte> HeadContent() => blocks.First is { } first
                ? first.Value.AsMemory(headOffset, (first == blocks.Last ? tailLength : BufferSize) - headOffset)
                : ReadOnlyMemory<byte>.Empty;

            void DiscardBytes(int count)
            {
                retainedLength -= count;
                while (count > 0)
                {
                    var length = HeadContent().Length;
                    if (count < length)
                    {
                        headOffset += count;
                        return;
                    }
                    if (spareBlock != null)
                        memory.Resize(memory.Bytes - BufferSize - BlockOverheadBytes);
                    spareBlock = blocks.First;
                    blocks.RemoveFirst();
                    headOffset = 0;
                    count -= length;
                }
            }

            static ReadOnlyMemory<byte> SkipLines(ReadOnlyMemory<byte> content, ref long count)
            {
                while (count > 0)
                {
                    var newline = content.Span.IndexOf((byte)'\n');
                    if (newline < 0)
                        return ReadOnlyMemory<byte>.Empty;
                    content = content[(newline + 1)..];
                    count--;
                }
                return content;
            }
        }
    }

    /// <summary>Keeps a host read failure separate from rejecting the retained suffix.</summary>
    private readonly record struct InputProcessingResult(ByteReadResult Read, bool MemoryLimitExceeded);

    /// <summary>
    /// Formats an invalid option error message.
    /// </summary>
    private static ReadOnlyMemory<byte> FormatInvalidOption(ReadOnlyMemory<byte> optionBytes)
    {
        var buffer = new byte[ErrorInvalidOptionPrefix.Length + optionBytes.Length + 1];
        ErrorInvalidOptionPrefix.CopyTo(buffer.AsMemory());
        optionBytes.CopyTo(buffer.AsMemory(ErrorInvalidOptionPrefix.Length));
        buffer[^1] = (byte)'\n';
        return buffer;
    }

    /// <summary>
    /// Formats a header line when multiple files are processed.
    /// </summary>
    private static ReadOnlyMemory<byte> FormatHeader(ReadOnlyMemory<byte> path)
    {
        var prefix = Utf8Text.Encode("==> ");
        var suffix = Utf8Text.Encode(" <==\n");
        var buffer = new byte[prefix.Length + path.Length + suffix.Length];
        var offset = 0;
        prefix.CopyTo(buffer.AsMemory(offset));
        offset += prefix.Length;
        path.CopyTo(buffer.AsMemory(offset));
        offset += path.Length;
        suffix.CopyTo(buffer.AsMemory(offset));
        return buffer;
    }

    /// <summary>
    /// Returns true when the invocation name refers to tail.
    /// </summary>
    private static bool IsTailName(string name) => name is "tail" || name.EndsWith("/tail");

    /// <summary> Parses tail command-line arguments into a configured tool instance. </summary>
    private sealed class Parser
    {
        /// <summary> Stores the invocation being parsed. </summary>
        private readonly CommandInvocation _invocation;
        /// <summary> Accumulates file path arguments. </summary>
        private readonly List<ResolvedPath> _paths = [];
        /// <summary> Stores the first parsing error message encountered. </summary>
        private ReadOnlyMemory<byte> _error = ReadOnlyMemory<byte>.Empty;
        private readonly ShellPath _currentDirectory;
        /// <summary> Stores the parsed output mode, defaulting to lines. </summary>
        private TailMode _mode = TailMode.Lines;
        /// <summary> Stores whether the count starts at the beginning or the end of the input. </summary>
        private TailOrigin _origin = TailOrigin.End;
        /// <summary> Stores the parsed count, defaulting to 10. </summary>
        private long _count = 10;

        public Parser(CommandInvocation invocation)
        {
            _invocation = invocation;
            _currentDirectory = invocation.CurrentDirectory;
        }

        public IShellTool Parse()
        {
            var parser = new CommandLineOptionParser(_invocation.Arguments, allowSingleDashLongOptions: false);
            while (parser.TryRead(out var item))
            {
                switch (item.Kind)
                {
                    case CommandLineOptionKind.ShortOption:
                        if (!ParseShortOption(item.ShortName))
                        {
                            return BuildErrorTool();
                        }

                        continue;
                    case CommandLineOptionKind.Argument:
                        if (!_invocation.TryDecodeArgument(item.ArgumentValue, out var path, out _error))
                            return BuildErrorTool();
                        _paths.Add(PathResolution.ResolveReadArgument(path, _currentDirectory));
                        continue;
                    case CommandLineOptionKind.LongOption:
                        _error = FormatInvalidOption(ByteMemoryBuilder.CreateUnaccounted(0).Append("--"u8).Append(item.LongName.Bytes).ToMemory());
                        return BuildErrorTool();
                }
            }

            return new Tail(
                _paths,
                ReadOnlyMemory<byte>.Empty,
                _invocation.StdIn,
                _invocation.StdOut,
                _invocation.StdErr,
                _mode,
                _origin,
                _count);

            bool ParseShortOption(byte option)
            {
                switch (option)
                {
                    case (byte)'n':
                        _mode = TailMode.Lines;
                        break;
                    case (byte)'c':
                        _mode = TailMode.Bytes;
                        break;
                    case (byte)'f':
                    case (byte)'F':
                        _error = ErrorFollowNotSupported;
                        return false;
                    default:
                        if (option is >= (byte)'0' and <= (byte)'9')
                        {
                            _mode = TailMode.Lines;
                            break;
                        }

                        _error = FormatInvalidOption(new byte[] { (byte)'-', option });
                        return false;
                }

                if (!TextSliceArgumentParser.TryReadCountText(_invocation, parser, option, out var value, out _error))
                    return false;
                // The minimum signed value has no positive signed magnitude.
                if (!Integers.TryParseNumber(value.AsSpan(), out var parsed) || parsed == long.MinValue)
                {
                    _error = ErrorInvalidCount;
                    return false;
                }

                _origin = value.StartsWith('+')
                    ? TailOrigin.Start
                    : TailOrigin.End;
                _count = Math.Abs(parsed);
                return true;
            }
        }

        /// <summary>
        /// Builds a configured tool instance that emits the stored parse error.
        /// </summary>
        private IShellTool BuildErrorTool()
        {
            var message = _error.IsEmpty ? ErrorMissingValue : _error;
            return new Tail(
                [],
                message,
                _invocation.StdIn,
                _invocation.StdOut,
                _invocation.StdErr,
                TailMode.Lines,
                TailOrigin.End,
                0);
        }
    }

    /// <summary> Enumerates the supported tail limit modes. </summary>
    private enum TailMode
    {
        Lines,
        Bytes
    }

    /// <summary> Indicates which end of the input a tail count is relative to. </summary>
    private enum TailOrigin
    {
        End,
        Start
    }
}
