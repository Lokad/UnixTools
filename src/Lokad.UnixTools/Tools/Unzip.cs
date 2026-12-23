using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Extracts or lists ZIP archives.",
    ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record UnzipArgs
{
    [Argument("List an archive.", Short = 'l', Long = "list", AllowRepeated = true)]
    public bool List { get; init; }

    [Argument("List compression methods, sizes and checksums.", Short = 'v', AllowRepeated = true)]
    public bool Verbose { get; init; }

    [Argument("Write member names and contents to standard output.", Short = 'c', AllowRepeated = true)]
    public bool ConsoleOutput { get; init; }

    [Argument("Test archive integrity.", Short = 't', Long = "test", AllowRepeated = true)]
    public bool Test { get; init; }

    [Argument("Write extracted data to standard output.", Short = 'p', Long = "pipe", AllowRepeated = true)]
    public bool Pipe { get; init; }

    [Argument("Suppress extraction progress (the default).", Short = 'q', AllowRepeated = true)]
    public bool Quiet { get; init; }

    [Argument("Replace older files and extract missing files.", Short = 'u', AllowRepeated = true)]
    public bool Update { get; init; }

    [Argument("Replace older files only.", Short = 'f', AllowRepeated = true)]
    public bool Freshen { get; init; }

    [Argument("Save existing files before replacement.", Short = 'B', AllowRepeated = true)]
    public bool Backup { get; init; }

    [Argument("Overwrite existing files without prompting.", Short = 'o', AllowRepeated = true)]
    public bool Overwrite { get; init; }

    [Argument("Skip existing files.", Short = 'n', AllowRepeated = true)]
    public bool NeverOverwrite { get; init; }

    [Argument("Extract by basename, omitting directory entries.", Short = 'j', AllowRepeated = true)]
    public bool JunkPaths { get; init; }

    [Argument("Lowercase legacy names, repeat for all names.", Short = 'L', AllowRepeated = true)]
    public bool Lowercase { get; init; }

    [Argument("Convert text line endings, repeat for all entries.", Short = 'a', AllowRepeated = true)]
    public bool Text { get; init; }

    [Argument("Return to binary extraction.", Short = 'b', AllowRepeated = true)]
    public bool Binary { get; init; }

    [Argument("Leave timestamps to the host (default).", Short = 'D', AllowRepeated = true)]
    public bool SkipTimes { get; init; }

    [Argument("Match member names without case sensitivity.", Short = 'C', AllowRepeated = true)]
    public bool IgnoreCase { get; init; }

    [Argument("Extract into this directory.", Short = 'd', Long = "directory", ConsumeNextValueVerbatim = true)]
    public string? Directory { get; init; }

    [Argument("Archive file.", Name = "archive")]
    public string? ArchiveFile { get; init; }

    [Argument("Archive members.", Name = "path")]
    public string[] Paths { get; init; } = [];
}

/// <summary>A host-backed implementation of ZIP extraction and inspection.</summary>
public sealed class Unzip : IShellTool
{
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: unzip [OPTION]... ARCHIVE [FILE]... [-x PATTERN...]
               unzip -Z[OPTION]... ARCHIVE [FILE]... [-x FILE]...
        Extracts or lists ZIP archives.

          -l, --list       list lengths, dates and member names
          -ll, -v          include compressed sizes, methods and checksums
          -c               write member names and contents to standard output
          -Z              list archive information (see zipinfo --help)
          -Z1             list member names only, one per line
          -t, --test       test archive integrity
          -p, --pipe       write extracted data to standard output
          -q               suppress progress, repeat to suppress the test summary
          -n               skip existing files, except when -B is active
          -B               save replaced files as name~, name~1, ... (replace name~ with -o)
          --B              cancel earlier -B switches
          -u               extract missing files and update older ones
          -f               update older files only, including when -u is specified
          -o               overwrite existing files without prompting
          --o              undo one earlier -o
          --n              clear all earlier -n switches
          -x               request extraction before the archive name (default)
          -x PATTERN...    exclude matching members after the archive name
          -j               extract by basename, ignoring directory entries
          -L               lowercase names from legacy systems, repeat for all names
          -a               convert text members to LF, repeat for all members
          -b               reset earlier -a conversions
          -D, -DD          leave directory and file timestamps to the host (default)
          -C               ignore case in member patterns
          -d, --directory  extract into DIRECTORY
              --help       display this help and exit

