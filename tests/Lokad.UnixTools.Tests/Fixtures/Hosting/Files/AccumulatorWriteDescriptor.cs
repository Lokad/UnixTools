using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Writes data into an accumulator buffer.
/// </summary>
public sealed class AccumulatorWriteDescriptor : IFileDescriptor
{
    private readonly AccumulatorBuffer _buffer;
    private FileDescriptorState _state;

    internal AccumulatorWriteDescriptor(AccumulatorBuffer buffer)
    {
        _buffer = buffer;
    }

    /// <inheritdoc />
    public ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<DescriptorWriteResult>(cancellationToken);

        if (_state.IsClosed)
            return ValueTask.FromResult(DescriptorWriteResult.WriteFailure);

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

    /// <summary>
    /// Gets the current buffered content.
    /// </summary>
    public ReadOnlyMemory<byte> Content =>
        _buffer.Content;

    /// <summary>Whether capture discarded bytes before the caller read the content.</summary>
    public bool IsTruncated => _buffer.IsTruncated;

    /// <summary>
    /// Gets the current buffered content decoded as UTF-8 text.
    /// </summary>
    public string TextContent =>
        Encoding.UTF8.GetString(_buffer.Content.Span);
}
