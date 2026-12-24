using System.Diagnostics.CodeAnalysis;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

public sealed partial class Tar
{
    private readonly record struct CreationSettings(TarEntryFormat Format, bool ExplicitFormat, DateTimeOffset? ModificationTime, bool IgnoreFailedRead)
    {
        private const long MaximumOctal = (1L << 33) - 1; // 11 octal digits plus a terminator

        internal static bool FitsUstar(DateTimeOffset time) => time.ToUnixTimeSeconds() is >= 0 and <= MaximumOctal;

        internal bool TryCreateEntry(FileTreeEntry source, ReadOnlyMemory<char> name, [NotNullWhen(true)] out TarEntry? entry)
        {
            var time = ModificationTime ?? source.Metadata.ModifiedAt;
            var type = source.IsDirectory ? TarEntryType.Directory : TarEntryType.RegularFile;
            var path = source.IsDirectory ? string.Concat(name.Span, "/") : name.ToString();
            if (Format == TarEntryFormat.Ustar && (!FitsUstar(time) || !FitsUstarName(path) ||
                !source.IsDirectory && source.Metadata.GetRequiredSize() > MaximumOctal))
            {
                entry = null;
                return false;
            }
            // POSIX pax uses ordinary ustar headers for members needing no extensions.
            // Honor an explicit format even for short portable names and integral timestamps.
            var basic = !ExplicitFormat && path.Length <= 100 && Ascii.IsValid(path) &&
                time.Ticks % TimeSpan.TicksPerSecond == 0 && FitsUstar(time) &&
                (source.IsDirectory || source.Metadata.GetRequiredSize() <= MaximumOctal);
            entry = basic || Format == TarEntryFormat.Ustar ? new UstarTarEntry(type, path) : new PaxTarEntry(type, path);
            entry.ModificationTime = time;
            return true;
        }

        private static bool FitsUstarName(ReadOnlySpan<char> path)
        {
            // The 155-byte prefix and 100-byte name have to split at a slash.
            var bytes = Encoding.UTF8.GetByteCount(path);
            if (bytes <= 100)
                return true;
            if (bytes > 256)
                return false;
            for (var split = path.Length - 2; split > 0; split--)
            {
                if (path[split] != '/')
                    continue;
                var prefix = Encoding.UTF8.GetByteCount(path[..split]);
                if (prefix <= 155)
                    return bytes - prefix - 1 <= 100;
            }
            return false;
        }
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

        // Batch headers, short payloads and padding for named archives. Keep stdout
        // immediate so an early pipe close can stop traversal. BufferedStream can
        // combine two blocks when a write crosses its boundary.
        const int BlockBytes = 20 * 512;
        IMemoryReservation? reservation = null;
        if (_archive != null && !_gzip && !host.MemoryBudget.TryReserve(2 * BlockBytes, out reservation))
            return await ReportAsync("tar: shared memory budget exhausted\n", ct).ConfigureAwait(false);
        using var bufferMemory = reservation;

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

        var creation = new ArchiveCreation(host, "tar", _archive, diagnostics, ct);
        return await creation.WriteAsync(descriptor, GenerateAsync).ConfigureAwait(false);

        async Task<bool> GenerateAsync(Stream output)
        {
            var completed = false;
            try
            {
                Stream? wrapper = _gzip ? new GZipStream(output, CompressionLevel.Optimal, true)
                    : bufferMemory != null ? new BufferedStream(output, BlockBytes) : null;
                try
                {
                    var target = wrapper ?? output;

                    completed = await WriteSourcesAsync(host, groups, diagnostics, creation, () => ValueTask.FromResult<Stream?>(target), null, ct).ConfigureAwait(false);
                    return completed;
                }
                finally
                {
                    if (wrapper is not null)
                        await ResourceCleanup.DisposeAsync(wrapper, operationFailed: !completed).ConfigureAwait(false);
                }
            }
            catch (InvalidOperationException ex)
            {
                await ReportAsync(ex.Message, ct).ConfigureAwait(false);
                return false;
            }
        }

        async Task<int> ReportAsync(string message, CancellationToken token)
        {
            await diagnostics.WriteAsync(message, token).ConfigureAwait(false);
            return 1;
        }
    }

