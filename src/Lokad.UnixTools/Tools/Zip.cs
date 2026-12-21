using System;
using Lokad.UnixTools.Hosting.Exceptions;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Creates or updates ZIP archives.", AllowSingleDashLongOptions = false)]
public partial record ZipArgs
{
    [Argument("Read newline-separated filenames from standard input.", Short = '@')]
    public bool NamesFromStdin { get; init; }

    [Argument("Recurse into directories.", Short = 'r', Long = "recurse", AllowRepeated = true)]
    public bool Recursive { get; init; }

    // Creation already runs quietly; accepting this option preserves error reporting.
    [Argument("Suppress creation progress (the default).", Short = 'q', Long = "quiet", AllowRepeated = true)]
    public bool Quiet { get; init; }

    [Argument("Store files by basename, without directory entries.", Short = 'j', Long = "junk-paths", AllowRepeated = true)]
    public bool JunkPaths { get; init; }

    [Argument("Select compression level.", ShortNames = new[] { '0', '1', '2', '3', '4', '5', '6', '7', '8', '9' },
        AllowRepeated = true)]
    public bool NumericLevel { get; init; }

    [Argument("Compression level from 0 (store) to 9 (best).", Long = "compression-level",
        ConsumeNextValueVerbatim = true)]
    public int? CompressionLevel { get; init; }

    [Argument("Archive file.", Name = "archive")]
    public string? ArchiveFile { get; init; }

    [Argument("Files or archive members.", Name = "path")]
    public string[] Paths { get; init; } = [];
}

/// <summary>A host-backed implementation of ZIP archive creation.</summary>
public sealed partial class Zip : IShellTool
{
    private const int EntryOverheadBytes = 512;
    private const int FlatMemberOverheadBytes = 128;

    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: zip [OPTION]... ARCHIVE [FILE]...
        Creates or updates ZIP archives.

          -r, --recurse                 recurse into directories
          -q, --quiet                   suppress creation progress (the default)
          -j, --junk-paths              store files by basename, without directory entries
          -@                           read newline-separated filenames from standard input
          -0 ... -9, --compression-level=LEVEL
                                         compression level from 0 (store) to 9 (best)
              --help                    display this help and exit

