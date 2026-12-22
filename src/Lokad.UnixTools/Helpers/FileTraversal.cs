using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>
/// Traverses filesystem paths using the operation visitor protocol.
/// </summary>
/// <remarks>
/// This helper delegates directory enumeration and path classification to operations
/// exposed by the host, as required by AGENTS.md.
/// </remarks>
internal sealed class FileTraversal(
    IReadOnlyList<FileTraversal.Rule> rules,
    IReadOnlyList<string> excludedDirectories,
    FileTraversal.DirectoryMode directories)
{
    internal bool SkipDevices { get; init; }

    internal enum DirectoryMode { Read, Recurse, Dereference, Skip }
    internal readonly record struct Rule(ReadOnlyMemory<byte> Pattern, bool Include);

    /// <summary>
    /// Traverses a path and invokes a callback for each discovered regular file or explicit FIFO.
    /// </summary>
    /// <remarks>
    /// Consumer completion unwinds nested directories without further file visits or directory listings.
    /// Callers decide when to stop; traversal errors remain separate and use <paramref name="onError"/>.
    /// Explicit FIFOs can be consumed as streams; other special entries report an error.
    /// Special entries in directory listings are skipped.
    /// </remarks>
    /// <param name="host">The host operation visitor.</param>
    /// <param name="path">The path to traverse.</param>
    /// <param name="onFile">Receives each file path and its capture result, or null when none was available; false stops traversal.</param>
    /// <param name="onError">Optional callback invoked for traversal errors; false stops traversal.</param>
    /// <param name="drainFiles">Processes pending files before another listing or a thrown lookup failure; false stops traversal.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>False when the consumer stops; true when the path finishes, including reported errors.</returns>
    internal Task<bool> TraverseAsync(
        IShellHost host,
        ResolvedPath path,
        Func<ResolvedPath, FileSnapshotResult?, Task<bool>> onFile,
        Func<ResolvedPath, OperationError, Task<bool>>? onError,
        Func<Task<bool>> drainFiles,
        CancellationToken cancellationToken) =>
        TraverseAsync(host, path, onFile, onError, null, drainFiles, cancellationToken);

    internal async Task<bool> TraverseAsync(
        IShellHost host,
        ResolvedPath path,
        Func<ResolvedPath, FileSnapshotResult?, Task<bool>> onFile,
        Func<ResolvedPath, OperationError, Task<bool>>? onError,
        Func<ResolvedPath, Task<bool>>? onLoop,
        Func<Task<bool>> drainFiles,
        CancellationToken cancellationToken)
    {
        var follow = directories == DirectoryMode.Dereference;
        FilePathResolutionResult result;
        try
        {
            result = await host.ResolveFileAsync(path.Lookup,
                follow ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Earlier inputs precede this failure. Their output may stop the command before
            // this operand is selected; cancellation must never start draining queued files.
            if (!await drainFiles().ConfigureAwait(false))
                return false;
            throw;
        }
        if (result.Error is { } error)
        {
            return await ReportErrorAsync(path, error, onError).ConfigureAwait(false);
        }
        var kind = result.Info.Kind;
        var name = path.Absolute.FileName;
        if (kind == FilePathKind.Directory && IsExcludedDirectory(name))
            return true;

        if (kind == FilePathKind.File && ShouldSkipFile(path.Display.Span, cancellationToken))
            return true;

        if (kind == FilePathKind.Directory)
        {
            if (directories == DirectoryMode.Skip)
                return true;
            if (directories == DirectoryMode.Read)
            {
                return await ReportErrorAsync(path, new OperationError("Is a directory\n"), onError).ConfigureAwait(false);
            }

            return await TraverseDirectoryAsync(host, path, follow ? DirectoryAncestor.Root(result.Info) : null,
                onFile, onError, onLoop, drainFiles, cancellationToken).ConfigureAwait(false);
        }

        if (kind == FilePathKind.Missing)
        {
            return await ReportErrorAsync(path, new OperationError("No such file or directory\n"), onError).ConfigureAwait(false);
        }

        if (SkipDevices && kind is FilePathKind.Fifo or FilePathKind.Socket or FilePathKind.BlockDevice or FilePathKind.CharacterDevice)
            return true;
        if (kind is not (FilePathKind.File or FilePathKind.Fifo))
        {
            return await ReportErrorAsync(path, new OperationError("Not a regular file\n"), onError).ConfigureAwait(false);
        }

        return await onFile(path, result.File).ConfigureAwait(false);
    }

    /// <summary>
    /// Recursively traverses a directory path, invoking callbacks for files.
    /// </summary>
    private async Task<bool> TraverseDirectoryAsync(
        IShellHost host,
        ResolvedPath path,
        DirectoryAncestor? ancestors,
        Func<ResolvedPath, FileSnapshotResult?, Task<bool>> onFile,
        Func<ResolvedPath, OperationError, Task<bool>>? onError,
        Func<ResolvedPath, Task<bool>>? onLoop,
        Func<Task<bool>> drainFiles,
        CancellationToken cancellationToken)
    {
        if (!await drainFiles().ConfigureAwait(false))
            return false;
        var listing = await host.ListDirectoryAsync(path.Lookup,
            ancestors == null ? DirectoryMetadataRequest.None : DirectoryMetadataRequest.Available,
            DirectorySnapshotRequest.CaptureAvailable, DirectoryAccessPattern.SingleDirectory, cancellationToken).ConfigureAwait(false);
        if (listing.Error is { } error)
        {
            var keepGoing = await ReportErrorAsync(path, error, onError).ConfigureAwait(false);
            if (!keepGoing || !listing.HasListing)
                return keepGoing;
        }

        for (var index = 0; index < listing.Entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = listing.Entries[index];
            if (entry.IsDot)
                continue;
            if (!entry.HasValidName)
            {
                if (!await drainFiles().ConfigureAwait(false) ||
                    !await ReportErrorAsync(path, DirectoryEntry.InvalidName, onError).ConfigureAwait(false))
                    return false;
                continue;
            }
            if (entry.IsDirectory && IsExcludedDirectory(entry.Name))
                continue;
            var kind = entry.Kind;
            var captured = entry.Snapshot is { } snapshot ? FileSnapshotResult.Success(snapshot) : null;
            ResolvedPath? resolved = null;
            DirectoryAncestor? next = null;
            if (ancestors != null && kind is FilePathKind.SymbolicLink or FilePathKind.Directory)
            {
                if (!await drainFiles().ConfigureAwait(false))
                    return false;
                var child = path.Child(entry.Name);
                resolved = child;
                var result = await ancestors.ResolveChildAsync(host, child, entry, listing.Metadata?[index],
                    FileSnapshotRequest.Capture, cancellationToken).ConfigureAwait(false);
                if (result.Error != null || result.Info.Kind == FilePathKind.Missing)
                {
                    if (!await ReportErrorAsync(child, result.Error ?? new OperationError("No such file or directory\n"),
                            onError).ConfigureAwait(false))
                        return false;
                    continue;
                }
                kind = result.Info.Kind;
                captured = result.File;
                if (kind == FilePathKind.Directory)
                {
                    if (!entry.IsDirectory && IsExcludedDirectory(entry.Name))
                        continue;
                    next = ancestors.Descend(entry, result.Info);
                    if (next == null)
                    {
                        if (onLoop != null && !await onLoop(child).ConfigureAwait(false))
                            return false;
                        continue;
                    }
                }
            }
            if (kind == FilePathKind.Directory)
            {
                if (!await TraverseDirectoryAsync(host, resolved ?? path.Child(entry.Name), next,
                        onFile, onError, onLoop, drainFiles, cancellationToken).ConfigureAwait(false))
                    return false;
                continue;
            }

            if (kind != FilePathKind.File || rules.Count > 0 && ShouldSkipFile(Utf8Text.Encode(entry.Name).Span, cancellationToken))
                continue;

            var filePath = resolved ?? path.Child(entry.Name);
            if (!await onFile(filePath, captured).ConfigureAwait(false))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Reports a traversal error through the optional callback.
    /// </summary>
    private static async Task<bool> ReportErrorAsync(
        ResolvedPath path,
        OperationError error,
        Func<ResolvedPath, OperationError, Task<bool>>? onError)
    {
        return onError == null || await onError(path, error).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns true when the directory name is in the excluded list.
    /// </summary>
    private bool IsExcludedDirectory(string name) =>
        excludedDirectories.Any(pattern => TextGlobMatcher.IsMatch(pattern.AsSpan(), name.AsSpan()));

    // Explicit operands also match path suffixes. Recursive entries only supply their basename.
    // The last matching rule wins. An initial inclusion means unmatched names are excluded.
    private bool ShouldSkipFile(ReadOnlySpan<byte> name, CancellationToken cancellationToken)
    {
        if (rules.Count == 0)
            return false;
        var work = long.MaxValue;
        for (var index = rules.Count - 1; index >= 0; index--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rule = rules[index];
            var suffix = name;
            while (true)
            {
                if (TextGlobMatcher.MatchUtf8(rule.Pattern.Span, default, suffix, true, ref work,
                        cancellationToken, out _) == GlobMatchResult.Match)
                    return !rule.Include;
                var slash = suffix.IndexOf((byte)'/');
                if (slash < 0)
                    break;
                suffix = suffix[(slash + 1)..];
            }
        }
        return rules[0].Include;
    }
}
