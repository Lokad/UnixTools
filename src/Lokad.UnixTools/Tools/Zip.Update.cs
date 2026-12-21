using System.IO.Compression;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

public sealed partial class Zip
{
    private readonly record struct SourceMember(string Name, ResolvedPath Root, FileTreeEntry Entry);

    private async Task<int> UpdateAsync(
        IShellHost host,
        ResolvedPath archivePath,
        ShellDiagnosticWriter diagnostics,
        MemoryCapacity memory,
        Func<Func<SourceMember, Task<bool>>, Task<bool>> walkInputs,
        Func<ZipArchive, SourceMember, Task<bool>> writeEntry,
        CancellationToken ct)
    {
        if (archivePath.Absolute.Parent is not { } parent)
            return await FailAsync("invalid archive path").ConfigureAwait(false);

        // A replacement renames a directory entry. Never follow a final link to
        // read a different archive or wait on a FIFO for an update.
        var existing = archivePath.WithLinkFollowing(FileLinkFollowing.NoFollow);
        var resolved = await host.ResolveFileAsync(existing.Lookup, ct).ConfigureAwait(false);
        if (resolved.Error != null || resolved.Info.Kind != FilePathKind.File || resolved.File?.Snapshot == null)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("zip", archivePath.Display,
                resolved.Error ?? resolved.File?.Error ?? new OperationError("Not a regular archive\n")), ct)
                .ConfigureAwait(false);
            return 1;
        }

        ShellPath? temporary = null;
        var ready = false;
        try
        {
            var result = await ZipArchiveOperations.ReadArchiveAsync(host, existing, _stdIn, _stdOut, _stdErr,
                "zip", resolved.File, BuildUpdateAsync, ct).ConfigureAwait(false);
            // The archive reader closes the original before returning. Both
            // descriptors must have closed successfully to authorize replacement.
            if (result != 0 || !ready || temporary == null)
                return 1;

            ct.ThrowIfCancellationRequested();
            var rename = await host.RenameEntryAsync(new FileEntryPath(temporary), existing.Lookup.EntryPath,
                FileOverwriteMode.ReplaceExisting, ct).ConfigureAwait(false);
            if (rename is { } failure)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatTransferError("zip", Utf8Text.Encode(temporary.Path),
                    archivePath.Display, failure), ct).ConfigureAwait(false);
                return 1;
            }
            temporary = null;
            return 0;
        }
        finally
        {
            if (temporary != null)
            {
                try
                {
                    var error = await host.DeleteFileAsync(new FileEntryPath(temporary), CancellationToken.None)
                        .ConfigureAwait(false);
                    if (error is { Kind: not OperationErrorKind.NotFound } failure)
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("zip", Utf8Text.Encode(temporary.Path),
                            failure), ct).ConfigureAwait(false);
                }
                catch
                {
                    // Cleanup cannot replace an earlier failure or cancellation.
                }
            }
        }

        async Task<int> BuildUpdateAsync(IShellHost _, ZipArchive original, ZipArchiveInput input,
            ShellDiagnosticWriter writer, CancellationToken token)
        {
            // Complete discovery before creating the temporary file, including for
            // recursive walks from root. Retain snapshots and names, never file data.
            var members = new Dictionary<string, SourceMember>(StringComparer.Ordinal);
            if (!await walkInputs(CollectAsync).ConfigureAwait(false))
                return 1;
            if (members.Count == 0)
                return await FailAsync("Nothing to do").ConfigureAwait(false);

            const int MaxAttempts = 32;
            for (var index = 0; index < MaxAttempts; index++)
            {
                token.ThrowIfCancellationRequested();
                var suffix = index == 0 ? ".zip-tmp" : $".zip-tmp.{index}";
                if (parent.TryChild(archivePath.Absolute.FileName + suffix) is not { } candidate)
                    return await FailAsync("invalid temporary archive name").ConfigureAwait(false);
                var opened = await host.OpenWritableFileAsync(new FilePathLookup(candidate, FileLinkFollowing.NoFollow),
                    WritableFileOpenMode.WriteTruncate, FileCreationMode.CreateNew, FileWriteRetention.ReleaseOnClose,
                    token).ConfigureAwait(false);
                if (opened.Error is { Kind: OperationErrorKind.AlreadyExists })
                    continue;
                if (opened.FileDescriptor is not { } descriptor)
                {
                    await writer.WriteAsync(ShellToolErrors.FormatPathError("zip", Utf8Text.Encode(candidate.Path),
                        opened.Error), token).ConfigureAwait(false);
                    return 1;
                }

                temporary = candidate;
                var completed = false;
                try
                {
                    using var output = host.CreateDescriptorWriteStream(descriptor, token);
                    var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
                    var copied = false;
                    try
                    {
                        if (!await MergeAsync(archive).ConfigureAwait(false))
                            return 1;
                        copied = true;
                    }
                    finally
                    {
                        ResourceCleanup.Dispose(archive, operationFailed: !copied);
                    }
                    completed = true;
                }
                catch (ClosedPipeException)
                {
                    token.ThrowIfCancellationRequested();
                    return await FailAsync("temporary archive closed before completion").ConfigureAwait(false);
                }
                catch (ShellDescriptorWriteException error)
                {
                    await writer.WriteAsync(ShellToolErrors.FormatPathError("zip", archivePath.Display, error.Error),
                        token).ConfigureAwait(false);
                    return 1;
                }
                finally
                {
                    var close = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !completed)
                        .ConfigureAwait(false);
                    if (close is { } failure)
                        await writer.WriteAsync(ShellToolErrors.FormatPathError("zip", archivePath.Display, failure),
                            token).ConfigureAwait(false);
                    ready = completed && close == null;
                }
                return ready ? 0 : 1;
            }
            return await FailAsync("cannot create temporary archive").ConfigureAwait(false);

            Task<bool> CollectAsync(SourceMember member)
            {
                // In addition to the output entry estimate, cover the captured
                // input and dictionary capacity, including overlap during growth.
                memory.Grow(1024L + 4L * member.Entry.Lookup.Path.Length);
                if (!members.TryAdd(member.Name, member))
                    throw new InvalidDataException($"conflicting archive member: {member.Name}");
                return Task.FromResult(true);
            }

            async Task<bool> MergeAsync(ZipArchive target)
            {
                target.Comment = original.Comment;
                var buffer = new byte[64 * 1024];
                for (var index = 0; index < original.Entries.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var entry = original.Entries[index];
                    if (members.Remove(entry.FullName, out var replacement))
                    {
                        if (!await writeEntry(target, replacement).ConfigureAwait(false))
                            return false;
                        continue;
                    }

                    if (!PathResolution.FitsPathLimits("/", entry.FullName) ||
                        ArchiveMemberPath.TryResolveMember(entry.FullName, ShellPath.Root) == null)
                        throw new InvalidDataException($"unsafe member name {entry.FullName}");
                    if (_options.RejectsArchiveMember(entry.FullName))
                        throw new InvalidDataException($"{_options.ArchiveRejectionMessage}: {entry.FullName}");

                    memory.Grow(EntryOverheadBytes + 6L * (entry.FullName.Length + entry.Comment.Length));
                    var level = input.Entries[index].CompressionMethod == 0
                        ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                    var retained = target.CreateEntry(entry.FullName, level);
                    retained.LastWriteTime = entry.LastWriteTime;
                    retained.ExternalAttributes = entry.ExternalAttributes;
                    retained.Comment = entry.Comment;
                    using var source = await input.OpenPayloadAsync(index, entry, buffer, token).ConfigureAwait(false);
                    using var destination = retained.Open();
                    await ZipArchiveOperations.CopyVerifiedAsync(entry, source, destination, buffer, token).ConfigureAwait(false);
                }
                foreach (var addition in members.Values)
                {
                    token.ThrowIfCancellationRequested();
                    if (!await writeEntry(target, addition).ConfigureAwait(false))
                        return false;
                }
                return true;
            }
        }

        Task<int> FailAsync(string message) => ZipArchiveOperations.ErrorAsync(diagnostics, $"zip: {message}\n", ct);
    }
}
