using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Estimates usage from file lengths. Allocated disk blocks are unavailable.",
    ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record DuArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Count file and directory identities.", Long = "inodes", AllowRepeated = true)]
    public bool Inodes { get; init; }
    [Argument("Count all files.", Short = 'a', Long = "all", AllowRepeated = true)] public bool All { get; init; }
    [Argument("Display sizes in bytes.", Short = 'b', Long = "bytes", AllowRepeated = true)] public bool Bytes { get; init; }
    [Argument("Round up to blocks of SIZE.", Short = 'B', Long = "block-size", ConsumeNextValueVerbatim = true)]
    public string[] BlockSizes { get; init; } = [];
    [Argument("Use mebibytes.", Short = 'm', AllowRepeated = true)] public bool Mebibytes { get; init; }
    [Argument("Show sizes at least SIZE, or at most SIZE when negative.", Short = 't',
        Long = "threshold", ConsumeNextValueVerbatim = true)]
    public string[] Thresholds { get; init; } = [];
    [Argument("Show latest modification time, or select atime or ctime.", Long = "time")]
    public IReadOnlyList<OptionalValue<string>> Times { get; init; } = [];
    [Argument("Use full-iso, long-iso, iso or +FORMAT.", Long = "time-style", ConsumeNextValueVerbatim = true)]
    public string[] TimeStyles { get; init; } = [];
    [Argument("Show grand total.", Short = 'c', Long = "total", AllowRepeated = true)] public bool Total { get; init; }
    [Argument("Max depth.", Short = 'd', Long = "max-depth", ConsumeNextValueVerbatim = true)] public int? MaxDepth { get; init; }
    [Argument("Human-readable sizes.", Short = 'h', Long = "human-readable", AllowRepeated = true)] public bool HumanSize { get; init; }
    [Argument("Follow symlinks on command line.", Short = 'H', Long = "dereference-args", AllowRepeated = true)] public bool FollowCommandLineSymlinks { get; init; }
    [Argument("Use kibibytes.", Short = 'k', AllowRepeated = true)] public bool Kibibytes { get; init; }
    [Argument("Count each hard link separately.", Short = 'l', Long = "count-links", AllowRepeated = true)]
    public bool CountLinks { get; init; }
    [Argument("Exclude matching paths from traversal.", Long = "exclude", ConsumeNextValueVerbatim = true)]
    public string[] Exclude { get; init; } = [];
    [Argument("Read exclusion patterns, one per line.", Short = 'X', Long = "exclude-from", ConsumeNextValueVerbatim = true)]
    public string[] ExclusionFiles { get; init; } = [];
    [Argument("Read NUL-terminated paths from a file or - for stdin.", Long = "files0-from", ConsumeNextValueVerbatim = true)]
    public string[] PathLists { get; init; } = [];
    [Argument("Follow all symlinks.", Short = 'L', Long = "dereference", AllowRepeated = true)] public bool FollowAllSymlinks { get; init; }
    [Argument("Inspect links themselves (default).", Short = 'P', Long = "no-dereference", AllowRepeated = true)]
    public bool Physical { get; init; }
    [Argument("Omit subdirectories from each directory's own usage.", Short = 'S', Long = "separate-dirs", AllowRepeated = true)]
    public bool SeparateDirectories { get; init; }
    [Argument("Summary only.", Short = 's', Long = "summarize", AllowRepeated = true)] public bool Summary { get; init; }
    [Argument("One filesystem only.", Short = 'x', AllowRepeated = true)] public bool OneFileSystem { get; init; }
    [Argument("Use SI units.", Long = "si", AllowRepeated = true)] public bool Si { get; init; }
    [Argument("Use apparent sizes, in KiB unless another unit is selected.", Long = "apparent-size", AllowRepeated = true)]
    public bool ApparentSize { get; init; }
    [Argument("Terminate records with NUL.", Short = '0', Long = "null", AllowRepeated = true)]
    public bool Null { get; init; }
    [Argument("Paths to measure.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary> A minimal implementation of the du tool. </summary>
public sealed class Du : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<DuArgs>("one-file-system");

    private enum Scale { Fixed, Human, Si }

    private readonly record struct Units(Scale Scale, long BlockSize, string Suffix)
    {
        public static Units Bytes => new(Scale.Fixed, 1, "");
        public static Units Kibibytes => new(Scale.Fixed, 1024, "");
        public static Units Mebibytes => new(Scale.Fixed, 1024 * 1024, "");
        public static Units Human => new(Scale.Human, 1024, "");
        public static Units Si => new(Scale.Si, 1000, "");

        public static bool TryParse(string value, out Units units)
        {
            units = default;
            if (value.Length != 0 && ("human-readable".StartsWith(value, StringComparison.Ordinal)
                || "si".StartsWith(value, StringComparison.Ordinal)))
            {
                units = value[0] == 's' ? Si : Human;
                return true;
            }
            if (!ScaledCount.TryParseDiskSize(value, out var size) || size == 0)
                return false;
            // A bare unit requests a suffix in the output, unlike -B1K.
            var suffix = char.IsAsciiLetter(value[0]) ? value switch
            {
                "k" => "K", "m" => "M", "KB" => "kB", "kiB" => "KiB",
                "mB" => "MB", "miB" => "MiB", _ => value
            } : "";
            units = new Units(Scale.Fixed, size, suffix);
            return true;
        }
    }

    private readonly record struct Threshold(long Bytes, bool Maximum)
    {
        public bool Includes(long bytes) => Maximum ? bytes <= Bytes : bytes >= Bytes;

        public static bool TryParse(string value, out Threshold threshold)
        {
            threshold = default;
            var maximum = value.StartsWith('-');
            if (!ScaledCount.TryParseDiskSize(value.AsSpan(maximum ? 1 : 0), out var bytes)
                || maximum && bytes == 0)
                return false;
            threshold = new Threshold(bytes, maximum);
            return true;
        }
    }

    private readonly Units _units;
    private readonly Threshold _threshold;
    private readonly IReadOnlyList<TextInputOperand> _exclusionFiles;
    private readonly TextInputOperand? _pathList;
    private readonly ShellPath _directory;
    private readonly FileDescriptor _stdIn;
    private readonly record struct TimeDisplay(FileTimeField Field, string Format)
    {
        public DateTimeOffset? Select(FileMetadata? metadata) =>
            metadata is { } known ? Field.Select(known) : null;
    }

    private readonly TimeDisplay? _time;
    private readonly record struct Usage(long Count, bool IsDirectory, DateTimeOffset? Latest);

    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly LinkMode _links;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly DuArgs _args;

    private Du(
        IReadOnlyList<ResolvedPath> paths,
        LinkMode links,
        CommandInvocation invocation,
        IReadOnlyList<TextInputOperand> exclusionFiles,
        TextInputOperand? pathList,
        DuArgs args,
        Units units,
        Threshold threshold,
        TimeDisplay? time)
    {
        _paths = paths;
        _links = links;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _stdIn = invocation.StdIn;
        _directory = invocation.CurrentDirectory;
        _exclusionFiles = exclusionFiles;
        _pathList = pathList;
        _args = args;
        _units = units;
        _threshold = threshold;
        _time = time;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!string.Equals(invocation.CommandName, "du", StringComparison.Ordinal))
            return null;

        DuArgs args;
        Units? units = null;
        var threshold = default(Threshold);
        var links = LinkMode.Physical;
        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames,
                [('B', "block-size"), ('t', "threshold"), (null, "time-style"), ('d', "max-depth"),
                 (null, "exclude"), ('X', "exclude-from"), (null, "files0-from")],
                out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<DuArgs>(textArguments);
            if (Parser.IsHelpRequested<DuArgs>(tokens))
                return TextToolHelp.FromArguments<DuArgs>("du", invocation.StdOut, failureExitCode: 1);
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                if (token is ShortArgSet flags)
                {
                    foreach (var flag in flags.Options)
                    {
                        links = flag switch
                        {
                            'H' => LinkMode.FollowRoots, 'L' => LinkMode.FollowAll, 'P' => LinkMode.Physical,
                            _ => links
                        };
                        units = flag switch
                        {
                            'b' => Units.Bytes, 'k' => Units.Kibibytes, 'm' => Units.Mebibytes, 'h' => Units.Human,
                            _ => units
                        };
                    }
                }
                else if (token is LongArg option)
                {
                    links = option.Name switch
                    {
                        "dereference-args" => LinkMode.FollowRoots, "dereference" => LinkMode.FollowAll,
                        "no-dereference" => LinkMode.Physical, _ => links
                    };
                    units = option.Name switch
                    {
                        "bytes" => Units.Bytes, "si" => Units.Si, "human-readable" => Units.Human,
                        _ => units
                    };
                }
                var block = token switch
                {
                    ShortArgWithValue { Name: 'B' } value => value.Value,
                    LongArgWithValue { Name: "block-size" } value => value.Value,
                    _ => null
                };
                if (block != null)
                {
                    if (!Units.TryParse(block, out var selected))
                        return new Error(Utf8Text.Encode($"du: invalid block size '{block}'\n"), invocation, 1);
                    units = selected;
                }
                var limit = token switch
                {
                    ShortArgWithValue { Name: 't' } value => value.Value,
                    LongArgWithValue { Name: "threshold" } value => value.Value,
                    _ => null
                };
                if (limit != null && !Threshold.TryParse(limit, out threshold))
                    return new Error(Utf8Text.Encode($"du: invalid threshold '{limit}'\n"), invocation, 1);
                var depth = token switch
                {
                    ShortArgWithValue { Name: 'd' } value => value.Value,
                    LongArgWithValue { Name: "max-depth" } value => value.Value,
                    _ => null
                };
                if (depth != null && !int.TryParse(depth, System.Globalization.NumberStyles.AllowLeadingSign,
                        System.Globalization.CultureInfo.InvariantCulture, out _))
                    return new Error(Utf8Text.Encode($"du: invalid maximum depth '{depth}'\n"), invocation, 1);
                arguments.Add(token);
            }
            args = Parser.ParseTokenized<DuArgs>(new TokenizedArguments(arguments));
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"du: {ex.Message}\n"), invocation, 1);
        }

        if (args.Summary && args.All)
            return new Error("du: cannot both summarize and show all entries\n"u8.ToArray(), invocation, 1);
        if (args.Summary && args.MaxDepth is not (null or 0))
            return new Error(Utf8Text.Encode($"du: summarizing conflicts with --max-depth={args.MaxDepth}\n"), invocation, 1);

        TimeDisplay? time = null;
        if (args.Times.Count > 0)
        {
            var field = FileTimeField.Modified;
            foreach (var requested in args.Times)
            {
                if (!requested.HasValue)
                    field = FileTimeField.Modified;
                else if (FileTimeFields.ParseName(requested.Value) is { } selected && selected != FileTimeField.Modified)
                    field = selected;
                else
                    return new Error(Utf8Text.Encode($"du: invalid time '{requested.Value}'\n"), invocation, 1);
            }
            var style = args.TimeStyles.LastOrDefault() ?? "long-iso";
            var format = style.StartsWith('+') ? style[1..]
                : IsPrefix(style, "iso") ? "%F"
                : IsPrefix(style, "long-iso") ? "%F %H:%M"
                : IsPrefix(style, "full-iso") ? "%F %T.%N %z" : null;
            if (format == null)
                return new Error(Utf8Text.Encode($"du: invalid time style '{style}'\n"), invocation, 1);
            time = new TimeDisplay(field, format);

            static bool IsPrefix(string name, string full) =>
                name.Length != 0 && full.StartsWith(name, StringComparison.Ordinal);
        }
        var currentDirectory = invocation.CurrentDirectory;
        if (args.PathLists.Length != 0 && args.Paths.Length != 0)
            return new Error("du: file operands cannot be combined with --files0-from\n"u8.ToArray(), invocation, 1);
        var paths = args.Paths.Select(p => PathResolution.ResolveReadArgument(p.Raw, currentDirectory)).ToList();
        TextInputOperand? list = null;
        if (args.PathLists.Length != 0)
        {
            if (!TextInputOperand.TryResolve(args.PathLists[^1], currentDirectory, out var source))
                return new Error("du: invalid file list path\n"u8.ToArray(), invocation, 1);
            list = source;
        }
        else if (paths.Count == 0)
            paths.Add(PathResolution.ResolveReadArgument(".", currentDirectory));

        var exclusions = new TextInputOperand[args.ExclusionFiles.Length];
        for (var index = 0; index < exclusions.Length; index++)
            if (!TextInputOperand.TryResolve(args.ExclusionFiles[index], currentDirectory, out exclusions[index]))
                return new Error("du: invalid exclusion file path\n"u8.ToArray(), invocation, 1);
        // Preserve the established byte default. Explicit --apparent-size,
        // like GNU du, uses 1 KiB blocks in the absence of a unit option.
        units ??= args.ApparentSize ? Units.Kibibytes : Units.Bytes;
        if (args.Inodes && units.Value.Scale == Scale.Fixed)
            units = Units.Bytes;
        return new Du(paths, links, invocation, exclusions, list, args, units.Value, threshold, time);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var metadataRequest = _args.Inodes ? FilePathInfoRequest.Metadata : FilePathInfoRequest.MetadataWithExactSize;
        if (_args.Inodes && (_args.ApparentSize || _args.Bytes))
            await diagnostics.WriteAsync("du: warning: options --apparent-size and -b are ineffective with --inodes\n",
                cancellationToken).ConfigureAwait(false);
        if (_args.Summary && _args.MaxDepth == 0)
            await diagnostics.WriteAsync("du: warning: summarizing is the same as using --max-depth=0\n", cancellationToken)
                .ConfigureAwait(false);
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var counted = new HashSet<FileIdentity>();
        var hadError = false;
        long grandTotal = 0;
        DateTimeOffset? grandLatest = null;
        var measured = false;
        var exclusions = new List<FileNamePattern>();
        var stopped = false;
        try
        {
            foreach (var pattern in _args.Exclude)
            {
                memory.Grow(128 + 6L * pattern.Length);
                exclusions.Add(new FileNamePattern(pattern, false));
            }
            foreach (var source in _exclusionFiles)
            {
                var loaded = await SequentialTextInputs.ProcessAsync(host, [source], null, _stdIn, _stdOut, diagnostics,
                    "du", LoadExclusionsAsync, cancellationToken).ConfigureAwait(false);
                if (loaded.ExitCode != 0 || !loaded.OutputOpen)
                    return loaded.ExitCode;
            }
            if (_pathList is { } list)
            {
                var result = await SequentialTextInputs.ProcessAsync(host, [list], null, _stdIn, _stdOut, diagnostics,
                    "du", ReadListAsync, cancellationToken).ConfigureAwait(false);
                if (result.ExitCode != 0 || !result.OutputOpen)
                    return hadError ? 1 : result.ExitCode;
            }
            else
                foreach (var operand in _paths)
                {
                    if (!CanContinue())
                        break;
                    await VisitRootAsync(operand).ConfigureAwait(false);
                }
            if (_args.Total && CanContinue())
                await WriteLineAsync(grandTotal, "total"u8.ToArray(), measured ? grandLatest : DateTimeOffset.UnixEpoch)
                    .ConfigureAwait(false);
        }
        catch (MemoryBudgetExceededException)
        {
            await diagnostics.WriteAsync("du: shared memory budget exhausted\n", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        return hadError || output.Result.IsError || diagnostics.Result.IsError ? 1 : 0;

        bool CanContinue() => !stopped && output.IsOpen && diagnostics.CanWriteTo(_stdOut);

        async Task<TextInputProcessingResult> LoadExclusionsAsync(SequentialTextInput input)
        {
            using var scratch = new MemoryCapacity(host.MemoryBudget, 0);
            using var reader = new DelimitedRecordReader(host, input.Descriptor, (byte)'\n',
                DelimitedRecordStorage.Reusable, scratch.Grow, keepBorrow: true, cancellationToken);
            while (await reader.ReadNextAsync().ConfigureAwait(false) is { } record)
            {
                cancellationToken.ThrowIfCancellationRequested();
                memory.Grow(128 + 2L * record.Content.Length);
                exclusions.Add(new FileNamePattern(record.Content.Span, false));
            }
            return new TextInputProcessingResult(reader.ReadFailure, output.Result);
        }

        async Task<TextInputProcessingResult> ReadListAsync(SequentialTextInput input)
        {
            using var reader = new NulPathReader(host, input, _stdOut, _stdErr, _directory, diagnostics,
                "du", NulPathPolicy.LiteralFromNamedList, cancellationToken);
            // Only group names already available from a sized, owned list. Stdin and
            // live inputs must advance one operand at a time, even on early output closure.
            const int limit = 64;
            using var batch = new MemoryCapacity(host.MemoryBudget, 0);
            var canBatch = input.ReadSize.HasValue && input.Descriptor != _stdIn;
            ResolvedPath[] paths = [];
            FilePathLookup[] lookups = [];
            while (CanContinue() && await reader.ReadNextAsync().ConfigureAwait(false) is { Path: { } path })
            {
                if (canBatch && paths.Length == 0)
                {
                    // Admit path slots, lookups and results after the first read buffer.
                    // Path payloads stay charged to the reader until the next group.
                    canBatch = batch.TryResize(limit * 512);
                    if (canBatch)
                    {
                        paths = new ResolvedPath[limit];
                        lookups = new FilePathLookup[limit];
                    }
                }
                if (!canBatch)
                {
                    await VisitRootAsync(path).ConfigureAwait(false);
                    continue;
                }

                var count = 0;
                var remaining = limit;
                do
                {
                    if (Excluded(path.Display.Span))
                        continue;
                    paths[count] = RootPath(path);
                    lookups[count] = paths[count].Lookup;
                    count++;
                } while (--remaining > 0 && reader.TryReadBufferedPath(out path));

                if (count == 0)
                    continue;
                var results = await host.ResolvePathsAsync(new ArraySegment<FilePathLookup>(lookups, 0, count),
                    metadataRequest, FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false);
                for (var index = 0; index < count && CanContinue(); index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var usage = await VisitResolvedAsync(paths[index], results[index], 0, 0, null).ConfigureAwait(false);
                    await IncludeRootAsync(usage).ConfigureAwait(false);
                }
                Array.Clear(paths, 0, count);
                Array.Clear(lookups, 0, count);
            }
            hadError |= reader.HadInvalidPath;
            return new TextInputProcessingResult(reader.ReadFailure, output.Result);
        }

        async Task VisitRootAsync(ResolvedPath operand)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Excluded(operand.Display.Span))
                return;
            var usage = await ResolveAndVisitAsync(RootPath(operand), 0, 0, null).ConfigureAwait(false);
            await IncludeRootAsync(usage).ConfigureAwait(false);
        }

        ResolvedPath RootPath(ResolvedPath operand) => operand.WithLinkFollowing(
            _links == LinkMode.Physical ? FileLinkFollowing.NoFollow : FileLinkFollowing.Follow);

        async Task IncludeRootAsync(Usage? usage)
        {
            if (usage == null)
            {
                hadError = true;
                return;
            }
            if (!_args.Total)
                return;
            if (usage.Value.Count > long.MaxValue - grandTotal)
            {
                stopped = hadError = true;
                await diagnostics.WriteAsync("du: total size exceeds the supported range\n", cancellationToken).ConfigureAwait(false);
                return;
            }
            grandTotal += usage.Value.Count;
            measured = true;
            grandLatest = Latest(grandLatest, usage.Value.Latest);
        }

        bool Excluded(ReadOnlySpan<byte> path)
        {
            foreach (var pattern in exclusions)
                if (pattern.MatchesPathSuffix(path, cancellationToken))
                    return true;
            return false;
        }

        // Keep the listing indexes for size batches. An ignored entry must never
        // cause a lookup, even inside another entry's metadata batch.
        IReadOnlyList<int> SelectEntries(ResolvedPath directory, IReadOnlyList<DirectoryEntry> entries)
        {
            var indices = new int[entries.Count];
            var count = 0;
            for (var index = 0; index < entries.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[index];
                if (!entry.IsDot && (!entry.HasValidName ||
                    !Excluded(Utf8Text.AppendPath(directory.Display.Span, entry.Name).Span)))
                    indices[count++] = index;
            }
            return new ArraySegment<int>(indices, 0, count);
        }

        async Task<Usage?> ResolveAndVisitAsync(ResolvedPath path, int depth, int followedLinks, DirectoryAncestor? ancestors)
        {
            // Following a chain of directory links through hosts without identity
            // information still needs a finite bound.
            if (followedLinks > DirectoryAncestor.MaximumFollowedLinks)
                return await FailAsync(path, new OperationError("Too many levels of symbolic links\n")).ConfigureAwait(false);
            var result = (await host.ResolvePathsAsync([path.Lookup], metadataRequest,
                FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
            return await VisitResolvedAsync(path, result, depth, followedLinks, ancestors).ConfigureAwait(false);
        }

        Task<Usage?> VisitResolvedAsync(ResolvedPath path, FilePathResolutionResult result,
            int depth, int followedLinks, DirectoryAncestor? ancestors) =>
            result.Error != null || result.Info.Kind == FilePathKind.Missing
                ? FailAsync(path, result.Error)
                : VisitAsync(path, result.Info.Kind, result.Info.Metadata, depth, followedLinks, ancestors);

        async Task<Usage?> FailAsync(ResolvedPath path, OperationError? error)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("du", path.Display, error), output, cancellationToken)
                .ConfigureAwait(false);
            return null;
        }

        async Task<Usage?> VisitAsync(ResolvedPath path, FilePathKind kind, FileMetadata? metadata,
            int depth, int followedLinks, DirectoryAncestor? ancestors)
        {
            var directory = kind == FilePathKind.Directory;
            if (!_args.CountLinks && metadata?.Identity is { } identity)
            {
                // Only probe separately when admitting another identity would request more
                // credit. A duplicate must still succeed with an exhausted budget.
                const int identityBytes = 160;
                if (memory.SpareBytes < identityBytes && counted.Contains(identity))
                    return new Usage(0, directory, null);
                memory.Grow(identityBytes);
                if (!counted.Add(identity))
                {
                    memory.Resize(memory.Bytes - identityBytes);
                    return new Usage(0, directory, null);
                }
            }

            var latest = _time?.Select(metadata);
            var directLatest = latest;
            long total = _args.Inodes ? 1 : 0;
            long subdirectories = 0;
            if (directory)
            {
                // -l counts sibling aliases but must not disable cycle protection.
                var trackBranch = _args.CountLinks && _links == LinkMode.FollowAll;
                using var branchMemory = trackBranch ? host.MemoryBudget.Reserve(80) : null;
                if (trackBranch)
                {
                    if (metadata?.Identity is { } key && ancestors?.Contains(key) == true)
                        return new Usage(0, true, null);
                    ancestors = new DirectoryAncestor(ancestors, metadata?.Identity, followedLinks);
                }
                var listing = await host.ListDirectoryAsync(path.Lookup, DirectoryMetadataRequest.Available,
                    DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, cancellationToken).ConfigureAwait(false);
                if (listing.Error is { } error)
                    return await FailAsync(path, error).ConfigureAwait(false);
                var success = true;
                using var selectionMemory = exclusions.Count > 0 && listing.Entries.Count > 0
                    ? host.MemoryBudget.Reserve((long)listing.Entries.Count * sizeof(int)) : null;
                IReadOnlyList<int>? order = selectionMemory == null ? null : SelectEntries(path, listing.Entries);
                IReadOnlyDictionary<int, FilePathResolutionResult>? sizes = null;
                for (var offset = 0; offset < (order?.Count ?? listing.Entries.Count) && output.IsOpen; offset++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var index = order?[offset] ?? offset;
                    var entry = listing.Entries[index];
                    if (entry.IsDot)
                        continue;
                    var follow = _links == LinkMode.FollowAll && entry.Kind == FilePathKind.SymbolicLink;
                    if (!path.TryChild(entry.Name, follow ? FileLinkFollowing.Follow : FileLinkFollowing.NoFollow, out var child))
                    {
                        await FailAsync(path, DirectoryEntry.InvalidName).ConfigureAwait(false);
                        success = false;
                        continue;
                    }

                    Usage? result;
                    if (follow || ((_time.HasValue || _args.Inodes) && entry.IsDirectory && listing.Metadata?[index] == null))
                    {
                        result = await ResolveAndVisitAsync(child, depth + 1, followedLinks + (follow ? 1 : 0), ancestors).ConfigureAwait(false);
                    }
                    else
                    {
                        var info = listing.Metadata?[index];
                        if (!entry.IsDirectory && (info == null || !_args.Inodes && info.Value.Size == null))
                        {
                            if (sizes == null || !sizes.TryGetValue(index, out var resolved))
                            {
                                sizes = await DirectoryMetadataBatch.ResolveAsync(host, path, listing, order, offset,
                                    _links == LinkMode.FollowAll, metadataRequest, cancellationToken).ConfigureAwait(false);
                                resolved = sizes[index];
                            }
                            if (resolved.Error is { } failure)
                            {
                                await FailAsync(child, failure).ConfigureAwait(false);
                                success = false;
                                continue;
                            }
                            if (resolved.Info.Kind == FilePathKind.Missing && _args.Inodes)
                                continue;
                            info = resolved.Info.Kind == FilePathKind.Missing ? null : resolved.Info.Metadata;
                        }
                        result = await VisitAsync(child, entry.Kind, info, depth + 1, followedLinks, ancestors).ConfigureAwait(false);
                    }
                    if (result is not { } childUsage)
                    {
                        success = false;
                        continue;
                    }
                    if (childUsage.Count > long.MaxValue - total)
                        return await FailAsync(path, new OperationError("total size exceeds the supported range\n")).ConfigureAwait(false);
                    total += childUsage.Count;
                    latest = Latest(latest, childUsage.Latest);
                    if (childUsage.IsDirectory)
                        subdirectories += childUsage.Count;
                    else
                        directLatest = Latest(directLatest, childUsage.Latest);
                }
                if (!success)
                    return null;
            }
            else if (!_args.Inodes)
            {
                // A listed child can disappear before the fallback metadata request.
                total = metadata?.GetRequiredSize() ?? 0;
            }

            var displayed = _args.SeparateDirectories ? total - subdirectories : total;
            if (output.IsOpen && _threshold.Includes(displayed) && (depth == 0 ||
                    (!_args.Summary && (directory || _args.All) && ShouldEmitAtDepth(depth))))
                await WriteLineAsync(displayed, path.Display, _args.SeparateDirectories ? directLatest : latest).ConfigureAwait(false);
            // The grand total includes every file even with -S and hidden directory rows.
            return new Usage(total, directory, latest);
        }

        static DateTimeOffset? Latest(DateTimeOffset? left, DateTimeOffset? right) =>
            left == null || right > left ? right : left;

        async Task WriteLineAsync(long size, ReadOnlyMemory<byte> path, DateTimeOffset? timestamp)
        {
            using var formatting = _time.HasValue ? new MemoryCapacity(host.MemoryBudget, 0) : null;
            var text = "-";
            if (_time is { } time && timestamp is { } value && formatting != null
                && !GnuDateFormatting.TryFormat(value, time.Format, GnuDateFormatDialect.Date, int.MaxValue,
                    out text, length => formatting.Grow(GnuDateFormatting.EstimatedBytesPerCharacter * length)))
            {
                stopped = hadError = true;
                await diagnostics.WriteAsync("du: time format exceeds the string length limit\n", cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            if (_units.Scale == Scale.Fixed)
            {
                await output.WriteIntegerAsync(NumberFormatting.GetBlockCount(size, _units.BlockSize)).ConfigureAwait(false);
                if (_units.Suffix.Length != 0)
                    await output.WriteUtf8Async(_units.Suffix.AsMemory()).ConfigureAwait(false);
            }
            else
                await output.WriteAsync(NumberFormatting.FormatScaledSize(size, (int)_units.BlockSize,
                    _units.Scale == Scale.Si ? "kMGTPE" : "KMGTPE")).ConfigureAwait(false);
            await output.WriteByteAsync((byte)'\t').ConfigureAwait(false);
            if (_time.HasValue)
            {
                await output.WriteUtf8Async(text.AsMemory()).ConfigureAwait(false);
                await output.WriteByteAsync((byte)'\t').ConfigureAwait(false);
            }
            await output.WriteAsync(path).ConfigureAwait(false);
            await output.WriteByteAsync(_args.Null ? (byte)0 : (byte)'\n').ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
        }
    }

    private bool ShouldEmitAtDepth(int depth) => _args.MaxDepth is null || depth <= _args.MaxDepth.Value;
}
