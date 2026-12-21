using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>Batches missing captures without replacing versions or failures supplied by discovery.</summary>
/// <remarks>
/// One caller adds and flushes files in discovery order. Consume an available prefix before another
/// lookup can block or fail. Consumers own filtering, diagnostics, loading and stopping; returning false
/// discards the unvisited suffix. The consumer may filter its scratch list but must not retain it.
/// A null resolver result leaves missing captures for the consumer's per-file fallback.
/// </remarks>
internal sealed class FileSnapshotBatch(
    FileSnapshotRequest snapshots,
    Func<IReadOnlyList<FilePathLookup>, Task<IReadOnlyList<FilePathResolutionResult>?>> tryResolve,
    Func<List<DiscoveredFile>, Task<bool>> consume,
    MemoryCapacity memory,
    CancellationToken cancellationToken)
{
    internal const int MaximumFiles = 256;
    private const int EntryMemoryBytes = 768;
    private readonly List<DiscoveredFile> _pending = [];
    private bool _canContinue = true;

    public bool HasPendingFiles => _pending.Count > 0;

    public Task<bool> AddAsync(ResolvedPath path, FileSnapshotResult? captured) =>
        AddAsync(new DiscoveredFile(path, captured));

    public async Task<bool> AddAsync(DiscoveredFile file)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_canContinue)
            return false;
        // Includes batch/list storage and temporary resolution results; reuse credit across batches.
        memory.Grow(EntryMemoryBytes);
        _pending.Add(file);
        return _pending.Count < MaximumFiles || await FlushAsync().ConfigureAwait(false);
    }

    public async Task<bool> FlushAsync()
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_canContinue || _pending.Count == 0)
            return _canContinue;
        try
        {
            var firstUnresolved = snapshots == FileSnapshotRequest.Capture
                ? _pending.FindIndex(file => file.Resolution is null) : -1;
            if (firstUnresolved > 0)
            {
                var captured = _pending.GetRange(0, firstUnresolved);
                _pending.RemoveRange(0, firstUnresolved);
                _canContinue = await consume(captured).ConfigureAwait(false);
                if (!_canContinue)
                    return false;
            }
            if (firstUnresolved >= 0)
            {
                var unresolved = _pending.Where(file => file.Resolution is null).Select(file => file.Path.Lookup).ToArray();
                var resolved = await tryResolve(unresolved).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (resolved is not null)
                {
                    var resolvedIndex = 0;
                    for (var index = 0; index < _pending.Count; index++)
                    {
                        if (_pending[index].Resolution is not null)
                            continue;
                        _pending[index] = _pending[index] with
                        {
                            Resolution = resolved[resolvedIndex++].File
                                ?? throw new InvalidOperationException("The host did not return the requested file resolution.")
                        };
                    }
                }
            }
            _canContinue = await consume(_pending).ConfigureAwait(false);
            return _canContinue;
        }
        finally
        {
            _pending.Clear();
            memory.Resize(0);
        }
    }
}

/// <summary>A discovered path with its captured version or failure; null means capture is still needed.</summary>
internal readonly record struct DiscoveredFile(ResolvedPath Path, FileSnapshotResult? Resolution)
{
    // Only an explicit operand may consume a live stream. A listed file could change kind before capture.
    internal FilePathKind? OperandKind { get; init; }
    internal bool IsExplicitFifo => OperandKind == FilePathKind.Fifo && Resolution is { IsFifo: true };
}
