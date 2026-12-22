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

    [Argument("Count all files.", Short = 'a', Long = "all", AllowRepeated = true)] public bool All { get; init; }
    [Argument("Display sizes in bytes.", Short = 'b', Long = "bytes", AllowRepeated = true)] public bool Bytes { get; init; }
    [Argument("Round up to blocks of SIZE.", Short = 'B', Long = "block-size", ConsumeNextValueVerbatim = true)]
    public string[] BlockSizes { get; init; } = [];
    [Argument("Use mebibytes.", Short = 'm', AllowRepeated = true)] public bool Mebibytes { get; init; }
    [Argument("Show sizes at least SIZE, or at most SIZE when negative.", Short = 't',
        Long = "threshold", ConsumeNextValueVerbatim = true)]
    public string[] Thresholds { get; init; } = [];
    [Argument("Show grand total.", Short = 'c', Long = "total", AllowRepeated = true)] public bool Total { get; init; }
    [Argument("Max depth.", Short = 'd', Long = "max-depth", ConsumeNextValueVerbatim = true)] public int? MaxDepth { get; init; }
    [Argument("Human-readable sizes.", Short = 'h', Long = "human-readable", AllowRepeated = true)] public bool HumanSize { get; init; }
    [Argument("Follow symlinks on command line.", Short = 'H', Long = "dereference-args", AllowRepeated = true)] public bool FollowCommandLineSymlinks { get; init; }
    [Argument("Use kibibytes.", Short = 'k', AllowRepeated = true)] public bool Kibibytes { get; init; }
    [Argument("Count each hard link separately.", Short = 'l', Long = "count-links", AllowRepeated = true)]
    public bool CountLinks { get; init; }
    [Argument("Exclude matching paths from traversal.", Long = "exclude", ConsumeNextValueVerbatim = true)]
    public string[] Exclude { get; init; } = [];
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
            if (value is "human-readable" or "si")
            {
                units = value == "si" ? Si : Human;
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
    private readonly FileNamePattern[] _exclude;
    private readonly record struct Usage(long Bytes, bool IsDirectory);

    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly LinkMode _links;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly DuArgs _args;

    private Du(
        IReadOnlyList<ResolvedPath> paths,
        LinkMode links,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        DuArgs args,
        Units units,
        Threshold threshold)
    {
        _paths = paths;
        _links = links;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _args = args;
        _units = units;
        _threshold = threshold;
        _exclude = args.Exclude.Select(pattern => new FileNamePattern(pattern, false)).ToArray();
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
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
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
            return new Error(Utf8Text.Encode($"du: {ex.Message}\n"), invocation, 2);
        }

        if (args.Summary && args.All)
            return new Error("du: cannot both summarize and show all entries\n"u8.ToArray(), invocation, 1);
        if (args.Summary && args.MaxDepth is not (null or 0))
            return new Error(Utf8Text.Encode($"du: summarizing conflicts with --max-depth={args.MaxDepth}\n"), invocation, 1);

        var currentDirectory = invocation.CurrentDirectory;
        var paths = args.Paths
            .Select(p => PathResolution.ResolveReadArgument(p.Raw, currentDirectory))
            .ToList();
        if (paths.Count == 0)
            paths.Add(PathResolution.ResolveReadArgument(".", currentDirectory));

        // Preserve the established byte default. Explicit --apparent-size, like GNU du,
        // uses 1 KiB blocks in the absence of a unit option.
        units ??= args.ApparentSize ? Units.Kibibytes : Units.Bytes;
        return new Du(paths, links, invocation.StdOut, invocation.StdErr, args, units.Value, threshold);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        if (_args.Summary && _args.MaxDepth == 0)
            await diagnostics.WriteAsync("du: warning: summarizing is the same as using --max-depth=0\n", cancellationToken)
                .ConfigureAwait(false);
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var counted = new HashSet<FileIdentity>();
        var hadError = false;
        long grandTotal = 0;
        try
        {
            foreach (var operand in _paths)
            {
                if (!output.IsOpen)
                    break;
                if (Excluded(operand.Display.Span))
                    continue;
                var path = operand.WithLinkFollowing(_links == LinkMode.Physical
                    ? FileLinkFollowing.NoFollow : FileLinkFollowing.Follow);
                var usage = await ResolveAndVisitAsync(path, 0, 0, null).ConfigureAwait(false);
                if (usage == null)
                {
                    hadError = true;
                    continue;
                }
                if (_args.Total)
                {
                    if (usage.Value.Bytes > long.MaxValue - grandTotal)
                    {
                        await diagnostics.WriteAsync("du: total size exceeds the supported range\n", cancellationToken).ConfigureAwait(false);
                        return 1;
                    }
                    grandTotal += usage.Value.Bytes;
                }
            }
        }
        catch (MemoryBudgetExceededException)
        {
            await diagnostics.WriteAsync("du: shared memory budget exhausted\n", cancellationToken).ConfigureAwait(false);
            return 1;
        }
        if (_args.Total && output.IsOpen)
            await WriteLineAsync(output, grandTotal, "total"u8.ToArray()).ConfigureAwait(false);
        return hadError || output.Result.IsError ? 1 : 0;

        bool Excluded(ReadOnlySpan<byte> path)
        {
            foreach (var pattern in _exclude)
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
            var result = (await host.ResolvePathsAsync([path.Lookup], FilePathInfoRequest.MetadataWithExactSize,
                FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
            if (result.Error != null || result.Info.Kind == FilePathKind.Missing)
                return await FailAsync(path, result.Error).ConfigureAwait(false);
            return await VisitAsync(path, result.Info.Kind, result.Info.Metadata, depth, followedLinks, ancestors).ConfigureAwait(false);
        }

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
                if (counted.Contains(identity))
                    return new Usage(0, directory);
                // Retain the host's immutable identity and allow for hash table growth.
                memory.Grow(160);
                counted.Add(identity);
            }

            long total = 0;
            long subdirectories = 0;
            if (directory)
            {
                // -l counts sibling aliases but must not disable cycle protection.
                var trackBranch = _args.CountLinks && _links == LinkMode.FollowAll;
                using var branchMemory = trackBranch ? host.MemoryBudget.Reserve(80) : null;
                if (trackBranch)
                {
                    if (metadata?.Identity is { } key && ancestors?.Contains(key) == true)
                        return new Usage(0, true);
                    ancestors = new DirectoryAncestor(ancestors, metadata?.Identity, followedLinks);
                }
                var listing = await host.ListDirectoryAsync(path.Lookup, DirectoryMetadataRequest.Available,
                    DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, cancellationToken).ConfigureAwait(false);
                if (listing.Error is { } error)
                    return await FailAsync(path, error).ConfigureAwait(false);
                var success = true;
                using var selectionMemory = _exclude.Length > 0 && listing.Entries.Count > 0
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
                    if (follow)
                    {
                        result = await ResolveAndVisitAsync(child, depth + 1, followedLinks + 1, ancestors).ConfigureAwait(false);
                    }
                    else
                    {
                        var info = listing.Metadata?[index];
                        if (!entry.IsDirectory && info?.Size == null)
                        {
                            if (sizes == null || !sizes.TryGetValue(index, out var resolved))
                            {
                                sizes = await DirectorySizeBatch.ResolveAsync(host, path, listing, order, offset,
                                    _links == LinkMode.FollowAll, cancellationToken).ConfigureAwait(false);
                                resolved = sizes[index];
                            }
                            if (resolved.Error is { } failure)
                            {
                                await FailAsync(child, failure).ConfigureAwait(false);
                                success = false;
                                continue;
                            }
                            info = resolved.Info.Kind == FilePathKind.Missing ? null : resolved.Info.Metadata;
                        }
                        result = await VisitAsync(child, entry.Kind, info, depth + 1, followedLinks, ancestors).ConfigureAwait(false);
                    }
                    if (result is not { } childUsage)
                    {
                        success = false;
                        continue;
                    }
                    if (childUsage.Bytes > long.MaxValue - total)
                        return await FailAsync(path, new OperationError("total size exceeds the supported range\n")).ConfigureAwait(false);
                    total += childUsage.Bytes;
                    if (childUsage.IsDirectory)
                        subdirectories += childUsage.Bytes;
                }
                if (!success)
                    return null;
            }
            else
            {
                // A listed child can disappear before the fallback metadata request.
                total = metadata?.GetRequiredSize() ?? 0;
            }

            var displayed = _args.SeparateDirectories ? total - subdirectories : total;
            if (output.IsOpen && _threshold.Includes(displayed) && (depth == 0 ||
                    (!_args.Summary && (directory || _args.All) && ShouldEmitAtDepth(depth))))
                await WriteLineAsync(output, displayed, path.Display).ConfigureAwait(false);
            // The grand total includes every file even with -S and hidden directory rows.
            return new Usage(total, directory);
        }
    }

    private bool ShouldEmitAtDepth(int depth) => _args.MaxDepth is null || depth <= _args.MaxDepth.Value;

    private async Task WriteLineAsync(
        ShellOutputBuffer output,
        long size,
        ReadOnlyMemory<byte> path)
    {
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
        await output.WriteAsync(path).ConfigureAwait(false);
        await output.WriteByteAsync(_args.Null ? (byte)0 : (byte)'\n').ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
    }
}
