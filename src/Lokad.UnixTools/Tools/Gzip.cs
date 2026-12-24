using System;
using System.Buffers.Binary;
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
using Lokad.UnixTools.Hosting.Memory;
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
    /// <summary>Descend into directories using physical traversal.</summary>
    public bool Recursive { get; init; }

    /// <summary>Allow regular-file replacement and plain input in forced stream decoding.</summary>
    public bool Force { get; init; }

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

    /// <summary>Use original names and times when explicitly requested.</summary>
    public bool Name { get; init; }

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
    [Argument("Process directory contents recursively.", Short = 'r', Long = "recursive", AllowRepeated = true)]
    public bool Recursive { get; init; }
    [Argument("Replace existing regular files or pass plain input through when decoding to stdout.", Short = 'f', Long = "force", AllowRepeated = true)]
    public bool Force { get; init; }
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
    [Argument("Save or restore original file names.", Short = 'N', Long = "name", AllowRepeated = true)]
    public bool Name { get; init; }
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
    private readonly bool _recursive;
    private readonly bool _force;
    private readonly bool _name;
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
        _recursive = args.Recursive;
        _force = args.Force;
        _name = args.Name;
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

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 1);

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
            bool? name = null;
            foreach (var token in tokens)
            {
                if (token is ShortArgSet flags)
                {
                    foreach (var option in flags.Options)
                    {
                        if (option is 'n' or 'N') name = option == 'N';
                        else if (option == 'v') reporting = Reporting.Verbose;
                        else if (option == 'q') reporting = Reporting.Quiet;
                        else if (option is >= '1' and <= '5') level = CompressionLevel.Fastest;
                        else if (option is >= '6' and <= '9') level = CompressionLevel.Optimal;
                    }
                }
                else if (token is LongArg { Name: "name" or "no-name" } naming)
                    name = naming.Name == "name";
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
                Recursive = args.Recursive,
                Force = args.Force,
                Test = args.Test,
                List = args.List,
                Suffix = suffix,
                Quiet = reporting == Reporting.Quiet,
                Verbose = reporting == Reporting.Verbose,
                NoName = name == false,
                Name = name == true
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
        var fatal = false;
        var hadError = false;
        var hadWarning = false;
        var listing = _outputMode == OutputMode.List ? new Listing(_reporting) : null;
        var metadata = !_decompress && _name || listing != null && _reporting == Reporting.Verbose ||
            _force && _outputMode == OutputMode.Files
            ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly;

        foreach (var operand in _paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var toStdout = _outputMode is OutputMode.StandardOutput or OutputMode.List
                || (_outputMode == OutputMode.Files && operand.IsStandardInput);
            if (fatal || !outputOpen || (toStdout && !diagnostics.CanWriteTo(_stdOut)))
                break;
            if (operand.Path is not { } path)
            {
                Observe(await ProcessInputAsync(_stdIn, null, null, null, null, DateTimeOffset.UnixEpoch).ConfigureAwait(false));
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
            if (namedOutput || _recursive)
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
            if (_recursive && resolved is { Error: null, Info.Kind: FilePathKind.Directory })
            {
                try
                {
                    await WalkAsync(path, resolved).ConfigureAwait(false);
                }
                catch (MemoryBudgetExceededException)
                {
                    await ReportAsync(path.Display, new OperationError("shared memory budget exhausted\n")).ConfigureAwait(false);
                    break;
                }
            }
            else
                await ProcessFileAsync(path, resolved, null).ConfigureAwait(false);
        }
        if (!fatal && listing != null && outputOpen && diagnostics.CanWriteTo(_stdOut) && _paths.Count > 1
            && listing.Totals() is { } totals)
            await WriteListingAsync(totals).ConfigureAwait(false);
        return hadError || diagnostics.Result.IsError ? 1 : hadWarning ? 2 : 0;

        void Observe(Outcome outcome)
        {
            fatal |= outcome == Outcome.Fatal;
            hadError |= outcome is Outcome.Failed or Outcome.Fatal;
            hadWarning |= outcome == Outcome.Skipped;
        }

        async Task WalkAsync(ResolvedPath root, FilePathResolutionResult resolved)
        {
            // Visit a potential destination before its source. Otherwise the
            // old snapshot of a.gz could cause us to unlink a newly written
            // a.gz when both a and a.gz occur in a single directory listing.
            // Folding ASCII puts .tar before .TGZ and .TAZ on decompression.
            using var writes = _force && _outputMode == OutputMode.Files ? new WalkWrites(host.MemoryBudget) : null;
            var order = writes == null ? FileTreeOrder.Host :
                _decompress ? FileTreeOrder.NameIgnoreCase : FileTreeOrder.ReverseNameIgnoreCase;
            await FileTreeWalker.WalkPhysicalAsync(host, root, resolved, VisitAsync, WalkErrorAsync, order, cancellationToken)
                .ConfigureAwait(false);

            async Task<FileTreeVisit> VisitAsync(ResolvedPath path, FileTreeEntry entry)
            {
                if (!entry.IsDirectory)
                {
                    var result = FilePathResolutionResult.Success(entry.Info) with { File = entry.Captured };
                    if (!await ProcessFileAsync(path, result, writes).ConfigureAwait(false))
                        writes?.Protect(path.Absolute);
                }
                return !fatal && outputOpen && diagnostics.CanWriteTo(_stdOut) ? FileTreeVisit.Continue : FileTreeVisit.Stop;
            }

            async Task<bool> WalkErrorAsync(ResolvedPath path, OperationError error)
            {
                await ReportAsync(path.Display, error).ConfigureAwait(false);
                writes?.Protect(path.Absolute);
                return !fatal && outputOpen && diagnostics.CanWriteTo(_stdOut);
            }
        }

        // A failed input must not become a later sibling's replacement target.
        async Task<bool> ProcessFileAsync(ResolvedPath path, FilePathResolutionResult resolved, WalkWrites? writes)
        {
            var namedOutput = _outputMode == OutputMode.Files;
            var captureError = resolved.File?.Outcome == FileSnapshotOutcome.Failed ? resolved.File.Error : null;
            if ((resolved.Error ?? captureError) is { } failure)
            {
                await ReportAsync(path.Display, failure).ConfigureAwait(false);
                return false;
            }
            var kind = resolved.Info.Kind;
            if (kind == FilePathKind.Missing)
            {
                await ReportAsync(path.Display, resolved.File?.Error ?? new OperationError("No such file or directory\n"))
                    .ConfigureAwait(false);
                return false;
            }
            if ((namedOutput || _recursive) && kind == FilePathKind.SymbolicLink)
            {
                await ReportAsync(path.Display, new OperationError("Too many levels of symbolic links\n")).ConfigureAwait(false);
                return false;
            }
            if (kind == FilePathKind.Directory || (namedOutput || _recursive) && kind != FilePathKind.File)
            {
                if (_reporting == Reporting.Quiet)
                    return false;
                hadWarning = true;
                var reason = kind == FilePathKind.Directory
                    ? "is a directory -- ignored" : "is not a directory or a regular file - ignored";
                await diagnostics.WriteAsync($"gzip: {Utf8Text.Decode(path.Display)} {reason}\n", cancellationToken)
                    .ConfigureAwait(false);
                return false;
            }

            ResolvedPath? destination = null;
            if (namedOutput || _recursive && _outputMode is OutputMode.Test or OutputMode.List)
            {
                var name = path.Absolute.FileName;
                var suffix = FindSuffix(name);
                var showWarning = _reporting == Reporting.Verbose || !_recursive && _reporting != Reporting.Quiet;
                if (!_decompress && !_force && suffix != null)
                {
                    if (showWarning)
                        await diagnostics.WriteAsync($"gzip: {Utf8Text.Decode(path.Display)} already has {suffix} suffix -- unchanged\n",
                            cancellationToken).ConfigureAwait(false);
                    return true;
                }
                if (_decompress && (suffix == null || name[..^suffix.Length] is "." or ".."))
                {
                    if (showWarning)
                    {
                        hadWarning = true;
                        await diagnostics.WriteAsync(FormatUnknownSuffixError(path.Display), cancellationToken).ConfigureAwait(false);
                    }
                    return true;
                }
                if (namedOutput)
                {
                    var outputName = _decompress && suffix != null ? StripSuffix(name, suffix) : name + _suffix;
                    if (path.Absolute.Parent?.TryChild(outputName) is not { } output)
                    {
                        await ReportAsync(path.Display, new OperationError("Invalid output name\n")).ConfigureAwait(false);
                        return false;
                    }
                    var display = Utf8Text.Decode(path.Display);
                    destination = new ResolvedPath(Utf8Text.Encode(_decompress && suffix != null
                        ? StripSuffix(display, suffix) : display + _suffix), output)
                        .WithLinkFollowing(FileLinkFollowing.NoFollow);
                }
            }

            var opened = await host.OpenInputAsync(path.Lookup, resolved.File, !namedOutput && kind == FilePathKind.Fifo,
                cancellationToken).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } inputFd)
            {
                hadError = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("gzip", path.Display, opened.Error),
                    cancellationToken).ConfigureAwait(false);
                return false;
            }

            var completed = false;
            var replacement = _force && namedOutput ? new ForcedOutput(resolved.Info) : null;
            try
            {
                try
                {
                    var modified = resolved.Info.HasMetadata ? resolved.Info.Metadata.ModifiedAt : DateTimeOffset.UnixEpoch;
                    var outcome = await ProcessInputAsync(inputFd, path, destination, replacement, writes, modified).ConfigureAwait(false);
                    Observe(outcome);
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
                if (completed && replacement?.Temporary is { } temporary && destination is { } target)
                {
                    if (await temporary.VerifyAsync(host, cancellationToken).ConfigureAwait(false) is { } stageError)
                    {
                        await ReportAsync(target.Display, stageError).ConfigureAwait(false);
                        return false;
                    }
                    var renameError = await host.RenameEntryAsync(temporary.Path.Lookup.EntryPath, target.Lookup.EntryPath,
                        FileOverwriteMode.ReplaceExisting, cancellationToken).ConfigureAwait(false);
                    if (renameError is { } rename)
                    {
                        await ReportAsync(target.Display, rename.Error).ConfigureAwait(false);
                        return false;
                    }
                    replacement.Temporary = null;
                }
            }
            finally
            {
                if (replacement?.Temporary is { } pending)
                    await pending.DiscardAsync(host, diagnostics, "gzip", cancellationToken).ConfigureAwait(false);
            }
            if (completed && replacement?.Progress is { } message)
                await diagnostics.WriteAsync(message, cancellationToken).ConfigureAwait(false);
            if (completed && !_keepOriginal && namedOutput)
            {
                var deleted = await host.DeleteFileAsync(path.Lookup.EntryPath, cancellationToken).ConfigureAwait(false);
                if (deleted is { } error)
                {
                    await ReportAsync(path.Display, error).ConfigureAwait(false);
                    return false;
                }
            }
            return completed;
        }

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

        async Task<Outcome> ProcessInputAsync(FileDescriptor inputFd, ResolvedPath? source,
            ResolvedPath? outputPath, ForcedOutput? replacement, WalkWrites? writes, DateTimeOffset modified)
        {
            var inputDisplay = source?.Display ?? ReadOnlyMemory<byte>.Empty;
            var inspectName = _name && _decompress && (outputPath != null || listing != null);
            // Charge the read buffer, codec workspace and compression staging
            // before claiming a name. The allowance is independent of file length.
            var workspace = (_decompress ? 2L : 5L) * BufferSize + (inspectName ? BufferSize : 0);
            if (!host.MemoryBudget.TryReserve(workspace, out var reservation))
            {
                await diagnostics.WriteAsync("gzip: shared memory budget exhausted\n", cancellationToken).ConfigureAwait(false);
                return Outcome.Failed;
            }
            using var memory = reservation;
            var framing = _decompress && (outputPath != null || listing != null || _reporting == Reporting.Verbose)
                ? new GzipFraming(inspectName) : null;
            using var input = framing == null ? new HostDescriptorReadStream(host, inputFd, cancellationToken)
                : new HostDescriptorReadStream(ReadCompressedAsync, cancellationToken);
            using var reader = _decompress ? new LokadGzipMemberReader(input) : null;
            var allowPlain = _force && outputPath == null && listing == null;
            var sizes = default(Sizes);
            var tail = GzipTail.None;

            async ValueTask<ByteReadResult> ReadCompressedAsync(Memory<byte> buffer, CancellationToken token)
            {
                var read = await host.ReadBytesAsync(inputFd, buffer, token).ConfigureAwait(false);
                framing?.Observe(buffer.Span[..read.BytesRead]);
                return read;
            }

            FileDescriptor? ownedOutput = null;
            var completed = false;
            var header = default(OriginalHeader);
            var redirected = false;
            try
            {
                if (reader != null && !allowPlain)
                {
                    var prefix = await reader.PeekAsync(2, cancellationToken).ConfigureAwait(false);
                    if (prefix.Length < 2 && !(_force && listing != null))
                        throw new InvalidDataException("Truncated gzip signature");
                    if (prefix.Span is [0x1f, 0x8b, ..])
                        prefix = await reader.PeekAsync(4, cancellationToken).ConfigureAwait(false);
                    if (prefix.Span is not [0x1f, 0x8b, ..] || prefix.Span is [_, _, not 8, ..] ||
                        (prefix.Length >= 4 && (prefix.Span[3] & 0xe0) != 0))
                    {
                        input.ReadFailure.ThrowIfError();
                        await diagnostics.WriteAsync(ErrorInvalidData, cancellationToken).ConfigureAwait(false);
                        return Outcome.Failed;
                    }
                }
                if (reader != null && framing != null && (outputPath != null || inspectName))
                {
                    var prefix = await reader.PeekAsync(10, cancellationToken).ConfigureAwait(false);
                    if (prefix.Length < 10)
                        throw new InvalidDataException("Truncated gzip header");
                    var stamp = BinaryPrimitives.ReadUInt32LittleEndian(prefix.Span[4..]);
                    if (!await framing.ReadHeaderAsync(reader, cancellationToken).ConfigureAwait(false))
                    {
                        input.ReadFailure.ThrowIfError();
                        await diagnostics.WriteAsync(ErrorInvalidData, cancellationToken).ConfigureAwait(false);
                        return Outcome.Failed;
                    }
                    if (inspectName)
                        header = framing.Original(stamp);
                    if (header.Name is { } name && outputPath is { } original && source is { } filePath &&
                        name != original.Absolute.FileName)
                    {
                        if (name == filePath.Absolute.FileName || original.Absolute.Parent is not { } parent ||
                            !PathResolution.FitsPathLimits(parent.Path, name) || parent.TryChild(name) is not { } child)
                        {
                            await ReportAsync(inputDisplay, new OperationError("Invalid original file name\n")).ConfigureAwait(false);
                            return Outcome.Failed;
                        }
                        redirected = true;
                        outputPath = new ResolvedPath(Utf8Text.Encode(ReplaceBasename(inputDisplay, name)), child)
                            .WithLinkFollowing(FileLinkFollowing.NoFollow);
                    }
                }
                if (outputPath is { } destination)
                {
                    if (writes != null && !writes.TryClaim(destination.Absolute, _decompress))
                    {
                        await ReportAsync(inputDisplay, new OperationError("Conflicting recursive output name\n"))
                            .ConfigureAwait(false);
                        return Outcome.Failed;
                    }
                    var opened = await host.OpenWritableFileAsync(destination.Lookup, WritableFileOpenMode.WriteTruncate,
                        FileCreationMode.CreateNew, FileWriteRetention.ReleaseOnClose, cancellationToken).ConfigureAwait(false);
                    // A header may select a new sibling, never grant permission to overwrite it.
                    if (!redirected && replacement != null && opened.Error is { Kind: OperationErrorKind.AlreadyExists })
                        opened = await replacement.OpenAsync(host, destination, cancellationToken).ConfigureAwait(false);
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
                if (reader != null)
                {
                    (sizes, tail) = await DecompressAsync(reader, output, framing, allowPlain, cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    var storedName = _name ? source?.Absolute.FileName : null;
                    var seconds = modified.ToUnixTimeSeconds();
                    if (storedName != null && seconds is <= 0 or > uint.MaxValue)
                    {
                        seconds = 0;
                        hadWarning = true;
                        if (_reporting != Reporting.Quiet)
                            await diagnostics.WriteAsync($"gzip: {Utf8Text.Decode(inputDisplay)}: warning: file timestamp out of range for gzip format\n",
                                cancellationToken).ConfigureAwait(false);
                    }
                    var member = storedName == null ? null : OriginalHeader.Encode(storedName, (uint)seconds);
                    sizes = await CompressAsync(input, output, member, cancellationToken).ConfigureAwait(false);
                }
                input.ReadFailure.ThrowIfError();
                cancellationToken.ThrowIfCancellationRequested();
                if (tail == GzipTail.Incomplete && _force && listing != null)
                    tail = GzipTail.Garbage;
                if (tail == GzipTail.Incomplete)
                {
                    var name = inputDisplay.IsEmpty ? "stdin" : Utf8Text.Decode(inputDisplay);
                    await diagnostics.WriteAsync($"\ngzip: {name}: unexpected end of file\n", cancellationToken)
                        .ConfigureAwait(false);
                    return Outcome.Fatal;
                }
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
                {
                    await diagnostics.WriteAsync(ErrorInvalidData, cancellationToken).ConfigureAwait(false);
                    return listing != null && reader is { RejectedMember: true } ? Outcome.Failed : Outcome.Fatal;
                }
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
                            if (replacement?.Temporary == null)
                                await RemovePartialAsync(destination).ConfigureAwait(false);
                        }
                    }
                }
            }
            if (!completed)
                return Outcome.Failed;
            if (tail == GzipTail.Garbage || tail == GzipTail.Padding && _reporting == Reporting.Verbose)
            {
                hadWarning = true;
                if (_reporting != Reporting.Quiet)
                {
                    var name = inputDisplay.IsEmpty ? "stdin" : Utf8Text.Decode(inputDisplay);
                    var kind = tail == GzipTail.Padding ? "zero bytes" : "garbage";
                    await diagnostics.WriteAsync($"\ngzip: {name}: decompression OK, trailing {kind} ignored\n", cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            if (listing != null && tail != GzipTail.None)
                return Outcome.Completed;
            if (listing != null)
            {
                var name = inputDisplay.IsEmpty ? "stdout" : Utf8Text.Decode(inputDisplay);
                if (!inputDisplay.IsEmpty && FindSuffix(name[(name.LastIndexOf('/') + 1)..]) is { } suffix)
                    name = StripSuffix(name, suffix);
                if (header.Name is { } storedName)
                    name = ReplaceBasename(inputDisplay, storedName);
                await WriteListingAsync(listing.Row(name, header.ModifiedAt ?? modified, sizes)).ConfigureAwait(false);
            }
            else if (_reporting == Reporting.Verbose && Progress(inputDisplay, outputPath, sizes) is { } message)
            {
                if (replacement != null)
                    replacement.Progress = message;
                else
                    await diagnostics.WriteAsync(message, cancellationToken).ConfigureAwait(false);
            }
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

    private sealed class WalkWrites(IMemoryBudget budget) : IDisposable
    {
        private readonly HashSet<string> _protected = new(StringComparer.Ordinal);
        private readonly MemoryCapacity _memory = new(budget, 0);

        public bool TryClaim(ShellPath path, bool decompress)
        {
            if (_protected.Contains(path.Path))
                return false;
            // Appending one fixed suffix is injective. Stripping different
            // recognized suffixes can map e.g. a.z and a.gz to the same a.
            if (decompress)
                Protect(path);
            return true;
        }

        public void Protect(ShellPath path)
        {
            _memory.Grow(160L + path.Path.Length * 2L);
            _protected.Add(path.Path);
        }

        public void Dispose() => _memory.Dispose();
    }

    // A force flag never permits truncating through a link. Stage a regular
    // replacement until both the output and the original have closed cleanly.
    private sealed class ForcedOutput(FilePathInfo source)
    {
        public TemporaryOutput? Temporary { get; set; }
        public string? Progress { get; set; }

        public async Task<FileOpenResult> OpenAsync(IShellHost host, ResolvedPath destination, CancellationToken token)
        {
            var target = (await host.ResolvePathsAsync([destination.Lookup], FilePathInfoRequest.Metadata,
                FileSnapshotRequest.None, token).ConfigureAwait(false))[0];
            if (target.Error is { } failure)
                return FileOpenResult.Failed(failure);
            if (target.Info.Kind != FilePathKind.File)
                return FileOpenResult.Failed(new OperationError("Not a regular file\n"));
            if (source.HasMetadata && source.Metadata.Identity is { } identity &&
                target.Info.HasMetadata && identity == target.Info.Metadata.Identity)
                return FileOpenResult.Failed(new OperationError("Input and output are the same file\n"));

            var result = await TemporaryOutput.CreateAsync(host, destination, ".gzip-tmp", token)
                .ConfigureAwait(false);
            if (result.Opened.FileDescriptor.HasValue)
                Temporary = result;
            return result.Opened;
        }
    }

    private enum Outcome { Completed, Skipped, Failed, Fatal, PipeClosed }

    private enum GzipTail { None, Padding, Garbage, Incomplete }

    private static async Task<(Sizes Sizes, GzipTail Tail)> DecompressAsync(LokadGzipMemberReader reader,
        Stream output, GzipFraming? framing, bool allowPlain, CancellationToken cancellationToken)
    {
        if (allowPlain)
        {
            var signature = await reader.PeekAsync(2, cancellationToken).ConfigureAwait(false);
            if (signature.Span is [(byte)'P', (byte)'K', ..])
                signature = await reader.PeekAsync(4, cancellationToken).ConfigureAwait(false);
            if (signature.Span is not [0x1f, 0x8b or 0x9e or 0x9d or 0x1e or 0xa0, ..] and
                not [(byte)'P', (byte)'K', 3, 4, ..])
            {
                var copied = await reader.CopyRemainingAsync(output, cancellationToken).ConfigureAwait(false);
                return (new Sizes(copied, copied, 0, 0), GzipTail.None);
            }
        }
        var buffer = new byte[BufferSize];
        var length = 0L;
        var concatenated = false;
        while (true)
        {
            length += await reader.CopyMemberAsync(output, buffer, cancellationToken).ConfigureAwait(false);
            var next = await reader.PeekAsync(2, cancellationToken).ConfigureAwait(false);
            if (next.Span is [0x1f, 0x8b, ..])
            {
                concatenated = true;
                continue;
            }

            var tail = GzipTail.None;
            if (!next.IsEmpty)
            {
                if (allowPlain)
                    length += await reader.CopyRemainingAsync(output, cancellationToken).ConfigureAwait(false);
                else if (next.Span[0] == 0)
                    tail = await reader.ConsumePaddingAsync(cancellationToken).ConfigureAwait(false)
                        ? GzipTail.Padding : GzipTail.Garbage;
                else
                    tail = next.Length == 1 ? GzipTail.Incomplete : GzipTail.Garbage;
            }
            return (framing?.GetSizes(length, concatenated) ?? default, tail);
        }
    }

    // Keep host reads and writes large, even when the compressor writes small blocks.
    // The compressed buffer holds at most one input batch plus pending DEFLATE data.
    private async Task<Sizes> CompressAsync(Stream input, Stream output, byte[]? header, CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        var count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        var extra = header == null ? 0 : header.Length - 10;
        if (count == 0)
        {
            // .NET 10 emits nothing for an untouched compressor. Supply the complete
            // empty member produced by gzip -nc on empty stdin.
            await WriteBlockAsync(EmptyMember).ConfigureAwait(false);
            return new Sizes(EmptyMember.Length + extra, 0, 18 + extra, 0);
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
        return new Sizes(compressed + extra, uncompressed, 18 + extra, 0);

        async ValueTask DrainAsync()
        {
            if (staging.Length == 0 || header != null && staging.Length < 10)
                return;
            await WriteBlockAsync(staging.GetBuffer().AsMemory(0, (int)staging.Length)).ConfigureAwait(false);
            compressed += staging.Length;
            staging.SetLength(0);
        }

        async ValueTask WriteBlockAsync(ReadOnlyMemory<byte> bytes)
        {
            if (header != null)
            {
                // GZipStream writes a fixed header without optional fields. Retain
                // its compression flags, OS byte and complete DEFLATE/trailer data.
                if (bytes.Span is not [0x1f, 0x8b, 8, 0, ..] || bytes.Length < 10)
                    throw new InvalidDataException("Unexpected gzip header");
                bytes.Span[8..10].CopyTo(header.AsSpan(8));
                await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
                bytes = bytes[10..];
                header = null;
            }
            await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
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
