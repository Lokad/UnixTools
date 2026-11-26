using System;
using Lokad.UnixTools.Hosting;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Borrows byte buffers from a read-only stream-backed descriptor.
/// </summary>
/// <remarks>
/// Disposing a borrow advances the shared cursor by its marked prefix. The descriptor owns
/// the supplied stream and disposes it when closed. A thrown refill cannot restore bytes
/// consumed by the failing stream operation itself.
/// </remarks>
public sealed class StreamFileDescriptor : IFileDescriptor
{
    private const int BufferSizeBytes = 4 * 1024 * 1024;

    private readonly Stream _stream;
    private readonly StreamDescriptorReader _reader;
    private FileDescriptorState _state;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamFileDescriptor"/> class.
    /// </summary>
    /// <param name="stream">The readable stream whose ownership transfers to the descriptor.</param>
    public StreamFileDescriptor(Stream stream, IMemoryBudget memoryBudget)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        if (!stream.CanRead)
        {
            throw new ArgumentException("Stream must be readable.", nameof(stream));
        }

        _reader = new StreamDescriptorReader(stream, BufferSizeBytes, memoryBudget);
    }

    /// <inheritdoc />
    public ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<DescriptorWriteResult>(cancellationToken);
        }

        return ValueTask.FromResult(DescriptorWriteResult.WriteFailure);
    }

    /// <inheritdoc />
    public ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _state.IsClosed
            ? ValueTask.FromResult(DescriptorReadBuffer.Failure(ByteReadResult.ReadFailure))
            : _reader.ReadAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<DescriptorReadInfo> GetReadInfoAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_state.IsClosed
            ? DescriptorReadInfo.Failure(OperationError.BadFileDescriptor) : _reader.GetReadInfo());
    }

    /// <inheritdoc />
    public ValueTask<DescriptorReadAtResult> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _state.IsClosed ? ValueTask.FromResult(DescriptorReadAtResult.Failure(OperationError.BadFileDescriptor))
            : _reader.ReadAtAsync(offset, destination, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<bool> CloseAsync(CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(_state.Close(cancellationToken, Close));

        void Close()
        {
            try
            {
                _stream.Dispose();
            }
            finally
            {
                _reader.Dispose();
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<FileContentSource> GetFinalValue(CancellationToken cancellationToken)
    {
        _state.RequireClosedSuccessfully(cancellationToken);
        return ValueTask.FromResult(FileContentSource.None);
    }
}
