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
    private sealed record Deletion(ZipMemberSelection Names, ZipMemberSelection? Filters);

    private abstract record SourceMember(string Name, DateTimeOffset ModifiedAt);
    private sealed record FileMember(string Name, ResolvedPath Root, FileTreeEntry Entry)
        : SourceMember(Name, Entry.Metadata.ModifiedAt);
    private sealed record StandardInputMember(DateTimeOffset CreatedAt) : SourceMember("-", CreatedAt);

    private async Task<int> UpdateAsync(
        IShellHost host,
        ResolvedPath archivePath,
        ShellDiagnosticWriter diagnostics,
        MemoryCapacity memory,
        Dictionary<string, SourceMember> members,
        Deletion? deletion,
        Func<ZipArchive, Task<int>>? prepareUpdates,
        Func<ZipArchive, SourceMember, Task<bool>> writeEntry,
        CancellationToken ct)
    {
        if (archivePath.Absolute.Parent is not { } parent)
            return await FailAsync("invalid archive path").ConfigureAwait(false);

        // A replacement renames a directory entry. Never follow a final link to
        // read a different archive or wait on a FIFO for an update.
        var existing = archivePath.WithLinkFollowing(FileLinkFollowing.NoFollow);
        var resolved = await host.ResolveFileAsync(existing.Lookup, ct).ConfigureAwait(false);
        if ((deletion != null || prepareUpdates != null) && resolved.Error == null && resolved.Info.Kind == FilePathKind.Missing)
        {
            if (deletion != null)
                await diagnostics.WriteAsync("zip: Nothing to do\n", ct).ConfigureAwait(false);
            return 12;
        }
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
            if (result != 0)
                return result;
            if (!ready || temporary == null)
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
            ShellDiagnosticWriter writer, ReadOnlyMemory<byte> archiveName, CancellationToken token)
        {
            if (prepareUpdates != null)
            {
                var status = await prepareUpdates(original).ConfigureAwait(false);
                if (status != 0)
                    return status;
            }

            // Match against archive names only. A no-op never opens a replacement.
            bool[]? remove = null;
            if (deletion != null)
            {
                memory.Grow(original.Entries.Count);
                remove = new bool[original.Entries.Count];
                var any = false;
                for (var index = 0; index < remove.Length; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var name = original.Entries[index].FullName;
                    if ((deletion.Names.Select(name, token)
                            || name.EndsWith('/') && deletion.Names.Select(name.TrimEnd('/'), token))
                        && (deletion.Filters == null || deletion.Filters.Select(name, token)))
                    {
                        remove[index] = true;
                        any = true;
                    }
                }
                if (_mustMatch && await deletion.Names.ReportMissingAsync("zip", diagnostics, token).ConfigureAwait(false))
                    return 18;
                if (!any)
                {
                    await diagnostics.WriteAsync("zip: Nothing to do\n", token).ConfigureAwait(false);
                    return 12;
                }
            }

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

            async Task<bool> MergeAsync(ZipArchive target)
            {
                target.Comment = original.Comment;
                var buffer = new byte[64 * 1024];
                for (var index = 0; index < original.Entries.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    if (remove?[index] == true)
                        continue;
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
                    using var source = (await input.OpenPayloadAsync(index, entry, buffer, readTimestamp: false, token)
                        .ConfigureAwait(false)).Content;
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
