using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Archives files.",
    ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record TarArgs
{
    [Argument("Create an archive.", Short = 'c', Long = "create", AllowRepeated = true)] public bool Create { get; init; }
    [Argument("Extract an archive.", Short = 'x', Long = "extract", AllowRepeated = true)] public bool Extract { get; init; }
    [Argument("List an archive.", Short = 't', Long = "list", AllowRepeated = true)] public bool List { get; init; }
    [Argument("Increase detail of entry reports.", Short = 'v', Long = "verbose", AllowRepeated = true)] public bool Verbose { get; init; }
    [Argument("Use gzip compression.", Short = 'z', Long = "gzip", AllowRepeated = true)] public bool Gzip { get; init; }
    [Argument("Send extracted files to standard output.", Short = 'O', Long = "to-stdout", AllowRepeated = true)]
    public bool ToStdout { get; init; }
    [Argument("Remove leading components when extracting.", Long = "strip-components", ConsumeNextValueVerbatim = true)]
    public int[] StripComponents { get; init; } = [];
    [Argument("Report existing files and keep them intact.", Short = 'k', Long = "keep-old-files", AllowRepeated = true)]
    public bool KeepOld { get; init; }
    [Argument("Skip existing files without failing.", Long = "skip-old-files", AllowRepeated = true)]
    public bool SkipOld { get; init; }
    [Argument("Resolve following operands relative to DIR.", Short = 'C', Long = "directory", ConsumeNextValueVerbatim = true)]
    public RawShellPath[] Directories { get; init; } = [];
    [Argument("Exclude matching member paths.", Long = "exclude", ConsumeNextValueVerbatim = true)]
    public string[] Excludes { get; init; } = [];
    [Argument("Do not descend into following directories.", Long = "no-recursion", AllowRepeated = true)]
    public bool NoRecursion { get; init; }
    [Argument("Restore recursive selection.", Long = "recursion", AllowRepeated = true)]
    public bool Recursion { get; init; }
    [Argument("Archive file.", Short = 'f', Long = "file", ConsumeNextValueVerbatim = true)] public string? ArchiveFile { get; init; }
    [Argument("Read NUL-delimited names from subsequent file lists.", Long = "null", AllowRepeated = true)]
    public bool Null { get; init; }
    [Argument("Restore LF-delimited file lists.", Long = "no-null", AllowRepeated = true)]
    public bool NoNull { get; init; }
    [Argument("Read paths or member names from FILE (or - for stdin).", Short = 'T', Long = "files-from", ConsumeNextValueVerbatim = true)]
    public RawShellPath[] FilesFrom { get; init; } = [];
    [Argument("Files or archive members.", Name = "path")] public string[] Paths { get; init; } = [];
}

/// <summary> A host-backed implementation of the common tar create, list, and extract modes. </summary>
public sealed partial class Tar : IShellTool
{
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: tar [OPTION]... [FILE]...
               tar KEY [ARG]... [FILE]...
        Archive files.

          -c, --create       create an archive
          -x, --extract      extract an archive
          -t, --list         list archive contents (repeat for details)
          -v, --verbose      report members, with details when repeated
          -z, --gzip         use gzip compression
          -O, --to-stdout    write extracted file contents to stdout in archive order
          -k, --keep-old-files
                            preserve existing files and report an error
              --skip-old-files
                            preserve existing files without failing
              --strip-components=N
                            remove N leading components from extracted paths
          -C, --directory=DIR
                            resolve following operands relative to DIR
              --exclude=GLOB omit matching names and their descendants
              --no-recursion select following directories without their children
              --recursion    restore recursive directory selection
          -f, --file=FILE    use FILE as the archive
          -T, --files-from=FILE
                            insert literal paths or member names from FILE (or - for stdin)
              --null         subsequent file lists use NUL
              --no-null      subsequent file lists use LF (default)
              --help         display this help and exit

