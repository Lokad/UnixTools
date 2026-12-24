using System;
using System.Formats.Tar;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

public sealed partial class Tar
{
    private enum ExistingFile { Overwrite, Keep, Skip, KeepNewer }
    private readonly record struct Extraction(bool ToStdout, int Strip, ExistingFile Existing, string Top, BackupOptions? Backup);

    private static bool TryArchiveDirectory(string? fileName, out string directory)
    {
        directory = string.Empty;
        if (fileName == null)
            return false;
        foreach (var suffix in new[] { ".tar.gz", ".tgz", ".tar", ".gz" })
        {
            if (!fileName.EndsWith(suffix, StringComparison.Ordinal) || fileName.Length == suffix.Length)
                continue;
            directory = fileName[..^suffix.Length];
            return directory is not ("." or "..");
        }
        return false;
    }

    private enum ExtractionResult { Processed, Omitted, Kept, Closed, Failed }

    // Selection keeps the stored spelling. Count dots for --strip-components
    // before omitting them from the path passed to the filesystem.
    private static string? ExtractionName(string stored, int strip, out bool omitted)
    {
        omitted = false;
        if (stored.Length == 0 || stored[0] == '/')
            return null;
        var path = stored.AsSpan().TrimEnd('/');
        var start = 0;
        var normalize = false;
        foreach (var range in path.Split('/'))
        {
            var part = path[range];
            if (part is not ("" or ".") && !ShellPath.IsValidChildName(part))
                return null;
            if (strip > 0)
            {
                if (!part.IsEmpty)
                    strip--;
                start = range.End.Value + 1;
            }
            else if (part is "" or ".")
                normalize = true;
        }
        if (start >= path.Length)
        {
            omitted = true;
            return string.Empty;
        }
        if (path[start] == '/')
            return null;
        if (!normalize)
            return start == 0 && path.Length == stored.Length ? stored : path[start..].ToString();
        // The raw member has already passed the path length limit.
        var suffix = path[start..];
        Span<char> canonical = suffix.Length <= 512 ? stackalloc char[suffix.Length] : new char[suffix.Length];
        var length = 0;
        foreach (var range in suffix.Split('/'))
        {
            var part = suffix[range];
            if (part is "" or ".")
                continue;
            if (length != 0)
                canonical[length++] = '/';
            part.CopyTo(canonical[length..]);
            length += part.Length;
        }
        return canonical[..length].ToString();
    }

