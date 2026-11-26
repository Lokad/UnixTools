using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Provides the current content of a file-backed descriptor while it remains open.
/// </summary>
/// <remarks>
/// <see cref="IFileDescriptor"/> also represents pipes, streams, and accumulators, whose content
/// cannot necessarily be captured as a stable <see cref="FileContentSource"/> while they remain
/// open. This specialization is for file-backed descriptors that can expose their current length
/// and publish a snapshot without closing, allowing subsequent appends to continue.
/// </remarks>
internal interface IFileContentDescriptor : IFileDescriptor
{
    /// <summary> Gets the current byte length, including successful writes made before close. </summary>
    long CurrentLength { get; }

    /// <summary>
    /// Captures content written so far without closing the descriptor. Implementations must allow
    /// subsequent appends to continue without modifying the returned snapshot. A changed blob may
    /// require a full-file commit; callers must propagate cancellation and close after store failure.
    /// Faulted descriptors must reject publication instead of exposing their original content.
    /// </summary>
    ValueTask<FileContentSource> GetCurrentValue(CancellationToken cancellationToken);
}