        Use - as ARCHIVE to write the archive to standard output.
        """);

    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly ResolvedPath? _archive;
    private readonly ShellPath _currentDirectory;
    private readonly bool _recursive;
    private readonly bool _junkPaths;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly FileDescriptor _stdIn;
    private readonly bool _namesFromStdin;

    private readonly UnixToolOptions _options;

    private Zip(
        IReadOnlyList<ResolvedPath> paths,
        ResolvedPath? archive,
        bool recursive,
        bool junkPaths,
        bool namesFromStdin,
        CompressionLevel compressionLevel,
        CommandInvocation invocation,
        UnixToolOptions options)
    {
        _options = options;
        _paths = paths;
        _archive = archive;
        _currentDirectory = invocation.CurrentDirectory;
        _recursive = recursive;
        _junkPaths = junkPaths;
        _compressionLevel = compressionLevel;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _stdIn = invocation.StdIn;
        _namesFromStdin = namesFromStdin;
    }

    private readonly CompressionLevel _compressionLevel;

    public static IShellTool? TryParse(CommandInvocation invocation) =>
        TryParse(invocation, UnixToolOptions.Default);

    internal static IShellTool? TryParse(CommandInvocation invocation, UnixToolOptions options)
    {
        if (!IsZipName(invocation.CommandName))
            return null;

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
            return new TextToolHelp(options.DescribeArchiveHelp(HelpMessage), invocation.StdOut, failureExitCode: 1);

        ZipArgs args;
        int? level = null;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<ZipArgs>(textArguments);
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                // -0 selects the store method independently of later deflate levels.
                if (token is ShortArgSet flags)
                {
                    foreach (var flag in flags.Options)
                        if (char.IsAsciiDigit(flag) && level != 0)
                            level = flag - '0';
                }
                else if (token is LongArgWithValue { Name: "compression-level" } option)
                {
                    if (!int.TryParse(option.Value, System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out var value) || value is < 0 or > 9)
                        return Invalid(invocation, "zip: compression level must be between 0 and 9\n");
                    if (level != 0)
                        level = value;
                }
                arguments.Add(token);
            }
            args = Parser.ParseTokenized<ZipArgs>(new TokenizedArguments(arguments));
        }
        catch (ParseException ex)
        {
            return Invalid(invocation, $"zip: {ex.Message}\n");
        }

        if (args.ArchiveFile is null)
            return Invalid(invocation, "zip: missing archive operand\n");

        var paths = args.Paths.Select(path => PathResolution.ResolveArgument(path, invocation.CurrentDirectory)).ToArray();
        if (paths.Length == 0 && !args.NamesFromStdin)
            return Invalid(invocation, "zip: Nothing to do\n");

        ResolvedPath? archive = args.ArchiveFile == "-"
            ? null
            : PathResolution.ResolveArgument(args.ArchiveFile, invocation.CurrentDirectory);
        var compressionLevel = level switch
        {
            0 => CompressionLevel.NoCompression,
            >= 1 and <= 5 => CompressionLevel.Fastest,
            9 => CompressionLevel.SmallestSize,
            _ => CompressionLevel.Optimal
        };

        return new Zip(paths, archive, args.Recursive, args.JunkPaths, args.NamesFromStdin, compressionLevel, invocation, options);
    }

    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        return CreateAsync(host, cancellationToken);
    }

    private async Task<int> CreateAsync(IShellHost host, CancellationToken ct)
    {
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        IReadOnlyList<ResolvedPath> paths;
        try
        {
            IReadOnlyList<ResolvedPath> inputs = _paths;
            if (_namesFromStdin)
            {
                if (!memory.TryResize((long)ArchiveFileLists.FileListPathOverheadBytes * _paths.Count))
                    return await ReportAsync("zip: shared memory budget exhausted\n", ct).ConfigureAwait(false);
                var listedPaths = new List<ResolvedPath>(_paths);
                if (!await ArchiveFileLists.TryVisitAsync(host, TextInputOperand.StandardInput, (byte)'\n',
                        (_, path) => listedPaths.Add(path), _currentDirectory, _stdIn, _stdOut, _stdErr, "zip", memory, ct)
                    .ConfigureAwait(false))
                    return 1;
                inputs = listedPaths;
            }
            if (inputs.Count == 0)
                return await ReportAsync("zip: Nothing to do\n", ct).ConfigureAwait(false);

            // Ignored nonrecursive directories must not hide explicitly selected files.
            paths = await PathResolution.PruneCreatePathsAsync(host, inputs,
                pruneDescendants: _recursive || !_junkPaths, ct).ConfigureAwait(false);
            if (_archive is { } outputArchive)
            {
                if (await PathResolution.CheckMutationParentAsync(host, outputArchive.Lookup, outputArchive.Absolute, ct)
                        .ConfigureAwait(false) is { } error)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("zip", outputArchive.Display, error), ct).ConfigureAwait(false);
                    return 1;
                }
                foreach (var path in paths)
                {
                    if (path.Absolute.IsRoot || !path.Absolute.IsEqualToOrParentOf(outputArchive.Absolute))
                        continue;
                    if (_junkPaths && !_recursive
                        && (await host.GetPathInfoAsync(path.Lookup, FilePathInfoRequest.KindOnly, ct).ConfigureAwait(false)).Kind
                            == FilePathKind.Directory)
                        continue;
                    return await ReportAsync("zip: archive file is inside an input path\n", ct).ConfigureAwait(false);
                }
            }
        }
        catch (IOException ex)
        {
            return await ReportAsync($"zip: {ex.Message}\n", ct).ConfigureAwait(false);
        }
        var hadError = false;
        var completed = false;
        OperationError? inputReadError = null;
        ReadOnlyMemory<byte> failedInputDisplay = default;
        OperationError? closeError = null;
        var descriptor = _stdOut;
        if (_archive is { } archivePath)
        {
            // New files must be claimed exclusively. Open an existing archive for
            // reading only, then build its replacement in a separate sibling.
            var device = archivePath.Absolute.Equals(FileDescriptor.DevNullPath);
            var opened = await host.OpenWritableFileAsync(archivePath.Lookup, WritableFileOpenMode.WriteTruncate,
                device ? FileCreationMode.OpenExisting : FileCreationMode.CreateNew,
                FileWriteRetention.AllowInMemory, ct).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } output)
            {
                if (!device && opened.Error is { Kind: OperationErrorKind.AlreadyExists })
                    return await UpdateAsync(host, archivePath, diagnostics, memory, WalkInputsAsync, WriteEntryAsync, ct)
                        .ConfigureAwait(false);
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("zip", archivePath.Display, opened.Error), ct).ConfigureAwait(false);
                return 1;
            }
            descriptor = output;
        }

        var exitCode = await ProcessArchiveAsync().ConfigureAwait(false);
        if (closeError is { } closeFailure)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("zip", _archive?.Display ?? ReadOnlyMemory<byte>.Empty, closeFailure), ct).ConfigureAwait(false);
            return 1;
        }
        return exitCode;

        async Task<int> ProcessArchiveAsync()
        {
            try
            {
                await using var output = diagnostics.CreateOutputStream(descriptor, ct);
                var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
                var walked = false;
                try
                {
                    hadError = !await WalkInputsAsync(member => WriteEntryAsync(archive, member)).ConfigureAwait(false);
                    walked = true;
                }
                finally
                {
                    ResourceCleanup.Dispose(archive, operationFailed: !walked || hadError);
                }

                completed = !hadError;
                return hadError ? 1 : 0;
            }
            catch (ClosedPipeException)
            {
                completed = false;
                ct.ThrowIfCancellationRequested();
                if (_archive is not { } closedArchive)
                {
                    if (inputReadError is { } error)
                        await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("zip", failedInputDisplay, error), ct).ConfigureAwait(false);
                    return hadError || inputReadError != null ? 1 : 0;
                }
                if (!hadError)
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("zip", closedArchive.Display,
                        new OperationError("Output closed before the file was written\n")), ct).ConfigureAwait(false);
                return 1;
            }
            catch (ShellDescriptorWriteException) when (hadError)
            {
                completed = false;
                ct.ThrowIfCancellationRequested();
                return 1;
            }
            catch (ShellDescriptorWriteException exception)
            {
                completed = false;
                if (_archive is null)
                    diagnostics.Observe(_stdOut, DescriptorWriteResult.Failure(exception.Error));
                await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("zip",
                    _archive?.Display ?? ReadOnlyMemory<byte>.Empty, exception.Error), ct).ConfigureAwait(false);
                return 1;
            }
            catch (InvalidDataException ex)
            {
                completed = false;
                return await ReportAsync($"zip: {ex.Message}\n", ct).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                completed = false;
                return await ReportAsync($"zip: {ex.Message}\n", ct).ConfigureAwait(false);
            }

            catch
            {
                completed = false;
                throw;
            }
            finally
            {
                if (_archive is not null)
                    // Descriptor cleanup must also run after command cancellation.
                    closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !completed).ConfigureAwait(false);
            }
        }

        async Task<bool> WalkInputsAsync(Func<SourceMember, Task<bool>> accept)
        {
            // ZipArchive retains each entry and both name representations until disposal.
            var members = new ArchiveMemberSelector(paths, _currentDirectory, _recursive, _archive?.Absolute,
                _junkPaths ? ArchiveMemberNaming.FileNamesOnly : ArchiveMemberNaming.PreservePaths);

            return await FileTreeWalker.WalkAsync(host, paths, VisitAsync, StopAsync, FileSizeRequest.KnownOnly, ct)
                .ConfigureAwait(false);

            async Task<bool> StopAsync(ResolvedPath path, OperationError error)
            {
                await ReportAsync($"zip: {path.Absolute.Path}: {error.Message}", ct).ConfigureAwait(false);
                return false;
            }

            async Task<FileTreeVisit> VisitAsync(ResolvedPath root, FileTreeEntry entry)
            {
                if (!await AddEntryAsync(root, entry).ConfigureAwait(false))
                    return FileTreeVisit.Stop;
                return _recursive ? FileTreeVisit.Continue : FileTreeVisit.SkipChildren;
            }

            async Task<bool> AddEntryAsync(ResolvedPath root, FileTreeEntry entry)
            {
                var name = _junkPaths && !entry.IsDirectory
                    ? entry.Path.FileName.AsMemory()
                    : ArchiveMemberPath.GetArchiveName(root, entry.Path, _currentDirectory);
                // Omitted directory members must still bound recursive traversal.
                if (_junkPaths && _recursive && entry.IsDirectory
                    && !PathResolution.FitsPathLimits(ReadOnlySpan<char>.Empty, name.Span))
                    return await RejectAsync($"input {PathResolution.PathLimitMessage}").ConfigureAwait(false);
                var beforeSelection = memory.Bytes;
                // Flattening retains a collision index in addition to ZipArchive's own entries.
                if (_junkPaths && !entry.IsDirectory
                    && !memory.TryResize(beforeSelection + FlatMemberOverheadBytes + sizeof(char) * name.Length))
                    return await RejectAsync("shared memory budget exhausted").ConfigureAwait(false);
                var selection = await members.SelectAsync(host, root, entry, name, ct).ConfigureAwait(false);
                if (selection != ArchiveMemberSelection.Include)
                    memory.Resize(beforeSelection);
                if (selection == ArchiveMemberSelection.Skip)
                    return true;
                if (selection == ArchiveMemberSelection.Conflict)
                    return await RejectAsync($"conflicting archive member: {name}").ConfigureAwait(false);

                if (!entry.IsDirectory && _options.RejectsArchiveMember(entry.Path.Path))
                    return await RejectAsync($"{_options.ArchiveRejectionMessage}: {entry.Path.Path}").ConfigureAwait(false);

                if (!PathResolution.FitsPathLimits(ReadOnlySpan<char>.Empty, name.Span))
                    return await RejectAsync($"member {PathResolution.PathLimitMessage}").ConfigureAwait(false);

                var suffixLength = entry.IsDirectory ? 1 : 0;
                // The shared path limit also keeps UTF-8 names below ZIP's 65,535-byte limit.
                var encodedNameBytes = Encoding.UTF8.GetByteCount(name.Span) + suffixLength;
                var nameBytes = sizeof(char) * (name.Length + suffixLength) + encodedNameBytes;
                if (!memory.TryResize(memory.Bytes + EntryOverheadBytes + nameBytes))
                    return await RejectAsync("shared memory budget exhausted").ConfigureAwait(false);

                var memberName = entry.IsDirectory ? string.Concat(name.Span, "/") : name.ToString();
                return await accept(new SourceMember(memberName, root, entry)).ConfigureAwait(false);

                async Task<bool> RejectAsync(string message)
                {
                    await ReportAsync($"zip: {message}\n", ct).ConfigureAwait(false);
                    return false;
                }
            }
        }

        async Task<bool> WriteEntryAsync(ZipArchive archive, SourceMember member)
        {
            var (name, root, entry) = member;
            var zipEntry = archive.CreateEntry(name, _compressionLevel);
            zipEntry.LastWriteTime = entry.Metadata.ModifiedAt < ZipArchiveOperations.ZipEpoch
                ? ZipArchiveOperations.ZipEpoch
                : entry.Metadata.ModifiedAt > ZipArchiveOperations.ZipMaximumTimestamp
                    ? ZipArchiveOperations.ZipMaximumTimestamp
                    : entry.Metadata.ModifiedAt;
            if (entry.IsDirectory)
                return true;

            var opened = await host.OpenFileAsync(entry.Lookup, entry.Captured, ct).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } descriptor)
            {
                hadError = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("zip",
                    entry.Path == root.Absolute ? root.Display : Utf8Text.Encode(entry.Path.Path), opened.Error), ct).ConfigureAwait(false);
                return false;
            }

            var inputFailed = true;
            await using var input = new HostDescriptorReadStream(host, descriptor, ct);
            try
            {
                var target = zipEntry.Open();
                var readCompleted = false;
                try
                {
                    await input.CopyToAsync(target, ct).ConfigureAwait(false);
                    readCompleted = true;
                }
                finally
                {
                    ResourceCleanup.Dispose(target, operationFailed: !readCompleted);
                }
                inputFailed = false;
            }
            catch (ClosedPipeException) when (_archive is null && !hadError
                && !input.ReadFailure.IsError && !ct.IsCancellationRequested)
            {
                // Quiet stdout closure succeeds, so input cleanup failures remain visible.
                inputFailed = false;
                throw;
            }
            catch (ShellDescriptorReadException exception)
            {
                hadError = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("zip",
                    entry.Path == root.Absolute ? root.Display : Utf8Text.Encode(entry.Path.Path), exception.Error), ct).ConfigureAwait(false);
                return false;
            }
            finally
            {
                // Output can stop before the next read exposes a pending failure.
                if (input.ReadFailure.Error is { } error)
                {
                    inputReadError = error;
                    failedInputDisplay = entry.Path == root.Absolute ? root.Display : Utf8Text.Encode(entry.Path.Path);
                }
                // A canceled copy still owns its input descriptor.
                var close = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, descriptor).ConfigureAwait(false);
                if (!inputFailed)
                {
                    // Check cancellation after cleanup, before propagating its failure.
                    ct.ThrowIfCancellationRequested();
                    close.Exception?.Throw();
                    if (close.Error is { } closeError)
                    {
                        hadError = true;
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("zip",
                            entry.Path == root.Absolute ? root.Display : Utf8Text.Encode(entry.Path.Path), closeError), ct).ConfigureAwait(false);
                    }
                }
            }
            return !hadError;
        }

        async Task<int> ReportAsync(string message, CancellationToken token)
        {
            await diagnostics.WriteAsync(message, token).ConfigureAwait(false);
            return 1;
        }
    }

    private static IShellTool Invalid(CommandInvocation invocation, string message) => new Error(Utf8Text.Encode(message), invocation, 2);
    private static bool IsZipName(string name) => name is "zip" || name.EndsWith("/zip", StringComparison.Ordinal);
}
