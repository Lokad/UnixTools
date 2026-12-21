using System;
using System.Linq;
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
    [Argument("List an archive.", Short = 'l', Long = "list")]
    public bool List { get; init; }

    [Argument("Test archive integrity.", Short = 't', Long = "test", AllowRepeated = true)]
    public bool Test { get; init; }

    [Argument("Write extracted data to standard output.", Short = 'p', Long = "pipe", AllowRepeated = true)]
    public bool Pipe { get; init; }

    // Extraction already runs quietly and overwrites without prompting.
    [Argument("Suppress extraction progress (the default).", Short = 'q')]
    public bool Quiet { get; init; }

    [Argument("Overwrite existing files without prompting (the default).", Short = 'o', AllowRepeated = true)]
    public bool Overwrite { get; init; }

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
        Usage: unzip [OPTION]... ARCHIVE [FILE]...
               unzip -Z[OPTION]... ARCHIVE [FILE]... [-x FILE]...
        Extracts or lists ZIP archives.

          -l, --list       list archive contents
          -Z              list archive information (see zipinfo --help)
          -Z1             list member names only, one per line
          -t, --test       test archive integrity
          -p, --pipe       write extracted data to standard output
          -q               suppress extraction progress (the default)
          -o               overwrite existing files without prompting (the default)
          -d, --directory  extract into DIRECTORY
              --help       display this help and exit

        Use - as ARCHIVE to read the archive from standard input.
        """);

    private readonly bool _list;
    private readonly bool _test;
    private readonly bool _pipe;
    private readonly IReadOnlyList<string> _memberFilters;
    private readonly ResolvedPath? _archive;
    private readonly ResolvedPath _destination;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private Unzip(
        bool list,
        bool test,
        bool pipe,
        IReadOnlyList<string> memberFilters,
        ResolvedPath? archive,
        ResolvedPath destination,
        CommandInvocation invocation)
    {
        _list = list;
        _test = test;
        _pipe = pipe;
        _memberFilters = memberFilters;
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
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<UnzipArgs>(textArguments);
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            var hasArchive = false;
            var hasDestination = false;
            while (tokens.Shift() is { } token)
            {
                if (token is ValueArg)
                    hasArchive = true;
                if (token is ShortArgWithValue { Name: 'd' } or LongArgWithValue { Name: "directory" })
                {
                    // After ARCHIVE, Info-ZIP treats a second -d as a member pattern.
                    // Refuse ambiguous destinations before creating any directories.
                    if (hasDestination)
                        return new Error("unzip: -d option used more than once\n"u8.ToArray(), invocation,
                            hasArchive ? 11 : 10);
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

        ResolvedPath? archive = args.ArchiveFile == "-"
            ? null
            : PathResolution.ResolveReadArgument(args.ArchiveFile, invocation.CurrentDirectory);
        var destination = args.Directory is null
            ? new ResolvedPath(Utf8Text.Encode(invocation.CurrentDirectory.Path), invocation.CurrentDirectory)
            : PathResolution.ResolveArgument(args.Directory, invocation.CurrentDirectory);
        var selectedModes =
            (args.List ? 1 : 0)
            + (args.Test ? 1 : 0)
            + (args.Pipe ? 1 : 0);
        if (selectedModes > 1)
            return Invalid(invocation, "unzip: conflicting operation options\n");
        return new Unzip(args.List, args.Test, args.Pipe, args.Paths, archive, destination, invocation);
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
            (host, archive, input, diagnostics, ct) => _list
                ? new ZipArchiveListing(new ZipinfoListingOptions(ZipinfoFormat.NamesOnly,
                        ShowHeader: false, ShowTotals: false, DecimalTime: false, Comment: false, IgnoreCase: false,
                        _memberFilters, []),
                    _archive?.Display ?? "-"u8.ToArray(), _stdOut, ZipArchiveListingKind.Unzip, "unzip")
                    .ListAsync(host, archive, input, diagnostics, ct)
                : _test ? TestArchiveAsync(host, archive, diagnostics, ct)
                : _pipe ? PipeArchiveAsync(host, archive, diagnostics, ct)
                : ExtractArchiveAsync(host, archive, diagnostics, ct),
            cancellationToken);
    }

    private async Task<int> ExtractArchiveAsync(IShellHost host, ZipArchive archive, ShellDiagnosticWriter diagnostics, CancellationToken ct)
    {
        // The implicit destination can exceed the archive limits even without -d.
        if (!PathResolution.FitsPathLimits(_destination.Absolute.Path, ReadOnlySpan<char>.Empty))
            return await ZipArchiveOperations.ErrorAsync(diagnostics, $"unzip: destination {PathResolution.PathLimitMessage}\n", ct).ConfigureAwait(false);

        // Conservative allowances for string headers, hash slots/buckets and resize overlap.
        const int DirectoryCacheEntryOverheadBytes = 128;
        const int DirectoryCacheFixedOverheadBytes = 256;
        var ensuredDirectories = new HashSet<string>(StringComparer.Ordinal);
        using var memory = new MemoryCapacity(host.MemoryBudget, DirectoryCacheFixedOverheadBytes);

        var destinationError = await EnsureDirectoryCachedAsync(_destination.Absolute).ConfigureAwait(false);
        if (destinationError is { } destinationFailure)
        {
            await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "unzip", _destination.Display, destinationFailure, ct)
                .ConfigureAwait(false);
            return 1;
        }

        foreach (var entry in archive.Entries)
        {
            if (!TrySelectMember(entry, out var destination))
                continue;

            if (destination is null)
                return await ZipArchiveOperations.ErrorAsync(diagnostics, $"unzip: unsafe member name {entry.FullName}\n", ct).ConfigureAwait(false);
            if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
            {
                var error = await EnsureDirectoryCachedAsync(destination).ConfigureAwait(false);
                if (error is { } directoryFailure)
                {
                    await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "unzip", Utf8Text.Encode(entry.FullName), directoryFailure, ct)
                        .ConfigureAwait(false);
                    return 1;
                }
                continue;
            }
            if (destination.Parent is not { } parent)
                return await ZipArchiveOperations.ErrorAsync(diagnostics, $"unzip: invalid member name {entry.FullName}\n", ct).ConfigureAwait(false);
            var parentError = await EnsureDirectoryCachedAsync(parent).ConfigureAwait(false);
            if (parentError is { } parentFailure)
            {
                await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "unzip", Utf8Text.Encode(entry.FullName), parentFailure, ct)
                    .ConfigureAwait(false);
                return 1;
            }

            using var input = await entry.OpenAsync(ct).ConfigureAwait(false);
            OperationError? writeError;
            try
            {
                writeError = await host.WriteFileAsync(new FilePathLookup(destination, FileLinkFollowing.Follow), input,
                    FileCreationMode.OpenOrCreate, ct).ConfigureAwait(false);
            }
            catch (ShellDescriptorWriteException exception)
            {
                writeError = exception.Error;
            }
            catch (Lokad.UnixTools.Hosting.Exceptions.ClosedPipeException)
            {
                ct.ThrowIfCancellationRequested();
                writeError = new OperationError("Output closed before the file was written\n");
            }
            if (writeError is { } failure)
            {
                await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "unzip", Utf8Text.Encode(entry.FullName), failure, ct)
                    .ConfigureAwait(false);
                return 1;
            }
        }
        return 0;

        async Task<OperationError?> EnsureDirectoryCachedAsync(ShellPath path)
        {
            if (ensuredDirectories.Contains(path.Path))
                return null;

            var error = await host.EnsureDirectoryAsync(new FilePathLookup(path, FileLinkFollowing.Follow), ct).ConfigureAwait(false);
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

    private async Task<int> PipeArchiveAsync(IShellHost host, ZipArchive archive, ShellDiagnosticWriter diagnostics, CancellationToken ct)
    {
        await using var output = diagnostics.CreateOutputStream(_stdOut, ct);
        foreach (var entry in archive.Entries)
        {
            if (!TrySelectMember(entry, out var memberPath))
                continue;

            if (memberPath is null)
                return await ZipArchiveOperations.ErrorAsync(diagnostics, $"unzip: unsafe member name {entry.FullName}\n", ct).ConfigureAwait(false);
            if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                continue;

            using var input = await entry.OpenAsync(ct).ConfigureAwait(false);
            await input.CopyToAsync(output, ct).ConfigureAwait(false);
        }
        return 0;
    }

    private async Task<int> TestArchiveAsync(IShellHost host, ZipArchive archive, ShellDiagnosticWriter diagnostics, CancellationToken ct)
    {
        foreach (var entry in archive.Entries)
        {
            if (!TrySelectMember(entry, out var memberPath))
                continue;

            if (memberPath is null)
                return await ZipArchiveOperations.ErrorAsync(diagnostics, $"unzip: unsafe member name {entry.FullName}\n", ct).ConfigureAwait(false);
            if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                continue;

            using var input = await entry.OpenAsync(ct).ConfigureAwait(false);
            await input.CopyToAsync(Stream.Null, ct).ConfigureAwait(false);
        }
        return 0;
    }

    private bool TrySelectMember(ZipArchiveEntry entry, out ShellPath? memberPath)
    {
        if (!ArchiveMemberPath.MatchesMember(entry.FullName, _memberFilters))
        {
            memberPath = null;
            return false;
        }

        var destination = _pipe || _test ? ShellPath.Root : _destination.Absolute;
        if (!PathResolution.FitsPathLimits(destination.Path, entry.FullName))
            throw new InvalidDataException($"member {PathResolution.PathLimitMessage}");

        memberPath = ArchiveMemberPath.TryResolveMember(entry.FullName, destination);
        return true;
    }

    private static IShellTool Invalid(CommandInvocation invocation, string message) => new Error(Utf8Text.Encode(message), invocation, 2);
    private static bool IsUnzipName(string name) => name is "unzip" || name.EndsWith("/unzip", StringComparison.Ordinal);
}
