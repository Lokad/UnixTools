using System.Text;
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
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var status = 0;
        var showHeaders = _args.Recursive || _paths.Length > 1;
        var wroteOutput = false;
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
                : _indicators == Indicators.Classify || _order == Order.Time && (_paths.Length > 1 || _args.IncludeDot)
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
                        var reason = result.Error?.MessageWithoutTerminator ?? "No such file or directory";
                        var message = $"ls: cannot access {UnixPathFormatting.Quote(path.Display)}: {reason}\n";
                        await diagnostics.WriteAsync(Utf8Text.Encode(message), output, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    operands.Add(new Operand(path, result.Info, start + index));
                }
            }

            operands.SortWithCancellation(CompareOperands, cancellationToken);
            foreach (var operand in operands)
            {
                if (!output.IsOpen)
                    break;
                cancellationToken.ThrowIfCancellationRequested();
                if (operand.Info.Kind == FilePathKind.Directory && !_args.DirectoryAsEntry)
                    await WriteDirectoriesAsync(operand).ConfigureAwait(false);
                else
                {
                    await output.WriteAsync(FormatEntry(operand.Path.Display, operand.Info.Kind, operand.Metadata))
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

        async Task WriteDirectoriesAsync(Operand root)
        {
            var needsAllMetadata = _args.LongFormat || _order is Order.Size or Order.Time;
            var needsMetadata = needsAllMetadata || _indicators == Indicators.Classify;
            var needsSize = _args.LongFormat || _order == Order.Size;
            // Path headers and stack capacity, including overlap during growth.
            const int PendingDirectoryOverheadBytes = 512;
            const int MaximumCapacityPerEntry = 4;
            using var pendingMemory = new MemoryCapacity(host.MemoryBudget, 0);
            var pending = new Stack<(ResolvedPath Path, FileMetadata Metadata, long MemoryBytes)>();
            pending.Push((root.Path, root.Metadata, 0)); // The caller already owns the operand.
            var listed = new List<DirectoryEntryInfo>();
            while (output.IsOpen && pending.TryPop(out var next))
            {
                await WriteDirectoryAsync(next.Path, next.Metadata).ConfigureAwait(false);
                pendingMemory.Resize(pendingMemory.Bytes - next.MemoryBytes);
                if (pending.Count < pending.EnsureCapacity(0) / MaximumCapacityPerEntry)
                    pending.TrimExcess();
                pendingMemory.TrimExcess();
            }

            async Task WriteDirectoryAsync(ResolvedPath directory, FileMetadata directoryMetadata)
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
                            pending.Push((directory.Child(entry.Entry.Name), entry.Metadata, bytes));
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
                            status = Math.Max(status, 1);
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

    private readonly record struct Operand(ResolvedPath Path, FilePathInfo Info, int Index)
    {
        public FileMetadata Metadata => Info.HasMetadata ? Info.Metadata : default;
    }

    private int CompareOperands(Operand left, Operand right)
    {
        if (!_args.DirectoryAsEntry && (left.Info.Kind == FilePathKind.Directory) != (right.Info.Kind == FilePathKind.Directory))
            return left.Info.Kind == FilePathKind.Directory ? 1 : -1;
        return _order == Order.None
            ? left.Index.CompareTo(right.Index)
            : Compare(left.Path.Display.Span, left.Info.Kind, left.Metadata,
                right.Path.Display.Span, right.Info.Kind, right.Metadata);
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

    /// <summary>Retains one immediate child's name and sort metadata, without copying its full path.</summary>
    private readonly record struct DirectoryEntryInfo(
        DirectoryEntry Entry,
        ReadOnlyMemory<byte> DisplayName,
        FileMetadata Metadata,
        int Index);

    private readonly record struct PendingEntry(DirectoryEntry Entry, ReadOnlyMemory<byte> DisplayName,
        ResolvedPath Path, int Index);
}
