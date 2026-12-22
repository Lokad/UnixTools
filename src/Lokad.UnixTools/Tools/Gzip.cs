using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tools;

/// <summary>Parsed command-line arguments shared by the gzip executor and human recognizer.</summary>
public readonly record struct GzipArguments(
    bool Decompress,
    bool KeepOriginal,
    bool Stdout,
    CompressionLevel CompressionLevel,
    IReadOnlyList<string> Paths)
{
    /// <summary>Validate all gzip members and discard decoded bytes.</summary>
    public bool Test { get; init; }

    /// <summary>List compressed members without creating files.</summary>
    public bool List { get; init; }
    /// <summary>Suppress warnings and listing headings.</summary>
    public bool Quiet { get; init; }
    /// <summary>Report per-input progress or detailed listings.</summary>
    public bool Verbose { get; init; }
    /// <summary>Omit original filenames and modification times, also the host-safe default.</summary>
    public bool NoName { get; init; }

    /// <summary>Preferred suffix for compression and decompression lookup.</summary>
    public string Suffix { get; init; } = ".gz";
}

[Arguments("Compresses or decompresses files.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record GzipArgs
{
    [Argument("Decompress.", Short = 'd', LongNames = new[] { "decompress", "uncompress" }, AllowRepeated = true)]
    public bool Decompress { get; init; }
    [Argument("Check compressed data without writing output.", Short = 't', Long = "test", AllowRepeated = true)]
    public bool Test { get; init; }
    [Argument("Keep original files.", Short = 'k', Long = "keep", AllowRepeated = true)]
    public bool KeepOriginal { get; init; }
    [Argument("Write to stdout.", Short = 'c', LongNames = new[] { "stdout", "to-stdout" }, AllowRepeated = true)]
    public bool Stdout { get; init; }
    [Argument("Use fast compression.", ShortNames = new[] { '1', '2', '3', '4', '5' }, Long = "fast", AllowRepeated = true)]
    public bool Fast { get; init; }
    [Argument("Use optimal compression.", ShortNames = new[] { '6', '7', '8', '9' }, Long = "best", AllowRepeated = true)]
    public bool Best { get; init; }
    [Argument("List compressed and uncompressed sizes.", Short = 'l', Long = "list", AllowRepeated = true)]
    public bool List { get; init; }
    [Argument("Suppress warnings and listing headings.", Short = 'q', Long = "quiet", AllowRepeated = true)]
    public bool Quiet { get; init; }
    [Argument("Show progress or detailed listings.", Short = 'v', Long = "verbose", AllowRepeated = true)]
    public bool Verbose { get; init; }
    [Argument("Omit original filename and time (default).", Short = 'n', Long = "no-name", AllowRepeated = true)]
    public bool NoName { get; init; }
    [Argument("Use this filename suffix instead of .gz.", Short = 'S', Long = "suffix", ConsumeNextValueVerbatim = true)]
    public string[] Suffixes { get; init; } = [];
    [Argument("Input files.", Name = "file")]
    public IReadOnlyList<string> Paths { get; init; } = [];
}

/// <summary> A minimal implementation of the gzip/gunzip tools. </summary>
/// <remarks>
/// Supports compression (-1 to -9, --fast, --best), decompression (-d), testing (-t), keep (-k),
/// and stdout (-c) modes. 'gunzip' is an alias for 'gzip -d'.
/// </remarks>
public sealed partial class Gzip : IShellTool
{
    private const int BufferSize = 128 * 1024;
    private static readonly ReadOnlyMemory<byte> EmptyMember =
        Convert.FromHexString("1F8B080000000000000303000000000000000000");
    private static readonly ReadOnlyMemory<byte> ErrorNoSuchFilePrefix =
        Utf8Text.Encode("gzip: ");
    private static readonly ReadOnlyMemory<byte> ErrorUnknownSuffix =
        Utf8Text.Encode(": unknown suffix -- ignored\n");
    private static readonly ReadOnlyMemory<byte> ErrorInvalidData =
        Utf8Text.Encode("gzip: invalid compressed data -- format violated\n");

    private readonly IReadOnlyList<TextInputOperand> _paths;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly bool _decompress;
    private readonly bool _keepOriginal;
    private enum OutputMode { Files, StandardOutput, Test, List }
    private enum Reporting { Normal, Quiet, Verbose }
    private readonly Reporting _reporting;
    private readonly OutputMode _outputMode;
    private readonly CompressionLevel _level;
    private readonly string _suffix;
    private readonly string[] _lookupSuffixes;
    // GNU gzip recognizes these suffixes on explicit operands. Only a
    // subset participate in fallback when the literal operand is absent.
    private static readonly string[] KnownSuffixes = [".tgz", ".taz", ".gz", ".z", "-gz", "-z", "_z"];
    private static readonly string[] DefaultLookupSuffixes = [".gz", ".z", "-z", ".Z"];

    private Gzip(IReadOnlyList<TextInputOperand> paths, CommandInvocation invocation, GzipArguments args)
    {
        _paths = paths;
        _stdIn = invocation.StdIn;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _decompress = args.Decompress;
        _keepOriginal = args.KeepOriginal;
        _reporting = args.Verbose ? Reporting.Verbose : args.Quiet ? Reporting.Quiet : Reporting.Normal;
        _outputMode = args.List ? OutputMode.List
            : args.Test ? OutputMode.Test : args.Stdout ? OutputMode.StandardOutput : OutputMode.Files;
        _level = args.CompressionLevel;
        _suffix = args.Suffix;
        _lookupSuffixes = _suffix == ".gz" ? DefaultLookupSuffixes
            : new[] { _suffix }.Concat(DefaultLookupSuffixes).Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    ///     If the provided command invocation is a 'gzip' or 'gunzip' call, parse and
    ///     return it, otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'gzip'/'gunzip' call but the arguments are invalid,
    ///     returns a tool that emits its errors on stderr and exits 1.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        var isGzip = IsGzipName(invocation.CommandName);
        var isGunzip = IsGunzipName(invocation.CommandName);
        if (!isGzip && !isGunzip)
            return null;

        if (!TryParseArguments(invocation, isGunzip, out var parsed, out var error))
            return new Error(error, invocation, 1);

        var paths = new List<TextInputOperand>(Math.Max(1, parsed.Paths.Count));
        foreach (var path in parsed.Paths)
        {
            if (path == "-")
                paths.Add(TextInputOperand.StandardInput);
            else if (PathResolution.TryResolveReadArgument(path, invocation.CurrentDirectory, out var input))
                paths.Add(new TextInputOperand(input));
            else
                return new Error(Utf8Text.Encode($"gzip: invalid path '{path}'\n"), invocation, 1);
        }
        if (paths.Count == 0)
            paths.Add(TextInputOperand.StandardInput);
        return new Gzip(paths, invocation, parsed);
    }

    /// <summary>Parses gzip or gunzip arguments without resolving their path operands.</summary>
    /// <param name="invocation">Invocation supplying arguments and their shared decoding budget.</param>
    /// <param name="decompressByDefault">Whether the command name was <c>gunzip</c>.</param>
    /// <param name="parsed">Parsed arguments when successful.</param>
    /// <param name="error">User-facing gzip error when parsing fails.</param>
    public static bool TryParseArguments(
        CommandInvocation invocation,
        bool decompressByDefault,
        out GzipArguments parsed,
        out ReadOnlyMemory<byte> error)
    {
        parsed = default;
        if (!TextToolIO.TryTokenizeOptions<GzipArgs>(invocation, "gzip", [('S', "suffix")],
            out var tokens, out var flagError))
        {
            error = flagError.Message;
            return false;
        }
        try
        {
            var level = CompressionLevel.Optimal;
            var reporting = Reporting.Normal;
            foreach (var token in tokens)
            {
                if (token is ShortArgSet flags)
                {
                    foreach (var option in flags.Options)
                    {
                        if (option == 'v') reporting = Reporting.Verbose;
                        else if (option == 'q') reporting = Reporting.Quiet;
                        else if (option is >= '1' and <= '5') level = CompressionLevel.Fastest;
                        else if (option is >= '6' and <= '9') level = CompressionLevel.Optimal;
                    }
                }
                else if (token is LongArg { Name: "quiet" })
                    reporting = Reporting.Quiet;
                else if (token is LongArg { Name: "verbose" })
                    reporting = Reporting.Verbose;
                else if (token is LongArg { Name: "fast" })
                    level = CompressionLevel.Fastest;
                else if (token is LongArg { Name: "best" })
                    level = CompressionLevel.Optimal;
            }
            var args = Parser.ParseTokenized<GzipArgs>(new TokenizedArguments(tokens));
            var suffix = args.Suffixes.LastOrDefault() ?? ".gz";
            if (suffix.Length == 0 || suffix.Contains('/') || Encoding.UTF8.GetByteCount(suffix) > 30)
            {
                error = Utf8Text.Encode($"gzip: invalid suffix '{suffix}'\n");
                return false;
            }
            error = ReadOnlyMemory<byte>.Empty;
            parsed = new GzipArguments(decompressByDefault || args.Decompress || args.Test || args.List,
                args.KeepOriginal, args.Stdout, level, args.Paths)
            {
                Test = args.Test,
                List = args.List,
                Suffix = suffix,
                Quiet = reporting == Reporting.Quiet,
                Verbose = reporting == Reporting.Verbose,
                NoName = args.NoName
            };
            return true;
        }
        catch (ParseException ex)
        {
            error = Utf8Text.Encode($"gzip: {ex.Message}\n");
            return false;
        }
    }

    private string? FindSuffix(string name)
    {
        foreach (var suffix in KnownSuffixes)
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return name[^suffix.Length..];
        return name.Length > _suffix.Length && name.EndsWith(_suffix, StringComparison.OrdinalIgnoreCase)
            ? name[^_suffix.Length..] : null;
    }

    private static string StripSuffix(string name, string suffix) =>
        name[..^suffix.Length] + (suffix.Equals(".tgz", StringComparison.OrdinalIgnoreCase)
            || suffix.Equals(".taz", StringComparison.OrdinalIgnoreCase) ? ".tar" : "");

    /// <summary> Executes the gzip/gunzip tool using the provided host. </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var outputOpen = true;
        var hadError = false;
        var hadWarning = false;
        var listing = _outputMode == OutputMode.List ? new Listing(_reporting) : null;
        var metadata = listing != null && _reporting == Reporting.Verbose
            ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly;

        foreach (var operand in _paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var toStdout = _outputMode is OutputMode.StandardOutput or OutputMode.List
                || (_outputMode == OutputMode.Files && operand.IsStandardInput);
            if (!outputOpen || (toStdout && !diagnostics.CanWriteTo(_stdOut)))
                break;
            if (operand.Path is not { } path)
            {
                hadError |= await ProcessInputAsync(_stdIn, ReadOnlyMemory<byte>.Empty, null, DateTimeOffset.UnixEpoch).ConfigureAwait(false) == Outcome.Failed;
                continue;
            }

            var namedOutput = _outputMode == OutputMode.Files;
            if (namedOutput && await PathResolution.CheckMutationParentAsync(host, path.Lookup, path.Absolute,
                    cancellationToken).ConfigureAwait(false) is { } parentError)
            {
                await ReportAsync(path.Display, parentError).ConfigureAwait(false);
                continue;
            }

            // Only a regular file can authorize creating a sibling and removing
            // the operand. A stream-only invocation may follow a link or open a FIFO.
            if (namedOutput)
                path = path.WithLinkFollowing(FileLinkFollowing.NoFollow);
            FilePathResolutionResult resolved;
            try
            {
                var alternatives = _decompress && FindSuffix(path.Absolute.FileName) == null ? _lookupSuffixes : [];
                (path, resolved) = await ArchiveInputNames.ResolveAsync(host, path, alternatives, metadata, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception error) when (error is PermissionDeniedException or MissingPathException or IOException)
            {
                await ReportAsync(path.Display, OperationError.FromException(error)).ConfigureAwait(false);
                continue;
            }
            var captureError = resolved.File?.Outcome == FileSnapshotOutcome.Failed ? resolved.File.Error : null;
            if ((resolved.Error ?? captureError) is { } failure)
            {
                await ReportAsync(path.Display, failure).ConfigureAwait(false);
                continue;
            }
            var kind = resolved.Info.Kind;
            if (kind == FilePathKind.Missing)
            {
                await ReportAsync(path.Display, resolved.File?.Error ?? new OperationError("No such file or directory\n"))
                    .ConfigureAwait(false);
                continue;
            }
            if (namedOutput && kind == FilePathKind.SymbolicLink)
            {
                await ReportAsync(path.Display, new OperationError("Too many levels of symbolic links\n")).ConfigureAwait(false);
                continue;
            }
            if (kind == FilePathKind.Directory || namedOutput && kind != FilePathKind.File)
            {
                if (_reporting == Reporting.Quiet)
                    continue;
                hadWarning = true;
                var reason = kind == FilePathKind.Directory
                    ? "is a directory -- ignored" : "is not a directory or a regular file - ignored";
                await diagnostics.WriteAsync($"gzip: {Utf8Text.Decode(path.Display)} {reason}\n", cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            var opened = await host.OpenInputAsync(path.Lookup, resolved.File, !namedOutput && kind == FilePathKind.Fifo,
                cancellationToken).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } inputFd)
            {
                hadError = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("gzip", path.Display, opened.Error),
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            var completed = false;
            try
            {
                ResolvedPath? destination = null;
                if (namedOutput)
                {
                    var name = path.Absolute.FileName;
                    var suffix = FindSuffix(name);
                    if (!_decompress && suffix != null)
                    {
                        if (_reporting == Reporting.Quiet)
                            continue;
                        await diagnostics.WriteAsync($"gzip: {Utf8Text.Decode(path.Display)} already has {suffix} suffix -- unchanged\n",
                            cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    if (_decompress && (suffix == null || name[..^suffix.Length] is "." or ".."))
                    {
                        if (_reporting == Reporting.Quiet)
                            continue;
                        hadWarning = true;
                        await diagnostics.WriteAsync(FormatUnknownSuffixError(path.Display), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    var outputName = suffix == null ? name + _suffix : StripSuffix(name, suffix);
                    if (path.Absolute.Parent?.TryChild(outputName) is not { } output)
                    {
                        await ReportAsync(path.Display, new OperationError("Invalid output name\n")).ConfigureAwait(false);
                        continue;
                    }
                    var display = Utf8Text.Decode(path.Display);
                    destination = new ResolvedPath(Utf8Text.Encode(suffix == null
                        ? display + _suffix : StripSuffix(display, suffix)), output);
                }
                var modified = resolved.Info.HasMetadata ? resolved.Info.Metadata.ModifiedAt : DateTimeOffset.UnixEpoch;
                var outcome = await ProcessInputAsync(inputFd, path.Display, destination, modified).ConfigureAwait(false);
                hadError |= outcome == Outcome.Failed;
                hadWarning |= outcome == Outcome.Skipped;
                completed = outcome == Outcome.Completed;
            }
            finally
            {
                var closeError = await host.CloseOwnedDescriptorAsync(inputFd, operationFailed: !completed).ConfigureAwait(false);
                if (closeError is { } error)
                {
                    completed = false;
                    await ReportAsync(path.Display, error).ConfigureAwait(false);
                }
            }
            if (completed && !_keepOriginal && namedOutput)
            {
                var deleted = await host.DeleteFileAsync(path.Lookup.EntryPath, cancellationToken).ConfigureAwait(false);
                if (deleted is { } error)
                    await ReportAsync(path.Display, error).ConfigureAwait(false);
            }
        }
        if (listing != null && outputOpen && diagnostics.CanWriteTo(_stdOut) && _paths.Count > 1
            && listing.Totals() is { } totals)
            await WriteListingAsync(totals).ConfigureAwait(false);
        return hadError || diagnostics.Result.IsError ? 1 : hadWarning ? 2 : 0;

        async ValueTask ReportAsync(ReadOnlyMemory<byte> display, OperationError error)
        {
            hadError = true;
            await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("gzip", display, error),
                cancellationToken).ConfigureAwait(false);
        }

        async Task WriteListingAsync(string text)
        {
            var result = await host.WriteAsync(_stdOut, Utf8Text.Encode(text), cancellationToken).ConfigureAwait(false);
            diagnostics.Observe(_stdOut, result);
            outputOpen = result.CanAcceptMore;
            if (result.Error is { } error)
                await ReportAsync(ReadOnlyMemory<byte>.Empty, error).ConfigureAwait(false);
        }

        async Task<Outcome> ProcessInputAsync(FileDescriptor inputFd, ReadOnlyMemory<byte> inputDisplay,
            ResolvedPath? outputPath, DateTimeOffset modified)
        {
            // Charge the read buffer, codec workspace and compression staging
            // before claiming a name. The allowance is independent of file length.
            if (!host.MemoryBudget.TryReserve((_decompress ? 2L : 5L) * BufferSize, out var reservation))
            {
                await diagnostics.WriteAsync("gzip: shared memory budget exhausted\n", cancellationToken).ConfigureAwait(false);
                return Outcome.Failed;
            }
            using var memory = reservation;
            var framing = _decompress && (listing != null || _reporting == Reporting.Verbose)
                ? new GzipFraming() : null;
            using var input = framing == null ? new HostDescriptorReadStream(host, inputFd, cancellationToken)
                : new HostDescriptorReadStream(ReadCompressedAsync, cancellationToken);
            var sizes = default(Sizes);

            async ValueTask<ByteReadResult> ReadCompressedAsync(Memory<byte> buffer, CancellationToken token)
            {
                var read = await host.ReadBytesAsync(inputFd, buffer, token).ConfigureAwait(false);
                framing?.Observe(buffer.Span[..read.BytesRead]);
                return read;
            }

            FileDescriptor? ownedOutput = null;
            var completed = false;
            try
            {
                if (outputPath is { } destination)
                {
                    var opened = await host.OpenWritableFileAsync(destination.Lookup, WritableFileOpenMode.WriteTruncate,
                        FileCreationMode.CreateNew, FileWriteRetention.ReleaseOnClose, cancellationToken).ConfigureAwait(false);
                    if (opened.FileDescriptor is not { } outputFd)
                    {
                        if (opened.Error is { Kind: OperationErrorKind.AlreadyExists })
                        {
                            await diagnostics.WriteAsync($"gzip: {Utf8Text.Decode(destination.Display)} already exists, not overwritten\n",
                                cancellationToken).ConfigureAwait(false);
                            return Outcome.Skipped;
                        }
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("gzip", destination.Display, opened.Error),
                            cancellationToken).ConfigureAwait(false);
                        return Outcome.Failed;
                    }
                    ownedOutput = outputFd;
                }

                using var output = ownedOutput is { } file
                    ? host.CreateDescriptorWriteStream(file, cancellationToken)
                    : _outputMode is OutputMode.Test or OutputMode.List ? Stream.Null
                    : diagnostics.CreateOutputStream(_stdOut, cancellationToken);
                if (_decompress)
                {
                    var bytes = await DecompressAsync(input, output, cancellationToken).ConfigureAwait(false);
                    if (framing != null)
                        sizes = framing.GetSizes(bytes);
                }
                else
                    sizes = await CompressAsync(input, output, cancellationToken).ConfigureAwait(false);
                input.ReadFailure.ThrowIfError();
                cancellationToken.ThrowIfCancellationRequested();
                completed = true;
            }
            catch (ShellDescriptorReadException exception)
            {
                await ReportAsync(inputDisplay, exception.Error).ConfigureAwait(false);
            }
            catch (ShellDescriptorWriteException exception)
            {
                if (outputPath is null)
                {
                    outputOpen = false;
                    diagnostics.Observe(_stdOut, DescriptorWriteResult.Failure(exception.Error));
                }
                await ReportAsync(outputPath?.Display ?? ReadOnlyMemory<byte>.Empty, exception.Error).ConfigureAwait(false);
            }
            catch (ClosedPipeException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (outputPath is not null)
                    await ReportAsync(outputPath.Value.Display, new OperationError("Output closed before the file was written\n"))
                        .ConfigureAwait(false);
                else
                {
                    outputOpen = false;
                    diagnostics.Observe(_stdOut, DescriptorWriteResult.Closed);
                    if (input.ReadFailure.Error is { } error)
                        await ReportAsync(inputDisplay, error).ConfigureAwait(false);
                    return Outcome.PipeClosed;
                }
            }
            catch (InvalidDataException)
            {
                if (input.ReadFailure.Error is { } error)
                    await ReportAsync(inputDisplay, error).ConfigureAwait(false);
                else
                    await diagnostics.WriteAsync(ErrorInvalidData, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (ownedOutput is { } descriptor && outputPath is { } destination)
                {
                    var published = false;
                    try
                    {
                        var error = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !completed)
                            .ConfigureAwait(false);
                        published = completed && error == null;
                        if (error is { } failure)
                            await ReportAsync(destination.Display, failure).ConfigureAwait(false);
                    }
                    finally
                    {
                        if (!published)
                        {
                            completed = false;
                            await RemovePartialAsync(destination).ConfigureAwait(false);
                        }
                    }
                }
            }
            if (!completed)
                return Outcome.Failed;
            if (listing != null)
            {
                var name = inputDisplay.IsEmpty ? "stdout" : Utf8Text.Decode(inputDisplay);
                if (!inputDisplay.IsEmpty && FindSuffix(name[(name.LastIndexOf('/') + 1)..]) is { } suffix)
                    name = StripSuffix(name, suffix);
                await WriteListingAsync(listing.Row(name, modified, sizes)).ConfigureAwait(false);
            }
            else if (_reporting == Reporting.Verbose && Progress(inputDisplay, outputPath, sizes) is { } message)
                await diagnostics.WriteAsync(message, cancellationToken).ConfigureAwait(false);
            return Outcome.Completed;
        }

        async Task RemovePartialAsync(ResolvedPath destination)
        {
            try
            {
                var error = await host.DeleteFileAsync(destination.Lookup.EntryPath, CancellationToken.None).ConfigureAwait(false);
                if (error is { Kind: not OperationErrorKind.NotFound } failure)
                    await ReportAsync(destination.Display, failure).ConfigureAwait(false);
            }
            catch
            {
                // Cleanup of our exclusive creation cannot replace the original exception or cancellation.
            }
        }
    }

    private enum Outcome { Completed, Skipped, Failed, PipeClosed }

    private static async Task<long> DecompressAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        using var decoder = new GzipReadStream(input);
        var buffer = new byte[BufferSize];
        var length = 0L;
        while (await decoder.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) is var count && count != 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            length += count;
        }
        return length;
    }

    // Keep host reads and writes large, even when the compressor writes small blocks.
    // The compressed buffer holds at most one input batch plus pending DEFLATE data.
    private async Task<Sizes> CompressAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        var count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (count == 0)
        {
            // .NET 10 emits nothing for an untouched compressor. Supply the complete
            // empty member produced by gzip -nc on empty stdin.
            await output.WriteAsync(EmptyMember, cancellationToken).ConfigureAwait(false);
            return new Sizes(EmptyMember.Length, 0, 18, 0);
        }

        long compressed = 0, uncompressed = 0;
        using var staging = new MemoryStream(2 * BufferSize);
        using (var compressor = new GZipStream(staging, _level, leaveOpen: true))
        {
            do
            {
                uncompressed += count;
                compressor.Write(buffer, 0, count);
                await DrainAsync().ConfigureAwait(false);
                count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            } while (count != 0);
        }
        await DrainAsync().ConfigureAwait(false);
        return new Sizes(compressed, uncompressed, 18, 0);

        async ValueTask DrainAsync()
        {
            if (staging.Length == 0)
                return;
            await output.WriteAsync(staging.GetBuffer().AsMemory(0, (int)staging.Length), cancellationToken)
                .ConfigureAwait(false);
            compressed += staging.Length;
            staging.SetLength(0);
        }
    }

    private static bool IsGzipName(string name) =>
        name is "gzip" || name.EndsWith("/gzip");

    private static bool IsGunzipName(string name) =>
        name is "gunzip" || name.EndsWith("/gunzip");

    private static ReadOnlyMemory<byte> FormatUnknownSuffixError(ReadOnlyMemory<byte> path)
    {
        var buffer = new byte[ErrorNoSuchFilePrefix.Length + path.Length + ErrorUnknownSuffix.Length];
        var offset = 0;
        ErrorNoSuchFilePrefix.CopyTo(buffer.AsMemory(offset));
        offset += ErrorNoSuchFilePrefix.Length;
        path.CopyTo(buffer.AsMemory(offset));
        offset += path.Length;
        ErrorUnknownSuffix.CopyTo(buffer.AsMemory(offset));
        return buffer;
    }

}
