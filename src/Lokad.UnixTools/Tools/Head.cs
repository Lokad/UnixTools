using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Copies the requested leading lines or bytes from each input.</summary>
public sealed class Head : IShellTool
{
    private const int ReadBufferSize = 64 * 1024;

    /// <summary> Error prefix for invalid option messages. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorInvalidOptionPrefix = Utf8Text.Encode("head: invalid option -- ");
    /// <summary> Error message for missing option values. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorMissingValue = Utf8Text.Encode("head: missing option value\n");
    private static readonly ReadOnlyMemory<byte> ErrorInvalidCount = Utf8Text.Encode("head: invalid count\n");
    private static readonly ReadOnlyMemory<byte> StandardInputName = "standard input"u8.ToArray();

    /// <summary>Named files and borrowed stdin occurrences, in operand order.</summary>
    private readonly IReadOnlyList<TextInputOperand> _inputs;
    /// <summary> Gets the error message emitted when parsing fails or arguments are invalid. </summary>
    private readonly ReadOnlyMemory<byte> _errorMessage;
    /// <summary> Gets the stdin descriptor used for input. </summary>
    private readonly FileDescriptor _stdIn;
    /// <summary> Gets the stdout descriptor used for output. </summary>
    private readonly FileDescriptor _stdOut;
    /// <summary> Gets the stderr descriptor used for errors. </summary>
    private readonly FileDescriptor _stdErr;
    /// <summary> Gets the output mode used to limit lines or bytes. </summary>
    private readonly HeadMode _mode;
    /// <summary> Gets the line or byte count limit. </summary>
    private readonly long _count;

    private Head(
        IReadOnlyList<TextInputOperand> inputs,
        ReadOnlyMemory<byte> errorMessage,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        HeadMode mode,
        long count)
    {
        _inputs = inputs;
        _errorMessage = errorMessage;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _mode = mode;
        _count = count;
    }

    /// <summary>
    ///     If the provided command invocation is a 'head' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'head' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "head" && !invocation.CommandName.EndsWith("/head"))
            return null;

