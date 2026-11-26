using System;

namespace Lokad.UnixTools.Hosting;

/// <summary>A host-owned content snapshot that can be opened later without resolving its path again.</summary>
/// <remarks>
/// Resolving a snapshot allocates no descriptor and holds no disposable resources. Only the originating
/// host may open it. Implementations retain immutable content or a version reference, never an open
/// stream. The snapshot may be opened repeatedly, with an independent cursor for each open.
/// Hosts may override equality to recognize the same captured content without I/O. Equality must
/// include host ownership; unequal snapshots need not have different bytes.
/// </remarks>
public abstract class FileSnapshot
{
    /// <summary>Initializes the scheduling information without fetching content bytes.</summary>
    protected FileSnapshot(long? size, bool isBuffered)
    {
        if (size < 0)
            throw new ArgumentOutOfRangeException(nameof(size));
        Size = size;
        IsBuffered = isBuffered;
    }

    /// <summary>The known nonnegative content length, or null when unavailable without reading.</summary>
    public long? Size { get; }

    /// <summary>Whether reading this snapshot needs no external I/O, allowing matching during other loads.</summary>
    public bool IsBuffered { get; }
}
