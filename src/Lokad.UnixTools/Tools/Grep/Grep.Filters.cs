using Lokad.UnixTools.Hosting.Tools;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Grep
{
    private abstract record FilterSource;
    private sealed record InlineFilter(FileTraversal.Rule Rule) : FilterSource;
    private sealed record ExclusionFile(ResolvedPath Path) : FilterSource;

    // File rules occupy the same position as --exclude-from. Copy each record out of the
    // reusable reader and charge it to the search scope before advancing to the next one.
    private async Task<IReadOnlyList<FileTraversal.Rule>?> LoadFiltersAsync(
        IShellHost host, ShellDiagnosticWriter diagnostics, IMemoryBudget memory, CancellationToken cancellationToken)
    {
        if (_filters.Count == 0)
            return [];
        using var retained = new MemoryCapacity(memory, 0);
        retained.Grow(96L * _filters.Count);
        var rules = new List<FileTraversal.Rule>(_filters.Count);
        foreach (var source in _filters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source is InlineFilter inline)
            {
                rules.Add(inline.Rule);
                continue;
            }

            var path = ((ExclusionFile)source).Path;
            var stdin = path.Display.Span.SequenceEqual("-"u8);
            var opened = stdin ? FileOpenResult.Opened(_stdIn, null)
                : await host.OpenFileAsync(path.Lookup, cancellationToken).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } descriptor)
            {
                await ReportFileErrorAsync(diagnostics, ShellToolErrors.FormatPathError("grep", path.Display, opened.Error),
                    cancellationToken).ConfigureAwait(false);
                return null;
            }

            var loaded = false;
            OperationError? failure = null;
            try
            {
                using var scratch = new MemoryCapacity(memory, 0);
                using var reader = new DelimitedRecordReader(host, descriptor, (byte)'\n', DelimitedRecordStorage.Reusable,
                    scratch.Grow, keepBorrow: false, cancellationToken);
                while (await reader.ReadNextAsync().ConfigureAwait(false) is { } record)
                {
                    retained.Grow(96L + record.Content.Length);
                    rules.Add(new FileTraversal.Rule(record.Content.ToArray(), Include: false));
                }
                failure = reader.ReadFailure.Error;
                loaded = !failure.HasValue;
            }
            finally
            {
                if (!stdin)
                {
                    var close = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !loaded).ConfigureAwait(false);
                    failure ??= close;
                }
            }
            if (failure is { } error)
            {
                await ReportReadErrorAsync(diagnostics, path.Display, error, cancellationToken).ConfigureAwait(false);
                return null;
            }
        }
        retained.DetachReservation();
        return rules;
    }
}
