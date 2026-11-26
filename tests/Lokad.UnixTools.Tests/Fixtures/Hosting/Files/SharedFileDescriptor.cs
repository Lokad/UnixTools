using IShellPipeMonitor = Lokad.Bash.IShellPipeMonitor;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Owns a physical descriptor shared by the evaluator's logical descriptor mappings.
/// </summary>
internal sealed class SharedFileDescriptor(IFileDescriptor descriptor)
{
    private readonly Lock _releaseLock = new();
    private bool _released;

    /// <summary>Gets the physical descriptor behind the host handle.</summary>
    public IFileDescriptor Descriptor { get; } = descriptor;

    /// <summary>The producer connection, shared by aliases of a pipe write endpoint.</summary>
    public IShellPipeMonitor? PipeWriter { get; init; }

    /// <summary>The input dependency for callers awaiting a pipe read endpoint's cleanup.</summary>
    public IShellPipeMonitor? PipeReader { get; init; }

    /// <summary>
    /// Releases the host handle and closes its physical descriptor once.
    /// </summary>
    /// <remarks>
    /// Once ownership is released it is never restored, including when
    /// physical descriptor cleanup throws.
    /// </remarks>
    public ValueTask<bool> ReleaseAsync()
    {
        lock (_releaseLock)
        {
            if (_released)
                return ValueTask.FromResult(false);
            _released = true;
        }

        // Releasing a handle is ownership cleanup. A canceled command token must not leak the physical descriptor.
        return Descriptor.CloseAsync(CancellationToken.None);
    }
}
