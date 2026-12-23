using System.Formats.Tar;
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
    private sealed class RewriteState(bool update, MemoryCapacity memory, bool exists)
    {
        private readonly Dictionary<string, Queue<DateTimeOffset>>? _times = update ? new(StringComparer.Ordinal) : null;
        internal bool Changed { get; set; }
        internal bool NeedsOutput => !exists || Changed;
        internal TemporaryOutput? Stage { get; set; }

        internal void Remember(TarEntry entry)
        {
            if (_times == null)
                return;
            var name = entry.Name.TrimEnd('/');
            if (!_times.TryGetValue(name, out var times))
            {
                memory.Grow(256L + 2L * name.Length);
                _times.Add(name, times = new());
            }
            memory.Grow(64);
            times.Enqueue(entry.ModificationTime);
        }

        internal bool Skip(FileTreeEntry entry, ReadOnlySpan<char> name, CancellationToken token)
        {
            if (Stage is { } stage && entry.Path.Equals(stage.Path.Absolute))
                return true;
            if (_times == null || !_times.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out var times))
                return false;
            // Each archived version compares against the first outstanding
            // operand of that spelling. Older versions do not satisfy it.
            while (times.TryDequeue(out var previous))
            {
                token.ThrowIfCancellationRequested();
                if (entry.Metadata.ModifiedAt <= previous)
                    return true;
            }
            return false;
        }

        internal static ReadOnlyMemory<char> StoredName(ResolvedPath root, FileTreeEntry entry,
            ResolvedPath directory, ReadOnlyMemory<char> canonical)
        {
            if (root.Display.Span.StartsWith("/"u8) || canonical.IsEmpty)
                return canonical;
            // Relative lookups are rooted at the -C traversal. Preserve harmless
            // dot prefixes, while keeping parent operands root-relative.
            var offset = directory.Lookup.Path.AsSpan().TrimEnd('/').Length + 1;
            var relative = entry.Lookup.Path.AsMemory(offset);
            foreach (var range in relative.Span.Split('/'))
                if (relative.Span[range] is "..")
                    return canonical;
            return relative[..relative.Span.TrimEnd('/').Length];
        }
    }

    private async Task<int> RewriteAsync(IShellHost host, IReadOnlyList<InputGroup> groups,
        ReadSelection selection, ShellDiagnosticWriter diagnostics, CancellationToken ct)
    {
        if (_archive is not { } archive)
            return await FailAsync("a named archive is required").ConfigureAwait(false);
        var path = archive.WithLinkFollowing(FileLinkFollowing.NoFollow);
        if (await PathResolution.CheckMutationParentAsync(host, path.Lookup, path.Absolute, ct)
                .ConfigureAwait(false) is { } parentError)
            return await FileErrorAsync(parentError).ConfigureAwait(false);
        if (groups.Any(group => group.Paths.Any(source => !source.Absolute.IsRoot &&
                source.Absolute.IsEqualToOrParentOf(path.Absolute))))
            return await FailAsync("archive file is inside an input path").ConfigureAwait(false);
        var resolved = (await host.ResolvePathsAsync([path.Lookup], FilePathInfoRequest.Metadata,
            FileSnapshotRequest.Capture, ct).ConfigureAwait(false))[0];
        if (resolved.Error is { } lookupError)
            return await FileErrorAsync(lookupError).ConfigureAwait(false);
        var exists = resolved.Info.Kind != FilePathKind.Missing;
        if (exists && (resolved.Info.Kind != FilePathKind.File || !resolved.Info.HasMetadata || resolved.File?.Snapshot == null))
            return await FailAsync("updates require a regular archive with a readable snapshot").ConfigureAwait(false);
        if (_mode == Mode.Delete && (!exists || resolved.Info.Metadata.Size == 0))
            return await FailAsync("archive is missing or empty").ConfigureAwait(false);
        if (_mode == Mode.Delete && selection.Requests.Count == 0)
            return 0;

        // The walk happens after creation. An explicit missing input must still
        // be reported, even if its name is a candidate for our staging file.
        bool Reserved(ShellPath candidate)
        {
            foreach (var group in groups)
                foreach (var source in group.Paths)
                {
                    ct.ThrowIfCancellationRequested();
                    if (candidate.IsEqualToOrParentOf(source.Absolute))
                        return true;
                }
            return false;
        }

        var published = false;
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var creation = new ArchiveCreation(host, "tar", path, diagnostics, ct);
        var rewrite = new RewriteState(_mode == Mode.Update, memory, exists);
        const int bufferSize = 32768;
        var hasContent = exists && resolved.Info.Metadata.Size != 0;
        var inspectFirst = hasContent && _mode is Mode.Update or Mode.Delete;
        byte[] buffer = [];
        var originalLength = 0L;
        var removed = new List<(long Start, long End)>();
        try
        {
            memory.Grow(bufferSize + 512 + sizeof(long) * (long)selection.Requests.Count);
            buffer = new byte[bufferSize];
            var result = await creation.WriteAsync(BuildAsync).ConfigureAwait(false);
            if (result != 0 || exists && !rewrite.Changed || rewrite.Stage is not { } temporary)
                return result;

            ct.ThrowIfCancellationRequested();
            if (exists && await TemporaryOutput.ValidateReplacementAsync(host, path.Lookup, resolved.Info.Metadata, ct)
                    .ConfigureAwait(false) is { } changed)
                return await FileErrorAsync(changed).ConfigureAwait(false);
            if (await temporary.VerifyAsync(host, ct).ConfigureAwait(false) is { } stageError)
                return await FileErrorAsync(stageError).ConfigureAwait(false);
            var rename = await host.RenameEntryAsync(temporary.Path.Lookup.EntryPath, path.Lookup.EntryPath,
                exists ? FileOverwriteMode.ReplaceExisting : FileOverwriteMode.RequireNewDestination, ct).ConfigureAwait(false);
            if (rename is { } error)
                return await FileErrorAsync(error.Error).ConfigureAwait(false);
            published = true;
            return 0;
        }
        catch (Exception ex) when (ex is MemoryBudgetExceededException or ByteMemoryBuilder.LimitExceededException)
        {
            return await FailAsync("shared memory budget exhausted").ConfigureAwait(false);
        }
        finally
        {
            if (!published && rewrite.Stage is { } pending)
                await pending.DiscardAsync(host, diagnostics, "tar", ct).ConfigureAwait(false);
        }

        async Task<bool> BuildAsync()
        {
            // Validate the captured archive before any staging for update and
            // delete. A failed selection and an unchanged update need no writes.
            if (inspectFirst)
            {
                if (!await ReadOriginalAsync(null).ConfigureAwait(false))
                    return false;
                if (creation.Incomplete)
                    return true; // ArchiveCreation reports the missing requests with status 2.
            }
            return await WriteSourcesAsync(host, groups, diagnostics, creation, StartAsync, rewrite, ct).ConfigureAwait(false);
        }

        async ValueTask<Stream?> StartAsync()
        {
            var stage = await TemporaryOutput.CreateAsync(host, path, ".tar-tmp", Reserved, ct).ConfigureAwait(false);
            if (stage.Opened.FileDescriptor is not { } descriptor)
            {
                await FileErrorAsync(stage.Opened.Error ?? new OperationError("Cannot create temporary archive\n"))
                    .ConfigureAwait(false);
                return null;
            }
            rewrite.Stage = stage;
            var target = creation.BeginOutput(descriptor);
            if (hasContent && !await ReadOriginalAsync(target).ConfigureAwait(false))
                return null;
            return target;
        }

        async Task<bool> ReadOriginalAsync(Stream? target)
        {
            var opened = await host.OpenInputAsync(path.Lookup, resolved.File, allowFifo: false, ct).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } descriptor)
            {
                await FileErrorAsync(opened.Error ?? new OperationError("Cannot open archive\n")).ConfigureAwait(false);
                return false;
            }
            var complete = false;
            OperationError? close;
            try
            {
                using var input = new HostDescriptorReadStream(host, descriptor, ct);
                if (inspectFirst && target != null)
                    await ReplayAsync(input, target).ConfigureAwait(false);
                else
                    await ScanAsync(input, target).ConfigureAwait(false);
                input.ReadFailure.ThrowIfError();
                complete = true;
            }
            finally
            {
                close = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !complete).ConfigureAwait(false);
            }
            if (close is not { } failure)
                return true;
            await FileErrorAsync(failure).ConfigureAwait(false);
            return false;
        }

        // Reopen the same immutable snapshot. Copy the original bytes, including
        // extension headers, without parsing or running member selection twice.
        async Task ReplayAsync(Stream input, Stream target)
        {
            long position = 0;
            foreach (var range in removed)
            {
                await AdvanceAsync(range.Start, copy: true).ConfigureAwait(false);
                await AdvanceAsync(range.End, copy: false).ConfigureAwait(false);
            }
            await AdvanceAsync(originalLength, copy: true).ConfigureAwait(false);

            async Task AdvanceAsync(long end, bool copy)
            {
                while (position < end)
                {
                    ct.ThrowIfCancellationRequested();
                    var chunk = buffer.AsMemory(0, (int)Math.Min(end - position, buffer.Length));
                    await input.ReadExactlyAsync(chunk, ct).ConfigureAwait(false);
                    if (copy)
                        await target.WriteAsync(chunk, ct).ConfigureAwait(false);
                    position += chunk.Length;
                }
            }
        }

        async Task ScanAsync(Stream input, Stream? target)
        {
            var zeros = new byte[512];
            using var headers = new ByteMemoryBuilder(512, host.MemoryBudget);
            using var reader = new TarMetadataReader(input, host.MemoryBudget);
            var matcher = _mode == Mode.Delete ? new MemberMatcher(selection, _occurrence, ct) : null;
            while (await reader.CaptureNextAsync(headers, ct).ConfigureAwait(false) is { } entry)
            {
                ct.ThrowIfCancellationRequested();
                var remove = matcher != null && entry.EntryType != TarEntryType.GlobalExtendedAttributes &&
                    matcher.Selected(entry.Name, out _);
                var start = originalLength;
                originalLength = checked(start + headers.Length);
                if (!remove)
                {
                    rewrite.Remember(entry);
                    if (target != null)
                        await target.WriteAsync(headers.ToMemory(), ct).ConfigureAwait(false);
                }

                // TarReader exposes an unpadded member. Recreate only the padding.
                // Reading rejected members also detects truncated data before publish.
                if (entry.Length != 0 && entry.DataStream == null && entry.EntryType != TarEntryType.GlobalExtendedAttributes)
                    throw new InvalidDataException("Missing TAR entry data");
                if (entry.DataStream is { } data)
                {
                    var remaining = entry.Length;
                    while (remaining > 0)
                    {
                        var count = (int)Math.Min(remaining, buffer.Length);
                        await data.ReadExactlyAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                        if (target != null)
                            await target.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                        remaining -= count;
                    }
                    var padding = (int)((512 - entry.Length % 512) % 512);
                    originalLength = checked(originalLength + entry.Length + padding);
                    if (target != null && padding > 0)
                        await target.WriteAsync(zeros.AsMemory(0, padding), ct).ConfigureAwait(false);
                }
                if (remove)
                {
                    rewrite.Changed = true;
                    memory.Grow(64);
                    removed.Add((start, originalLength));
                }
            }

            // Do not discard another archive or an unrecognized trailer.
            if (headers.Length != 512 || headers.ToMemory().Span.ContainsAnyExcept((byte)0))
                throw new InvalidDataException("Invalid TAR end marker");
            long trailing = 0;
            int length;
            while ((length = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.AsSpan(0, length).ContainsAnyExcept((byte)0))
                    throw new InvalidDataException("Unexpected data after the end of the TAR archive");
                trailing += length;
            }
            if (trailing < 512 || trailing % 512 != 0)
                throw new InvalidDataException("Incomplete TAR end records");
            if (matcher != null && await matcher.ReportMissingAsync(diagnostics).ConfigureAwait(false))
                creation.Incomplete = true;
        }

        async Task<int> FileErrorAsync(OperationError error)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tar", archive.Display, error), ct).ConfigureAwait(false);
            return 2;
        }

        async Task<int> FailAsync(string message)
        {
            await diagnostics.WriteAsync($"tar: {message}\n", ct).ConfigureAwait(false);
            return 2;
        }
    }
}