    private async Task<bool> WriteSourcesAsync(IShellHost host, IReadOnlyList<InputGroup> groups,
        ShellDiagnosticWriter diagnostics, ArchiveCreation creation, Func<ValueTask<Stream?>> start, RewriteState? rewrite, CancellationToken ct)
    {
        Stream? target = null;
        TarWriter? writer = null;
        var wroteEntry = false;
        var entriesCompleted = false;
        try
        {
            // Appends validate and copy the original in one pass, before
            // opening any sources. Updates can wait for the first new member.
            if (_mode == Mode.Append)
            {
                target = await start().ConfigureAwait(false);
                if (target == null)
                    return false;
            }
            foreach (var group in groups)
            {
                var members = new ArchiveMemberSelector(group.Paths, group.Directory.Absolute, group.Recursive,
                    _archive?.Absolute, ArchiveMemberNaming.PreserveOccurrences);
                if (!await FileTreeWalker.WalkAsync(host, group.Paths, VisitAsync, SkipAsync, SkipAsync, FileSizeRequest.Exact, _order, ct)
                    .ConfigureAwait(false))
                    return false;

                async Task<FileTreeVisit> VisitAsync(ResolvedPath root, ResolvedPath path, FileTreeEntry entry)
                {
                    var name = ArchiveMemberPath.GetArchiveName(root, entry.Path, group.Directory.Absolute);
                    var stored = rewrite == null ? name : RewriteState.StoredName(root, entry, group.Directory, name);
                    if (!PathResolution.FitsPathLimits(ReadOnlySpan<char>.Empty, stored.Span))
                    {
                        await ReportAsync($"tar: member {PathResolution.PathLimitMessage}\n", ct).ConfigureAwait(false);
                        return FileTreeVisit.Stop;
                    }
                    // Explicit roots were filtered before lookup. Excluded child
                    // directories must not be listed, even for nested glob matches.
                    if (group.Excludes.Count != 0 && entry.Lookup != root.Lookup
                        && group.Excludes.Matches(name.Span, includeAncestors: false, ct))
                        return FileTreeVisit.SkipChildren;
                    var children = group.Recursive ? FileTreeVisit.Continue : FileTreeVisit.SkipChildren;
                    if (entry.IsDirectory && group.Tags.Count > 0)
                    {
                        var selection = await CheckTagsAsync(path).ConfigureAwait(false);
                        if (selection == null)
                            return FileTreeVisit.SkipChildren;
                        children = selection;
                    }
                    if (rewrite != null && rewrite.Skip(entry, stored.Span, ct))
                        return children;
                    if (!await AddEntryAsync(root, entry, members, name, stored).ConfigureAwait(false))
                        return FileTreeVisit.Stop;
                    return children;
                }

                // Null omits the directory itself. A failed probe must not expose
                // its contents. The last matching tag in effect for this root wins.
                async Task<FileTreeVisit?> CheckTagsAsync(ResolvedPath path)
                {
                    for (var index = group.Tags.Count - 1; index >= 0; index--)
                    {
                        ct.ThrowIfCancellationRequested();
                        var tag = group.Tags.Items[index];
                        if (!path.TryChild(tag.Name, FileLinkFollowing.NoFollow, out var marker))
                        {
                            await SkipAsync(path, DirectoryEntry.InvalidName).ConfigureAwait(false);
                            return null;
                        }
                        var keep = group.Recursive && tag.Mode == TagMode.KeepMarker;
                        var result = (await host.ResolvePathsAsync([marker.Lookup],
                            keep ? FilePathInfoRequest.MetadataWithExactSize : FilePathInfoRequest.KindOnly,
                            keep ? FileSnapshotRequest.Capture : FileSnapshotRequest.None, ct).ConfigureAwait(false))[0];
                        if (result.Error is { } error)
                        {
                            if (error.Kind == OperationErrorKind.NotFound)
                                continue;
                            await SkipAsync(marker, error).ConfigureAwait(false);
                            return null;
                        }
                        if (result.Info.Kind == FilePathKind.Missing)
                            continue;
                        if (tag.Mode == TagMode.OmitDirectory)
                            return null;
                        return keep ? FileTreeVisit.Only(marker, result) : FileTreeVisit.SkipChildren;
                    }
                    return group.Recursive ? FileTreeVisit.Continue : FileTreeVisit.SkipChildren;
                }
            }

            async Task<bool> SkipAsync(ResolvedPath path, OperationError error)
            {
                if (!_creation.IgnoreFailedRead || error.Kind is not (OperationErrorKind.NotFound
                    or OperationErrorKind.PermissionDenied or OperationErrorKind.NotDirectory))
                    creation.Incomplete = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tar", path.Display, error), ct)
                    .ConfigureAwait(false);
                return true;
            }

            // TarWriter emits nothing without entries, including when '.' is empty.
            // An empty TAR needs two 512-byte zero records.
            if (!wroteEntry && (rewrite == null || rewrite.NeedsOutput))
            {
                target ??= await start().ConfigureAwait(false);
                if (target == null)
                    return false;
                await target.WriteAsync(new byte[2 * 512], ct).ConfigureAwait(false);
            }
            entriesCompleted = true;
        }
        finally
        {
            if (writer != null)
                await ResourceCleanup.DisposeAsync(writer, operationFailed: !entriesCompleted).ConfigureAwait(false);
        }
        return true;

        async Task<bool> AddEntryAsync(ResolvedPath root, FileTreeEntry entry,
            ArchiveMemberSelector members, ReadOnlyMemory<char> canonical, ReadOnlyMemory<char> name)
        {
            var selection = await members.SelectAsync(host, root, entry, canonical, ct).ConfigureAwait(false);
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

            if (!_creation.TryCreateEntry(entry, name, out var written))
            {
                creation.Incomplete = true;
                await ReportAsync($"tar: {name}: cannot represent member in {_creation.Format} format\n", ct)
                    .ConfigureAwait(false);
                return true;
            }
            if (target == null)
            {
                target = await start().ConfigureAwait(false);
                if (target == null)
                    return false;
            }
            writer ??= new TarWriter(target, _creation.Format, leaveOpen: true);
            if (entry.IsDirectory)
                await writer.WriteEntryAsync(written, ct).ConfigureAwait(false);
            else
            {
                var result = await creation.CopyAsync(root, entry, async source =>
                {
                    using var input = new LengthAwareReadStream(source, entry.Metadata.GetRequiredSize());
                    written.DataStream = input;
                    await writer.WriteEntryAsync(written, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
                if (result is ArchiveInputResult.Unavailable or ArchiveInputResult.OpenFailed)
                {
                    if (!_creation.IgnoreFailedRead || result == ArchiveInputResult.OpenFailed)
                        creation.Incomplete = true;
                    return true;
                }
                if (result == ArchiveInputResult.Failed)
                    return false;
            }

            wroteEntry = true;
            if (rewrite != null)
                rewrite.Changed = true;
            var report = await ReportEntryAsync(host, diagnostics, written, ct).ConfigureAwait(false);
            return report.CanAcceptMore;
        }

        ValueTask<DescriptorWriteResult> ReportAsync(string message, CancellationToken token) =>
            diagnostics.WriteAsync(message, token);
    }
}
