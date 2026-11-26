using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Reads data from an accumulator buffer.
/// </summary>
internal sealed class AccumulatorReadDescriptor : IFileDescriptor
{
    private readonly AccumulatorBuffer _buffer;
    private FileDescriptorState _state;

    internal AccumulatorReadDescriptor(AccumulatorBuffer buffer)
    {
        _buffer = buffer;
    }

    /// <inheritdoc />
    public ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        return cancellationToken.IsCancellationRequested
            ? ValueTask.FromCanceled<DescriptorWriteResult>(cancellationToken)
            : ValueTask.FromResult(DescriptorWriteResult.WriteFailure);
    }

    /// <inheritdoc />
    public ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _state.IsClosed ? ValueTask.FromResult(DescriptorReadBuffer.Failure(ByteReadResult.ReadFailure))
            : _buffer.ReadAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<DescriptorReadInfo> GetReadInfoAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(default(DescriptorReadInfo));
    }

    public ValueTask<DescriptorReadAtResult> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(default(DescriptorReadAtResult));
    }

    /// <inheritdoc />
    public ValueTask<bool> CloseAsync(CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(_state.Close(cancellationToken, _buffer.CloseReader));
    }

    /// <inheritdoc />
    public ValueTask<FileContentSource> GetFinalValue(CancellationToken cancellationToken)
    {
        _state.RequireClosedSuccessfully(cancellationToken);
        return ValueTask.FromResult(FileContentSource.None);
    }
}