        var parser = new Parser(invocation);
        return parser.Parse();
    }

    /// <summary>Copies input prefixes without consuming their unread suffixes.</summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        if (!_errorMessage.IsEmpty)
        {
            var diagnostic = await host.WriteAsync(_stdErr, _errorMessage, cancellationToken).ConfigureAwait(false);
            return diagnostic.IsError ? 1 : 2;
        }

        var hadOpenError = false;
        var hadReadError = false;
        var firstHeader = true;
        var output = DescriptorWriteResult.Open;
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        byte[] buffer = [];
        using var bufferMemory = host.MemoryBudget.Reserve(0);
        foreach (var input in _inputs)
        {
            if (!output.CanAcceptMore)
                break;
            cancellationToken.ThrowIfCancellationRequested();
            var descriptor = _stdIn;
            var name = StandardInputName;
            if (input.Path is { } path)
            {
                name = path.Display;
                var opened = await host.OpenFileAsync(path.Lookup, cancellationToken).ConfigureAwait(false);
                if (opened.FileDescriptor is not { } openedDescriptor)
                {
                    hadOpenError = true;
                    await WriteInputErrorAsync(
                        FormatInputError("head: cannot open "u8, name, " for reading: "u8,
                            opened.Error?.Message ?? "No such file or directory\n")).ConfigureAwait(false);
                    continue;
                }
                descriptor = openedDescriptor;
            }

            var failed = false;
            try
            {
                if (_inputs.Count > 1)
                {
                    output = await host.WriteAsync(_stdOut, FormatHeader(name), cancellationToken).ConfigureAwait(false);
                    firstHeader = false;
                }
                failed = output.IsError;
                if (output.CanAcceptMore)
                {
                    var read = await ProcessDescriptorAsync(descriptor).ConfigureAwait(false);
                    failed = read.IsError || output.IsError;
                    if (read.Error is { } error)
                    {
                        hadReadError = true;
                        await WriteInputErrorAsync(
                            FormatInputError("head: error reading "u8, name, ": "u8,
                                error.Message)).ConfigureAwait(false);
                    }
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
                    var closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: failed || hadOpenError || hadReadError).ConfigureAwait(false);
                    if (closeError is { } error)
                    {
                        hadReadError = true;
                        await WriteInputErrorAsync(ShellToolErrors.FormatReadError("head", name, error)).ConfigureAwait(false);
                    }
                }
            }
        }

        return output.IsError || hadReadError || hadOpenError ? 1 : 0;

        async ValueTask WriteInputErrorAsync(ReadOnlyMemory<byte> message)
        {
            // A merged diagnostic shares stdout's downstream lifetime; separate stderr does not.
            diagnostics.Observe(_stdOut, output);
            var diagnostic = await diagnostics.WriteAsync(message, cancellationToken).ConfigureAwait(false);
            if (_stdErr == _stdOut)
                output = diagnostic;
        }

        async Task<ByteReadResult> ProcessDescriptorAsync(FileDescriptor descriptor)
        {
            if (_count == 0)
                return ByteReadResult.EndOfFile;
            if (buffer.Length == 0)
            {
                var length = _mode == HeadMode.Bytes ? (int)Math.Min(ReadBufferSize, _count) : ReadBufferSize;
                bufferMemory.Resize(length);
                buffer = new byte[length];
            }
            var remaining = _count;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ByteReadResult result;
                int length;
                var maximumBytes = _mode == HeadMode.Bytes ? (int)Math.Min(buffer.Length, remaining) : buffer.Length;
                using (var read = await host.ReadAsync(descriptor, DescriptorReadRequest.UpTo(maximumBytes), cancellationToken).ConfigureAwait(false))
                {
                    result = read.Result;
                    length = read.Content.Length;
                    if (_mode == HeadMode.Bytes)
                    {
                        remaining -= length;
                    }
                    else
                    {
                        // Scan a bounded prefix without retaining whole lines or allocating line offsets.
                        for (var index = 0; index < length; index++)
                        {
                            if (read.Content.Span[index] == (byte)'\n' && --remaining == 0)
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

        ReadOnlyMemory<byte> FormatHeader(ReadOnlyMemory<byte> name)
        {
            var header = ByteMemoryBuilder.CreateUnaccounted(0);
            if (!firstHeader)
                header.Append((byte)'\n');
            return header.Append("==> "u8).Append(name).Append(" <==\n"u8).ToMemory();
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

    /// <summary> Parses head command-line arguments into a configured tool instance. </summary>
    private sealed class Parser(CommandInvocation invocation)
    {
        /// <summary> Stores the invocation being parsed. </summary>
        private readonly CommandInvocation _invocation = invocation;
        /// <summary>Accumulates file and stdin operands.</summary>
        private readonly List<TextInputOperand> _inputs = [];
        /// <summary> Stores the first parsing error message encountered. </summary>
        private ReadOnlyMemory<byte> _error = ReadOnlyMemory<byte>.Empty;
        private readonly ShellPath _currentDirectory = invocation.CurrentDirectory;
        /// <summary> Stores the parsed output mode, defaulting to lines. </summary>
        private HeadMode _mode = HeadMode.Lines;
        /// <summary> Stores the parsed count, defaulting to 10. </summary>
        private long _count = 10;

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
                        _inputs.Add(path == "-" ? TextInputOperand.StandardInput
                            : new TextInputOperand(PathResolution.ResolveReadArgument(path, _currentDirectory)));
                        continue;
                    case CommandLineOptionKind.LongOption:
                        _error = FormatInvalidOption(ByteMemoryBuilder.CreateUnaccounted(0).Append("--"u8).Append(item.LongName.Bytes).ToMemory());
                        return BuildErrorTool();
                }
            }

            return new Head(
                _inputs.Count == 0 ? [TextInputOperand.StandardInput] : _inputs,
                ReadOnlyMemory<byte>.Empty,
                _invocation.StdIn,
                _invocation.StdOut,
                _invocation.StdErr,
                _mode,
                _count);

            bool ParseShortOption(byte option)
            {
                switch (option)
                {
                    case (byte)'n':
                        _mode = HeadMode.Lines;
                        break;
                    case (byte)'c':
                        _mode = HeadMode.Bytes;
                        break;
                    default:
                        if (option is >= (byte)'0' and <= (byte)'9')
                        {
                            _mode = HeadMode.Lines;
                            break;
                        }

                        _error = FormatInvalidOption(new byte[] { (byte)'-', option });
                        return false;
                }

                if (!TextSliceArgumentParser.TryReadCountText(_invocation, parser, option, out var text, out _error))
                    return false;
                if (!Integers.TryParseNumber(text.AsSpan(), out _count) || _count < 0)
                {
                    _error = ErrorInvalidCount;
                    return false;
                }
                return true;
            }
        }

        /// <summary>
        /// Builds a configured tool instance that emits the stored parse error.
        /// </summary>
        private IShellTool BuildErrorTool()
        {
            var message = _error.IsEmpty ? ErrorMissingValue : _error;
            return new Head(
                [],
                message,
                _invocation.StdIn,
                _invocation.StdOut,
                _invocation.StdErr,
                HeadMode.Lines,
                0);
        }
    }

    /// <summary> Enumerates the supported head limit modes. </summary>
    private enum HeadMode
    {
        Lines,
        Bytes
    }
}