        By default, skip occupied paths with a warning and return status 1.
        Put options before ARCHIVE. Only -x and the first -d are special after it.
        After ARCHIVE, -- names a literal member. Use [-]x to select the member -x.
        FILE patterns match whole member names. Wildcards can match across directories.
        Use - as ARCHIVE to read the archive from standard input.
        """);

    private enum Mode { Extract, List, DetailedList, Test, Pipe, Console }

    private readonly Mode _mode;
    private enum Replacement { WarnOnCollision, Overwrite, Skip, IgnoreOverwriteFlag }

    private enum Selection { All, Update, Freshen }
    private readonly Selection _selection;
    private readonly Replacement _replacement;
    private readonly BackupOptions? _backup;
    private readonly int _quiet;
    private readonly UnzipConversion _lowercase;
    private readonly UnzipConversion _text;
    private readonly bool _junkPaths;
    private readonly bool _ignoreCase;
    private readonly IReadOnlyList<string> _memberFilters;
    private readonly IReadOnlyList<string> _exclusions;
    private readonly ResolvedPath? _archive;
    private readonly ResolvedPath _destination;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private Unzip(
        Mode mode,
        UnzipArgs args,
        int quiet,
        UnzipConversion lowercase,
        UnzipConversion text,
        ZipReadArguments operands,
        ResolvedPath? archive,
        ResolvedPath destination,
        CommandInvocation invocation)
    {
        _mode = mode;
        _selection = args.Freshen ? Selection.Freshen : args.Update ? Selection.Update : Selection.All;
        _replacement = (args.NeverOverwrite, args.Overwrite) switch
        {
            (true, true) => Replacement.IgnoreOverwriteFlag,
            (true, false) => Replacement.Skip,
            (false, true) => Replacement.Overwrite,
            (false, false) => Replacement.WarnOnCollision
        };
        _backup = args.Backup
            ? new BackupOptions(_replacement == Replacement.Overwrite ? BackupMode.Simple : BackupMode.FirstFree, "~") : null;
        _quiet = quiet;
        _lowercase = lowercase;
        _text = text;
        _junkPaths = args.JunkPaths;
        _ignoreCase = args.IgnoreCase;
        _memberFilters = operands.Members;
        _exclusions = operands.Exclusions ?? [];
        _archive = archive;
        _destination = destination;
        _stdIn = invocation.StdIn;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsUnzipName(invocation.CommandName))
            return null;

        if (invocation.Arguments.Count > 0 && invocation.Arguments[0].Bytes.Span.StartsWith("-Z"u8))
            return Zipinfo.TryParse(invocation);

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 1);

        UnzipArgs args;
        var quiet = 0;
        var lists = 0;
        var lowercase = 0;
        var text = 0;
        ZipReadArguments operands;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            operands = ZipReadArguments.Split(textArguments, unzip: true);
            if (operands.InvalidReversal)
                return new Error("unzip: invalid option reversal\n"u8.ToArray(), invocation, 10);
            if (operands.MissingDirectory)
                return new Error("unzip: -d requires a directory\n"u8.ToArray(), invocation, 10);
            if (!TextToolIO.TryPreserveAttachedEquals(invocation, operands.Command, [('d', "directory")],
                    out var command, out decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<UnzipArgs>(command);
            var arguments = new List<ITokenizedArguments>(operands.Command.Count);
            var hasDestination = false;
            while (tokens.Shift() is { } token)
            {
                if (token is ShortArgSet flags)
                {
                    foreach (var flag in flags.Options)
                    {
                        switch (flag)
                        {
                            case 'q': quiet++; break;
                            case 'l': lists++; break;
                            case 'L': lowercase++; break;
                            case 'a': text++; break;
                            case 'b': text = 0; break;
                        }
                    }
                }
                else if (token is LongArg { Name: "list" })
                    lists++;
                if (token is ShortArgWithValue { Name: 'd' } or LongArgWithValue { Name: "directory" })
                {
                    if (hasDestination)
                        return new Error("unzip: -d option used more than once\n"u8.ToArray(), invocation, 10);
                    hasDestination = true;
                }
                arguments.Add(token);
            }
            args = Parser.ParseTokenized<UnzipArgs>(new TokenizedArguments(arguments));
        }
        catch (ParseException ex)
        {
            return Invalid(invocation, $"unzip: {ex.Message}\n");
        }

        if (args.ArchiveFile is null)
            return Invalid(invocation, "unzip: missing archive operand\n");

        if (args.Directory is { } directory
            && !PathResolution.FitsPathLimits(
                directory.StartsWith('/') ? ReadOnlySpan<char>.Empty : invocation.CurrentDirectory.Path.AsSpan(),
                directory))
        {
            return Invalid(invocation, $"unzip: destination {PathResolution.PathLimitMessage}\n");
        }

        if (!ZipArchiveOperations.TryResolveInput(args.ArchiveFile, invocation.CurrentDirectory, out var archive))
            return new Error("unzip: invalid archive path\n"u8.ToArray(), invocation, 9);
        var destination = ResolvedPath.FromDirectory(invocation.CurrentDirectory);
        if (args.Directory != null && !PathResolution.TryResolveArgument(args.Directory, invocation.CurrentDirectory, out destination))
            return new Error("unzip: invalid extraction directory\n"u8.ToArray(), invocation, 10);
        if (args.Test && (args.Pipe || args.ConsoleOutput) || args.Freshen && args.NeverOverwrite ||
            (args.Freshen || args.Update) && (args.Pipe || args.ConsoleOutput || args.Test))
            return new Error("unzip: conflicting operation options\n"u8.ToArray(), invocation, 10);
        var mode = args.Test ? Mode.Test
            : args.Pipe ? Mode.Pipe
            : args.ConsoleOutput ? Mode.Console
            : args.Verbose || lists > 1 ? Mode.DetailedList
            : args.List ? Mode.List : Mode.Extract;
        return new Unzip(mode, args, quiet, Conversion(lowercase), Conversion(text), operands, archive, destination, invocation);

        static UnzipConversion Conversion(int count) => count switch
        {
            0 => UnzipConversion.None,
            1 => UnzipConversion.Automatic,
            _ => UnzipConversion.All
        };
    }

    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        return ZipArchiveOperations.ReadArchiveAsync(
            host,
            _archive,
            _stdIn,
            _stdOut,
            _stdErr,
            "unzip",
            captured: null,
            (host, archive, input, diagnostics, name, ct) => _mode is Mode.List or Mode.DetailedList
                ? new ZipArchiveListing(new ZipinfoListingOptions(
                        _mode == Mode.List ? ZipinfoFormat.Short : ZipinfoFormat.Long,
                        ShowHeader: _quiet == 0, ShowTotals: _quiet < 2, DecimalTime: false, Comment: _quiet == 0, IgnoreCase: _ignoreCase,
                        _memberFilters, _exclusions),
                    _stdOut, ZipArchiveListingKind.Unzip, "unzip", _lowercase)
                    .ListAsync(host, archive, input, diagnostics, name, ct)
                : ProcessMembersAsync(host, archive, input, diagnostics, name, ct),
            cancellationToken);
    }

    private async Task<int> ProcessMembersAsync(
        IShellHost host, ZipArchive archive, ZipArchiveInput input, ShellDiagnosticWriter diagnostics,
        ResolvedPath? archivePath, CancellationToken ct)
    {
        var archiveName = archivePath?.Display ?? "-"u8.ToArray();
        var extract = _mode == Mode.Extract;
        if (_replacement == Replacement.IgnoreOverwriteFlag)
            await diagnostics.WriteAsync("unzip: both -n and -o specified, ignoring -o\n", ct).ConfigureAwait(false);
        var skip = _backup == null && _replacement != Replacement.Overwrite;
        if (extract && !PathResolution.FitsPathLimits(_destination.Lookup.Path, ReadOnlySpan<char>.Empty))
            return await ZipArchiveOperations.ErrorAsync(diagnostics, $"unzip: destination {PathResolution.PathLimitMessage}\n", ct).ConfigureAwait(false);

        // Conservative allowances for string headers, hash slots/buckets and resize overlap.
        const int DirectoryCacheEntryOverheadBytes = 128;
        const int DirectoryCacheFixedOverheadBytes = 256;
        var ensuredDirectories = new HashSet<string>(StringComparer.Ordinal);
        using var memory = new MemoryCapacity(host.MemoryBudget, extract ? DirectoryCacheFixedOverheadBytes : 0);
        if (extract && await PrepareDestinationAsync().ConfigureAwait(false) is { } destinationFailure)
        {
            await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "unzip", _destination.Display, destinationFailure, ct)
                .ConfigureAwait(false);
            return 1;
        }

        var testSummary = _mode == Mode.Test && _quiet < 2;
        var progress = _quiet == 0 && _mode is Mode.Console or Mode.Test;
        await using var output = _mode is Mode.Pipe or Mode.Console || testSummary
            ? diagnostics.CreateOutputStream(_stdOut, ct) : Stream.Null;
        if (progress)
            await ReportAsync($"Archive:  {Utf8Text.Decode(archiveName)}\n").ConfigureAwait(false);

        ValueTask ReportAsync(string message) => output.WriteAsync(Utf8Text.Encode(message), ct);

        var buffer = new byte[64 * 1024];
        var selection = new ZipMemberSelection(_memberFilters, _exclusions, _ignoreCase, ct);
        var root = extract ? _destination.Absolute : ShellPath.Root;
        var prefix = extract ? _destination.Lookup.Path : "/";
        var status = 0;
        var skippedExisting = false;
        var selected = 0;
        for (var index = 0; index < archive.Entries.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = archive.Entries[index];
            var metadata = input.Entries[index];
            var name = MemberName(entry.FullName, metadata, _lowercase, out _);
            if (!selection.Select(name, ct))
                continue;
            selected++;
            if (!PathResolution.FitsPathLimits(prefix, entry.FullName))
                throw new InvalidDataException($"member {PathResolution.PathLimitMessage}");
            var destination = ArchiveMemberPath.TryResolveMember(entry.FullName, root);
            if (destination is null)
                return await ZipArchiveOperations.ErrorAsync(diagnostics, $"unzip: unsafe member name {entry.FullName}\n", ct).ConfigureAwait(false);

            if (name != entry.FullName)
            {
                if (!PathResolution.FitsPathLimits(prefix, name) ||
                    ArchiveMemberPath.TryResolveMember(name, root) is not { } mapped)
                    return await ZipArchiveOperations.ErrorAsync(diagnostics, $"unzip: unsafe member name {name}\n", ct).ConfigureAwait(false);
                destination = mapped;
            }

            var directory = name.EndsWith('/');
            if (extract && _junkPaths)
            {
                // Check the original path before discarding components. Filtering
                // also uses the stored name, including any directory prefix.
                if (directory)
                    continue;
                if (destination.Equals(root) || root.TryChild(destination.FileName) is not { } flat)
                    return await ZipArchiveOperations.ErrorAsync(diagnostics, $"unzip: invalid member name {entry.FullName}\n", ct)
                        .ConfigureAwait(false);
                destination = flat;
            }
            var creation = skip ? FileCreationMode.CreateNew : FileCreationMode.OpenOrCreate;
            FileMetadata? existing = null;
            if (extract && (_selection != Selection.All || _backup != null))
            {
                if (directory && _selection == Selection.Freshen)
                    continue;
                if (!directory)
                {
                    var path = ArchiveMemberPath.Lookup(_destination, destination, FileLinkFollowing.NoFollow);
                    var current = (await host.ResolvePathsAsync([path], FilePathInfoRequest.Metadata,
                        FileSnapshotRequest.None, ct).ConfigureAwait(false))[0];
                    if (current.Error is { Kind: not OperationErrorKind.NotFound } issue)
                        return await ReportMemberErrorAsync(entry, issue).ConfigureAwait(false);
                    if (current.Error != null || current.Info.Kind == FilePathKind.Missing)
                    {
                        if (_selection == Selection.Freshen)
                            continue;
                        // Do not truncate a late arrival that was never compared.
                        creation = FileCreationMode.CreateNew;
                    }
                    else
                    {
                        if (skip && _replacement is Replacement.Skip or Replacement.IgnoreOverwriteFlag)
                            continue;
                        if (current.Info.Kind != FilePathKind.File || !current.Info.HasMetadata)
                            return await ReportMemberErrorAsync(entry, new OperationError("Not a regular file\n"))
                                .ConfigureAwait(false);
                        existing = current.Info.Metadata;
                        creation = FileCreationMode.OpenExisting;
                    }
                }
            }

            if (extract && _selection != Selection.Freshen)
            {
                if ((directory ? destination : destination.Parent) is not { } parent)
                    return await ZipArchiveOperations.ErrorAsync(diagnostics, $"unzip: invalid member name {entry.FullName}\n", ct).ConfigureAwait(false);
                if (await EnsureDirectoryCachedAsync(parent).ConfigureAwait(false) is { } error)
                    return await ReportMemberErrorAsync(entry, error).ConfigureAwait(false);
            }
            if (directory && _mode is not (Mode.Test or Mode.Console))
                continue;

            try
            {
                var convert = _mode != Mode.Test && (_text == UnzipConversion.All ||
                    _text == UnzipConversion.Automatic && (metadata.InternalAttributes & 1) != 0);
                var payload = await input.OpenPayloadAsync(index, entry, buffer, existing.HasValue && _selection != Selection.All, ct).ConfigureAwait(false);
                using var source = payload.Content;
                if (_selection != Selection.All && existing is { ModifiedAt: var time })
                {
                    var newer = payload.ModifiedSeconds is { } seconds
                        ? seconds > time.ToUnixTimeSeconds()
                        : new DateTimeOffset(entry.LastWriteTime.DateTime, TimeSpan.Zero).ToUnixTimeSeconds()
                            > ZipArchiveOperations.DosSeconds(time);
                    if (!newer)
                        continue;
                    if (skip)
                    {
                        await WarnAsync(destination).ConfigureAwait(false);
                        continue;
                    }
                }
                if (!extract)
                {
                    if (_mode == Mode.Console && progress)
                    {
                        var action = input.Entries[index].CompressionMethod == 0 ? " extracting" : "  inflating";
                        var type = _text == UnzipConversion.Automatic ? convert ? "[text]  " : "[binary]" : "";
                        await ReportAsync($"{action}: {name,-24}{type}\n").ConfigureAwait(false);
                    }
                    await CopyAsync(_mode == Mode.Test ? Stream.Null : output).ConfigureAwait(false);
                    if (progress)
                        await ReportAsync(_mode == Mode.Test ? $"    testing: {name,-25}OK\n" : "\n")
                            .ConfigureAwait(false);
                    continue;
                }

                if (_backup != null)
                {
                    var path = new ResolvedPath(Utf8Text.Encode(name), destination,
                        ArchiveMemberPath.Lookup(_destination, destination, FileLinkFollowing.NoFollow));
                    var problem = await ArchiveReplacement.WriteAsync(host, diagnostics, "unzip", archivePath,
                        path, existing, _backup, CopyAsync, ct).ConfigureAwait(false);
                    if (problem is { } error)
                        return await ReportMemberErrorAsync(entry, error).ConfigureAwait(false);
                    continue;
                }

                var lookup = ArchiveMemberPath.Lookup(_destination, destination, skip || _selection != Selection.All
                    ? FileLinkFollowing.NoFollow : FileLinkFollowing.Follow);
                var writeError = await host.WriteFileContentAsync(lookup, CopyAsync, creation, ct).ConfigureAwait(false);
                if (skip && writeError is { AlreadyExists: true })
                {
                    if (_replacement == Replacement.WarnOnCollision)
                        await WarnAsync(destination).ConfigureAwait(false);
                    continue;
                }
                if (writeError is { Error: var failure })
                    return await ReportMemberErrorAsync(entry, failure).ConfigureAwait(false);

                Task CopyAsync(Stream target) => ZipArchiveOperations.CopyVerifiedAsync(entry, source, target, buffer, convert, ct);
            }
            catch (InvalidDataException ex)
            {
                // A failed CRC leaves direct writes in place. Staged replacements are discarded. Other selected entries
                // can still be read independently using their directory offsets.
                await diagnostics.WriteAsync($"unzip: {ex.Message}\n", ct).ConfigureAwait(false);
                status = 2;
            }
            catch (ShellDescriptorWriteException exception) when (extract)
            {
                return await ReportMemberErrorAsync(entry, exception.Error).ConfigureAwait(false);
            }
            catch (Hosting.Exceptions.ClosedPipeException) when (extract)
            {
                ct.ThrowIfCancellationRequested();
                return await ReportMemberErrorAsync(entry, new OperationError("Output closed before the file was written\n"))
                    .ConfigureAwait(false);
            }
        }
        var missing = await selection.ReportMissingAsync("unzip", diagnostics, ct).ConfigureAwait(false);
        foreach (var pattern in selection.UnmatchedExclusions())
        {
            var warning = $"caution: excluded filename not matched:  {pattern}\n";
            if (testSummary)
                await ReportAsync(warning).ConfigureAwait(false);
            else
                await diagnostics.WriteAsync(warning, ct).ConfigureAwait(false);
        }
        var filtered = _memberFilters.Count != 0 || _exclusions.Count != 0;
        if (testSummary && status == 0)
        {
            var archiveDisplay = Utf8Text.Decode(archiveName);
            var message = !filtered ? $"No errors detected in compressed data of {archiveDisplay}.\n"
                : selected == 0 ? $"Caution:  zero files tested in {archiveDisplay}.\n"
                : FormattableString.Invariant($"No errors detected in {archiveDisplay} for the {selected} file{(selected == 1 ? "" : "s")} tested.\n");
            await ReportAsync(message).ConfigureAwait(false);
        }
        if (status != 0)
            return status;
        if (missing || filtered && selected == 0)
            return 11;
        return skippedExisting ? 1 : 0;

        async Task WarnAsync(ShellPath path)
        {
            await diagnostics.WriteAsync(
                $"unzip: {path.Path} already exists, skipping (use -o to overwrite)\n", ct).ConfigureAwait(false);
            skippedExisting = true;
        }

        async Task<int> ReportMemberErrorAsync(ZipArchiveEntry entry, OperationError failure)
        {
            await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "unzip", Utf8Text.Encode(entry.FullName), failure, ct)
                .ConfigureAwait(false);
            return 1;
        }

        async Task<OperationError?> PrepareDestinationAsync()
        {
            if (_selection != Selection.Freshen)
            {
                // Only the final directory may be created by -d. The host checks
                // all preceding components before making any change.
                var result = await host.CreateDirectoryAsync(_destination.Lookup, ct).ConfigureAwait(false);
                return (result as DirectoryCreationResult.Failed)?.Error;
            }

            var current = (await host.ResolvePathsAsync([_destination.Lookup], FilePathInfoRequest.KindOnly,
                FileSnapshotRequest.None, ct).ConfigureAwait(false))[0];
            if (current.Error is { } error)
                return error.Kind == OperationErrorKind.NotFound ? null : error;
            return current.Info.Kind is FilePathKind.Missing or FilePathKind.Directory
                ? null : new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory };
        }

        async Task<OperationError?> EnsureDirectoryCachedAsync(ShellPath path)
        {
            if (path.Equals(root) || ensuredDirectories.Contains(path.Path))
                return null;

            var error = await ArchiveMemberPath.EnsureDirectoriesAsync(host, _destination, path, ct).ConfigureAwait(false);
            if (error is { } failure)
                return failure;

            // Cache only the requested directory; retaining every parent creates quadratic
            // string storage for deep paths.
            var entryBytes = DirectoryCacheEntryOverheadBytes + sizeof(char) * path.Path.Length;
            memory.Grow(entryBytes);
            ensuredDirectories.Add(path.Path);

            return null;
        }
    }

    internal static string MemberName(string original, ZipEntryMetadata metadata, UnzipConversion policy, out bool converted)
    {
        // Info-ZIP consults the "made by" system and lowers ASCII only.
        converted = policy == UnzipConversion.All || policy == UnzipConversion.Automatic &&
            metadata.HostSystem is 0 or 2 or 4 or 9 or 10 or 15 or 17;
        if (!converted || original.AsSpan().IndexOfAnyInRange('A', 'Z') < 0)
            return original;
        return string.Create(original.Length, original, static (target, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                target[i] = source[i] is >= 'A' and <= 'Z' ? (char)(source[i] + 32) : source[i];
        });
    }

    private static IShellTool Invalid(CommandInvocation invocation, string message) => new Error(Utf8Text.Encode(message), invocation, 2);
    private static bool IsUnzipName(string name) => name is "unzip" || name.EndsWith("/unzip", StringComparison.Ordinal);
}

internal enum UnzipConversion { None, Automatic, All }
