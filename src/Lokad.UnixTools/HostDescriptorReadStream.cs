using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools;

/// <summary>
///     Wraps an <see cref="IShellHost"/> descriptor as a readable <see cref="Stream"/>
///     so that consumers can pull bytes lazily without buffering all input.
/// </summary>
public sealed class HostDescriptorReadStream : Stream
{
    private readonly Func<Memory<byte>, CancellationToken, ValueTask<ByteReadResult>> _read;
    private readonly CancellationToken _cancellationToken;
    private ByteReadResult _pendingError;
    private bool _reachedEof;
    private readonly Func<CancellationToken, ValueTask<DescriptorReadInfo>>? _getReadInfo;
    private readonly Func<long, Memory<byte>, CancellationToken, ValueTask<DescriptorReadAtResult>>? _readAt;
    private long? _length;
    private long _position;
    private bool _started;
    private long _cacheStart = -1;
    private int _cacheLength;
    private byte[]? _cache;
    private IMemoryReservation? _cacheMemory;
    private bool _disposed;

    public HostDescriptorReadStream(IShellHost host, FileDescriptor descriptor, CancellationToken cancel)
        : this((buffer, token) => host.ReadBytesAsync(descriptor, buffer, token), cancel)
    {
        _getReadInfo = token => host.GetReadInfoAsync(descriptor, token);
        _readAt = (offset, destination, token) => host.ReadAtAsync(descriptor, offset, destination, token);
    }

    /// <summary>Adapts another descriptor byte reader without transferring descriptor ownership.</summary>
    internal HostDescriptorReadStream(
        Func<Memory<byte>, CancellationToken, ValueTask<ByteReadResult>> read, CancellationToken cancel)
    {
        _read = read;
        _cancellationToken = cancel;
    }

    /// <summary>A failure already observed, even if its last bytes were returned to the consumer.</summary>
    public ByteReadResult ReadFailure => _pendingError;

    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed && _length.HasValue;
    public override bool CanWrite => false;
    public override long Length => _length ?? throw new NotSupportedException();

    public override long Position
    {
        get => CanSeek ? _position : throw new NotSupportedException();
        set => Seek(value, SeekOrigin.Begin);
    }

    /// <summary>Enables an independent cursor over the opened file version, with a charged bounded cache.</summary>
    /// <remarks>Call before reading. Unsupported sources remain sequential; admission failure never changes strategy.</remarks>
    public async ValueTask EnableRandomAccessAsync(IMemoryBudget budget, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _cancellationToken.ThrowIfCancellationRequested();
        cancellationToken.ThrowIfCancellationRequested();
        if (CanSeek)
            return;
        if (_started)
            throw new InvalidOperationException("Enable random access before reading.");
        if (_getReadInfo is not { } inspect || _readAt == null)
            return;
        using var cancellation = CancellationTokenScope.Combine(_cancellationToken, cancellationToken);
        var info = await inspect(cancellation.Token).ConfigureAwait(false);
        if (info.Error is { } error)
            throw new ShellDescriptorReadException(error);
        cancellation.Token.ThrowIfCancellationRequested();
        if (!info.SupportsReadAt || info.Length is not { } length)
            return;
        var memory = budget.Reserve(DescriptorReader.BufferSize);
        try { _cache = new byte[DescriptorReader.BufferSize]; }
        catch { memory.Dispose(); throw; }
        _cacheMemory = memory;
        _length = length;
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _cancellationToken.ThrowIfCancellationRequested();
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty)
            return 0;
        _started = true;
        if (_cache is { } cache && _readAt is { } readAt)
        {
            using var combined = CancellationTokenScope.Combine(_cancellationToken, cancellationToken);
            if (_position < _cacheStart || _position >= _cacheStart + _cacheLength)
            {
                // Drain valid bytes from partial failures before reporting their diagnostic.
                _pendingError.ThrowIfError();
                if (_position >= Length)
                    return 0;
                _cacheStart = -1;
                _cacheLength = 0;
                var range = await readAt(_position, cache.AsMemory(0, (int)Math.Min(cache.Length, Length - _position)), combined.Token)
                    .ConfigureAwait(false);
                if (range.Read is not { } read)
                    throw new IOException("Descriptor no longer supports positional reads.");
                _cacheStart = _position;
                _cacheLength = read.BytesRead;
                if (read.IsError)
                {
                    _pendingError = read;
                    if (read.BytesRead == 0)
                        read.ThrowIfError();
                }
            }
            var offset = (int)(_position - _cacheStart);
            var count = Math.Min(buffer.Length, _cacheLength - offset);
            cache.AsMemory(offset, count).CopyTo(buffer);
            _position += count;
            return count;
        }
        _pendingError.ThrowIfError();
        if (_reachedEof)
            return 0;

        using var cancellation = CancellationTokenScope.Combine(_cancellationToken, cancellationToken);
        var result = await _read(buffer, cancellation.Token)
            .ConfigureAwait(false);
        if (result.IsError)
        {
            _pendingError = result;
            if (result.BytesRead == 0)
                result.ThrowIfError();
        }

        _reachedEof = result.ReachedEoF;

        return result.BytesRead;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pendingError.ThrowIfError();
        if (_length is not { } length)
            throw new NotSupportedException();
        return _position = StreamSeeking.ResolvePosition(_position, length, offset, origin);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            _cache = null;
            _cacheMemory?.Dispose();
            _cacheMemory = null;
        }
        base.Dispose(disposing);
    }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
