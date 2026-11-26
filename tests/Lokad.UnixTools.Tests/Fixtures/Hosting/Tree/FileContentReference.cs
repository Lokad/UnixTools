using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Lokad.UnixTools.Tree;

/// <summary>A reference to one immutable file version, without an open stream or descriptor.</summary>
/// <remarks>
/// Creating a reference must not retrieve file bytes. The reference must remain bound to the
/// selected version after edits, renames, or deletion, including changes in the backing provider.
/// Implementations must support concurrent opens without accessing mutable file-tree state.
/// </remarks>
public abstract class FileContentReference
{
    protected FileContentReference(long? size)
    {
        if (size is < 0)
            throw new ArgumentOutOfRangeException(nameof(size));
        Size = size;
    }

    /// <summary>The exact byte length, or null when it cannot be obtained without reading content.</summary>
    public long? Size { get; }

    /// <summary>
    /// Opens an independent readable stream positioned at the beginning of the selected version.
    /// The caller owns the returned stream. On failure or cancellation, the implementation must
    /// dispose any stream it created. Return null when the selected version is unavailable;
    /// never substitute the latest version. Cancellation and unexpected I/O failures propagate.
    /// </summary>
    public abstract Task<Stream?> TryOpenReadAsync(CancellationToken cancellationToken);
}
