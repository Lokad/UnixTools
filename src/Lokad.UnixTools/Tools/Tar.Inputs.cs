using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Tar
{
    private abstract record Source;
    private sealed record Literal(string Name) : Source;
    private sealed record FileList(TextInputOperand Input, byte Terminator) : Source;

    /// <summary>Validates all lists in argument order before opening an archive or writing any member.</summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var paths = new List<ResolvedPath>();
        var filters = new List<string>();
        var lists = new HashSet<string>(StringComparer.Ordinal);
        var duplicate = false;
        foreach (var source in _sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source is Literal literal)
            {
                if (_mode != Mode.Create)
                    filters.Add(literal.Name);
                else if (PathResolution.TryResolveArgument(literal.Name, _currentDirectory, out var resolved))
                    paths.Add(resolved);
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
                    _currentDirectory, _stdIn, _stdOut, _stdErr, "tar", memory, cancellationToken).ConfigureAwait(false))
                return 1;
        }

        var status = _mode == Mode.Create
            ? await CreateAsync(host, paths, diagnostics, cancellationToken).ConfigureAwait(false)
            : await ReadArchiveAsync(host, filters, diagnostics, cancellationToken).ConfigureAwait(false);
        return duplicate && status == 0 ? 2 : status;

        void Append(string name, ResolvedPath path)
        {
            if (_mode == Mode.Create)
                paths.Add(path);
            else
                filters.Add(name);
        }
    }
}
