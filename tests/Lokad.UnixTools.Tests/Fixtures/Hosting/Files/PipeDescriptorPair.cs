using IShellPipeMonitor = Lokad.Bash.IShellPipeMonitor;
using Lokad.UnixTools.Hosting.Memory;
using System.Threading;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Provides paired read/write descriptors for an in-memory pipe.
/// </summary>
/// <param name="read">The read descriptor.</param>
/// <param name="write">The write descriptor.</param>

public sealed class PipeDescriptorPair(IFileDescriptor read, IFileDescriptor write)
{
    /// <summary>
    /// Gets the read descriptor.
    /// </summary>
    public IFileDescriptor Read { get; } = read;

    /// <summary>
    /// Gets the write descriptor.
    /// </summary>
    public IFileDescriptor Write { get; } = write;

    /// <summary>
    /// Creates a bounded byte pipe with paired descriptors and the specified lifetime token.
    /// </summary>
    /// <param name="lifetimeToken">The token whose cancellation closes pipeline pipes.</param>
    /// <param name="monitor">Optional tracking of pending reads on this pipeline.</param>
    public static PipeDescriptorPair Create(CancellationToken lifetimeToken, IShellPipeMonitor? monitor, IMemoryBudget memoryBudget)
    {
        var buffer = new PipeBuffer(lifetimeToken, monitor, memoryBudget);
        return new PipeDescriptorPair(new PipeReadDescriptor(buffer), new PipeWriteDescriptor(buffer));
    }
}