        A traditional KEY such as tf or czf takes its option arguments in order.
        Gzip is detected for named archive inputs. Use -z for compressed stdin.
        Use - as FILE to read from standard input or write to standard output.
        File lists and explicit names are processed in argument order.
        Empty records are ignored. Directory changes accumulate. Archive and
        list files are opened relative to the original working directory.
        """);

    private readonly Mode _mode;
    private readonly Detail _detail;
    private readonly Extraction _extraction;
    private readonly IReadOnlyList<Source> _sources;
    private readonly ResolvedPath? _archive;
    private readonly bool _gzip;
    private readonly ShellPath _currentDirectory;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private readonly UnixToolOptions _options;

    private Tar(
        Mode mode,
        Detail detail,
        Extraction extraction,
        IReadOnlyList<Source> sources,
        ResolvedPath? archive,
        bool gzip,
        CommandInvocation invocation,
        UnixToolOptions options)
    {
        _options = options;
        _mode = mode;
        _detail = detail;
        _extraction = extraction;
        _sources = sources;
        _archive = archive;
        _gzip = gzip;
        _currentDirectory = invocation.CurrentDirectory;
        _stdIn = invocation.StdIn;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
    }

    /// <summary> Parses a tar invocation, returning null for another command. </summary>
    public static IShellTool? TryParse(CommandInvocation invocation) =>
        TryParse(invocation, UnixToolOptions.Default);

    internal static IShellTool? TryParse(CommandInvocation invocation, UnixToolOptions options)
    {
        if (!IsTarName(invocation.CommandName))
            return null;

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
            return new TextToolHelp(options.DescribeArchiveHelp(HelpMessage), invocation.StdOut, failureExitCode: 1);

        TarArgs args;
        var verbosity = 0;
        var sources = new List<Source>();
        var separator = (byte)'\n';
        var stdinList = false;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            if (textArguments.Count > 0 && textArguments[0] is { Length: > 0 } key && key[0] != '-')
            {
                // In the traditional syntax "cfv t" the v is a flag. Each
                // option that needs a value consumes the next separate word.
                if (!invocation.TryChargeArgumentCopies(2L * key.Length, out var copyError))
                    return new Error(copyError, invocation, 2);
                var expanded = new List<string>();
                var index = 1;
                foreach (var option in key)
                {
                    if (option is not ('c' or 't' or 'x' or 'v' or 'z' or 'f' or 'T' or 'O' or 'k' or 'C'))
                        return Invalid(invocation, $"tar: invalid option -- '{option}'\n");
                    expanded.Add("-" + option);
                    if (option is 'f' or 'T' or 'C')
                    {
                        if (index == textArguments.Count)
                            return Invalid(invocation, $"tar: option requires an argument -- '{option}'\n");
                        expanded.Add(textArguments[index++]);
                    }
                }
                while (index < textArguments.Count)
                    expanded.Add(textArguments[index++]);
                textArguments = expanded;
            }
            var tokens = TextToolIO.TokenizeArguments<TarArgs>(textArguments);
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            var hasArchive = false;
            while (tokens.Shift() is { } token)
            {
                if (token is ShortArgWithValue { Name: 'f' } or LongArgWithValue { Name: "file" })
                {
                    if (hasArchive)
                        return Invalid(invocation, "tar: Multiple archive files require '-M' option\n");
                    hasArchive = true;
                }
                if (token is ShortArgSet flags)
                    verbosity += flags.Options.Count(option => option is 'v' or 't');
                else if (token is LongArg { Name: "verbose" or "list" })
                    verbosity++;
                switch (token)
                {
                    case ShortArgWithValue { Name: 'C' } dir:
                        sources.Add(new ChangeDirectory(dir.Value));
                        break;
                    case LongArgWithValue { Name: "directory" } directory:
                        sources.Add(new ChangeDirectory(directory.Value));
                        break;
                    case LongArgWithValue { Name: "exclude" } exclude:
                        if (!invocation.TryChargeArgumentCopies(6L * exclude.Value.Length, out var error))
                            return new Error(error, invocation, 2);
                        sources.Add(new Exclusion(new FileNamePattern(exclude.Value, ignoreCase: false)));
                        break;
                    case LongArg { Name: "recursion" or "no-recursion" } recursion:
                        sources.Add(new Recursion(recursion.Name == "recursion"));
                        break;
                    case ValueArg value:
                        sources.Add(new Literal(value.Value));
                        break;
                    case LongArg { Name: "null" }: separator = 0; break;
                    case LongArg { Name: "no-null" }: separator = (byte)'\n'; break;
                    case ShortArgWithValue { Name: 'T' } or LongArgWithValue { Name: "files-from" }:
                        var raw = token is ShortArgWithValue option ? option.Value : ((LongArgWithValue)token).Value;
                        var list = TextInputOperand.StandardInput;
                        if (raw != "-")
                        {
                            if (!PathResolution.TryResolveReadArgument(raw, invocation.CurrentDirectory, out var file))
                                return Invalid(invocation, "tar: invalid file list path\n");
                            list = new TextInputOperand(file);
                        }
                        else if (stdinList)
                            return Invalid(invocation, "tar: Options '-T' and '-T' both want standard input\n");
                        else
                            stdinList = true;
                        sources.Add(new FileList(list, separator));
                        break;
                }
                arguments.Add(token);
            }
            args = Parser.ParseTokenized<TarArgs>(new TokenizedArguments(arguments));
        }
        catch (ParseException ex)
        {
            return Invalid(invocation, $"tar: {ex.Message}\n");
        }

        var selectedModes = (args.Create ? 1 : 0) + (args.Extract ? 1 : 0) + (args.List ? 1 : 0);
        if (selectedModes > 1)
            return Invalid(invocation, "tar: conflicting operation options\n");

        var mode = args.Create ? Mode.Create : args.Extract ? Mode.Extract : args.List ? Mode.List : Mode.None;
        if (mode == Mode.None)
            return Invalid(invocation, "tar: You must specify one of -c, -t, or -x\n");

        ResolvedPath? archive = args.ArchiveFile is null || args.ArchiveFile == "-"
            ? null
            : mode == Mode.Create ? PathResolution.ResolveArgument(args.ArchiveFile, invocation.CurrentDirectory)
            : PathResolution.ResolveReadArgument(args.ArchiveFile, invocation.CurrentDirectory);
        if (mode != Mode.Create && archive == null && stdinList)
            return Invalid(invocation, "tar: Options '-f' and '-T' both want standard input\n");
        if (mode == Mode.Create && !sources.Any(source => source is Literal or FileList))
            return Invalid(invocation, "tar: Cowardly refusing to create an empty archive\n");

        if (args.StripComponents.Any(count => count < 0))
            return Invalid(invocation, "tar: Invalid number of elements\n");
        if (args.KeepOld && args.SkipOld)
            return Invalid(invocation, "tar: '--skip-old-files' cannot be used with '--keep-old-files'\n");
        var existing = args.KeepOld ? ExistingFile.Keep : args.SkipOld ? ExistingFile.Skip : ExistingFile.Overwrite;
        var extraction = new Extraction(args.ToStdout, args.StripComponents.LastOrDefault(), existing);
        var detail = verbosity switch { 0 => Detail.Silent, 1 => Detail.Name, _ => Detail.Verbose };
        return new Tar(mode, detail, extraction, sources, archive, args.Gzip, invocation, options);
    }

    private async Task<int> CreateAsync(
        IShellHost host, IReadOnlyList<InputGroup> groups, ShellDiagnosticWriter diagnostics, CancellationToken ct)
    {
        if (_archive is { } outputArchive)
        {
            if (await PathResolution.CheckMutationParentAsync(host, outputArchive.Lookup, outputArchive.Absolute, ct)
                    .ConfigureAwait(false) is { } error)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tar", outputArchive.Display, error), ct).ConfigureAwait(false);
                return 1;
            }
            if (groups.Any(group => group.Paths.Any(path => !path.Absolute.IsRoot
                && path.Absolute.IsEqualToOrParentOf(outputArchive.Absolute))))
                return await ReportAsync("tar: archive file is inside an input path\n", ct).ConfigureAwait(false);
        }

        var descriptor = _stdOut;
        if (_archive is { } archive)
        {
            var opened = await host.OpenWritableFileAsync(archive.Lookup, WritableFileOpenMode.WriteTruncate, FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, ct).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } output)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tar", archive.Display, opened.Error), ct).ConfigureAwait(false);
                return 1;
            }
            descriptor = output;
        }

        var completed = false;
        var hadError = false;
        var discoveryFailed = false;
        OperationError? inputReadError = null;
        ReadOnlyMemory<byte> failedInputDisplay = default;
        OperationError? closeError = null;
        var exitCode = await ProcessArchiveAsync().ConfigureAwait(false);
        if (closeError is { } closeFailure)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("tar", _archive?.Display ?? ReadOnlyMemory<byte>.Empty, closeFailure), ct).ConfigureAwait(false);
            return 1;
        }
        return exitCode;

        async Task<int> ProcessArchiveAsync()
        {
            try
            {
                await using var output = diagnostics.CreateOutputStream(descriptor, ct);
                var compressed = _gzip ? new GZipStream(output, CompressionLevel.Optimal, true) : null;
                try
                {
                    Stream target = compressed ?? output;

                    var writer = new TarWriter(target, leaveOpen: true);
                    var wroteEntry = false;
                    var entriesCompleted = false;
                    try
                    {
                        foreach (var group in groups)
                        {
                            var members = new ArchiveMemberSelector(group.Paths, group.Directory.Absolute, group.Recursive,
                                _archive?.Absolute, ArchiveMemberNaming.PreserveOccurrences);
                            if (!await FileTreeWalker.WalkAsync(host, group.Paths, VisitAsync, SkipAsync, FileSizeRequest.Exact, ct)
                                .ConfigureAwait(false))
                            {
                                hadError = true;
                                return 1;
                            }

                            async Task<FileTreeVisit> VisitAsync(ResolvedPath root, FileTreeEntry entry)
                            {
                                var name = ArchiveMemberPath.GetArchiveName(root, entry.Path, group.Directory.Absolute);
                                if (!PathResolution.FitsPathLimits(ReadOnlySpan<char>.Empty, name.Span))
                                {
                                    await ReportAsync($"tar: member {PathResolution.PathLimitMessage}\n", ct).ConfigureAwait(false);
                                    return FileTreeVisit.Stop;
                                }
                                // Explicit roots were filtered before lookup. Excluded child
                                // directories must not be listed, even for nested glob matches.
                                if (group.Excludes.Count != 0 && entry.Lookup != root.Lookup
                                    && group.Excludes.Matches(name.Span, includeAncestors: false, ct))
                                    return FileTreeVisit.SkipChildren;
                                if (!await AddEntryAsync(root, entry, members, name).ConfigureAwait(false))
                                    return FileTreeVisit.Stop;
                                return group.Recursive ? FileTreeVisit.Continue : FileTreeVisit.SkipChildren;
                            }
                        }

                        async Task<bool> SkipAsync(ResolvedPath path, OperationError error)
                        {
                            discoveryFailed = true;
                            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tar", path.Display, error), ct)
                                .ConfigureAwait(false);
                            return true;
                        }

                        // TarWriter emits nothing without entries, including when '.' is empty.
                        // An empty TAR needs two 512-byte zero records.
                        if (!wroteEntry)
                            await target.WriteAsync(new byte[2 * 512], ct).ConfigureAwait(false);
                        entriesCompleted = true;
                    }
                    finally
                    {
                        ResourceCleanup.Dispose(writer, operationFailed: !entriesCompleted);
                    }
                    completed = true;
                    return discoveryFailed ? 2 : 0;

                    async Task<bool> AddEntryAsync(ResolvedPath root, FileTreeEntry entry,
                        ArchiveMemberSelector members, ReadOnlyMemory<char> name)
                    {
                        var selection = await members.SelectAsync(host, root, entry, name, ct).ConfigureAwait(false);
                        if (selection == ArchiveMemberSelection.Skip)
                            return true;
                        if (selection == ArchiveMemberSelection.Conflict)
                        {
                            await ReportAsync($"tar: conflicting archive member: {name}\n", ct).ConfigureAwait(false);
                            return false;
                        }

                        if (!entry.IsDirectory && _options.RejectsArchiveMember(entry.Path.Path))
                        {
                            await ReportAsync($"tar: {_options.ArchiveRejectionMessage}: {entry.Path.Path}\n", ct).ConfigureAwait(false);
                            return false;
                        }

                        TarEntry written;
                        if (entry.IsDirectory)
                        {
                            var directoryEntry = new PaxTarEntry(TarEntryType.Directory, string.Concat(name.Span, "/"))
                            {
                                ModificationTime = entry.Metadata.ModifiedAt
                            };
                            written = directoryEntry;
                            await writer.WriteEntryAsync(directoryEntry, ct).ConfigureAwait(false);
                        }
                        else
                        {
                            var opened = await host.OpenFileAsync(entry.Lookup, entry.Captured, ct).ConfigureAwait(false);
                            if (opened.FileDescriptor is not { } inputDescriptor)
                            {
                                // The writer has not seen this member yet. Later inputs remain writable.
                                discoveryFailed = true;
                                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tar",
                                    entry.Path == root.Absolute ? root.Display : Utf8Text.Encode(entry.Path.Path), opened.Error), ct).ConfigureAwait(false);
                                return true;
                            }

                            var inputFailed = true;
                            using var source = new HostDescriptorReadStream(host, inputDescriptor, ct);
                            try
                            {
                                await using var input = new LengthAwareReadStream(
                                    source,
                                    entry.Metadata.GetRequiredSize());
                                var fileEntry = new PaxTarEntry(TarEntryType.RegularFile, name.ToString())
                                {
                                    DataStream = input,
                                    ModificationTime = entry.Metadata.ModifiedAt
                                };
                                written = fileEntry;
                                await writer.WriteEntryAsync(fileEntry, ct).ConfigureAwait(false);
                                source.ReadFailure.ThrowIfError();
                                inputFailed = false;
                            }
                            catch (ClosedPipeException) when (_archive is null && !hadError
                                && !source.ReadFailure.IsError && !ct.IsCancellationRequested)
                            {
                                // Quiet stdout closure succeeds, so input cleanup failures remain visible.
                                inputFailed = false;
                                throw;
                            }
                            catch (ShellDescriptorReadException exception)
                            {
                                hadError = true;
                                await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("tar",
                                    entry.Path == root.Absolute ? root.Display : Utf8Text.Encode(entry.Path.Path), exception.Error), ct).ConfigureAwait(false);
                                return false;
                            }
                            finally
                            {
                                // Output can stop before the next read exposes a pending failure.
                                if (source.ReadFailure.Error is { } error)
                                {
                                    inputReadError = error;
                                    failedInputDisplay = entry.Path == root.Absolute ? root.Display : Utf8Text.Encode(entry.Path.Path);
                                }
                                var close = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, inputDescriptor).ConfigureAwait(false);
                                if (!inputFailed)
                                {
                                    // Check cancellation after cleanup, before propagating its failure.
                                    ct.ThrowIfCancellationRequested();
                                    close.Exception?.Throw();
                                    if (close.Error is { } closeError)
                                    {
                                        hadError = true;
                                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tar",
                                            entry.Path == root.Absolute ? root.Display : Utf8Text.Encode(entry.Path.Path), closeError), ct).ConfigureAwait(false);
                                    }
                                }
                            }
                        }

                        wroteEntry = true;
                        if (hadError)
                            return false;
                        var report = await ReportEntryAsync(host, diagnostics, written, ct).ConfigureAwait(false);
                        return report.CanAcceptMore;
                    }
                }
                finally
                {
                    if (compressed is not null)
                    {
                        var archiveCompleted = completed;
                        completed = false;
                        await ResourceCleanup.DisposeAsync(compressed, operationFailed: !archiveCompleted).ConfigureAwait(false);
                        completed = archiveCompleted;
                    }
                }
            }
            catch (ClosedPipeException)
            {
                completed = false;
                ct.ThrowIfCancellationRequested();
                if (_archive is not { } closedArchive)
                {
                    if (inputReadError is { } error)
                        await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("tar", failedInputDisplay, error), ct).ConfigureAwait(false);
                    return hadError || inputReadError != null ? 1 : discoveryFailed ? 2 : 0;
                }
                if (!hadError)
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tar", closedArchive.Display,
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
                await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("tar",
                    _archive?.Display ?? ReadOnlyMemory<byte>.Empty, exception.Error), ct).ConfigureAwait(false);
                return 1;
            }
            catch (InvalidOperationException ex)
            {
                completed = false;
                return await ReportAsync(ex.Message, ct).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                completed = false;
                return await ReportAsync($"tar: {ex.Message}\n", ct).ConfigureAwait(false);
            }
            catch
            {
                completed = false;
                throw;
            }
            finally
            {
                if (_archive is not null)
                    closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !completed).ConfigureAwait(false);
            }
        }

        async Task<int> ReportAsync(string message, CancellationToken token)
        {
            await diagnostics.WriteAsync(message, token).ConfigureAwait(false);
            return 1;
        }
    }

    private async Task<int> ReadArchiveAsync(
        IShellHost host, ReadSelection selection, ShellDiagnosticWriter diagnostics, CancellationToken ct)
    {
        var opened = _archive is { } archive
            ? await host.OpenFileAsync(archive.Lookup, ct).ConfigureAwait(false)
            : FileOpenResult.Opened(_stdIn, readSize: null);

        if (opened.FileDescriptor is not { } descriptor)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tar",
                _archive?.Display ?? ReadOnlyMemory<byte>.Empty, opened.Error), ct).ConfigureAwait(false);
            return 1;
        }

        var completed = false;
        await using var input = new HostDescriptorReadStream(host, descriptor, ct);
        OperationError? closeError = null;
        var exitCode = await ProcessArchiveAsync().ConfigureAwait(false);
        if (closeError is { } closeFailure)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("tar", _archive?.Display ?? ReadOnlyMemory<byte>.Empty, closeFailure), ct).ConfigureAwait(false);
            return 1;
        }
        return exitCode;

        async Task<int> ProcessArchiveAsync()
        {
            try
            {
                if (_archive is not null && !_gzip)
                    await input.EnableRandomAccessAsync(host.MemoryBudget, ct).ConfigureAwait(false);
                // Probe at most one TAR record. A short read can split the gzip magic.
                const int recordSize = 512;
                using var prefixMemory = host.MemoryBudget.Reserve(recordSize);
                var prefix = new byte[recordSize];
                var count = await input.ReadAtLeastAsync(prefix, 2, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                if (count == 0)
                {
                    await diagnostics.WriteAsync("tar: This does not look like a tar archive\n", ct).ConfigureAwait(false);
                    return 2;
                }
                var gzip = count >= 2 && prefix[0] == 0x1f && prefix[1] == 0x8b;
                if (gzip && !_gzip && _archive == null)
                {
                    await diagnostics.WriteAsync("tar: Archive is compressed. Use -z option\n", ct).ConfigureAwait(false);
                    return 2;
                }

                var rewind = input.CanSeek && !input.ReadFailure.IsError;
                if (rewind)
                    input.Position = 0;
                using var replay = rewind ? null : ReplayPrefix(input, prefix.AsMemory(0, count));
                var archiveInput = replay ?? input;
                using var decompressed = _gzip || gzip ? new GzipReadStream(archiveInput) : null;
                using var reader = new TarMetadataReader((Stream?)decompressed ?? archiveInput, host.MemoryBudget);
                var result = await ReadMembersAsync(host, reader, selection, diagnostics, decompressed, ct).ConfigureAwait(false);
                input.ReadFailure.ThrowIfError();
                completed = result == 0;
                return result;
            }
            catch (ShellDescriptorReadException exception)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("tar",
                    _archive?.Display ?? ReadOnlyMemory<byte>.Empty, exception.Error), ct).ConfigureAwait(false);
                return 1;
            }
            catch (MemoryBudgetExceededException)
            {
                return await ErrorAsync(diagnostics, "tar: shared memory budget exhausted\n", ct).ConfigureAwait(false);
            }
            catch (InvalidDataException ex)
            {
                await diagnostics.WriteAsync(input.ReadFailure.Error is { } error
                    ? ShellToolErrors.FormatReadError("tar", _archive?.Display ?? ReadOnlyMemory<byte>.Empty, error)
                    : Utf8Text.Encode($"tar: {ex.Message}\n"), ct).ConfigureAwait(false);
                return 1;
            }
            catch (IOException ex) { return await ErrorAsync(diagnostics, $"tar: {ex.Message}\n", ct).ConfigureAwait(false); }
            finally
            {
                if (_archive is not null)
                    // Release the owned archive descriptor even after a canceled read.
                    closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !completed).ConfigureAwait(false);
            }
        }
    }

    // The returned adapter borrows both the prefix and the archive stream.
    private static HostDescriptorReadStream ReplayPrefix(Stream input, ReadOnlyMemory<byte> prefix) =>
        new(async (buffer, token) =>
        {
            if (!prefix.IsEmpty)
            {
                var length = Math.Min(prefix.Length, buffer.Length);
                prefix[..length].CopyTo(buffer);
                prefix = prefix[length..];
                return ByteReadResult.Success(length, reachedEoF: false);
            }
            var count = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            return count == 0 ? ByteReadResult.EndOfFile : ByteReadResult.Success(count, reachedEoF: false);
        }, CancellationToken.None);

    private async Task<int> ReadMembersAsync(
        IShellHost host, TarMetadataReader reader, ReadSelection selection,
        ShellDiagnosticWriter diagnostics, GzipReadStream? decompressed, CancellationToken ct)
    {
        var filters = selection.Requests;
        using var reservation = host.MemoryBudget.Reserve(filters.Count);
        var matched = new bool[filters.Count];
        var failed = false;
        while (await reader.GetNextEntryAsync(ct).ConfigureAwait(false) is { } entry)
        {
            if (!Selected(entry.Name, out var directory))
                continue;
            if (!PathResolution.FitsPathLimits(ReadOnlySpan<char>.Empty, entry.Name))
                return await ErrorAsync(diagnostics, $"tar: member {PathResolution.PathLimitMessage}\n", ct).ConfigureAwait(false);
            if (selection.Excludes.Count > 0 && selection.Excludes.Matches(entry.Name.AsSpan(), includeAncestors: true, ct))
                continue;
            if (_mode == Mode.Extract)
            {
                switch (await ExtractEntryAsync(host, entry, directory, diagnostics, ct).ConfigureAwait(false))
                {
                    case ExtractionResult.Omitted: continue;
                    case ExtractionResult.Kept: failed = true; break;
                    case ExtractionResult.Closed: return failed ? 2 : 0;
                    case ExtractionResult.Failed: return 1;
                }
            }

            var report = await ReportEntryAsync(host, diagnostics, entry, ct).ConfigureAwait(false);
            if (!report.CanAcceptMore)
                return report.IsError ? 1 : failed ? 2 : 0;
        }

        // TarReader stops at the zero record, before the gzip footer. Only drain
        // after normal archive completion, never after early output closure.
        if (decompressed != null)
        {
            const int drainBufferSize = 8192;
            using var memory = host.MemoryBudget.Reserve(drainBufferSize);
            await decompressed.CopyToAsync(Stream.Null, drainBufferSize, ct).ConfigureAwait(false);
        }

        for (var i = 0; i < matched.Length; i++)
        {
            if (matched[i])
                continue;
            failed = true;
            await diagnostics.WriteAsync($"tar: {filters[i].Name}: Not found in archive\n", ct).ConfigureAwait(false);
        }
        if (!failed)
            return 0;
        await diagnostics.WriteAsync("tar: Exiting with failure status due to previous errors\n", ct).ConfigureAwait(false);
        return 2;

        bool Selected(string name, out ResolvedPath directory)
        {
            directory = selection.DefaultDirectory;
            if (matched.Length == 0)
                return true;
            var member = name.AsSpan().TrimEnd('/');
            // GNU tar credits the first matching request, including for overlapping directories.
            for (var i = 0; i < matched.Length; i++)
            {
                if ((i & 255) == 0)
                    ct.ThrowIfCancellationRequested();
                var filter = filters[i].Name.AsSpan().TrimEnd('/');
                if (member.SequenceEqual(filter) || filters[i].Recursive && member.Length > filter.Length && member[filter.Length] == '/'
                    && member.StartsWith(filter, StringComparison.Ordinal))
                {
                    directory = filters[i].Directory;
                    matched[i] = true;
                    return true;
                }
            }
            return false;
        }
    }

    private static async Task<int> ErrorAsync(ShellDiagnosticWriter diagnostics, string message, CancellationToken ct)
    {
        await diagnostics.WriteAsync(message, ct).ConfigureAwait(false);
        return 1;
    }

    private static IShellTool Invalid(CommandInvocation invocation, string message) => new Error(Utf8Text.Encode(message), invocation, 2);
    private static bool IsTarName(string name) => name is "tar" || name.EndsWith("/tar", StringComparison.Ordinal);
    private enum Mode { None, Create, Extract, List }

    // TarWriter requires seekable entry streams when its archive output is not seekable.
    // The host stream is forward-only, but the metadata gives TarWriter the length it needs.
    private sealed class LengthAwareReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _length;
        private long _position;

        public LengthAwareReadStream(Stream inner, long length)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(length);
            _inner = inner;
            _length = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position
        {
            get => _position;
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _length - _position;
            if (count == 0 || remaining == 0)
                return 0;

            var read = _inner.Read(buffer, offset, (int)Math.Min(count, remaining));
            if (read == 0)
                throw new EndOfStreamException("The file changed while it was being archived.");
            _position += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken)
        {
            var remaining = _length - _position;
            if (buffer.IsEmpty || remaining == 0)
                return 0;

            var read = await _inner.ReadAsync(
                    buffer[..(int)Math.Min(buffer.Length, remaining)],
                    cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException("The file changed while it was being archived.");
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            var target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => _length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (target != _position)
                throw new NotSupportedException("The host-backed archive entry cannot seek.");
            return _position;
        }

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
