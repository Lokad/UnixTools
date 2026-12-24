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

[Arguments("Splits input into files or prints one partition.",
    ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record SplitArgs
{
    [Argument("Historical -N line count.",
        ShortNames = new[] { '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' }, AllowRepeated = true)]
    public bool NumericLines { get; init; }

    [Argument("Lines per output file.", Short = 'l', Long = "lines", ConsumeNextValueVerbatim = true)]
    public int[] Lines { get; init; } = [];

    [Argument("Bytes per output file, optionally followed by a size unit.", Short = 'b', Long = "bytes", ConsumeNextValueVerbatim = true)]
    public string[] Bytes { get; init; } = [];

    [Argument("Prefer complete records within a byte limit.", Short = 'C', Long = "line-bytes", ConsumeNextValueVerbatim = true)]
    public string[] LineBytes { get; init; } = [];

    [Argument("Partition input into N chunks or print chunk K/N.", Short = 'n', Long = "number", ConsumeNextValueVerbatim = true)]
    public string[] Numbers { get; init; } = [];

    [Argument("Skip empty output files with --number.", Short = 'e', Long = "elide-empty-files", AllowRepeated = true)]
    public bool ElideEmpty { get; init; }

    [Argument("Announce each output file.", Long = "verbose", AllowRepeated = true)]
    public bool Verbose { get; init; }

    [Argument("Send round-robin records directly to their outputs.", Short = 'u', Long = "unbuffered", AllowRepeated = true)]
    public bool Unbuffered { get; init; }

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
public sealed partial class Split : IShellTool
{
    private static readonly ShellValue[] LongNames = TextToolIO.ByteOptionNames(
        TextToolIO.GnuOptionNames<SplitArgs>("filter"));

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
          -N                           historical line count (last -N wins)
          -b, --bytes=SIZE             bytes per output file
          -C, --line-bytes=SIZE        fit complete records where possible within SIZE bytes
          -n, --number=CHUNKS          split into N parts or print part K/N (numbered from 1)
          -e, --elide-empty-files      skip empty outputs with -n
          -u, --unbuffered             send round-robin records directly (already the default)
              --verbose                announce each file creation attempt
          -t, --separator=SEP          use a single byte or \0 as the record separator
          -a, --suffix-length=N        fixed suffix width; zero restores automatic width
          -d, --numeric-suffixes[=FROM] decimal suffixes starting at FROM (default 0)
          -x, --hex-suffixes[=FROM]     hexadecimal suffixes starting at FROM (default 0)
              --additional-suffix=TEXT append TEXT after each generated suffix
              --help                  display this help and exit

        CHUNKS is N or K/N for byte partitions. Prefix with l/ to keep records
        whole in the partition where they begin. Both use budgeted storage for unknown
        lengths. Prefix with r/ to distribute records round-robin without measuring.

        SIZE is a positive integer, optionally with b (512), K/M/G/T/P/E
        (powers of 1024), KB/MB/... (powers of 1000), or KiB/MiB/... units.
        Byte limits preserve raw data and may split a text character or line.
        Line mode defaults to LF and retains CR and final partial records.
        Automatic suffix width starts at 2 and grows. FROM and -n fix the width.
        Suffix width is limited to 255 characters; at most 676 files are created.
        An exhausted suffix or output limit leaves completed files in place.

        """.ReplaceLineEndings("\n"));

    private readonly ResolvedPath? _input;
    private readonly SplitPrefix _prefix;
    private readonly SplitPlan _plan;
    private readonly byte _separator;
    private readonly SuffixOptions _suffixOptions;
    private readonly bool _verbose;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private Split(
        ResolvedPath? input,
        SplitPrefix prefix,
        SplitPlan plan,
        byte separator,
        SuffixOptions suffixOptions,
        bool verbose,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr)
    {
        _input = input;
        _prefix = prefix;
        _plan = plan;
        _separator = separator;
        _suffixOptions = suffixOptions;
        _verbose = verbose;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not ("split" or "/usr/bin/split"))
        {
            return null;
        }

        SplitArgs args;
        long? historicalLines = null;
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
            if (!TextToolIO.TryPreserveAttachedEquals(invocation, arguments,
                [('l', "lines"), ('b', "bytes"), ('C', "line-bytes"), ('n', "number"),
                 ('t', "separator"), ('a', "suffix-length"), (null, "additional-suffix")],
                out var normalized, out var copyError))
                return new Error(copyError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<SplitArgs>(normalized);
            var parsed = new List<ITokenizedArguments>(arguments.Count);
            while (tokens.Shift() is { } token)
            {
                parsed.Add(token);
                switch (token)
                {
                    case ShortArgSet flags:
                        // Digits in one option word form a count, even around switches.
                        // A new word replaces that count. Larger limits cannot be reached.
                        long? countInWord = null;
                        foreach (var flag in flags.Options)
                        {
                            if (char.IsAsciiDigit(flag))
                            {
                                var digit = flag - '0';
                                var prefix = countInWord ?? 0;
                                countInWord = prefix > (long.MaxValue - digit) / 10 ? long.MaxValue : prefix * 10 + digit;
                            }
                            if (flag == 'd') suffixKind = SuffixKind.Numeric;
                            if (flag == 'x') suffixKind = SuffixKind.Hexadecimal;
                        }
                        historicalLines = countInWord ?? historicalLines;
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
        if (args.Lines.Length + args.Bytes.Length + args.LineBytes.Length + args.Numbers.Length +
            (historicalLines.HasValue ? 1 : 0) > 1)
            return Failure("cannot split in more than one way");
        var limit = new ChunkLimit(ChunkKind.Lines, historicalLines ?? args.Lines.FirstOrDefault(DefaultLineCount));
        if (limit.Count <= 0)
            return Failure("line count must be greater than zero");
        var byteCount = args.Bytes.FirstOrDefault() ?? args.LineBytes.FirstOrDefault();
        if (byteCount != null)
        {
            if (!ScaledCount.TryParse(byteCount, saturate: false, out var bytes) || bytes == 0)
                return Failure($"invalid byte count '{byteCount}'");
            limit = new ChunkLimit(args.Bytes.Length > 0 ? ChunkKind.Bytes : ChunkKind.LineBytes, bytes);
        }

        SplitPlan plan;
        if (args.Numbers.FirstOrDefault() is { } spec)
        {
            if (!TryParsePartitions(spec, args.ElideEmpty, out var partitions))
                return Failure($"invalid number of chunks '{spec}'");
            plan = partitions;
        }
        else
            plan = new Sequential(limit);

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
        if (plan is Partitions numbered)
        {
            var minimum = 1;
            var radix = Alphabet(suffixKind).Length;
            for (var highest = numbered.Count - 1; highest >= radix; highest /= radix)
                minimum++;
            if (requestedWidth > 0 && requestedWidth < minimum)
                return Failure($"the suffix length needs to be at least {minimum}");
            width = Math.Max(width, minimum);
        }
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
            requestedWidth == 0 && explicitStart == null && plan is Sequential,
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
                plan,
                separator ?? (byte)'\n',
                suffixOptions,
                args.Verbose,
                invocation.StdIn,
                invocation.StdOut,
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
                TextToolIO.ExpandLongOption(ref item, LongNames);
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
                        || name.SequenceEqual("line-bytes"u8) || name.SequenceEqual("number"u8)))
                        parser.TryReadRaw(out _);
                }
                else if (item.Kind == CommandLineOptionKind.ShortOption
                    && item.ShortName is (byte)'l' or (byte)'b' or (byte)'a' or (byte)'t' or (byte)'C' or (byte)'n')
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
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var inputDescriptor = _stdIn;
        FileIdentity? inputIdentity = null;
        long? readSize = null;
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
            readSize = opened.ReadSize;
            closeInput = true;
        }

        ExceptionDispatchInfo? executionError = null;
        var exitCode = 1;
        try
        {
            using var memory = host.MemoryBudget.Reserve(BufferSize);
            var buffer = new byte[BufferSize];
            using var chunks = new ChunkReader(host, inputDescriptor, buffer, _separator, cancellationToken);
            exitCode = await ExecuteCoreAsync(chunks).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is MemoryBudgetExceededException or ByteMemoryBuilder.LimitExceededException)
        {
            await diagnostics.WriteAsync("split: shared memory budget exhausted\n", cancellationToken).ConfigureAwait(false);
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
                    await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("split",
                        _input?.Display ?? ReadOnlyMemory<byte>.Empty, error), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        executionError?.Throw();
        return exitCode;

        async Task<int> ExecuteCoreAsync(ChunkReader chunks)
        {
            var progress = new VerboseOutput(host, "split", _stdOut, diagnostics, _verbose);
            var outputIndex = 0;
            var digits = new char[_suffixOptions.Width];
            var alphabet = Alphabet(_suffixOptions.Kind);
            var firstDigit = alphabet[0];
            var lastDigit = alphabet[^1];
            Array.Fill(digits, firstDigit);
            if (_suffixOptions.Kind != SuffixKind.Alphabetic)
                _suffixOptions.NumericStart.AsSpan().CopyTo(digits.AsSpan(digits.Length - _suffixOptions.NumericStart.Length));
            var firstSuffix = true;
            var growthPosition = 0;
            if (_plan is Partitions { Mode: PartitionMode.RoundRobin } rounds)
            {
                if (!await WriteRoundsAsync(host, diagnostics, chunks, rounds, NextFileAsync, WriteChunkAsync, cancellationToken)
                    .ConfigureAwait(false))
                    return StoppedStatus();
            }
            else if (_plan is Partitions partitions)
            {
                if (!await WritePartitionsAsync(diagnostics, chunks, partitions, readSize, WriteChunkAsync, cancellationToken)
                    .ConfigureAwait(false))
                    return StoppedStatus();
            }
            else
            {
                var limit = ((Sequential)_plan).Limit;
                while (await chunks.StartChunkAsync(limit).ConfigureAwait(false))
                {
                    if (!await WriteChunkAsync().ConfigureAwait(false))
                        return StoppedStatus();
                }
            }

            if (chunks.ReadFailure.Error is { } readError)
            {
                await diagnostics.WriteAsync(
                    ShellToolErrors.FormatReadError("split", _input?.Display ?? ReadOnlyMemory<byte>.Empty, readError),
                    cancellationToken).ConfigureAwait(false);
                return 1;
            }
            return 0;

            // A closed progress pipe ends the command cleanly. Other early exits report failures.
            int StoppedStatus() => !progress.CanContinue && !progress.Failed ? 0 : 1;

            async Task<ChunkFile?> NextFileAsync()
            {
                if (!TryCreateSuffix(out var suffix))
                {
                    await diagnostics.WriteAsync("split: output file suffixes exhausted\n", cancellationToken)
                        .ConfigureAwait(false);
                    return null;
                }
                if (outputIndex >= MaximumOutputFiles)
                {
                    await diagnostics.WriteAsync("split: output file limit of 676 exceeded\n", cancellationToken)
                        .ConfigureAwait(false);
                    return null;
                }
                var outputPath = new FilePathLookup(RawShellPath.Parse(suffix.AppendTo(_prefix.Absolute, _suffixOptions.Additional)),
                    ShellPath.Root, FileLinkFollowing.Follow);
                if (await TryGetCreationModeAsync(outputPath, suffix).ConfigureAwait(false) is not { } mode)
                    return null;

                var name = suffix.AppendTo(_prefix.Raw, _suffixOptions.Additional);
                if (progress.Enabled)
                {
                    await progress.WriteLineAsync($"creating file {UnixPathFormatting.QuotePath(name)}", cancellationToken)
                        .ConfigureAwait(false);
                    if (!progress.CanContinue)
                        return null;
                }
                outputIndex++;
                return new ChunkFile(outputPath, mode, name);
            }

            async Task<bool> WriteChunkAsync()
            {
                if (await NextFileAsync().ConfigureAwait(false) is not { } file)
                    return false;
                OperationError? error;
                try
                {
                    error = (await host.WriteFileContentAsync(
                            file.Path, chunks.CopyChunkAsync, file.Mode, cancellationToken)
                        .ConfigureAwait(false))?.Error;
                }
                catch (ShellDescriptorReadException exception)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("split",
                        _input?.Display ?? ReadOnlyMemory<byte>.Empty, exception.Error), cancellationToken).ConfigureAwait(false);
                    return false;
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
                            host, _stdErr, "split", Utf8Text.Encode(file.Name), failure, cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }
                return true;
            }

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
                await diagnostics.WriteAsync($"split: '{name}' would overwrite input, aborting\n", cancellationToken)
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

    private readonly record struct SplitPrefix(string Raw, string Absolute);

    private readonly record struct SplitSuffix(string Value)
    {
        public string AppendTo(string prefix, string additional) => string.Concat(prefix, Value, additional);
    }

    private static string Alphabet(SuffixKind kind) => kind switch
    {
        SuffixKind.Numeric => "0123456789",
        SuffixKind.Hexadecimal => "0123456789abcdef",
        _ => "abcdefghijklmnopqrstuvwxyz"
    };

    private readonly record struct ChunkFile(FilePathLookup Path, FileCreationMode Mode, string Name);
    private abstract record SplitPlan;
    private sealed record Sequential(ChunkLimit Limit) : SplitPlan;
    private enum ChunkKind { Lines, Bytes, LineBytes, ThroughRecord }
    private readonly record struct ChunkLimit(ChunkKind Kind, long Count);
    private enum SuffixKind { Alphabetic, Numeric, Hexadecimal }
    private readonly record struct SuffixOptions(
        SuffixKind Kind, int Width, bool AutomaticWidth, string NumericStart, string Additional);
}
