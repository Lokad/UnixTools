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
    private enum ExistingFile { Overwrite, Keep, Skip }
    private readonly record struct Extraction(bool ToStdout, int Strip, ExistingFile Existing, string Top);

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

    private async Task<ExtractionResult> ExtractEntryAsync(
        IShellHost host, TarEntry entry, ResolvedPath baseDirectory, ShellDiagnosticWriter diagnostics, CancellationToken ct)
    {
        // Check the original name even when stripping would discard an unsafe prefix.
        var root = _extraction.ToStdout ? ShellPath.Root : baseDirectory.Absolute;
        if (!PathResolution.FitsPathLimits(root.Path, entry.Name))
            return await FailAsync($"tar: member {PathResolution.PathLimitMessage}\n").ConfigureAwait(false);
        var destination = ArchiveMemberPath.TryResolveMember(entry.Name, root);
        if (destination == null)
            return await FailAsync($"tar: removing leading or embedded '..' from member name {entry.Name}\n").ConfigureAwait(false);
        var name = entry.Name.AsSpan().TrimEnd('/');
        if (_extraction.Strip > 0)
        {
            for (var i = 0; i < _extraction.Strip; i++)
            {
                var slash = name.IndexOf('/');
                if (slash < 0)
                    return ExtractionResult.Omitted;
                name = name[(slash + 1)..];
            }
            destination = root.TryDescendant(name.ToString());
        }
        if (destination == null || destination == root)
            return await FailAsync($"tar: invalid member name {entry.Name}\n").ConfigureAwait(false);

        // The extra directory is part of the destination suffix. The -C traversal
        // remains the validated base and is never recreated during extraction.
        if (!_extraction.ToStdout && _extraction.Top.Length > 0)
        {
            if (!PathResolution.FitsPathLimits(root.Path, _extraction.Top))
                return await FailAsync($"tar: member {PathResolution.PathLimitMessage}\n").ConfigureAwait(false);
            var top = root.TryDescendant(_extraction.Top);
            if (top == null || !PathResolution.FitsPathLimits(top.Path, name))
                return await FailAsync($"tar: member {PathResolution.PathLimitMessage}\n").ConfigureAwait(false);
            destination = top.TryDescendant(ArchiveMemberPath.NormalizeMemberName(name.ToString()));
            if (destination == null)
                return await FailAsync($"tar: invalid member name {entry.Name}\n").ConfigureAwait(false);
        }

        var directory = entry.EntryType == TarEntryType.Directory;
        if (!directory && entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
            return await FailAsync($"tar: unsupported member type for {entry.Name}\n").ConfigureAwait(false);
        if (!_extraction.ToStdout)
        {
            if ((directory ? destination : destination.Parent) is not { } parent)
                return await FailAsync($"tar: invalid member name {entry.Name}\n").ConfigureAwait(false);
            if (await EnsureParentAsync(parent).ConfigureAwait(false) is { } parentError)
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

            var exclusive = _extraction.Existing != ExistingFile.Overwrite;
            var lookup = Lookup(destination, exclusive ? FileLinkFollowing.NoFollow : FileLinkFollowing.Follow);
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
            if (_detail != Detail.Silent)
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

        FilePathLookup Lookup(ShellPath path, FileLinkFollowing follow)
        {
            if (baseDirectory.Lookup.Path == root.Path)
                return new FilePathLookup(path, follow);
            var suffix = path.Path[(root.IsRoot ? 1 : root.Path.Length + 1)..];
            return baseDirectory.Descendant(suffix).WithLinkFollowing(follow).Lookup;
        }

        async Task<OperationError?> EnsureParentAsync(ShellPath path)
        {
            if (baseDirectory.Lookup.Path == _currentDirectory.Path)
                return await host.EnsureDirectoryAsync(new FilePathLookup(path, FileLinkFollowing.Follow), ct)
                    .ConfigureAwait(false);
            if (path.Equals(root))
                return null;
            // A validated -C directory already exists. Never create its traversal prefixes.
            foreach (var step in Lookup(path, FileLinkFollowing.Follow).CreationSteps())
            {
                if (step.Path.Length <= baseDirectory.Lookup.Path.AsSpan().TrimEnd('/').Length)
                    continue;
                if (await host.CreateDirectoryAsync(step, ct).ConfigureAwait(false) is DirectoryCreationResult.Failed error)
                    return error.Error;
            }
            return null;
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
