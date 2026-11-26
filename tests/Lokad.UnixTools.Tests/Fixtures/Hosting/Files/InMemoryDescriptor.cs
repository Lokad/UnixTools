using System;
using Lokad.UnixTools.Hosting;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Implements an in-memory descriptor that supports read and write modes.
/// </summary>
/// <remarks>Write buffers use the shared allowance; published snapshots retain their reservations.</remarks>
public sealed class InMemoryDescriptor : IFileContentDescriptor
{
    private readonly ReadOnlyMemory<byte> _source;
    private readonly bool _includeSourceOnWrite;
    private readonly IMemoryBudget _memoryBudget;
    private ByteMemoryBuilder? _buffer;
    private DescriptorMode _mode;
    private FileDescriptorState _state;
    private int _readOffset;
    private ReadOnlyMemory<byte> _writtenInline = ReadOnlyMemory<byte>.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryDescriptor"/> class.
    /// </summary>
    /// <param name="content">The initial content for read mode.</param>
    /// <param name="includeSourceOnWrite"> If true, writing appends. If false, writing truncates existing content. </param>
    /// <param name="memoryBudget">The shared allowance for writable storage.</param>
    public InMemoryDescriptor(ReadOnlyMemory<byte> content, bool includeSourceOnWrite, IMemoryBudget memoryBudget)
    {
        _source = content;
        _includeSourceOnWrite = includeSourceOnWrite;
        _memoryBudget = memoryBudget;
    }

    /// <summary>
    /// Gets the current buffered content.
    /// </summary>
    public ReadOnlyMemory<byte> Content =>
        _mode == DescriptorMode.Write
            ? _buffer?.ToMemory() ?? _writtenInline
            : _source;

    /// <inheritdoc />
    long IFileContentDescriptor.CurrentLength => Content.Length;

    /// <inheritdoc />
    public ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_state.IsClosed)
            return ValueTask.FromResult(DescriptorWriteResult.WriteFailure);

        var buffer = GetWriteBuffer();
        if (buffer == null)
            return ValueTask.FromResult(DescriptorWriteResult.WriteFailure);

        buffer.Append(content);
        return ValueTask.FromResult(DescriptorWriteResult.Open);

        ByteMemoryBuilder? GetWriteBuffer()
        {
            if (_mode == DescriptorMode.Read)
                return null;
            if (_buffer is { } existing)
                return existing;

            var created = new ByteMemoryBuilder(_includeSourceOnWrite ? _source.Length : 0, _memoryBudget);
            if (_includeSourceOnWrite && !_source.IsEmpty)
                created.Append(_source);

            _buffer = created;
            _mode = DescriptorMode.Write;
            return created;
        }
    }

    private DescriptorReadBufferOwner? _readBuffers;

    /// <inheritdoc />
    public ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_state.IsClosed || _mode == DescriptorMode.Write)
            return ValueTask.FromResult(DescriptorReadBuffer.Failure(ByteReadResult.ReadFailure));
        _mode = DescriptorMode.Read;
        if (_readOffset >= _source.Length)
            return ValueTask.FromResult(DescriptorReadBuffer.EndOfFile);
        var length = Math.Min(request.MaximumBytes, _source.Length - _readOffset);
        return ValueTask.FromResult((_readBuffers ??= new(count => _readOffset += count, _memoryBudget)).Borrow(_source.Slice(_readOffset, length),
            ByteReadResult.Success(length, _readOffset + length == _source.Length), canRetain: true));
    }

    /// <inheritdoc />
    public ValueTask<DescriptorReadInfo> GetReadInfoAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_state.IsClosed || _mode == DescriptorMode.Write
            ? DescriptorReadInfo.Failure(OperationError.BadFileDescriptor) : DescriptorReadInfo.RandomAccess(_source.Length));
    }

    /// <inheritdoc />
    public ValueTask<DescriptorReadAtResult> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (destination.IsEmpty)
            throw new ArgumentException("Destination must not be empty.", nameof(destination));
        cancellationToken.ThrowIfCancellationRequested();
        if (_state.IsClosed || _mode == DescriptorMode.Write)
            return ValueTask.FromResult(DescriptorReadAtResult.Failure(OperationError.BadFileDescriptor));
        _mode = DescriptorMode.Read;
        var count = (int)Math.Min(destination.Length, Math.Max(0, _source.Length - offset));
        if (count != 0)
            _source.Slice((int)offset, count).CopyTo(destination);
        return ValueTask.FromResult(DescriptorReadAtResult.FromRead(count == 0 ? ByteReadResult.EndOfFile
            : ByteReadResult.Success(count, offset + count == _source.Length)));
    }

    /// <inheritdoc />
    public ValueTask<bool> CloseAsync(CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(_state.Close(cancellationToken, Close));

        void Close()
        {
            if (_mode == DescriptorMode.Write)
            {
                _writtenInline = _buffer?.DetachSnapshot() ?? ReadOnlyMemory<byte>.Empty;
                _buffer?.Dispose();
                _buffer = null;
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<FileContentSource> GetFinalValue(CancellationToken cancellationToken)
    {
        _state.RequireClosedSuccessfully(cancellationToken);

        return _mode switch
        {
            DescriptorMode.Write => ValueTask.FromResult(FileContentSource.FromInline(_writtenInline)),
            DescriptorMode.Read => ValueTask.FromResult(FileContentSource.FromInline(_source)),
            DescriptorMode.None => ValueTask.FromResult(FileContentSource.FromInline(_source)),
            _ => ValueTask.FromResult(FileContentSource.None)
        };
    }

    /// <inheritdoc />
    ValueTask<FileContentSource> IFileContentDescriptor.GetCurrentValue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(FileContentSource.FromInline(Content));
    }

    private enum DescriptorMode
    {
        None,
        Read,
        Write
    }
}
