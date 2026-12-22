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

[Arguments("Creates or updates ZIP archives.",
    ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record ZipArgs
{
    [Argument("Read newline-separated filenames from standard input.", Short = '@', AllowRepeated = true)]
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

    [Argument("Include only matching members.", Short = 'i', Long = "include", ConsumeNextValueVerbatim = true)]
    public string[] Includes { get; init; } = [];

    [Argument("Exclude matching members.", Short = 'x', Long = "exclude", ConsumeNextValueVerbatim = true)]
    public string[] Excludes { get; init; } = [];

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
          -i, --include PATTERN...      include only matching members
          -x, --exclude PATTERN...      exclude matching members
          -@                           read newline-separated filenames from standard input
          -0 ... -9, --compression-level=LEVEL
                                         compression level from 0 (store) to 9 (best)
              --help                    display this help and exit

        Pattern lists end at the next option or a separate @. Attached patterns
        take one value. @FILE loads LF-delimited patterns. Wildcards may match
        across directory separators.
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
    private readonly IReadOnlyList<string> _includes;
    private readonly IReadOnlyList<string> _excludes;

    private readonly UnixToolOptions _options;

    private Zip(
        IReadOnlyList<ResolvedPath> paths,
        ResolvedPath? archive,
        ZipArgs args,
        CompressionLevel compressionLevel,
        CommandInvocation invocation,
        UnixToolOptions options)
    {
        _options = options;
        _paths = paths;
        _archive = archive;
        _currentDirectory = invocation.CurrentDirectory;
        _recursive = args.Recursive;
        _junkPaths = args.JunkPaths;
        _includes = args.Includes;
        _excludes = args.Excludes;
        _compressionLevel = compressionLevel;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _stdIn = invocation.StdIn;
        _namesFromStdin = args.NamesFromStdin;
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
            if (!TryExpandLists(textArguments, out var expanded))
                return new Error("zip: missing pattern for -i or -x\n"u8.ToArray(), invocation, 16);
            var tokens = TextToolIO.TokenizeArguments<ZipArgs>(expanded);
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

        if ((args.ArchiveFile == null || args.Paths.Length == 0 && !args.NamesFromStdin)
            && (args.Includes.Length != 0 || args.Excludes.Length != 0))
            return new Error("zip: nothing to select from\n"u8.ToArray(), invocation, 16);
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

        return new Zip(paths, archive, args, compressionLevel, invocation, options);

        // Only a separate -i/-x value starts a list. Normalize each additional
        // pattern into one occurrence for the generated option binder.
        static bool TryExpandLists(IReadOnlyList<string> words, out List<string> result)
        {
            result = new List<string>(words.Count);
            for (var index = 0; index < words.Count; index++)
            {
                var option = words[index];
                result.Add(option);
                if (option == "--")
                {
                    while (++index < words.Count)
                        result.Add(words[index]);
                    break;
                }
                if (option == "--compression-level" && index + 1 < words.Count)
                {
                    result.Add(words[++index]);
                    continue;
                }
                var flag = option switch
                {
                    "--include" => "-i",
                    "--exclude" => "-x",
                    _ when option.Length > 1 && option[0] == '-' && option[1] != '-'
                        && option.AsSpan(1).IndexOfAny('i', 'x') == option.Length - 2
                        => option[^1] == 'i' ? "-i" : "-x",
                    _ => null
                };
                if (flag == null)
                    continue;
                if (++index == words.Count || words[index] == "@")
                    return false;
                result.Add(words[index]);
                while (index + 1 < words.Count && !words[index + 1].StartsWith('-'))
                {
                    if (words[++index] == "@")
                        break;
                    result.Add(flag);
                    result.Add(words[index]);
                }
            }
            return true;
        }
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
                        (_, path) => listedPaths.Add(path), ResolvedPath.FromDirectory(_currentDirectory),
                        _stdIn, _stdOut, _stdErr, "zip", memory, ct)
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
        var creation = new ArchiveCreation(host, "zip", _archive, diagnostics, ct);
        ZipMemberSelection? filters = null;
        Dictionary<string, SourceMember>? prepared = null;
        if (_includes.Count != 0 || _excludes.Count != 0)
        {
            var includes = await ExpandPatternsAsync(_includes).ConfigureAwait(false);
            if (includes == null)
                return 18;
            var excludes = await ExpandPatternsAsync(_excludes).ConfigureAwait(false);
            if (excludes == null)
                return 18;
            filters = new ZipMemberSelection(includes, excludes, ignoreCase: false, ct);
            // With exclusions alone an empty selection must produce no archive,
            // even on stdout. Keep the snapshots so the walk happens only once.
            prepared = await PrepareInputsAsync().ConfigureAwait(false);
            if (prepared == null)
                return 1;
            if (prepared.Count == 0 && includes.Count == 0)
                return await NothingSelectedAsync().ConfigureAwait(false);
        }

        async Task<Dictionary<string, SourceMember>?> PrepareInputsAsync()
        {
            if (prepared != null)
                return prepared;
            var selected = new Dictionary<string, SourceMember>(StringComparer.Ordinal);
            try
            {
                return await WalkInputsAsync(CollectAsync).ConfigureAwait(false) ? selected : null;
            }
            catch (Exception error) when (error is IOException or InvalidDataException)
            {
                await ReportAsync($"zip: {error.Message}\n", ct).ConfigureAwait(false);
                return null;
            }

            async Task<bool> CollectAsync(SourceMember member)
            {
                // Cover captured inputs and dictionary capacity during growth.
                if (!memory.TryResize(memory.Bytes + 1024L + 4L * member.Entry.Lookup.Path.Length))
                {
                    await ReportAsync("zip: shared memory budget exhausted\n", ct).ConfigureAwait(false);
                    return false;
                }
                if (!selected.TryAdd(member.Name, member))
                    throw new InvalidDataException($"conflicting archive member: {member.Name}");
                return true;
            }
        }

        async Task<int> NothingSelectedAsync()
        {
            await diagnostics.WriteAsync("zip: Nothing to do\n", ct).ConfigureAwait(false);
            return 12;
        }

        async Task<IReadOnlyList<string>?> ExpandPatternsAsync(IReadOnlyList<string> source)
        {
            if (!source.Any(pattern => pattern.StartsWith('@')))
                return source;
            var expanded = new List<string>(source.Count);
            foreach (var pattern in source)
            {
                if (!pattern.StartsWith('@'))
                    expanded.Add(pattern);
                else
                {
                    if (!PathResolution.TryResolveReadArgument(pattern[1..], _currentDirectory, out var path))
                    {
                        await ReportAsync("zip: invalid pattern file\n", ct).ConfigureAwait(false);
                        return null;
                    }
                    if (!await ArchiveFileLists.TryReadRecordsAsync(host, new TextInputOperand(path), (byte)'\n',
                            name => { expanded.Add(name); return null; }, 0, _stdIn, _stdOut, _stdErr, "zip", memory, ct)
                        .ConfigureAwait(false))
                        return null;
                }
            }
            return expanded;
        }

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
                {
                    if (prepared is { Count: 0 })
                        return await NothingSelectedAsync().ConfigureAwait(false);
                    return await UpdateAsync(host, archivePath, diagnostics, memory, PrepareInputsAsync, WriteEntryAsync, ct)
                        .ConfigureAwait(false);
                }
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("zip", archivePath.Display, opened.Error), ct).ConfigureAwait(false);
                return 1;
            }
            descriptor = output;
        }

        return await creation.WriteAsync(descriptor, GenerateAsync).ConfigureAwait(false);

        async Task<bool> GenerateAsync(Stream output)
        {
            var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            var completed = false;
            try
            {
                completed = await WalkInputsAsync(member => WriteEntryAsync(archive, member)).ConfigureAwait(false);
                return completed;
            }
            finally
            {
                ResourceCleanup.Dispose(archive, operationFailed: !completed);
            }
        }

        async Task<bool> WalkInputsAsync(Func<SourceMember, Task<bool>> accept)
        {
            if (prepared != null)
            {
                foreach (var member in prepared.Values)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!await accept(member).ConfigureAwait(false))
                        return false;
                }
                return true;
            }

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
                var sourceName = ArchiveMemberPath.GetArchiveName(root, entry.Path, _currentDirectory);
                // Omitted directory members must still bound recursive traversal.
                if (_junkPaths && _recursive && entry.IsDirectory
                    && !PathResolution.FitsPathLimits(ReadOnlySpan<char>.Empty, sourceName.Span))
                    return await RejectAsync($"input {PathResolution.PathLimitMessage}").ConfigureAwait(false);
                string? selectedName = null;
                if (filters != null && !sourceName.IsEmpty)
                {
                    selectedName = entry.IsDirectory ? string.Concat(sourceName.Span, "/") : sourceName.ToString();
                    if (!filters.Select(selectedName, ct))
                        return true;
                }
                var name = _junkPaths && !entry.IsDirectory ? entry.Path.FileName.AsMemory() : sourceName;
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

                var memberName = !_junkPaths && selectedName != null ? selectedName
                    : entry.IsDirectory ? string.Concat(name.Span, "/") : name.ToString();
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

            return await creation.CopyAsync(root, entry, CopyAsync).ConfigureAwait(false) == ArchiveInputResult.Written;

            async Task CopyAsync(Stream input)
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
            }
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
