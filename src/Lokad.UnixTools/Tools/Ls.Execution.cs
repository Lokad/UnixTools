using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

public sealed partial class Ls
{
    /// <summary>
    /// Executes the ls tool using the provided host.
    /// </summary>
    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken) =>
        ExecuteAsync(host, TimeProvider.System, cancellationToken);

    internal async Task<int> ExecuteAsync(IShellHost host, TimeProvider clock, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var status = 0;
        var now = _timeStyle == null ? default : clock.GetUtcNow();
        var showHeaders = _args.Recursive || _paths.Length > 1;
        var wroteOutput = false;
        var followTraversal = _links == LinkMode.FollowAll && _args.Recursive && !_args.DirectoryAsEntry;
        var groupDirectories = _args.DirectoriesFirst && _order != Order.None;
        try
        {
            // Files precede all directory listings. Only retain operand metadata while
            // determining their global order, never prefetch a directory's contents.
            const int batchSize = 256;
            const int bytesPerOperand = 512; // Operand, lookup, and overlapping resolution result.
            using var memory = new MemoryCapacity(host.MemoryBudget,
                _paths.Length == 1 ? 0 : (long)_paths.Length * bytesPerOperand);
            var operands = new List<Operand>(_paths.Length);
            var request = _args.LongFormat || _order == Order.Size && (_paths.Length > 1 || _args.IncludeDot)
                ? FilePathInfoRequest.MetadataWithExactSize
                : followTraversal || _indicators == Indicators.Classify || _order == Order.Time && (_paths.Length > 1 || _args.IncludeDot)
                    ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly;
            for (var start = 0; start < _paths.Length && output.IsOpen; start += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var lookups = new FilePathLookup[Math.Min(batchSize, _paths.Length - start)];
                for (var index = 0; index < lookups.Length; index++)
                    lookups[index] = _paths[start + index].Lookup;
                var results = await host.ResolvePathsAsync(lookups, request, FileSnapshotRequest.None, cancellationToken)
                    .ConfigureAwait(false);
                for (var index = 0; index < results.Count && output.IsOpen; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var path = _paths[start + index];
                    var result = results[index];
                    if (result.Error != null || result.Info.Kind == FilePathKind.Missing)
                    {
                        status = 2;
                        await CannotAccessAsync(path, result.Error).ConfigureAwait(false);
                        continue;
                    }
                    operands.Add(new Operand(path, result.Info, start + index));
                }
            }

            if (_links == LinkMode.FollowRootDirectories || _links == LinkMode.Physical && groupDirectories)
            {
                await ResolveDirectoryLinksAsync(operands, _links == LinkMode.Physical ? FilePathInfoRequest.KindOnly : request,
                    static operand => operand.Info.Kind == FilePathKind.SymbolicLink ? operand.Path.WithLinkFollowing(FileLinkFollowing.Follow) : null,
                    (operand, target, info) => _links == LinkMode.Physical
                        ? operand with { DirectoryLink = true }
                        : new Operand(target, info, operand.Index)).ConfigureAwait(false);
            }
            if (NeedsWidths)
            {
                for (var index = 0; index < operands.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var operand = operands[index];
                    operands[index] = operand with { Label = Measure(operand.Path.Display, memory) };
                }
            }
            operands.SortWithCancellation(CompareOperands, cancellationToken);
            var firstDirectory = 0;
            if (MultiEntry)
            {
                while (firstDirectory < operands.Count
                    && (_args.DirectoryAsEntry || operands[firstDirectory].Info.Kind != FilePathKind.Directory))
                    firstDirectory++;
                await WriteRowsAsync(output, firstDirectory, index =>
                {
                    var item = operands[index];
                    return new Cell(item.Label, Indicator(item.Info.Kind, item.Metadata.EffectiveAccess));
                }, host.MemoryBudget, cancellationToken).ConfigureAwait(false);
                if (firstDirectory != 0)
                {
                    await output.FlushAsync().ConfigureAwait(false);
                    wroteOutput = true;
                }
            }
            for (var index = firstDirectory; index < operands.Count; index++)
            {
                var operand = operands[index];
                if (!output.IsOpen)
                    break;
                cancellationToken.ThrowIfCancellationRequested();
                if (operand.Info.Kind == FilePathKind.Directory && !_args.DirectoryAsEntry)
                    await WriteDirectoriesAsync(operand).ConfigureAwait(false);
                else
                {
                    await output.WriteAsync(FormatEntry(NeedsWidths ? operand.Label.Bytes : Display(operand.Path.Display), operand.Info.Kind, operand.Metadata, now))
                        .ConfigureAwait(false);
                    await output.FlushAsync().ConfigureAwait(false);
                    wroteOutput = true;
                }
            }
        }
        catch (MemoryBudgetExceededException)
        {
            await diagnostics.WriteAsync("ls: shared memory budget exhausted\n", cancellationToken).ConfigureAwait(false);
            return Math.Max(1, status);
        }

        if (output.Result.IsError)
        {
            await diagnostics.ReportOutputFailureAsync("ls", _stdOut, output.Result, cancellationToken).ConfigureAwait(false);
            status = Math.Max(status, 1);
        }
        return status;

        async ValueTask CannotAccessAsync(ResolvedPath path, OperationError? error)
        {
            var reason = error?.MessageWithoutTerminator ?? "No such file or directory";
            var message = $"ls: cannot access {UnixPathFormatting.Quote(path.Display)}: {reason}\n";
            await diagnostics.WriteAsync(Utf8Text.Encode(message), output, cancellationToken).ConfigureAwait(false);
        }

        // Conditional dereference is best effort. A dangling link remains visible as
        // a link, and grouping alone never changes the rendered kind or traversal.
        async Task ResolveDirectoryLinksAsync<T>(List<T> entries, FilePathInfoRequest request,
            Func<T, ResolvedPath?> targetOf, Func<T, ResolvedPath, FilePathInfo, T> directoryLink)
        {
            var batch = new List<(int Index, ResolvedPath Path)>();
            for (var index = 0; index < entries.Count && output.IsOpen;)
            {
                while (index < entries.Count && batch.Count < 256)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (targetOf(entries[index]) is { } path)
                        batch.Add((index, path));
                    index++;
                }
                if (batch.Count == 0)
                    break;
                var results = await host.ResolvePathsAsync(batch.Select(item => item.Path.Lookup).ToArray(),
                    request, FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false);
                for (var i = 0; i < batch.Count; i++)
                {
                    if (results[i].Error != null || results[i].Info.Kind != FilePathKind.Directory)
                        continue;
                    var (entryIndex, path) = batch[i];
                    entries[entryIndex] = directoryLink(entries[entryIndex], path, results[i].Info);
                }
                batch.Clear();
            }
        }

        async Task WriteDirectoriesAsync(Operand root)
        {
            var needsAllMetadata = _args.LongFormat || _order is Order.Size or Order.Time;
            var needsMetadata = followTraversal || needsAllMetadata || _indicators == Indicators.Classify;
            var needsSize = _args.LongFormat || _order == Order.Size;
            // Path headers and stack capacity, including overlap during growth.
            const int PendingDirectoryOverheadBytes = 512;
            const int MaximumCapacityPerEntry = 4;
            using var pendingMemory = new MemoryCapacity(host.MemoryBudget, 0);
            var pending = new Stack<PendingDirectory>();
            pending.Push(new PendingDirectory(root.Path, root.Metadata,
                followTraversal ? DirectoryAncestor.Root(root.Info) : null, 0));
            var listed = new List<DirectoryEntryInfo>();
            while (output.IsOpen && pending.TryPop(out var next))
            {
                if (followTraversal && next.Ancestors == null)
                {
                    status = 2;
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", next.Path.Display,
                        new OperationError("not listing already-listed directory\n")), output, cancellationToken).ConfigureAwait(false);
                }
                else
                    await WriteDirectoryAsync(next.Path, next.Metadata, next.Ancestors).ConfigureAwait(false);
                pendingMemory.Resize(pendingMemory.Bytes - next.MemoryBytes);
                if (pending.Count < pending.EnsureCapacity(0) / MaximumCapacityPerEntry)
                    pending.TrimExcess();
                pendingMemory.TrimExcess();
            }

            // Listings may already be ordered. Check after any delayed metadata lookups.
            void SortIfNeeded<T>(List<T> entries, Comparison<T> compare)
            {
                for (var index = 1; index < entries.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (compare(entries[index - 1], entries[index]) <= 0)
                        continue;
                    entries.SortWithCancellation(compare, cancellationToken);
                    break;
                }
            }

            async Task WriteDirectoryAsync(ResolvedPath directory, FileMetadata directoryMetadata, DirectoryAncestor? ancestors)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (showHeaders)
                {
                    if (wroteOutput)
                        await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                    await output.WriteAsync(FormatHeader(directory.Display)).ConfigureAwait(false);
                    await output.FlushAsync().ConfigureAwait(false);
                    if (!output.IsOpen)
                        return;
                }
                wroteOutput = true;

                var listing = await host.ListDirectoryAsync(directory.Lookup,
                    needsMetadata ? DirectoryMetadataRequest.Available : DirectoryMetadataRequest.None,
                    DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, cancellationToken).ConfigureAwait(false);
                if (listing.Error is { } error)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", directory.Display, error), output, cancellationToken)
                        .ConfigureAwait(false);
                    status = Math.Max(status, 1);
                    if (!listing.HasListing || !output.IsOpen)
                        return;
                }
                // Single-column names need no per-entry metadata, layout labels or traversal state.
                var namesOnly = !needsMetadata && !groupDirectories && !_args.Recursive &&
                    !NeedsWidths && _indicators == Indicators.None;
                var capacity = namesOnly ? checked(listing.Entries.Count + (_args.IncludeDot ? 2 : 0)) : 0;
                using var nameMemory = new MemoryCapacity(host.MemoryBudget, 16L * capacity);
                var names = namesOnly ? new List<ReadOnlyMemory<byte>>(capacity) : null;
                var metadataEntries = new List<PendingEntry>();
                for (var index = _args.IncludeDot ? -2 : 0; output.IsOpen && index < listing.Entries.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DirectoryEntry entry;
                    FileMetadata? metadata = null;
                    if (index < 0)
                    {
                        entry = new DirectoryEntry(index == -2 ? "." : "..", FilePathKind.Directory);
                        if (index == -2)
                            metadata = directoryMetadata;
                    }
                    else
                    {
                        entry = listing.Entries[index];
                        if (entry.IsDot)
                            continue;
                        if (!entry.HasValidName)
                        {
                            status = Math.Max(status, 1);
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
                    if (names != null)
                    {
                        names.Add(name);
                        continue;
                    }
                    var follow = _links == LinkMode.FollowAll && entry.Kind == FilePathKind.SymbolicLink &&
                        (needsAllMetadata || _args.Recursive || _indicators != Indicators.None || groupDirectories);
                    var requiresMetadata = needsAllMetadata || followTraversal && entry.IsDirectory ||
                        _indicators == Indicators.Classify && entry.Kind == FilePathKind.File;
                    if (follow || requiresMetadata && (metadata == null || needsSize && !metadata.Value.Size.HasValue))
                    {
                        var child = entry.IsDot
                            ? PathResolution.ResolveReadArgument(directory.Lookup.Path.TrimEnd('/') + "/" + entry.Name, ShellPath.Root)
                            : directory.Child(entry.Name, follow ? FileLinkFollowing.Follow : FileLinkFollowing.NoFollow);
                        if (follow && ancestors is { FollowedLinks: >= DirectoryAncestor.MaximumFollowedLinks })
                        {
                            status = Math.Max(status, 1);
                            await CannotAccessAsync(child, new OperationError("Too many levels of symbolic links\n")).ConfigureAwait(false);
                            listed.Add(new DirectoryEntryInfo(entry, name, UnavailableMetadata, index));
                            continue;
                        }
                        metadataEntries.Add(new PendingEntry(entry, name, child, index, follow));
                        if (metadataEntries.Count == 256)
                            await LoadMetadataAsync().ConfigureAwait(false);
                    }
                    else
                        listed.Add(new DirectoryEntryInfo(entry, name, metadata.GetValueOrDefault(), index));
                }
                if (names != null)
                {
                    if (_order != Order.None)
                        SortIfNeeded(names, (left, right) =>
                            Compare(left.Span, false, default, 0, right.Span, false, default, 0));

                    foreach (var name in names)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!output.IsOpen)
                            break;
                        var display = Display(name);
                        var terminator = _args.Zero ? (byte)0 : (byte)'\n';
                        if (!output.TryWriteRecord(display.Span, terminator))
                            await output.WriteAsync(ByteLines.AppendTerminator(display, terminator)).ConfigureAwait(false);
                    }
                    await output.FlushAsync().ConfigureAwait(false);
                    return;
                }
                if (output.IsOpen && metadataEntries.Count > 0)
                    await LoadMetadataAsync().ConfigureAwait(false);

                if (groupDirectories && _links != LinkMode.FollowAll)
                {
                    await ResolveDirectoryLinksAsync(listed, FilePathInfoRequest.KindOnly,
                        item => item.Kind == FilePathKind.SymbolicLink ? directory.Child(item.Entry.Name) : null,
                        static (item, _, _) => item with { DirectoryLink = true }).ConfigureAwait(false);
                }
                using var labels = new MemoryCapacity(host.MemoryBudget, 0);
                if (NeedsWidths)
                {
                    for (var index = 0; index < listed.Count; index++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = listed[index];
                        listed[index] = entry with { Label = Measure(entry.DisplayName, labels) };
                    }
                }
                SortIfNeeded(listed, CompareEntries);

                if (MultiEntry)
                {
                    await WriteRowsAsync(output, listed.Count, index =>
                    {
                        var item = listed[index];
                        return new Cell(item.Label, Indicator(item.Kind, item.Metadata.EffectiveAccess));
                    }, host.MemoryBudget, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    foreach (var entry in listed)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!output.IsOpen)
                            break;
                        var display = NeedsWidths ? entry.Label.Bytes : Display(entry.DisplayName);
                        if (!_args.LongFormat && _indicators == Indicators.None &&
                            output.TryWriteRecord(display.Span, _args.Zero ? (byte)0 : (byte)'\n'))
                            continue;
                        await output.WriteAsync(FormatEntry(display, entry.Kind, entry.Metadata, now)).ConfigureAwait(false);
                    }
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
                        if (entry.Kind == FilePathKind.Directory && !entry.Entry.IsDot)
                        {
                            var bytes = PendingDirectoryOverheadBytes + directory.EstimateMemoryBytes(
                                checked(entry.DisplayName.Length + 1));
                            pendingMemory.Grow(bytes);
                            var policy = entry.Entry.Kind == FilePathKind.SymbolicLink
                                ? FileLinkFollowing.Follow : FileLinkFollowing.NoFollow;
                            var branch = ancestors?.Descend(entry.Entry, new FilePathInfo(entry.Kind, entry.Metadata));
                            pending.Push(new PendingDirectory(directory.Child(entry.Entry.Name, policy),
                                entry.Metadata, branch, bytes));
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
                        if (entry.Follow && (results[i].Error != null || results[i].Info.Kind == FilePathKind.Missing))
                        {
                            status = Math.Max(status, 1);
                            await CannotAccessAsync(entry.Path, results[i].Error).ConfigureAwait(false);
                            listed.Add(new DirectoryEntryInfo(entry.Entry, entry.DisplayName, UnavailableMetadata, entry.Index));
                            continue;
                        }
                        if (results[i].Error is { } metadataError)
                        {
                            status = Math.Max(status, 1);
                            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("ls", entry.Path.Display, metadataError),
                                output, cancellationToken).ConfigureAwait(false);
                            continue;
                        }
                        var info = results[i].Info;
                        // Keep listed entries visible with zero/default metadata if they disappear.
                        var metadata = info.Kind == FilePathKind.Missing ? UnavailableMetadata : info.Metadata;
                        listed.Add(new DirectoryEntryInfo(entry.Entry, entry.DisplayName, metadata, entry.Index)
                        {
                            Kind = entry.Follow ? info.Kind : entry.Entry.Kind
                        });
                    }
                    metadataEntries.Clear();
                }
            }
        }
    }

    private static FileMetadata UnavailableMetadata => new(0, default, FileAccessRights.None, null, null, null, null, null);

    private readonly record struct PendingDirectory(ResolvedPath Path, FileMetadata Metadata,
        DirectoryAncestor? Ancestors, long MemoryBytes);

    private readonly record struct Operand(ResolvedPath Path, FilePathInfo Info, int Index)
    {
        public Label Label { get; init; }
        public bool DirectoryLink { get; init; }
        public bool GroupAsDirectory => DirectoryLink || Info.Kind == FilePathKind.Directory;
        public FileMetadata Metadata => Info.HasMetadata ? Info.Metadata : default;
    }

    private int CompareOperands(Operand left, Operand right)
    {
        if (!_args.DirectoryAsEntry && (left.Info.Kind == FilePathKind.Directory) != (right.Info.Kind == FilePathKind.Directory))
            return left.Info.Kind == FilePathKind.Directory ? 1 : -1;
        return _order == Order.None
            ? left.Index.CompareTo(right.Index)
            : Compare(left.Path.Display.Span, left.GroupAsDirectory, left.Metadata, left.Label.Width,
                right.Path.Display.Span, right.GroupAsDirectory, right.Metadata, right.Label.Width);
    }

    private bool Ignored(ReadOnlySpan<byte> name, CancellationToken token)
    {
        if (_args.IgnoreBackups && name[^1] == (byte)'~')
            return true;
        foreach (var pattern in _ignore)
            if ((name[0] != '.' || pattern.StartsWithDot) && pattern.IsMatch(name, token))
                return true;
        return false;
    }

    private int CompareEntries(DirectoryEntryInfo left, DirectoryEntryInfo right) => _order == Order.None
        ? left.Index.CompareTo(right.Index)
        : Compare(left.DisplayName.Span, left.GroupAsDirectory, left.Metadata, left.Label.Width, right.DisplayName.Span, right.GroupAsDirectory, right.Metadata, right.Label.Width);

    private int Compare(ReadOnlySpan<byte> left, bool leftDirectory, in FileMetadata leftMetadata, int leftWidth,
        ReadOnlySpan<byte> right, bool rightDirectory, in FileMetadata rightMetadata, int rightWidth)
    {
        if (_args.DirectoriesFirst && leftDirectory != rightDirectory)
            return leftDirectory ? -1 : 1;
        var result = _order switch
        {
            Order.Width => leftWidth.CompareTo(rightWidth),
            Order.Time => Nullable.Compare(_timeField.Select(rightMetadata), _timeField.Select(leftMetadata)),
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

    private ReadOnlyMemory<byte> FormatEntry(ReadOnlyMemory<byte> displayName, FilePathKind kind, FileMetadata metadata,
        DateTimeOffset now)
    {
        var indicator = Indicator(kind, metadata.EffectiveAccess);
        var length = displayName.Length + (indicator == 0 ? 1 : 2);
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
                timestamp = Utf8Text.Encode(_timeField.Select(metadata) is { } time ? _timeStyle.Format(time, now) : "-");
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
        displayName.CopyTo(buffer.AsMemory(offset));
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
        var display = Display(path);
        var buffer = new byte[display.Length + 2];
        display.CopyTo(buffer);
        buffer[^2] = (byte)':';
        buffer[^1] = (byte)'\n';
        return buffer;
    }

    private ReadOnlyMemory<byte> Display(ReadOnlyMemory<byte> value) =>
        UnixPathFormatting.ListingName(value, _presentation.Style, _presentation.HideControls);

    /// <summary>Retains one immediate child's name and sort metadata, without copying its full path.</summary>
    private readonly record struct DirectoryEntryInfo(
        DirectoryEntry Entry,
        ReadOnlyMemory<byte> DisplayName,
        FileMetadata Metadata,
        int Index)
    {
        public FilePathKind Kind { get; init; } = Entry.Kind;
        public Label Label { get; init; }
        public bool DirectoryLink { get; init; }
        public bool GroupAsDirectory => DirectoryLink || Kind == FilePathKind.Directory;
    }

    private readonly record struct PendingEntry(DirectoryEntry Entry, ReadOnlyMemory<byte> DisplayName,
        ResolvedPath Path, int Index, bool Follow);
}
