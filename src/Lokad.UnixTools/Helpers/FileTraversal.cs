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
internal sealed class FileTraversal
{
    /// <summary> Stores file name patterns to include during traversal. </summary>
    private readonly IReadOnlyList<string> _includedFiles;
    /// <summary> Stores directory names to skip during traversal. </summary>
    private readonly IReadOnlyList<string> _excludedDirectories;
    /// <summary> Stores file names to skip during traversal. </summary>
    private readonly IReadOnlyList<string> _excludedFiles;
    /// <summary> Stores whether traversal should recurse into subdirectories. </summary>
    private readonly bool _recursive;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileTraversal"/> class.
    /// </summary>
    /// <param name="includedFiles">File name patterns to include.</param>
    /// <param name="excludedDirectories">Directory names to skip.</param>
    /// <param name="excludedFiles">File names to skip.</param>
    /// <param name="recursive">Whether to traverse directories recursively.</param>
    public FileTraversal(
        IReadOnlyList<string> includedFiles,
        IReadOnlyList<string> excludedDirectories,
        IReadOnlyList<string> excludedFiles,
        bool recursive)
    {
        _includedFiles = includedFiles;
        _excludedDirectories = excludedDirectories;
        _excludedFiles = excludedFiles;
        _recursive = recursive;
    }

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
    internal async Task<bool> TraverseAsync(
        IShellHost host,
        ResolvedPath path,
        Func<ResolvedPath, FileSnapshotResult?, Task<bool>> onFile,
        Func<ResolvedPath, OperationError, Task<bool>>? onError,
        Func<Task<bool>> drainFiles,
        CancellationToken cancellationToken)
    {
        FilePathResolutionResult result;
        try
        {
            result = await host.ResolveFileAsync(path.Lookup, cancellationToken).ConfigureAwait(false);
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

        if (kind == FilePathKind.File && ShouldSkipFile(name))
            return true;

        if (kind == FilePathKind.Directory)
        {
            if (!_recursive)
            {
                return await ReportErrorAsync(path, new OperationError("Is a directory\n"), onError).ConfigureAwait(false);
            }

            return await TraverseDirectoryAsync(host, path, onFile, onError, drainFiles, cancellationToken).ConfigureAwait(false);
        }

        if (kind == FilePathKind.Missing)
        {
            return await ReportErrorAsync(path, new OperationError("No such file or directory\n"), onError).ConfigureAwait(false);
        }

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
        Func<ResolvedPath, FileSnapshotResult?, Task<bool>> onFile,
        Func<ResolvedPath, OperationError, Task<bool>>? onError,
        Func<Task<bool>> drainFiles,
        CancellationToken cancellationToken)
    {
        if (!await drainFiles().ConfigureAwait(false))
            return false;
        var listing = await host.ListDirectoryAsync(path.Lookup, DirectoryMetadataRequest.None,
            DirectorySnapshotRequest.CaptureAvailable, DirectoryAccessPattern.SingleDirectory, cancellationToken).ConfigureAwait(false);
        if (listing.Error is { } error)
        {
            var keepGoing = await ReportErrorAsync(path, error, onError).ConfigureAwait(false);
            if (!keepGoing || !listing.HasListing)
                return keepGoing;
        }

        foreach (var entry in listing.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.IsDot)
                continue;
            if (!entry.HasValidName)
            {
                if (!await drainFiles().ConfigureAwait(false) ||
                    !await ReportErrorAsync(path, DirectoryEntry.InvalidName, onError).ConfigureAwait(false))
                    return false;
                continue;
            }
            if (entry.IsDirectory)
            {
                if (IsExcludedDirectory(entry.Name))
                    continue;

                var childPath = path.Child(entry.Name);
                if (!await TraverseDirectoryAsync(host, childPath, onFile, onError, drainFiles, cancellationToken).ConfigureAwait(false))
                    return false;
                continue;
            }

            if (entry.Kind != FilePathKind.File || ShouldSkipFile(entry.Name))
                continue;

            var filePath = path.Child(entry.Name);
            var captured = entry.Snapshot is { } snapshot ? FileSnapshotResult.Success(snapshot) : null;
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
        _excludedDirectories.Any(pattern => TextGlobMatcher.IsMatch(pattern.AsSpan(), name.AsSpan()));

    /// <summary>
    /// Returns true when the file name is in the excluded list.
    /// </summary>
    private bool ShouldSkipFile(string name) =>
        _excludedFiles.Any(pattern => TextGlobMatcher.IsMatch(pattern.AsSpan(), name.AsSpan()))
        || (_includedFiles.Count > 0
            && !_includedFiles.Any(pattern => TextGlobMatcher.IsMatch(pattern.AsSpan(), name.AsSpan())));

}
