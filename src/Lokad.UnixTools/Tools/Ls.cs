using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Lists directory entries.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record LsArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Long format.", Short = 'l', AllowRepeated = true)] public bool LongFormat { get; init; }
    [Argument("List directories themselves, not their contents.", Short = 'd', Long = "directory", AllowRepeated = true)] public bool DirectoryAsEntry { get; init; }
    [Argument("Include hidden entries.", Short = 'a', Long = "all", AllowRepeated = true)] public bool IncludeDot { get; init; }
    [Argument("Include hidden entries, excluding '.' and '..'.", Short = 'A', Long = "almost-all", AllowRepeated = true)] public bool AlmostAll { get; init; }
    [Argument("Human-readable sizes.", Short = 'h', Long = "human-readable", AllowRepeated = true)] public bool HumanSize { get; init; }
    [Argument("Sort by modification time.", Short = 't', AllowRepeated = true)] public bool SortTime { get; init; }
    [Argument("Reverse sort.", Short = 'r', Long = "reverse", AllowRepeated = true)] public bool Reverse { get; init; }
    [Argument("Sort by size.", Short = 'S', AllowRepeated = true)] public bool SortSize { get; init; }
    [Argument("One entry per line (ignored).", Short = '1', AllowRepeated = true)] public bool OnePerLine { get; init; }
    [Argument("Recursive listing.", Short = 'R', Long = "recursive", AllowRepeated = true)] public bool Recursive { get; init; }
    [Argument("Escape nongraphic characters.", Short = 'b', Long = "escape", AllowRepeated = true)] public bool EscapeNames { get; init; }
    [Argument("Sort by version.", Short = 'v', AllowRepeated = true)] public bool SortVersion { get; init; }
    [Argument("Sort by extension.", Short = 'X', AllowRepeated = true)] public bool SortExtension { get; init; }
    [Argument("Keep directory order.", Short = 'U', AllowRepeated = true)] public bool Unsorted { get; init; }
    [Argument("Sort by name, time, size, extension, version or none.", Long = "sort", ConsumeNextValueVerbatim = true)]
    public string? Sort { get; init; }
    [Argument("Group directories before files.", Long = "group-directories-first", AllowRepeated = true)]
    public bool DirectoriesFirst { get; init; }
    [Argument("Ignore matching directory entries.", Short = 'I', Long = "ignore", ConsumeNextValueVerbatim = true)]
    public string[] Ignore { get; init; } = [];
    [Argument("Append / to directories.", Short = 'p', AllowRepeated = true)] public bool Slash { get; init; }
    [Argument("Append a type indicator.", Short = 'F', AllowRepeated = true)] public bool Classify { get; init; }
    [Argument("Append a type indicator (always, never or auto).", Long = "classify")]
    public IReadOnlyList<OptionalValue<string>> Classification { get; init; } = [];
    [Argument("Append type indicators except *.", Long = "file-type", AllowRepeated = true)]
    public bool FileType { get; init; }
    [Argument("Type indicators (none, slash, file-type or classify).", Long = "indicator-style", ConsumeNextValueVerbatim = true)]
    public string? IndicatorStyle { get; init; }
    [Argument("Print names literally.", Short = 'N', Long = "literal", AllowRepeated = true)]
    public bool Literal { get; init; }
    [Argument("Use NUL terminators and literal names.", Long = "zero", AllowRepeated = true)]
    public bool Zero { get; init; }
    [Argument("Color policy (accepted without terminal styling).", Long = "color")]
    public IReadOnlyList<OptionalValue<string>> ColorModes { get; init; } = [];
    public string? Color
    {
        get => field ?? (ColorModes.Count == 0 ? null : ColorModes[^1].TryGetValue(out var value) ? value : "always");
        init;
    }
    [Argument("Timestamp style.", Long = "time-style")] public string? TimeStyle { get; init; }
    [Argument("Long format with full timestamps (like -l --time-style=full-iso).", Long = "full-time", AllowRepeated = true)]
    public bool FullTime { get; init; }
    [Argument("Paths to list.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary>Lists operands and directory entries in the selected order.</summary>
public sealed partial class Ls : IShellTool
{
    private enum Order { Name, Time, Size, Extension, Version, None }
    private enum Indicators { None, Slash, FileType, Classify }

    private readonly ResolvedPath[] _paths;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly LsArgs _args;
    private readonly LsTimeStyle? _timeStyle;
    private readonly Order _order;
    private readonly Indicators _indicators;
    private readonly FileNamePattern[] _ignore;

    private Ls(CommandInvocation invocation, LsArgs args, LsTimeStyle? timeStyle, Order order, Indicators indicators)
    {
        _paths = args.Paths.Length == 0 ? [PathResolution.ResolveReadArgument(".", invocation.CurrentDirectory)]
            : args.Paths.Select(p => PathResolution.ResolveReadArgument(p.Raw, invocation.CurrentDirectory)).ToArray();
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _args = args;
        _timeStyle = timeStyle;
        _order = order;
        _indicators = indicators;
        _ignore = args.Ignore.Select(value => new FileNamePattern(value, false)).ToArray();
    }

    /// <summary>Parses ls arguments, returning null for another command.</summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsLsName(invocation.CommandName))
            return null;
        if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
            return new Error(decodeError, invocation, 2);

        var order = Order.Name;
        var indicators = Indicators.None;
        var includeDot = false;
        var escape = false;
        LsArgs args;
        try
        {
            var tokens = TextToolIO.TokenizeArguments<LsArgs>(textArguments);
            if (Parser.IsHelpRequested<LsArgs>(tokens))
                return TextToolHelp.FromArguments<LsArgs>("ls", invocation.StdOut, failureExitCode: 1);
            var expanded = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                expanded.Add(token);
                switch (token)
                {
                    case ShortArgSet flags:
                        foreach (var flag in flags.Options)
                        {
                            switch (flag)
                            {
                                case 't': order = Order.Time; break;
                                case 'S': order = Order.Size; break;
                                case 'v': order = Order.Version; break;
                                case 'X': order = Order.Extension; break;
                                case 'U': order = Order.None; break;
                                case 'p': indicators = Indicators.Slash; break;
                                case 'F': indicators = Indicators.Classify; break;
                                case 'a': includeDot = true; break;
                                case 'A': includeDot = false; break;
                                case 'b': escape = true; break;
                                case 'N': escape = false; break;
                            }
                        }
                        break;
                    case LongArg flag:
                        switch (flag.Name)
                        {
                            case "all": includeDot = true; break;
                            case "almost-all": includeDot = false; break;
                            case "zero" or "literal": escape = false; break;
                            case "escape": escape = true; break;
                            case "file-type": indicators = Indicators.FileType; break;
                            case "classify": indicators = Indicators.Classify; break;
                            case "full-time": expanded.Add(new LongArgWithValue("time-style", "full-iso")); break;
                        }
                        break;
                    case LongArgWithValue option:
                        switch (option.Name)
                        {
                            case "sort":
                                switch (option.Value)
                                {
                                    case "name": order = Order.Name; break;
                                    case "none": order = Order.None; break;
                                    case "size": order = Order.Size; break;
                                    case "time": order = Order.Time; break;
                                    case "version": order = Order.Version; break;
                                    case "extension": order = Order.Extension; break;
                                    default: return Invalid(option);
                                }
                                break;
                            case "indicator-style":
                                switch (option.Value)
                                {
                                    case "none": indicators = Indicators.None; break;
                                    case "slash": indicators = Indicators.Slash; break;
                                    case "file-type": indicators = Indicators.FileType; break;
                                    case "classify": indicators = Indicators.Classify; break;
                                    default: return Invalid(option);
                                }
                                break;
                            case "color" or "classify":
                                if (option.Value is "always" or "yes" or "force")
                                {
                                    if (option.Name == "classify")
                                        indicators = Indicators.Classify;
                                }
                                else if (option.Value is not ("never" or "no" or "none" or "auto" or "tty" or "if-tty"))
                                    return Invalid(option);
                                break;
                            case "full-time":
                                return new Error(Utf8Text.Encode("ls: option \u0060--full-time\u0060 does not accept a value\n"), invocation, 2);
                        }
                        break;
                }
            }
            args = Parser.ParseTokenized<LsArgs>(new TokenizedArguments(expanded));
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"ls: {ex.Message}\n"), invocation, 2);
        }

        args = args with { LongFormat = args.LongFormat || args.FullTime, IncludeDot = includeDot, EscapeNames = escape };
        if (!TryParseTimeStyle(args.LongFormat ? args.TimeStyle : null, out var timeStyle, out var error))
            return new Error(Utf8Text.Encode(error), invocation, 2);

        return new Ls(invocation, args, timeStyle, order, indicators);

        Error Invalid(LongArgWithValue option) =>
            new(Utf8Text.Encode($"ls: invalid argument '{option.Value}' for '--{option.Name}'\n"), invocation, 1);

        static bool TryParseTimeStyle(string? raw, out LsTimeStyle? timeStyle, out string error)
        {
            timeStyle = null;
            error = string.Empty;
            if (raw == null)
                return true;

            var style = raw.StartsWith("posix-", StringComparison.Ordinal)
                ? raw["posix-".Length..]
                : raw;

            var format = style switch
            {
                "full-iso" => "%Y-%m-%d %H:%M:%S.%N %z",
                "long-iso" => "%Y-%m-%d %H:%M",
                "iso" => "%Y-%m-%d \n%m-%d %H:%M",
                "locale" => "%b %e  %Y\n%b %e %H:%M",
                _ when style.StartsWith("+", StringComparison.Ordinal) => style[1..],
                _ => null
            };

            if (format == null)
            {
                error = $"ls: invalid time style '{raw}'\n";
                return false;
            }

            var newlineIndex = format.IndexOf('\n', StringComparison.Ordinal);
            var nonRecentFormat = newlineIndex < 0
                ? format
                : format[..newlineIndex];
            var recentFormat = newlineIndex < 0
                ? format
                : format[(newlineIndex + 1)..];

            try
            {
                GnuDateFormatting.Validate(nonRecentFormat);
                GnuDateFormatting.Validate(recentFormat);
            }
            catch (GnuDateFormatException ex)
            {
                error = $"ls: {ex.Message}\n";
                return false;
            }

            timeStyle = new LsTimeStyle(nonRecentFormat, recentFormat);
            return true;
        }
    }

    /// <summary>
    /// Executes the ls tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        IReadOnlyList<ResolvedPath> paths = _paths;
        var showHeaders = _args.Recursive && !_args.DirectoryAsEntry;
        var knownPaths = new List<FilePathResolutionResult>();
        if (!_args.DirectoryAsEntry && !_args.Recursive && paths.Count > 1)
        {
            // A directory operand makes every operand receive a header. Look ahead only
            // until that decision is known, retaining metadata rather than directory contents.
            foreach (var path in paths)
            {
                var info = await GetOperandInfoAsync(path).ConfigureAwait(false);
                knownPaths.Add(info);
                if (info.Error is null && info.Info.Kind == FilePathKind.Directory)
                {
                    showHeaders = true;
                    break;
                }
            }
        }

        var hadError = false;
        for (var index = 0; index < paths.Count && output.IsOpen; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = paths[index];
            var result = index < knownPaths.Count
                ? knownPaths[index]
                : await GetOperandInfoAsync(path).ConfigureAwait(false);
            if (result.Error is { } error)
            {
                hadError = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", path.Display, error), output, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }
            var info = result.Info;
            if (showHeaders)
            {
                await output.WriteAsync(FormatHeader(path.Display)).ConfigureAwait(false);
                await output.FlushAsync().ConfigureAwait(false);
                if (!output.IsOpen)
                    break;
            }

            if (info.Kind == FilePathKind.Missing)
            {
                hadError = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", path.Display, null), output, cancellationToken).ConfigureAwait(false);
            }
            else if (info.Kind == FilePathKind.Directory && !_args.DirectoryAsEntry)
            {
                await WriteDirectoriesAsync(path).ConfigureAwait(false);
            }
            else
            {
                await output.WriteAsync(FormatEntry(
                    path.Display, info.Kind, info.HasMetadata ? info.Metadata : default)).ConfigureAwait(false);
            }

            if (showHeaders && index < paths.Count - 1)
                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            // Observe closure or failure before visiting another operand.
            await output.FlushAsync().ConfigureAwait(false);
        }

        if (output.Result.IsError)
        {
            await diagnostics.ReportOutputFailureAsync("ls", _stdOut, output.Result, cancellationToken).ConfigureAwait(false);
            return 1;
        }
        return hadError ? 1 : 0;

        async Task<FilePathResolutionResult> GetOperandInfoAsync(ResolvedPath path) =>
            (await host.ResolvePathsAsync([path.Lookup],
                _args.LongFormat ? FilePathInfoRequest.MetadataWithExactSize
                    : _indicators == Indicators.Classify ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly,
                FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];

        async Task WriteDirectoriesAsync(ResolvedPath root)
        {
            var needsAllMetadata = _args.LongFormat || _order is Order.Size or Order.Time;
            var needsMetadata = needsAllMetadata || _indicators == Indicators.Classify;
            var needsSize = _args.LongFormat || _order == Order.Size;
            // Path headers and stack capacity, including overlap during growth.
            const int PendingDirectoryOverheadBytes = 512;
            const int MaximumCapacityPerEntry = 4;
            using var pendingMemory = new MemoryCapacity(host.MemoryBudget, 0);
            var pending = new Stack<(ResolvedPath Path, long MemoryBytes)>();
            pending.Push((root, 0)); // The caller already owns the operand.
            var firstDirectory = true;
            var listed = new List<DirectoryEntryInfo>();
            while (output.IsOpen && pending.TryPop(out var next))
            {
                await WriteDirectoryAsync(next.Path).ConfigureAwait(false);
                pendingMemory.Resize(pendingMemory.Bytes - next.MemoryBytes);
                if (pending.Count < pending.EnsureCapacity(0) / MaximumCapacityPerEntry)
                    pending.TrimExcess();
                pendingMemory.TrimExcess();
            }

            async Task WriteDirectoryAsync(ResolvedPath directory)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!firstDirectory)
                {
                    await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                    await output.WriteAsync(FormatHeader(directory.Display)).ConfigureAwait(false);
                    await output.FlushAsync().ConfigureAwait(false);
                    if (!output.IsOpen)
                        return;
                }
                firstDirectory = false;

                var listing = await host.ListDirectoryAsync(directory.Lookup,
                    needsMetadata ? DirectoryMetadataRequest.Available : DirectoryMetadataRequest.None,
                    DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, cancellationToken).ConfigureAwait(false);
                if (listing.Error is { } error)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", directory.Display, error), output, cancellationToken)
                        .ConfigureAwait(false);
                    hadError = true;
                    if (!listing.HasListing || !output.IsOpen)
                        return;
                }
                var metadataEntries = new List<PendingEntry>();
                for (var index = _args.IncludeDot ? -2 : 0; output.IsOpen && index < listing.Entries.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DirectoryEntry entry;
                    FileMetadata? metadata = null;
                    if (index < 0)
                    {
                        entry = new DirectoryEntry(index == -2 ? "." : "..", FilePathKind.Directory);
                    }
                    else
                    {
                        entry = listing.Entries[index];
                        if (entry.IsDot)
                            continue;
                        if (!entry.HasValidName)
                        {
                            hadError = true;
                            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", directory.Display, DirectoryEntry.InvalidName),
                                output, cancellationToken).ConfigureAwait(false);
                            continue;
                        }
                        if (!_args.IncludeDot && !_args.AlmostAll && entry.Name[0] == '.')
                            continue;
                        metadata = listing.Metadata?[index];
                    }

                    var name = Utf8Text.Encode(entry.Name);
                    if (Ignored(name.Span, cancellationToken))
                        continue;
                    if ((needsAllMetadata || _indicators == Indicators.Classify && entry.Kind == FilePathKind.File) &&
                        (metadata == null || needsSize && !metadata.Value.Size.HasValue))
                    {
                        var child = entry.IsDot
                            ? PathResolution.ResolveReadArgument(directory.Lookup.Path.TrimEnd('/') + "/" + entry.Name, ShellPath.Root)
                            : directory.Child(entry.Name, FileLinkFollowing.NoFollow);
                        metadataEntries.Add(new PendingEntry(entry, name, child, index));
                        if (metadataEntries.Count == 256)
                            await LoadMetadataAsync().ConfigureAwait(false);
                    }
                    else
                        listed.Add(new DirectoryEntryInfo(entry, name, metadata.GetValueOrDefault(), index));
                }
                if (output.IsOpen && metadataEntries.Count > 0)
                    await LoadMetadataAsync().ConfigureAwait(false);

                listed.SortWithCancellation(CompareEntries, cancellationToken);

                foreach (var entry in listed)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!output.IsOpen)
                        break;
                    await output.WriteAsync(FormatEntry(entry.DisplayName, entry.Entry.Kind, entry.Metadata))
                        .ConfigureAwait(false);
                }
                // Publish this directory before loading any descendants.
                await output.FlushAsync().ConfigureAwait(false);

                if (_args.Recursive && output.IsOpen)
                {
                    // Reverse the push order to keep depth-first traversal in display order.
                    // Retain only pending directory paths, never completed subtree listings.
                    for (var index = listed.Count - 1; index >= 0; index--)
                    {
                        var entry = listed[index];
                        if (entry.Entry.IsDirectory && !entry.Entry.IsDot)
                        {
                            var bytes = PendingDirectoryOverheadBytes + directory.EstimateMemoryBytes(
                                checked(Encoding.UTF8.GetByteCount(entry.Entry.Name) + 1));
                            pendingMemory.Grow(bytes);
                            pending.Push((directory.Child(entry.Entry.Name), bytes));
                        }
                    }
                }
                listed.Clear();

                async Task LoadMetadataAsync()
                {
                    var results = await host.ResolvePathsAsync(
                        metadataEntries.Select(entry => entry.Path.Lookup).ToArray(),
                        needsSize ? FilePathInfoRequest.MetadataWithExactSize : FilePathInfoRequest.Metadata, FileSnapshotRequest.None,
                        cancellationToken).ConfigureAwait(false);
                    for (var i = 0; i < metadataEntries.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = metadataEntries[i];
                        if (results[i].Error is { } metadataError)
                        {
                            hadError = true;
                            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", entry.Path.Display, metadataError),
                                output, cancellationToken).ConfigureAwait(false);
                            continue;
                        }
                        var info = results[i].Info;
                        // Keep listed entries visible with zero/default metadata if they disappear.
                        var metadata = info.Kind == FilePathKind.Missing
                            ? new FileMetadata(0, default, FileAccessRights.None, null, null, null, null, null)
                            : info.Metadata;
                        listed.Add(new DirectoryEntryInfo(entry.Entry, entry.DisplayName, metadata, entry.Index));
                    }
                    metadataEntries.Clear();
                }
            }
        }
    }

    private bool Ignored(ReadOnlySpan<byte> name, CancellationToken token)
    {
        foreach (var pattern in _ignore)
            if ((name[0] != '.' || pattern.StartsWithDot) && pattern.IsMatch(name, token))
                return true;
        return false;
    }

    private int CompareEntries(DirectoryEntryInfo left, DirectoryEntryInfo right) => _order == Order.None
        ? left.Index.CompareTo(right.Index)
        : Compare(left.DisplayName.Span, left.Entry.Kind, left.Metadata, right.DisplayName.Span, right.Entry.Kind, right.Metadata);

    private int Compare(ReadOnlySpan<byte> left, FilePathKind leftKind, in FileMetadata leftMetadata,
        ReadOnlySpan<byte> right, FilePathKind rightKind, in FileMetadata rightMetadata)
    {
        if (_args.DirectoriesFirst && (leftKind == FilePathKind.Directory) != (rightKind == FilePathKind.Directory))
            return leftKind == FilePathKind.Directory ? -1 : 1;
        var result = _order switch
        {
            Order.Time => rightMetadata.ModifiedAt.CompareTo(leftMetadata.ModifiedAt),
            Order.Size => rightMetadata.GetRequiredSize().CompareTo(leftMetadata.GetRequiredSize()),
            Order.Extension => ByteMemoryComparer.Compare(Extension(left), Extension(right)),
            Order.Version => VersionOrder.Compare(left, right, false),
            _ => 0
        };
        if (result == 0)
            result = ByteMemoryComparer.Compare(left, right);
        return _args.Reverse ? -result : result;

        static ReadOnlySpan<byte> Extension(ReadOnlySpan<byte> name)
        {
            var dot = name.LastIndexOf((byte)'.');
            return dot < 0 ? default : name[dot..];
        }
    }

    private byte Indicator(FilePathKind kind, FileAccessRights access) => (_indicators, kind) switch
    {
        (Indicators.None, _) => 0,
        (_, FilePathKind.Directory) => (byte)'/',
        (Indicators.Slash, _) => 0,
        (_, FilePathKind.SymbolicLink) => (byte)'@',
        (_, FilePathKind.Socket) => (byte)'=',
        (_, FilePathKind.Fifo) => (byte)'|',
        (Indicators.Classify, FilePathKind.File) when (access & FileAccessRights.Execute) != 0 => (byte)'*',
        _ => 0
    };

    private ReadOnlyMemory<byte> FormatEntry(ReadOnlyMemory<byte> displayName, FilePathKind kind, FileMetadata metadata)
    {
        var indicator = Indicator(kind, metadata.EffectiveAccess);
        var length = GetDisplayLength(displayName.Span) + (indicator == 0 ? 1 : 2);
        ReadOnlyMemory<byte> permission = default, size = default, timestamp = default;
        if (_args.LongFormat)
        {
            permission = Utf8Text.Encode(PermissionFormatting.FormatSymbolic(kind, metadata.EffectiveAccess));
            size = _args.HumanSize
                ? NumberFormatting.FormatScaledSize(metadata.GetRequiredSize(), 1024, "KMGTPE")
                : NumberFormatting.FormatNumber(metadata.GetRequiredSize());
            length += permission.Length + size.Length + 2;
            if (_timeStyle != null)
            {
                timestamp = Utf8Text.Encode(_timeStyle.Format(metadata.ModifiedAt));
                length += timestamp.Length + 1;
            }
        }
        var buffer = new byte[length];
        var offset = 0;
        if (_args.LongFormat)
        {
            AppendColumn(permission);
            AppendColumn(size);
            if (_timeStyle != null)
                AppendColumn(timestamp);
        }
        WriteDisplay(displayName.Span, buffer.AsSpan(offset));
        if (indicator != 0)
            buffer[^2] = indicator;
        buffer[^1] = _args.Zero ? (byte)0 : (byte)'\n';
        return buffer;

        void AppendColumn(ReadOnlyMemory<byte> value)
        {
            value.CopyTo(buffer.AsMemory(offset));
            offset += value.Length;
            buffer[offset++] = (byte)' ';
        }
    }

    /// <summary>
    /// Formats a header line for directory listings.
    /// </summary>
    private ReadOnlyMemory<byte> FormatHeader(ReadOnlyMemory<byte> path)
    {
        var displayPathLength = GetDisplayLength(path.Span);
        var buffer = new byte[displayPathLength + 2];
        WriteDisplay(path.Span, buffer);
        buffer[^2] = (byte)':';
        buffer[^1] = (byte)'\n';
        return buffer;
    }

    private int GetDisplayLength(ReadOnlySpan<byte> value)
    {
        return _args.EscapeNames
            ? UnixPathFormatting.GetEscapedListingPathLength(value)
            : value.Length;
    }

    private void WriteDisplay(ReadOnlySpan<byte> value, Span<byte> destination)
    {
        if (_args.EscapeNames)
        {
            UnixPathFormatting.WriteEscapedListingPath(value, destination);
            return;
        }

        value.CopyTo(destination);
    }

    private sealed record LsTimeStyle(string NonRecentFormat, string RecentFormat)
    {
        public string Format(DateTimeOffset value)
        {
            var format = IsRecent(value) ? RecentFormat : NonRecentFormat;
            return GnuDateFormatting.Format(value, format);

            static bool IsRecent(DateTimeOffset value)
            {
                var now = DateTimeOffset.UtcNow;
                return value <= now && value >= now.AddMonths(-6);
            }
        }
    }

    /// <summary>
    /// Returns true when the invocation name refers to ls.
    /// </summary>
    private static bool IsLsName(string name) => name is "ls" || name.EndsWith("/ls");

    /// <summary>Retains one immediate child's name and sort metadata, without copying its full path.</summary>
    private readonly record struct DirectoryEntryInfo(
        DirectoryEntry Entry,
        ReadOnlyMemory<byte> DisplayName,
        FileMetadata Metadata,
        int Index);

    private readonly record struct PendingEntry(DirectoryEntry Entry, ReadOnlyMemory<byte> DisplayName,
        ResolvedPath Path, int Index);
}