    private async Task<ExtractionResult> ExtractEntryAsync(
        IShellHost host, TarEntry entry, ResolvedPath baseDirectory, ShellDiagnosticWriter diagnostics,
        BackupNames? backups, CancellationToken ct)
    {
        // Check the original name even when stripping would discard an unsafe prefix.
        var prefix = _extraction.ToStdout ? "/" : baseDirectory.Lookup.Path;
        if (!PathResolution.FitsPathLimits(prefix, entry.Name))
            return await FailAsync($"tar: member {PathResolution.PathLimitMessage}\n").ConfigureAwait(false);
        var name = ExtractionName(entry.Name, _extraction.Strip, out var omitted);
        if (name == null)
            return await FailAsync($"tar: invalid member name {entry.Name}\n").ConfigureAwait(false);
        if (omitted)
            return ExtractionResult.Omitted;

        var directory = entry.EntryType == TarEntryType.Directory;
        if (name.Length == 0)
            return directory ? ExtractionResult.Processed
                : await FailAsync($"tar: invalid member name {entry.Name}\n").ConfigureAwait(false);

        var root = _extraction.ToStdout ? ShellPath.Root : baseDirectory.Absolute;
        if (!_extraction.ToStdout && _extraction.Top.Length > 0)
        {
            if (!PathResolution.FitsPathLimits(prefix, _extraction.Top))
                return await FailAsync($"tar: member {PathResolution.PathLimitMessage}\n").ConfigureAwait(false);
            name = _extraction.Top + "/" + name;
            if (!PathResolution.FitsPathLimits(prefix, name))
                return await FailAsync($"tar: member {PathResolution.PathLimitMessage}\n").ConfigureAwait(false);
        }
        if (root.TryDescendant(name) is not { } destination)
            return await FailAsync($"tar: invalid member name {entry.Name}\n").ConfigureAwait(false);

        if (!directory && entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            return await FailAsync($"tar: unsupported member type for {entry.Name}\n").ConfigureAwait(false);
        if (!_extraction.ToStdout)
        {
            if ((directory ? destination : destination.Parent) is not { } parent)
                return await FailAsync($"tar: invalid member name {entry.Name}\n").ConfigureAwait(false);
            var ensure = baseDirectory.Lookup.Path == _currentDirectory.Path
                ? host.EnsureDirectoryAsync(new FilePathLookup(parent, FileLinkFollowing.Follow), ct)
                : ArchiveMemberPath.EnsureDirectoriesAsync(host, baseDirectory, parent, ct);
            if (await ensure.ConfigureAwait(false) is { } parentError)
                return await FileErrorAsync(parentError).ConfigureAwait(false);
        }
        if (directory)
            return ExtractionResult.Processed;

        // TarReader represents empty regular files without a data stream.
        if (entry.DataStream == null && entry.Length != 0)
            return await FailAsync($"tar: missing data for {entry.Name}\n").ConfigureAwait(false);
        var data = entry.DataStream ?? Stream.Null;
        try
        {
            if (_extraction.ToStdout)
            {
                using var output = diagnostics.CreateOutputStream(_stdOut, ct);
                await data.CopyToAsync(output, ct).ConfigureAwait(false);
                return ExtractionResult.Processed;
            }

            var exclusive = _extraction.Existing != ExistingFile.Overwrite || _extraction.Backup != null;
            var lookup = ArchiveMemberPath.Lookup(baseDirectory, destination, exclusive ? FileLinkFollowing.NoFollow : FileLinkFollowing.Follow);
            if (_extraction.Existing == ExistingFile.KeepNewer || _extraction.Backup != null)
                return await ExtractStagedAsync(new ResolvedPath(Utf8Text.Encode(entry.Name), destination, lookup))
                    .ConfigureAwait(false);
            var failure = await host.WriteFileContentAsync(lookup, target => data.CopyToAsync(target, ct),
                exclusive ? FileCreationMode.CreateNew : FileCreationMode.OpenOrCreate, ct).ConfigureAwait(false);
            if (failure == null)
                return ExtractionResult.Processed;
            if (!exclusive || !failure.Value.AlreadyExists)
                return await FileErrorAsync(failure.Value.Error).ConfigureAwait(false);
            if (_extraction.Existing == ExistingFile.Keep)
            {
                await diagnostics.WriteAsync($"tar: {entry.Name}: Cannot open: {failure.Value.Error.Message}", ct)
                    .ConfigureAwait(false);
                return ExtractionResult.Kept;
            }
            if (_listing.Detail != Detail.Silent)
                await diagnostics.WriteAsync($"tar: {entry.Name}: skipping existing file\n", ct).ConfigureAwait(false);
            return ExtractionResult.Processed;
        }
        catch (ShellDescriptorWriteException error)
        {
            return await FileErrorAsync(error.Error).ConfigureAwait(false);
        }
        catch (ClosedPipeException)
        {
            ct.ThrowIfCancellationRequested();
            return _extraction.ToStdout ? ExtractionResult.Closed
                : await FileErrorAsync(new OperationError("Output closed before the file was written\n")).ConfigureAwait(false);
        }

        async Task<ExtractionResult> ExtractStagedAsync(ResolvedPath target)
        {
            var current = (await host.ResolvePathsAsync([target.Lookup], FilePathInfoRequest.Metadata,
                FileSnapshotRequest.None, ct).ConfigureAwait(false))[0];
            if (current.Error is { } error)
                return await FileErrorAsync(error).ConfigureAwait(false);
            if (current.Info.Kind == FilePathKind.Missing && _extraction.Backup == null)
            {
                var creation = await host.WriteFileAsync(target.Lookup, data, FileCreationMode.CreateNew, ct)
                    .ConfigureAwait(false);
                return creation is { } failure ? await FileErrorAsync(failure).ConfigureAwait(false)
                    : ExtractionResult.Processed;
            }
            if (current.Info.Kind != FilePathKind.Missing && (current.Info.Kind != FilePathKind.File || !current.Info.HasMetadata))
                return await FailAsync($"tar: {entry.Name}: Not a regular file\n").ConfigureAwait(false);
            FileMetadata? original = current.Info.HasMetadata ? current.Info.Metadata : null;
            if (_extraction.Backup == null && original?.ModifiedAt >= entry.ModificationTime)
            {
                await diagnostics.WriteAsync($"tar: {entry.Name}: Current file is newer or same age\n", ct)
                    .ConfigureAwait(false);
                return ExtractionResult.Processed;
            }

            var result = await ArchiveReplacement.WriteAsync(host, diagnostics, "tar", _archive, target, original,
                backups, output => data.CopyToAsync(output, ct), ct).ConfigureAwait(false);
            return result is { } problem ? await FileErrorAsync(problem).ConfigureAwait(false) : ExtractionResult.Processed;
        }

        async Task<ExtractionResult> FileErrorAsync(OperationError error)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("tar", Utf8Text.Encode(entry.Name), error), ct)
                .ConfigureAwait(false);
            return ExtractionResult.Failed;
        }

        async Task<ExtractionResult> FailAsync(string message)
        {
            await diagnostics.WriteAsync(message, ct).ConfigureAwait(false);
            return ExtractionResult.Failed;
        }
    }
}
