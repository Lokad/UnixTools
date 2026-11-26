using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Models an owned file descriptor used by <see cref="IShellHost"/> implementations.
/// </summary>
/// <remarks>
/// A host must serialize calls and outstanding read borrows for each descriptor. Implementations keep cursor and stream
/// state that cannot be read, written, or closed concurrently.
/// </remarks>
public interface IFileDescriptor
{
    /// <summary>
    /// Writes bytes to the descriptor.
    /// </summary>
    /// <param name="content">The content to write.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The write result, preserving downstream closure separately from failure and its known cause.</returns>
    /// <remarks>
    /// File descriptors advance their shared read/write cursor; append mode selects EOF per write.
    /// Failures supply an operation error, leaving exit status to commands.
    /// Cancellation and underlying I/O exceptions may propagate.
    /// </remarks>
    ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken);

    /// <summary>Borrows a bounded window from the shared byte cursor.</summary>
    /// <remarks>
    /// The caller serializes reads, writes and close until the returned borrow is disposed.
    /// Evaluate MinimumBytes under that serialization; a continued read may restart after an alias advances.
    /// Disposal commits only its marked prefix. Buffer memory may be reused after disposal.
    /// The maximum bounds the offered data; only the minimum can require waiting. Return fewer
    /// bytes only at EOF or failure. Read-ahead retains unconsumed bytes across cancellation and
    /// thrown refills, except bytes lost within a failing underlying I/O operation itself.
    /// EOF and failures are distinct. Providers decide whether Retain can avoid a copy.
    /// </remarks>
    ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken);

    /// <summary>Inspects read capabilities and available length without moving the sequential cursor.</summary>
    /// <remarks>May open a deferred source; must not seek, scan, or buffer it to discover capabilities.</remarks>
    ValueTask<DescriptorReadInfo> GetReadInfoAsync(CancellationToken cancellationToken);

    /// <summary>Copies bytes from an absolute offset without consuming the shared sequential cursor.</summary>
    /// <remarks>
    /// The caller supplies nonempty destination storage and a nonnegative offset.
    /// The owner serializes access with reads, writes, borrows and close. Preserve sequential lookahead
    /// and continuations even when positional I/O fails. Unsupported access returns the default without
    /// consuming bytes. Expected failures carry diagnostics; cancellation and unexpected failures propagate.
    /// </remarks>
    ValueTask<DescriptorReadAtResult> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken);

    /// <summary>
    /// Closes the descriptor.
    /// </summary>
    /// <remarks>
    /// Cancellation is observed before close ownership is claimed. Once claimed,
    /// complete cleanup and finalization without observing later caller cancellation.
    /// The descriptor is terminal even when cleanup throws; later uncanceled close
    /// calls return false and no final value is available after a failed cleanup.
    /// Attempt disposal of owned resources even if finalization fails, preserving
    /// that failure when disposal also throws. Wrappers must preserve this contract.
    /// </remarks>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// True when this call claimed and completed the close; false when another call
    /// had already claimed it. Cleanup failures are propagated as exceptions.
    /// </returns>
    ValueTask<bool> CloseAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Gets the final content source after <see cref="CloseAsync"/> returned true.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The final content source.</returns>
    /// <exception cref="InvalidOperationException">
    /// The descriptor has not closed successfully.
    /// </exception>
    ValueTask<FileContentSource> GetFinalValue(CancellationToken cancellationToken);
}
