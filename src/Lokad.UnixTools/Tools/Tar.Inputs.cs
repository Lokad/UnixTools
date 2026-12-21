using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Tar
{
    private abstract record Source;
    private sealed record Literal(string Name) : Source;
    private sealed record ChangeDirectory(string Path) : Source;
    private sealed record FileList(TextInputOperand Input, byte Terminator) : Source;

    private sealed record InputGroup(ResolvedPath Directory, List<ResolvedPath> Paths);
    private sealed record MemberRequest(string Name, ResolvedPath Directory);
    private sealed record ReadSelection(ResolvedPath DefaultDirectory, IReadOnlyList<MemberRequest> Requests);

    /// <summary>Validates all lists in argument order before opening an archive or writing any member.</summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var directory = new ResolvedPath(Utf8Text.Encode(_currentDirectory.Path), _currentDirectory);
        var groups = new List<InputGroup>();
        InputGroup? group = null;
        var filters = new List<MemberRequest>();
        var lists = new HashSet<string>(StringComparer.Ordinal);
        var duplicate = false;
        foreach (var source in _sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source is ChangeDirectory change)
            {
                if (!PathResolution.TryResolveReadArgument(change.Path, directory.Absolute, out var path))
                    return await ErrorAsync(diagnostics, "tar: invalid directory\n", cancellationToken).ConfigureAwait(false);
                var next = PreserveTraversal(change.Path, path);
                var info = (await host.ResolvePathsAsync([next.Lookup], FilePathInfoRequest.KindOnly,
                    FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
                if (info.Error != null || info.Info.Kind != FilePathKind.Directory)
                {
                    var detail = info.Error?.Message ?? (info.Info.Kind == FilePathKind.Missing
                        ? "No such file or directory\n" : "Not a directory\n");
                    await diagnostics.WriteAsync($"tar: {change.Path}: Cannot open: {detail}", cancellationToken)
                        .ConfigureAwait(false);
                    return 2;
                }
                directory = next;
                group = null;
                continue;
            }

            if (source is Literal literal)
            {
                if (_mode != Mode.Create)
                    filters.Add(new MemberRequest(literal.Name, directory));
                else if (PathResolution.TryResolveArgument(literal.Name, directory.Absolute, out var resolved))
                    Append(literal.Name, resolved);
                else
                    return await ErrorAsync(diagnostics, $"tar: invalid path '{literal.Name}'\n", cancellationToken)
                        .ConfigureAwait(false);
                continue;
            }

            var list = (FileList)source;
            if (list.Input.Path is { } file && !lists.Add(PathResolution.GetTraversalKey(file.Lookup, file.Absolute)))
            {
                await diagnostics.WriteAsync($"tar: {Utf8Text.Decode(file.Display)}: file list requested from command line already read from command line\n",
                    cancellationToken).ConfigureAwait(false);
                duplicate = true;
                continue;
            }
            if (!await ArchiveFileLists.TryVisitAsync(host, list.Input, list.Terminator, Append,
                    directory.Absolute, _stdIn, _stdOut, _stdErr, "tar", memory, cancellationToken).ConfigureAwait(false))
                return 1;
        }

        var status = _mode == Mode.Create
            ? await CreateAsync(host, groups, diagnostics, cancellationToken).ConfigureAwait(false)
            : await ReadArchiveAsync(host, new ReadSelection(directory, filters), diagnostics, cancellationToken).ConfigureAwait(false);
        if (status == 0 && _mode == Mode.Create && _sources[^1] is ChangeDirectory)
        {
            await diagnostics.WriteAsync("tar: -C has no effect after the last input path\n", cancellationToken).ConfigureAwait(false);
            return 2;
        }
        return duplicate && status == 0 ? 2 : status;

        void Append(string name, ResolvedPath path)
        {
            if (_mode != Mode.Create)
            {
                filters.Add(new MemberRequest(name, directory));
                return;
            }
            if (group == null)
            {
                group = new InputGroup(directory, []);
                groups.Add(group);
            }
            group.Paths.Add(PreserveTraversal(name, path));
        }

        ResolvedPath PreserveTraversal(string name, ResolvedPath path)
        {
            if (name.StartsWith('/') || directory.Lookup.Path == directory.Absolute.Path)
                return path;
            // Do not collapse ".." across a directory link when rebasing the next operand.
            var raw = RawShellPath.Parse(directory.Lookup.Path.TrimEnd('/') + "/" + name);
            return new ResolvedPath(path.Display, path.Absolute,
                new FilePathLookup(raw, ShellPath.Root, FileLinkFollowing.Follow));
        }
    }
}
