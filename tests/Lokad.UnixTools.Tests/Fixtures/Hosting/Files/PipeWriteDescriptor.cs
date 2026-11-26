using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Writes data into a pipe buffer.
/// </summary>
public sealed class PipeWriteDescriptor : IFileDescriptor
{
    private readonly PipeBuffer _buffer;
    private FileDescriptorState _state;

    internal PipeWriteDescriptor(PipeBuffer buffer)
    {
        _buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
    }

    /// <inheritdoc />
    public ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<DescriptorWriteResult>(cancellationToken);
        }

        if (_state.IsClosed)
        {
            return ValueTask.FromResult(DescriptorWriteResult.WriteFailure);
        }

        return _buffer.WriteAsync(content, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(DescriptorReadBuffer.Failure(ByteReadResult.ReadFailure));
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
        return ValueTask.FromResult(_state.Close(cancellationToken, () => _buffer.CloseWriter()));
    }

    /// <inheritdoc />
    public ValueTask<FileContentSource> GetFinalValue(CancellationToken cancellationToken)
    {
        _state.RequireClosedSuccessfully(cancellationToken);
        return ValueTask.FromResult(FileContentSource.None);
    }
}
