using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tools;

[Arguments("Splits input into files containing a fixed number of lines or bytes.",
    ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record SplitArgs
{
    [Argument("Lines per output file.", Short = 'l', Long = "lines", ConsumeNextValueVerbatim = true)]
    public int[] Lines { get; init; } = [];

    [Argument("Bytes per output file, optionally followed by a size unit.", Short = 'b', Long = "bytes", ConsumeNextValueVerbatim = true)]
    public string[] Bytes { get; init; } = [];

    [Argument("Prefer complete records within a byte limit.", Short = 'C', Long = "line-bytes", ConsumeNextValueVerbatim = true)]
    public string[] LineBytes { get; init; } = [];

    [Argument("Record separator (one byte or \\0).", Short = 't', Long = "separator", ConsumeNextValueVerbatim = true)]
    public string[] Separators { get; init; } = [];

    [Argument("Suffix width; zero restores the default.", Short = 'a', Long = "suffix-length", ConsumeNextValueVerbatim = true)]
    public int[] SuffixLengths { get; init; } = [];

    [Argument("Use decimal suffixes starting at zero.", Short = 'd', AllowRepeated = true)]
    public bool Numeric { get; init; }

    [Argument("Use hexadecimal suffixes starting at zero.", Short = 'x', AllowRepeated = true)]
    public bool Hexadecimal { get; init; }

    [Argument("Starting hexadecimal suffix.", Long = "hex-suffixes")]
    public IReadOnlyList<OptionalValue<string>> HexadecimalStarts { get; init; } = [];

    [Argument("Starting decimal suffix.", Long = "numeric-suffixes")]
    public IReadOnlyList<OptionalValue<string>> NumericStarts { get; init; } = [];

    [Argument("Text appended after the generated suffix.", Long = "additional-suffix", ConsumeNextValueVerbatim = true)]
    public string[] AdditionalSuffixes { get; init; } = [];

    [Argument("Display help.", Long = "help")]
    public bool Help { get; init; }

    [Argument("Optional input file and output prefix.", Name = "operand")]
    public string[] Operands { get; init; } = [];
}

/// <summary>Splits a byte stream into sequential VFS files with line or byte limits.</summary>
public sealed class Split : IShellTool
{
    private const int BufferSize = 64 * 1024;
    private const int DefaultLineCount = 1000;
    private const int DefaultSuffixLength = 2;
    private const int MaximumSuffixLength = 255;
    private const int MaximumOutputFiles = 26 * 26;

    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: split [OPTION]... [FILE [PREFIX]]
        Split FILE into sequential files; omitted FILE or '-' reads stdin.
        Default: 1000 lines per file, prefix 'x', alphabetic suffixes starting at 'aa'.

          -l, --lines=N                lines per output file
          -b, --bytes=SIZE             bytes per output file
          -C, --line-bytes=SIZE        fit complete records where possible within SIZE bytes
          -t, --separator=SEP          use a single byte or \0 as the record separator
          -a, --suffix-length=N        fixed suffix width; zero restores automatic width
          -d, --numeric-suffixes[=FROM] decimal suffixes starting at FROM (default 0)
          -x, --hex-suffixes[=FROM]     hexadecimal suffixes starting at FROM (default 0)
              --additional-suffix=TEXT append TEXT after each generated suffix
              --help                  display this help and exit

        SIZE is a positive integer, optionally with b (512), K/M/G/T/P/E
        (powers of 1024), KB/MB/... (powers of 1000), or KiB/MiB/... units.
        Byte limits preserve raw data and may split a text character or line.
        Line mode defaults to LF and retains CR and final partial records.
        Automatic suffix width starts at 2 and grows; explicit FROM fixes the width.
        Suffix width is limited to 255 characters; at most 676 files are created.
        An exhausted suffix or output limit leaves completed files in place.

        """.ReplaceLineEndings("\n"));

    private readonly ResolvedPath? _input;
    private readonly SplitPrefix _prefix;
    private readonly ChunkLimit _limit;
    private readonly byte _separator;
    private readonly SuffixOptions _suffixOptions;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdErr;

    private Split(
        ResolvedPath? input,
        SplitPrefix prefix,
        ChunkLimit limit,
        byte separator,
        SuffixOptions suffixOptions,
        FileDescriptor stdIn,
        FileDescriptor stdErr)
    {
        _input = input;
        _prefix = prefix;
        _limit = limit;
        _separator = separator;
        _suffixOptions = suffixOptions;
        _stdIn = stdIn;
        _stdErr = stdErr;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not ("split" or "/usr/bin/split"))
        {
            return null;
        }

        SplitArgs args;
        var suffixKind = SuffixKind.Alphabetic;
        string? explicitStart = null;
        try
        {
            var arguments = new List<string>();
            var count = ArgumentsThroughHelp();
            for (var index = 0; index < count; index++)
            {
                if (!invocation.TryDecodeArgument(invocation.Arguments[index], out var text, out var decodeError))
                    return new Error(decodeError, invocation, 2);
                arguments.Add(text);
            }
            var tokens = TextToolIO.TokenizeArguments<SplitArgs>(arguments);
            var parsed = new List<ITokenizedArguments>(arguments.Count);
            while (tokens.Shift() is { } token)
            {
                parsed.Add(token);
                switch (token)
                {
                    case ShortArgSet flags:
                        foreach (var flag in flags.Options)
                        {
                            if (flag == 'd') suffixKind = SuffixKind.Numeric;
                            if (flag == 'x') suffixKind = SuffixKind.Hexadecimal;
                        }
                        break;
                    case LongArg { Name: "numeric-suffixes" }: suffixKind = SuffixKind.Numeric; break;
                    case LongArg { Name: "hex-suffixes" }: suffixKind = SuffixKind.Hexadecimal; break;
                    case LongArgWithValue { Name: "numeric-suffixes" or "hex-suffixes" } option:
                        suffixKind = option.Name == "numeric-suffixes" ? SuffixKind.Numeric : SuffixKind.Hexadecimal;
                        explicitStart = option.Value;
                        if (!ValidStart(explicitStart, suffixKind))
                            return Failure($"invalid {SuffixDescription(suffixKind)} suffix start '{explicitStart}'");
                        break;
                }
            }
            args = Parser.ParseTokenized<SplitArgs>(new TokenizedArguments(parsed));
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"split: {ex.Message}\n"), invocation, 1);
        }

        // Help ignores subsequent arguments; validate preceding option values first.
        if (args.Lines.Length + args.Bytes.Length + args.LineBytes.Length > 1)
            return Failure("cannot split in more than one way");
        var limit = new ChunkLimit(ChunkKind.Lines, args.Lines.Length == 0 ? DefaultLineCount : args.Lines[0]);
        if (limit.Count <= 0)
            return Failure("line count must be greater than zero");
        var byteCount = args.Bytes.FirstOrDefault() ?? args.LineBytes.FirstOrDefault();
        if (byteCount != null)
        {
            if (!ScaledCount.TryParse(byteCount, saturate: false, out var bytes) || bytes == 0)
                return Failure($"invalid byte count '{byteCount}'");
            limit = new ChunkLimit(args.Bytes.Length > 0 ? ChunkKind.Bytes : ChunkKind.LineBytes, bytes);
        }

        if (args.SuffixLengths.Any(length => length < 0))
            return Failure("suffix length must be nonnegative");
        byte? separator = null;
        foreach (var value in args.Separators)
        {
            if (value.Length == 0)
                return Failure("empty record separator");
            if (value != "\\0" && (value.Length != 1 || !char.IsAscii(value[0])))
                return Failure($"multi-character separator '{value}'");
            var next = value == "\\0" ? (byte)0 : (byte)value[0];
            if (separator.HasValue && separator.Value != next)
                return Failure("multiple separator characters specified");
            separator = next;
        }
        if (args.AdditionalSuffixes.Any(suffix => suffix.Contains('/', StringComparison.Ordinal)))
            return Failure("additional suffix must not contain a directory separator");
        if (args.Help)
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 1);

        if (args.Operands.Length > 2)
            return new Error(Utf8Text.Encode($"split: extra operand '{args.Operands[2]}'\n"), invocation, 1);
        if (args.SuffixLengths.Any(length => length > MaximumSuffixLength))
            return Failure($"suffix length must be between 0 and {MaximumSuffixLength}");
        var requestedWidth = args.SuffixLengths.LastOrDefault();
        var width = requestedWidth == 0 ? DefaultSuffixLength : requestedWidth;
        var numericStart = "0";
        if (explicitStart is { } start)
        {
            if (!ValidStart(start, suffixKind))
                return Failure($"invalid {SuffixDescription(suffixKind)} suffix start '{start}'");
            if (!invocation.TryChargeArgumentCopies(start.Length, out var copyError))
                return new Error(copyError, invocation, 2);
            numericStart = start.TrimStart('0');
            if (numericStart.Length == 0)
                numericStart = "0";
        }
        if (numericStart.Length > width)
            return Failure($"{SuffixDescription(suffixKind)} suffix start is too large for the suffix length");
        var additional = args.AdditionalSuffixes.LastOrDefault() ?? "";
        var suffixOptions = new SuffixOptions(
            suffixKind,
            width,
            requestedWidth == 0 && explicitStart == null,
            numericStart,
            additional);

        var inputText = args.Operands.Length > 0 ? args.Operands[0] : "-";
        var prefixText = args.Operands.Length > 1 ? args.Operands[1] : "x";
        try
        {
            var input = inputText == "-"
                ? (ResolvedPath?)null
                : RawShellPath.TryParse(inputText, out var rawInput)
                    ? PathResolution.ResolveReadArgument(rawInput.Raw, invocation.CurrentDirectory)
                    : throw new ShellPathException($"'{inputText}' is not a valid shell path.");
            var prefixProbeText = prefixText + new string('a', width) + additional;
            if (!RawShellPath.TryParse(prefixProbeText, out var prefixProbe))
                return new Error(Utf8Text.Encode($"split: invalid output prefix '{prefixText}'\n"), invocation, 1);

            var absoluteProbe = new FilePathLookup(prefixProbe, invocation.CurrentDirectory, FileLinkFollowing.Follow);
            var prefix = new SplitPrefix(
                prefixText,
                absoluteProbe.Path[..^(width + additional.Length)]);
            return new Split(
                input,
                prefix,
                limit,
                separator ?? (byte)'\n',
                suffixOptions,
                invocation.StdIn,
                invocation.StdErr);
        }
        catch (ShellPathException ex)
        {
            return new Error(Utf8Text.Encode($"split: {ex.Message}\n"), invocation, 1);
        }

        static bool ValidStart(string value, SuffixKind kind) =>
            kind == SuffixKind.Hexadecimal ? value.All(char.IsAsciiHexDigitLower) : value.All(char.IsAsciiDigit);

        static string SuffixDescription(SuffixKind kind) =>
            kind == SuffixKind.Hexadecimal ? "hexadecimal" : "numeric";

        IShellTool Failure(string message) => new Error(Utf8Text.Encode($"split: {message}\n"), invocation, 1);

        // Unlike schema help inspection, split validates only the prefix ending in
        // --help. Keep that boundary; option binding and optional values are generated.
        int ArgumentsThroughHelp()
        {
            var parser = new CommandLineOptionParser(invocation.Arguments, false);
            while (parser.TryRead(out var item))
            {
                if (TextToolIO.TryReadUnicodeShortOption(item, parser, out var rune))
                    throw new ParseException($"unknown short option '-{rune}'");
                if (item.Kind == CommandLineOptionKind.LongOption)
                {
                    var name = item.LongName.Bytes.Span;
                    if (!item.HasValue && name.SequenceEqual("help"u8))
                    {
                        var count = invocation.Arguments.Count;
                        while (parser.TryReadRaw(out _))
                            count--;
                        return count;
                    }
                    if (!item.HasValue && (name.SequenceEqual("lines"u8)
                        || name.SequenceEqual("bytes"u8) || name.SequenceEqual("suffix-length"u8)
                        || name.SequenceEqual("additional-suffix"u8) || name.SequenceEqual("separator"u8)
                        || name.SequenceEqual("line-bytes"u8)))
                        parser.TryReadRaw(out _);
                }
                else if (item.Kind == CommandLineOptionKind.ShortOption
                    && item.ShortName is (byte)'l' or (byte)'b' or (byte)'a' or (byte)'t' or (byte)'C')
                {
                    if (!parser.TryReadShortGroupRemainder(out _))
                        parser.TryReadRaw(out _);
                }
            }
            return invocation.Arguments.Count;
        }
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var inputDescriptor = _stdIn;
        FileIdentity? inputIdentity = null;
        var closeInput = false;
        if (_input is { } input)
        {
            // Capture the identity with the read version. Re-resolving the input after
            // opening it could compare the output with a different file.
            FilePathResolutionResult resolved;
            try
            {
                resolved = await host.ResolveFileAsync(input.Lookup, FilePathInfoRequest.Metadata, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is PermissionDeniedException or MissingPathException or IOException)
            {
                resolved = FilePathResolutionResult.Failure(OperationError.FromException(exception));
            }
            if (resolved.Error is { } failure)
            {
                await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "split", input.Display, failure, cancellationToken)
                    .ConfigureAwait(false);
                return 1;
            }
            if (resolved.Info.HasMetadata)
                inputIdentity = resolved.Info.Metadata.Identity;
            var opened = await host.OpenInputAsync(input.Lookup, resolved.File,
                resolved.Info.Kind == FilePathKind.Fifo, cancellationToken).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } descriptor)
            {
                await ShellToolErrors.WritePathErrorAsync(
                        host, _stdErr, "split", input.Display, opened.Error, cancellationToken)
                    .ConfigureAwait(false);
                return 1;
            }

            inputDescriptor = descriptor;
            closeInput = true;
        }

        ExceptionDispatchInfo? executionError = null;
        var exitCode = 1;
        try
        {
            using var memory = host.MemoryBudget.Reserve(BufferSize);
            var buffer = new byte[BufferSize];
            using var chunks = new ChunkReadStream(host, inputDescriptor, buffer, _separator);
            exitCode = await ExecuteCoreAsync(chunks).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is MemoryBudgetExceededException or ByteMemoryBuilder.LimitExceededException)
        {
            await host.WriteAsync(_stdErr, "split: shared memory budget exhausted\n", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            executionError = ExceptionDispatchInfo.Capture(exception);
        }
        finally
        {
            if (closeInput)
            {
                var closeError = await host.CloseOwnedDescriptorAsync(inputDescriptor,
                    operationFailed: executionError != null || exitCode != 0).ConfigureAwait(false);
                if (closeError is { } error)
                {
                    exitCode = 1;
                    await host.WriteAsync(_stdErr, ShellToolErrors.FormatReadError("split",
                        _input?.Display ?? ReadOnlyMemory<byte>.Empty, error), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        executionError?.Throw();
        return exitCode;

        async Task<int> ExecuteCoreAsync(ChunkReadStream chunks)
        {
            var outputIndex = 0;
            var digits = new char[_suffixOptions.Width];
            var alphabet = _suffixOptions.Kind switch
            {
                SuffixKind.Numeric => "0123456789",
                SuffixKind.Hexadecimal => "0123456789abcdef",
                _ => "abcdefghijklmnopqrstuvwxyz"
            };
            var firstDigit = alphabet[0];
            var lastDigit = alphabet[^1];
            Array.Fill(digits, firstDigit);
            if (_suffixOptions.Kind != SuffixKind.Alphabetic)
                _suffixOptions.NumericStart.AsSpan().CopyTo(digits.AsSpan(digits.Length - _suffixOptions.NumericStart.Length));
            var firstSuffix = true;
            var growthPosition = 0;
            while (await chunks.StartChunkAsync(_limit, cancellationToken).ConfigureAwait(false))
            {
                if (!TryCreateSuffix(out var suffix))
                {
                    await host.WriteAsync(_stdErr, "split: output file suffixes exhausted\n", cancellationToken)
                        .ConfigureAwait(false);
                    return 1;
                }
                if (outputIndex >= MaximumOutputFiles)
                {
                    await host.WriteAsync(_stdErr, "split: output file limit of 676 exceeded\n", cancellationToken)
                        .ConfigureAwait(false);
                    return 1;
                }
                var outputPath = new FilePathLookup(RawShellPath.Parse(suffix.AppendTo(_prefix.Absolute, _suffixOptions.Additional)),
                    ShellPath.Root, FileLinkFollowing.Follow);
                if (await TryGetCreationModeAsync(outputPath, suffix).ConfigureAwait(false) is not { } mode)
                    return 1;

                OperationError? error;
                try
                {
                    error = await host.WriteFileAsync(
                            outputPath, chunks, mode, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (ShellDescriptorReadException exception)
                {
                    await host.WriteAsync(_stdErr, ShellToolErrors.FormatReadError("split",
                        _input?.Display ?? ReadOnlyMemory<byte>.Empty, exception.Error), cancellationToken).ConfigureAwait(false);
                    return 1;
                }
                catch (ClosedPipeException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    error = new OperationError("Output closed before the file was written\n");
                }
                catch (ShellDescriptorWriteException exception)
                {
                    error = exception.Error;
                }
                if (error is { } failure)
                {
                    await ShellToolErrors.WritePathErrorAsync(
                            host, _stdErr, "split", Utf8Text.Encode(suffix.AppendTo(_prefix.Raw, _suffixOptions.Additional)), failure, cancellationToken)
                        .ConfigureAwait(false);
                    return 1;
                }
                outputIndex++;
            }

            if (chunks.ReadFailure.Error is { } readError)
            {
                await host.WriteAsync(_stdErr,
                    ShellToolErrors.FormatReadError("split", _input?.Display ?? ReadOnlyMemory<byte>.Empty, readError),
                    cancellationToken).ConfigureAwait(false);
                return 1;
            }
            return 0;

            async ValueTask<FileCreationMode?> TryGetCreationModeAsync(FilePathLookup outputPath, SplitSuffix suffix)
            {
                if (_input is not { } source)
                    return FileCreationMode.OpenOrCreate;

                FileIdentity? outputIdentity = null;
                if (inputIdentity != null)
                {
                    var target = (await host.ResolvePathsAsync([outputPath], FilePathInfoRequest.Metadata,
                        FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
                    if (target.Error is { } lookupError)
                    {
                        await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "split",
                            Utf8Text.Encode(suffix.AppendTo(_prefix.Raw, _suffixOptions.Additional)),
                            lookupError, cancellationToken).ConfigureAwait(false);
                        return null;
                    }
                    if (target.Info.Kind == FilePathKind.Missing)
                        return FileCreationMode.CreateNew;
                    if (target.Info.HasMetadata)
                        outputIdentity = target.Info.Metadata.Identity;
                }

                // Preserve traversal for the write. Only use lexical equivalence as
                // a fallback when the host cannot compare the two file identities.
                var sameFile = outputIdentity != null
                    ? inputIdentity == outputIdentity
                    : source.Absolute.Equals(outputPath.ResolveWithoutSymbolicLinks().Path);
                if (!sameFile)
                    return FileCreationMode.OpenOrCreate;

                var name = suffix.AppendTo(_prefix.Raw, _suffixOptions.Additional);
                await host.WriteAsync(_stdErr, $"split: '{name}' would overwrite input, aborting\n", cancellationToken)
                    .ConfigureAwait(false);
                return null;
            }

            bool TryCreateSuffix(out SplitSuffix suffix)
            {
                if (!firstSuffix)
                {
                    var position = digits.Length - 1;
                    while (position >= 0 && digits[position] == lastDigit)
                        digits[position--] = firstDigit;
                    if (position < 0)
                    {
                        suffix = new SplitSuffix("");
                        return false;
                    }
                    digits[position] = alphabet[alphabet.IndexOf(digits[position]) + 1];
                }
                firstSuffix = false;
                if (_suffixOptions.AutomaticWidth && digits[growthPosition] == lastDigit)
                {
                    if (digits.Length + 2 > MaximumSuffixLength)
                    {
                        suffix = new SplitSuffix("");
                        return false;
                    }
                    var expanded = new char[digits.Length + 2];
                    Array.Fill(expanded, firstDigit);
                    digits.CopyTo(expanded, 0);
                    digits = expanded;
                    growthPosition++;
                }
                suffix = new SplitSuffix(new string(digits));
                return true;
            }
        }
    }

    /// <summary>Exposes one chunk at a time, retaining only a borrowed read buffer between output files.</summary>
    /// <remarks>The host borrows this stream for each write; neither it nor the input descriptor is owned here.</remarks>
    private sealed class ChunkReadStream(IShellHost host, FileDescriptor input, Memory<byte> buffer, byte separator) : Stream
    {
        private ReadOnlyMemory<byte> _remaining;
        private bool _finished;
        private ChunkLimit _limit;
        private long _unitsRemaining;

        // -C retains only an undecided record tail across host reads. The
        // destination borrows _ready until it has drained through ReadAsync.
        private ByteMemoryBuilder? _tail;
        private ReadOnlyMemory<byte> _ready;
        private bool _hasRecord;

        public ByteReadResult ReadFailure { get; private set; }

        public async ValueTask<bool> StartChunkAsync(ChunkLimit limit, CancellationToken cancellationToken)
        {
            _limit = limit;
            _unitsRemaining = limit.Count;
            _hasRecord = false;
            return _tail is { Length: > 0 } || await EnsureBufferedAsync(cancellationToken).ConfigureAwait(false);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] destination, int offset, int count) =>
            ReadAsync(destination.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (destination.IsEmpty || _unitsRemaining == 0)
                return 0;
            if (_limit.Kind == ChunkKind.LineBytes)
                return await ReadLineBytesAsync(destination, cancellationToken).ConfigureAwait(false);
            if (!await EnsureBufferedAsync(cancellationToken).ConfigureAwait(false))
                return 0;

            var available = _remaining[..Math.Min(destination.Length, _remaining.Length)];
            int length;
            if (_limit.Kind == ChunkKind.Bytes)
            {
                length = (int)Math.Min(available.Length, _unitsRemaining);
                _unitsRemaining -= length;
            }
            else
            {
                length = GetWriteLength(available.Span, _unitsRemaining, separator, out var newlineCount);
                _unitsRemaining -= newlineCount;
            }
            available[..length].CopyTo(destination);
            _remaining = _remaining[length..];
            return length;

            static int GetWriteLength(ReadOnlySpan<byte> content, long linesRemaining, byte separator, out int newlineCount)
            {
                newlineCount = 0;
                var offset = 0;
                while (offset < content.Length)
                {
                    var newline = content[offset..].IndexOf(separator);
                    if (newline < 0)
                        return content.Length;

                    newlineCount++;
                    offset += newline + 1;
                    if (newlineCount >= linesRemaining)
                        return offset;
                }

                return content.Length;
            }
        }

        private async ValueTask<int> ReadLineBytesAsync(Memory<byte> destination, CancellationToken token)
        {
            while (_ready.IsEmpty)
            {
                if (!_hasRecord && _tail is { Length: > 0 })
                {
                    // This record did not fit in the preceding output file.
                    PublishTail();
                    break;
                }
                if (!await EnsureBufferedAsync(token).ConfigureAwait(false))
                {
                    if (_tail is not { Length: > 0 })
                        return 0;
                    PublishTail();
                    break;
                }

                var room = _unitsRemaining - (_tail?.Length ?? 0);
                var window = _remaining[..(int)Math.Min(room, _remaining.Length)];
                var last = window.Span.LastIndexOf(separator);
                // GNU split closes a full window at its last delimiter. A shorter
                // final window also includes any unterminated record.
                var final = _finished && _remaining.Length < room;
                if (last >= 0 || final)
                {
                    if (_tail is { Length: > 0 })
                    {
                        // The next delimiter or EOF fits. Release the earlier part first.
                        PublishTail();
                        break;
                    }
                    _hasRecord = true;
                    _ready = final ? window : window[..(last + 1)];
                    _remaining = _remaining[_ready.Length..];
                }
                else if (!_hasRecord)
                {
                    // A long first record can be streamed in byte-sized chunks.
                    _ready = window;
                    _remaining = _remaining[window.Length..];
                }
                else if (window.Length == room)
                {
                    // Leave the entire partial record for the next chunk.
                    return 0;
                }
                else
                {
                    _tail ??= new ByteMemoryBuilder(0, host.MemoryBudget);
                    _tail.Append(window);
                    _remaining = _remaining[window.Length..];
                }
            }

            var count = Math.Min(destination.Length, _ready.Length);
            _ready[..count].CopyTo(destination);
            _ready = _ready[count..];
            _unitsRemaining -= count;
            return count;

            void PublishTail()
            {
                if (_tail != null)
                {
                    _ready = _tail.ToMemory();
                    // Truncate only resets length. Do not append again until _ready is empty.
                    _tail.Truncate(0);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _tail?.Dispose();
            base.Dispose(disposing);
        }

        private async ValueTask<bool> EnsureBufferedAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_remaining.IsEmpty)
            {
                if (_finished)
                    return false;

                var read = await host.ReadBytesAsync(input, buffer, cancellationToken).ConfigureAwait(false);
                if (read.IsError)
                    ReadFailure = read;
                _finished = read.IsError || read.ReachedEoF;
                // Drain any returned bytes, even across chunk boundaries, before reporting the read failure.
                _remaining = buffer[..read.BytesRead];
            }
            return !_remaining.IsEmpty;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] source, int offset, int count) => throw new NotSupportedException();
    }

    private readonly record struct SplitPrefix(string Raw, string Absolute);

    private readonly record struct SplitSuffix(string Value)
    {
        public string AppendTo(string prefix, string additional) => string.Concat(prefix, Value, additional);
    }

    private enum ChunkKind { Lines, Bytes, LineBytes }
    private readonly record struct ChunkLimit(ChunkKind Kind, long Count);
    private enum SuffixKind { Alphabetic, Numeric, Hexadecimal }
    private readonly record struct SuffixOptions(
        SuffixKind Kind, int Width, bool AutomaticWidth, string NumericStart, string Additional);
}
