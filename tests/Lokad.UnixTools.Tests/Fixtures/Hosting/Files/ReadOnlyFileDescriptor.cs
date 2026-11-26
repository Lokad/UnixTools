using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Files;

/// <summary>Rejects writes to a read-only open, including before its first read.</summary>
/// <remarks>The backing owns the cursor and terminal-close state; this wrapper never publishes a delta.</remarks>
internal sealed class ReadOnlyFileDescriptor(IFileDescriptor inner, long? size) : IFileDescriptor
{
    /// <summary>Byte length of the content captured by this open, without reading or publishing it.</summary>
    public long? Size { get; } = size;

    /// <inheritdoc />
    public ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(DescriptorWriteResult.WriteFailure);
    }

    /// <inheritdoc />
    public ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken) =>
        inner.ReadAsync(request, cancellationToken);

    /// <inheritdoc />
    public async ValueTask<DescriptorReadInfo> GetReadInfoAsync(CancellationToken cancellationToken)
    {
        var info = await inner.GetReadInfoAsync(cancellationToken).ConfigureAwait(false);
        if (info.Error.HasValue || info.Length.HasValue || Size == null)
            return info;
        return info.SupportsReadAt ? DescriptorReadInfo.RandomAccess(Size) : DescriptorReadInfo.Sequential(Size);
    }

    /// <inheritdoc />
    public ValueTask<DescriptorReadAtResult> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken) =>
        inner.ReadAtAsync(offset, destination, cancellationToken);

    /// <inheritdoc />
    public ValueTask<bool> CloseAsync(CancellationToken cancellationToken) =>
        inner.CloseAsync(cancellationToken);

    /// <inheritdoc />
    public ValueTask<FileContentSource> GetFinalValue(CancellationToken cancellationToken) =>
        inner.GetFinalValue(cancellationToken);
}
