using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Converts text between character encodings.",
    ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record IconvArgs
{
    [Argument("Source encoding (default UTF-8).", Short = 'f', Long = "from-code", ConsumeNextValueVerbatim = true)]
    public string? FromCode { get; init; }

    [Argument("Destination encoding (default UTF-8).", Short = 't', Long = "to-code", ConsumeNextValueVerbatim = true)]
    public string? ToCode { get; init; }

    [Argument("Output file (default stdout).", Short = 'o', Long = "output", ConsumeNextValueVerbatim = true)]
    public string? Output { get; init; }

    [Argument("List supported encoding names.", Short = 'l', Long = "list", AllowRepeated = true)]
    public bool List { get; init; }

    [Argument("Discard invalid or unrepresentable characters.", Short = 'c', AllowRepeated = true)]
    public bool Discard { get; init; }

    [Argument("Accepted for GNU/Linux compatibility; has no effect.", Short = 's', Long = "silent", AllowRepeated = true)]
    public bool Silent { get; init; }

    [Argument("Print input names on stderr.", Long = "verbose", AllowRepeated = true)]
    public bool Verbose { get; init; }

    [Argument("Display help.", Short = '?', Long = "help")]
    public bool Help { get; init; }

    [Argument("Display usage.", Long = "usage")]
    public bool Usage { get; init; }

    [Argument("Display the implementation version.", Short = 'V', Long = "version")]
    public bool Version { get; init; }

    [Argument("Input files; omitted or '-' reads stdin.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Converts byte streams using only .NET codecs and host-owned I/O.</summary>
/// <remarks>
/// UTF-8 is the locale-independent default. Generic UTF-16/32 consume a matching
/// BOM, default to little endian, and emit a little-endian BOM on nonempty output.
/// Explicit LE/BE names preserve BOM characters. Conversion state resets per file.
/// Only //IGNORE is supported; transliteration and custom codecs are excluded.
/// Character mappings and malformed-sequence classification follow the .NET codecs.
/// Strict conversion publishes the valid prefix before reporting a codec error.
/// </remarks>
public sealed class Iconv : IShellTool
{
    private const int BufferSize = 64 * 1024;
    // Explicit newlines keep help LF-only regardless of source-file line endings.
    private static readonly ReadOnlyMemory<byte> HelpMessage = (
        "Usage: iconv [OPTION]... [FILE]...\n"u8 +
        "Convert text between character encodings; no FILE or '-' reads stdin.\n"u8 +
        "\n"u8 +
        "  -f, --from-code=NAME  source encoding (default UTF-8)\n"u8 +
        "  -t, --to-code=NAME    destination encoding (default UTF-8)\n"u8 +
        "  -o, --output=FILE     output file (default stdout)\n"u8 +
        "  -l, --list            list supported encoding names\n"u8 +
        "  -c                    discard invalid or unrepresentable characters\n"u8 +
        "  -s, --silent          accepted for compatibility; has no effect\n"u8 +
        "      --verbose         print input names on stderr\n"u8 +
        "  -?, --help            display this help and exit\n"u8 +
        "      --usage           display usage and exit\n"u8 +
        "  -V, --version         display version information and exit\n"u8 +
        "\n"u8 +
        "UTF-8 defaults; generic UTF-16/32 use BOMs and otherwise little endian.\n"u8 +
        "//IGNORE discards invalid/unrepresentable characters and exits 1 if any.\n"u8 +
        "-c continues silently and exits 1 if it discards any characters.\n"u8 +
        "Incomplete final sequences remain errors. //TRANSLIT is unsupported.\n"u8 +
        "Use --list for supported names. Locale settings are ignored.\n"u8 +
        "Conversion errors may omit the last buffered block from partial output.\n"u8 +
        "An output alias requires space to retain the converted bytes before writing.\n"u8).ToArray();

    private readonly CommandInvocation _invocation;
    private readonly IconvArgs _args;
    private readonly Encoding _from;
    private readonly Encoding _to;
    private readonly bool _readBom;
    private readonly bool _writeBom;
    private readonly bool _ignore;
    private readonly ResolvedPath? _output;
    // An absent file operand denotes standard input.
    private readonly IReadOnlyList<ResolvedPath?> _inputs;

    private Iconv(CommandInvocation invocation, IconvArgs args, Encoding from, Encoding to,
        bool readBom, bool writeBom, bool ignore, ResolvedPath? output, IReadOnlyList<ResolvedPath?> inputs)
    {
        _invocation = invocation;
        _args = args;
        _from = from;
        _to = to;
        _readBom = readBom;
        _writeBom = writeBom;
        _ignore = ignore;
        _output = output;
        _inputs = inputs;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not ("iconv" or "/usr/bin/iconv"))
            return null;
        try
        {
            if (!TextToolIO.TryGetUnixArguments(invocation, [('f', "from-code"), ('t', "to-code"), ('o', "output")],
                    out var arguments, out var decodeError))
                return new Error(decodeError, invocation, 1);
            var args = Parser.Parse<IconvArgs>(arguments);
            if (args.Help || args.Usage)
                return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 1);
            if (args.Version)
                return new TextToolHelp(Utf8Text.Encode($"iconv (Lokad.UnixTools) {typeof(Iconv).Assembly.GetName().Version}\n"), invocation.StdOut, failureExitCode: 1);
            if (args.List)
                return new TextToolHelp(Utf8Text.Encode(string.Join("\n", TextEncodingCatalog.Names.Order(StringComparer.Ordinal)) + "\n"), invocation.StdOut, failureExitCode: 1);

            // glibc ignores '=' in codec names. Keep the output path byte-for-byte literal.
            var fromName = args.FromCode?.TrimStart('=') ?? "UTF-8";
            var toName = args.ToCode?.TrimStart('=') ?? "UTF-8";
            var ignore = toName.EndsWith("//IGNORE", StringComparison.OrdinalIgnoreCase);
            if (ignore)
                toName = toName[..^8];
            if (fromName.Contains("//", StringComparison.Ordinal) || toName.Contains("//", StringComparison.Ordinal))
                return Failure("unsupported encoding suffix; only destination //IGNORE is supported");
            if (!TextEncodingCatalog.TryGetEncoding(fromName, out var from))
                return Failure($"unsupported source encoding '{fromName}'; use --list");
            if (!TextEncodingCatalog.TryGetEncoding(toName, out var to))
                return Failure($"unsupported destination encoding '{toName}'; use --list");
            var inputs = new List<ResolvedPath?>();
            foreach (var file in args.Files)
            {
                if (file.Raw == "-")
                    inputs.Add(null);
                else if (PathResolution.TryResolveReadArgument(file.Raw, invocation.CurrentDirectory, out var path))
                    inputs.Add(path);
                else
                    return Failure($"invalid input path '{file.Raw}'");
            }
            if (inputs.Count == 0)
                inputs.Add(null);
            ResolvedPath? output = null;
            if (args.Output is { } outputText)
            {
                if (!PathResolution.TryResolveReadArgument(outputText, invocation.CurrentDirectory, out var resolved))
                    return Failure($"invalid output path '{outputText}'");
                output = resolved;
            }
            return new Iconv(invocation, args, from, to, HasBom(fromName), HasBom(toName), ignore, output, inputs);

            IShellTool Failure(string message) => new Error(Utf8Text.Encode($"iconv: {message}\n"), invocation, 1);
            static bool HasBom(string name) => name.Equals("UTF-16", StringComparison.OrdinalIgnoreCase)
                || name.Equals("UTF16", StringComparison.OrdinalIgnoreCase)
                || name.Equals("UTF-32", StringComparison.OrdinalIgnoreCase)
                || name.Equals("UTF32", StringComparison.OrdinalIgnoreCase);
        }
        catch (ParseException exception)
        {
            return new Error(Utf8Text.Encode($"iconv: {exception.Message}\n"), invocation, 64);
        }
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var hadError = false;
        var discardedCharacters = false;
        var reportDiscards = _ignore && !_args.Discard;
        var inputName = "-";
        ReadOnlyMemory<byte> inputDisplay = default;
        var diagnostics = new ShellDiagnosticWriter(host, _invocation.StdErr);
        ExceptionDispatchInfo? cleanupFailure = null;
        OperationError? cleanupError = null;
        ByteReadResult readFailure = default;
        FileOpenResult?[]? pendingInputs = null;
        IReadOnlyList<FilePathResolutionResult>? captures = null;
        var creation = FileCreationMode.OpenOrCreate;
        var deferReplacement = false;
        IMemoryReservation? preparation = null;
        try
        {
            try
            {
                if (_output is { } outputFile)
                {
                    if (_inputs.Any(static input => input.HasValue))
                    {
                        // Allow for per-operand lookups, captured versions and pending descriptors.
                        if (!host.MemoryBudget.TryReserve(512L * _inputs.Count, out preparation))
                        {
                            await ReportAsync("shared memory budget exhausted").ConfigureAwait(false);
                            return 1;
                        }
                        if (!await PrepareInputsAsync(outputFile).ConfigureAwait(false))
                            return 1;
                    }
                    OperationError? error;
                    if (deferReplacement && preparation != null)
                        error = await WriteDeferredAsync(outputFile, preparation).ConfigureAwait(false);
                    else
                    {
                        await using var source = OpenConversion();
                        error = await host.WriteFileAsync(outputFile.Lookup, source, creation,
                            cancellationToken).ConfigureAwait(false);
                    }
                    if (error != null)
                    {
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("iconv", outputFile.Display, error),
                            cancellationToken).ConfigureAwait(false);
                        return 1;
                    }
                }
                else
                {
                    await using var source = OpenConversion();
                    using var output = diagnostics.CreateOutputStream(_invocation.StdOut, cancellationToken);
                    await source.CopyToAsync(output, BufferSize, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (ClosedPipeException) when (_output == null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                diagnostics.Observe(_invocation.StdOut, DescriptorWriteResult.Closed);
            }
            // A consumer can stop at a yielded chunk before the stream throws its
            // pending read error. Preserve that error after disposing the iterator.
            readFailure.ThrowIfError();
            // An early stdout consumer is successful, so it cannot hide failed cleanup.
            // Real conversion, write and cancellation failures bypass this check and win.
            if (!hadError && !discardedCharacters)
            {
                cleanupFailure?.Throw();
                if (cleanupError is { } closeError)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("iconv", inputDisplay, closeError), cancellationToken).ConfigureAwait(false);
                    return 1;
                }
            }
        }
        catch (DecoderFallbackException)
        {
            await ReportAsync($"{inputName}: invalid or incomplete input sequence").ConfigureAwait(false);
            return 1;
        }
        catch (EncoderFallbackException)
        {
            await ReportAsync($"{inputName}: character cannot be represented in the destination encoding").ConfigureAwait(false);
            return 1;
        }
        catch (ClosedPipeException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ReportAsync("write error").ConfigureAwait(false);
            return 1;
        }
        catch (ShellDescriptorReadException exception)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("iconv", inputDisplay, exception.Error),
                cancellationToken).ConfigureAwait(false);
            return 1;
        }
        catch (ShellDescriptorWriteException exception)
        {
            if (_output == null)
                diagnostics.Observe(_invocation.StdOut, DescriptorWriteResult.Failure(exception.Error));
            await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("iconv", _output?.Display ?? ReadOnlyMemory<byte>.Empty, exception.Error),
                cancellationToken).ConfigureAwait(false);
            return 1;
        }
        catch (IOException exception)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("iconv", ReadOnlyMemory<byte>.Empty,
                OperationError.FromException(exception)), cancellationToken).ConfigureAwait(false);
            return 1;
        }
        finally
        {
            // Conversion takes ownership of one input at a time. Unclaimed opens
            // remain here only after early termination, including cancellation.
            if (pendingInputs != null)
                foreach (var pending in pendingInputs)
                    if (pending?.FileDescriptor is { } descriptor)
                        await ShellDescriptorCleanup.TryCloseOwnedAsync(host, descriptor).ConfigureAwait(false);
            preparation?.Dispose();
        }
        if (discardedCharacters && reportDiscards)
            await ReportAsync("invalid or unrepresentable characters were discarded").ConfigureAwait(false);
        return hadError || diagnostics.Result.IsError || discardedCharacters ? 1 : 0;

        async Task<int> ReportAsync(string message) => ((await diagnostics.WriteAsync(
            Utf8Text.Encode($"iconv: {message}\n"), cancellationToken).ConfigureAwait(false)).IsError ? 1 : 0);

        ShellChunkReadStream OpenConversion() => new(ReadFilesAsync(cancellationToken).GetAsyncEnumerator());

        // Delay replacement for aliases and for batches too large to pre-open.
        // A failed conversion or close must leave the original intact.
        async Task<OperationError?> WriteDeferredAsync(ResolvedPath output, IMemoryReservation memory)
        {
            var chunks = new List<byte[]>();
            await foreach (var bytes in ReadFilesAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!memory.TryResize(checked(memory.Bytes + bytes.Length + 64)))
                    return new OperationError("shared memory budget exhausted\n");
                chunks.Add(bytes.ToArray());
            }
            if (hadError || readFailure.IsError || cleanupFailure != null || cleanupError != null ||
                discardedCharacters && reportDiscards)
                return null; // Report the earlier failure through the normal input path.

            var failure = await host.WriteFileContentAsync(output.Lookup, async destination =>
            {
                foreach (var chunk in chunks)
                    await destination.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
            }, FileCreationMode.OpenExisting, cancellationToken).ConfigureAwait(false);
            return failure?.Error;
        }

        async Task<bool> PrepareInputsAsync(ResolvedPath output)
        {
            var parentError = await PathResolution.CheckMutationParentAsync(host, output.Lookup, output.Absolute,
                cancellationToken).ConfigureAwait(false);
            if (parentError is { } failure)
                return await RejectAsync(output, failure).ConfigureAwait(false);

            var target = (await host.ResolvePathsAsync([output.Lookup], FilePathInfoRequest.Metadata,
                FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
            if (target.Error is { } error)
                return await RejectAsync(output, error).ConfigureAwait(false);
            var identity = target.Info.HasMetadata ? target.Info.Metadata.Identity : null;
            var paths = new List<FilePathLookup>(_inputs.Count);
            foreach (var input in _inputs)
                if (input is { } path)
                    paths.Add(path.Lookup);

            // Bind each name to one version before opening the truncating writer.
            // FIFO snapshots classify the operand without waiting for a producer.
            var resolved = await host.ResolvePathsAsync(paths,
                identity == null ? FilePathInfoRequest.KindOnly : FilePathInfoRequest.Metadata,
                FileSnapshotRequest.Capture, cancellationToken).ConfigureAwait(false);
            // New files can stream successful inputs past open failures. Never
            // truncate a concurrent creation. A known FIFO must not make us
            // wait for a producer when another operand has already failed.
            var create = target.Info.Kind == FilePathKind.Missing;
            creation = create ? FileCreationMode.CreateNew : FileCreationMode.OpenExisting;
            const int maxPreparedDescriptors = 32;
            deferReplacement = !create && paths.Count > maxPreparedDescriptors;
            if (create || deferReplacement)
                captures = resolved;
            else
                pendingInputs = new FileOpenResult?[_inputs.Count];

            if (create && !resolved.Any(static r => r.Info.Kind == FilePathKind.Fifo))
                return true;
            var next = 0;
            for (var index = 0; index < _inputs.Count; index++)
            {
                if (_inputs[index] is not { } path)
                    continue;
                cancellationToken.ThrowIfCancellationRequested();
                var result = resolved[next++];
                if (result.Error is { } lookupError)
                    return await RejectAsync(path, lookupError).ConfigureAwait(false);
                if (result.File?.Error is { Kind: OperationErrorKind.IsDirectory } directory)
                {
                    if (pendingInputs != null)
                        pendingInputs[index] = FileOpenResult.Failed(directory);
                    continue;
                }
                if (path.Absolute.Equals(output.Absolute) ||
                    identity != null && result.Info.HasMetadata && result.Info.Metadata.Identity == identity)
                {
                    if (result.Info.Kind == FilePathKind.Fifo)
                        return await RejectAsync(path, new OperationError("Output cannot alias an input FIFO\n")).ConfigureAwait(false);
                    deferReplacement = true;
                }
                if (result.Info.Kind == FilePathKind.Fifo && result.File is { IsFifo: true })
                    continue;
                if (result.File?.Snapshot is not { } snapshot)
                    return await RejectAsync(path, result.File?.Error).ConfigureAwait(false);

                if (pendingInputs == null)
                    continue;
                var opened = await host.OpenReadAsync(snapshot, FileReadOpenMode.Immediate, cancellationToken)
                    .ConfigureAwait(false);
                if (opened.FileDescriptor == null)
                    return await RejectAsync(path, opened.Error).ConfigureAwait(false);
                pendingInputs[index] = opened;
            }
            return true;

            async Task<bool> RejectAsync(ResolvedPath path, OperationError? reason)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("iconv", path.Display, reason),
                    cancellationToken).ConfigureAwait(false);
                return false;
            }
        }

        async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadFilesAsync([EnumeratorCancellation] CancellationToken cancel)
        {
            var bytes = new byte[BufferSize];
            var outputBytes = new byte[BufferSize];
            var nextCapture = 0;
            for (var index = 0; index < _inputs.Count; index++)
            {
                var operand = _inputs[index];
                cancel.ThrowIfCancellationRequested();
                if (_output == null && !diagnostics.CanWriteTo(_invocation.StdOut))
                    yield break;
                var descriptor = _invocation.StdIn;
                inputName = operand is { } named ? Utf8Text.Decode(named.Display) : "-";
                inputDisplay = operand?.Display ?? ReadOnlyMemory<byte>.Empty;
                if (operand is { } path)
                {
                    FileOpenResult opened;
                    if (captures != null)
                    {
                        var result = captures[nextCapture++];
                        opened = result.Error != null || result.File == null
                            ? FileOpenResult.Failed(result.Error ?? new OperationError("Cannot open file\n"))
                            : await host.OpenInputAsync(path.Lookup, result.File, allowFifo: true, cancel).ConfigureAwait(false);
                    }
                    else if (pendingInputs == null)
                        opened = await host.OpenFileAsync(path.Lookup, cancel).ConfigureAwait(false);
                    else if (pendingInputs[index] is { } prepared)
                    {
                        pendingInputs[index] = null;
                        opened = prepared;
                    }
                    else
                        opened = await host.OpenFifoAsync(path.Lookup, cancel).ConfigureAwait(false);
                    if (opened.FileDescriptor is not { } file)
                    {
                        if (opened.Error is { Kind: OperationErrorKind.IsDirectory } directory)
                        {
                            hadError = true;
                            await diagnostics.WriteAsync("iconv: error while reading the input: " + directory.Message, cancel)
                                .ConfigureAwait(false);
                            yield break;
                        }
                        hadError = true;
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("iconv", path.Display, opened.Error), cancel).ConfigureAwait(false);
                        continue;
                    }
                    descriptor = file;
                }
                using var input = new HostDescriptorReadStream(host, descriptor, cancel);
                try
                {
                    if (_args.Verbose)
                        await diagnostics.WriteAsync(Utf8Text.Encode($"{inputName}:\n"), cancel).ConfigureAwait(false);
                    if (_output == null && !diagnostics.CanWriteTo(_invocation.StdOut))
                        yield break;
                    var from = _from;
                    var to = (Encoding)_to.Clone();
                    // Read a complete BOM even when the host returns one byte at a time.
                    var count = _readBom
                        ? await input.ReadAtLeastAsync(bytes.AsMemory(0, 4), 4, throwOnEndOfStream: false, cancel).ConfigureAwait(false)
                        : await input.ReadAsync(bytes, cancel).ConfigureAwait(false);
                    var offset = 0;
                    if (_readBom && TextEncodingCatalog.TryReadUnicodeBom(bytes.AsSpan(0, count),
                            utf32: from.CodePage == 12000, out var bomEncoding, out var bomLength))
                    {
                        from = bomEncoding;
                        offset = bomLength;
                    }
                    var discard = _args.Discard || _ignore;
                    void OnDiscard() => discardedCharacters = true;
                    from = (Encoding)from.Clone();
                    from.DecoderFallback = discard
                        ? new DiscardDecoderFallback(OnDiscard)
                        : DecoderFallback.ExceptionFallback;
                    to.EncoderFallback = discard
                        ? new DiscardEncoderFallback(OnDiscard)
                        : EncoderFallback.ExceptionFallback;
                    var decoder = from.GetDecoder();
                    var encoder = to.GetEncoder();
                    var characters = new char[from.GetMaxCharCount(BufferSize)];
                    var writeBom = _writeBom;
                    var firstBlock = true;
                    while (true)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var eof = count == 0;
                        // -c and //IGNORE do not hide a truncated final multibyte sequence.
                        if (eof)
                            decoder.Fallback = DecoderFallback.ExceptionFallback;
                        // Most blocks need a single pass. If a codec rejects a block,
                        // retry just the prefix before its first invalid byte/character.
                        // A negative index points into a previous, buffered sequence.
                        ExceptionDispatchInfo? conversionFailure = null;
                        int charCount;
                        try
                        {
                            // GetChars can consume a buffered lead byte before throwing
                            // on a later character. GetCharCount leaves that state intact.
                            // UTF-8 can only complete a prior character on a continuation.
                            if (!discard && !firstBlock && !eof && !from.IsSingleByte &&
                                (from.CodePage != Encoding.UTF8.CodePage || (bytes[offset] & 0xc0) == 0x80))
                                decoder.GetCharCount(bytes.AsSpan(offset, count - offset), flush: false);
                            charCount = decoder.GetChars(bytes.AsSpan(offset, count - offset), characters, flush: eof);
                        }
                        catch (DecoderFallbackException error) when (error.Index > 0 && error.Index < count - offset)
                        {
                            hadError = true;
                            conversionFailure = ExceptionDispatchInfo.Capture(error);
                            charCount = decoder.GetChars(bytes.AsSpan(offset, error.Index), characters, flush: false);
                        }
                        var charOffset = 0;
                        bool encoded;
                        do
                        {
                            int bytesUsed;
                            try
                            {
                                encoder.Convert(characters.AsSpan(charOffset, charCount - charOffset), outputBytes,
                                    flush: eof, out var charsUsed, out bytesUsed, out encoded);
                                charOffset += charsUsed;
                            }
                            catch (EncoderFallbackException error) when (error.Index > 0 && error.Index < charCount - charOffset)
                            {
                                hadError = true;
                                conversionFailure = ExceptionDispatchInfo.Capture(error);
                                charCount = charOffset + error.Index;
                                encoded = false;
                                continue;
                            }
                            if (bytesUsed > 0)
                            {
                                if (writeBom)
                                {
                                    writeBom = false;
                                    yield return to.GetPreamble();
                                }
                                yield return outputBytes.AsMemory(0, bytesUsed);
                            }
                        } while (!encoded);
                        conversionFailure?.Throw();
                        if (eof)
                            break;
                        firstBlock = false;
                        offset = 0;
                        count = await input.ReadAsync(bytes, cancel).ConfigureAwait(false);
                    }
                }
                finally
                {
                    readFailure = input.ReadFailure;
                    if (operand != null)
                    {
                        // Defer propagation until the consumer has reported its outcome.
                        // Disposal at a yield point does not reveal why the consumer stopped.
                        var closed = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, descriptor).ConfigureAwait(false);
                        cleanupFailure ??= closed.Exception;
                        cleanupError ??= closed.Error;
                    }
                }
                // //IGNORE finishes the affected file, then stops; -c still continues.
                if (cleanupFailure != null || cleanupError != null || (discardedCharacters && reportDiscards))
                    yield break;
            }
        }
    }

    private sealed class DiscardDecoderFallback(Action discarded) : DecoderFallback
    {
        public override int MaxCharCount => 0;
        public override DecoderFallbackBuffer CreateFallbackBuffer() => new Buffer(discarded);

        private sealed class Buffer(Action discarded) : DecoderFallbackBuffer
        {
            public override int Remaining => 0;
            public override char GetNextChar() => '\0';
            public override bool MovePrevious() => false;
            public override bool Fallback(byte[] bytesUnknown, int index)
            {
                discarded();
                return false;
            }
        }
    }

    private sealed class DiscardEncoderFallback(Action discarded) : EncoderFallback
    {
        public override int MaxCharCount => 0;
        public override EncoderFallbackBuffer CreateFallbackBuffer() => new Buffer(discarded);

        private sealed class Buffer(Action discarded) : EncoderFallbackBuffer
        {
            public override int Remaining => 0;
            public override char GetNextChar() => '\0';
            public override bool MovePrevious() => false;
            public override bool Fallback(char charUnknown, int index)
            {
                discarded();
                return false;
            }
            public override bool Fallback(char charUnknownHigh, char charUnknownLow, int index) => Fallback(charUnknownHigh, index);
        }
    }
}
