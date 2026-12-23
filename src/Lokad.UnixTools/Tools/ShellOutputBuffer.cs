using System.Buffers;
using System.Buffers.Text;
using System.Text;
using System.Text.Encodings.Web;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

/// <summary>Batches shell output while allowing an arbitrarily large logical stream.</summary>
internal sealed class ShellOutputBuffer : IDisposable
{
    public const int TargetBufferSize = 64 * 1024;

    private readonly IShellHost _host;
    private readonly FileDescriptor _descriptor;
    private readonly CancellationToken _cancellationToken;
    private byte[] _buffer;
    private readonly IMemoryReservation? _memory;
    private int _bufferLength;
    private bool _isOpen = true;

    public ShellOutputBuffer(
        IShellHost host,
        FileDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        _host = host;
        _descriptor = descriptor;
        _cancellationToken = cancellationToken;
        _memory = host.MemoryBudget.Reserve(TargetBufferSize);
        try { _buffer = new byte[TargetBufferSize]; }
        catch { _memory.Dispose(); throw; }
    }

    /// <summary>The caller keeps the pre-admitted buffer reserved and exclusive until disposal.</summary>
    internal ShellOutputBuffer(IShellHost host, FileDescriptor descriptor, byte[] storage, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(storage.Length, TargetBufferSize);
        _host = host;
        _descriptor = descriptor;
        _cancellationToken = cancellationToken;
        _buffer = storage;
    }

    public bool IsOpen => _isOpen;

    /// <summary>Bytes successfully published through this buffer, excluding pending writes.</summary>
    internal long BytesWritten { get; private set; }

    internal FileDescriptor Descriptor => _descriptor;

    /// <summary>Last write outcome, retaining the failure diagnostic for the command to interpret.</summary>
    public DescriptorWriteResult Result { get; private set; } = DescriptorWriteResult.Open;

    // A false result leaves both the buffer and the record untouched.
    internal bool TryWriteRecord(ReadOnlySpan<byte> content, byte terminator)
    {
        if (!_isOpen || content.Length >= _buffer.Length - _bufferLength)
            return false;
        content.CopyTo(_buffer.AsSpan(_bufferLength));
        _bufferLength += content.Length;
        _buffer[_bufferLength++] = terminator;
        return true;
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> content)
    {
        if (!_isOpen || content.IsEmpty)
            return ValueTask.CompletedTask;
        if (content.Length >= TargetBufferSize || content.Length > TargetBufferSize - _bufferLength)
            return FlushAndWriteAsync(content);

        content.Span.CopyTo(_buffer.AsSpan(_bufferLength));
        _bufferLength += content.Length;
        return ValueTask.CompletedTask;
    }

    private async ValueTask FlushAndWriteAsync(ReadOnlyMemory<byte> content)
    {
        await FlushAsync().ConfigureAwait(false);
        if (!_isOpen)
            return;

        if (content.Length >= TargetBufferSize)
        {

            var result = await _host.WriteAsync(_descriptor, content, _cancellationToken)
                .ConfigureAwait(false);
            if (result.CanAcceptMore)
                BytesWritten += content.Length;
            ObserveResult(result);
            return;
        }

        content.Span.CopyTo(_buffer);
        _bufferLength = content.Length;
    }

    /// <summary>Encodes text incrementally without allocating an array for the complete value.</summary>
    public async ValueTask WriteUtf8Async(ReadOnlyMemory<char> value)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        while (_isOpen && !value.IsEmpty)
        {
            var available = TargetBufferSize - _bufferLength;
            if (available < 4)
            {
                await FlushAsync().ConfigureAwait(false);
                if (!_isOpen)
                    return;
                available = TargetBufferSize;
            }

            var charsUsed = EncodeUtf8Prefix(
                value.Span, _buffer.AsSpan(_bufferLength, available), out var bytesWritten);
            _bufferLength += bytesWritten;
            value = value[charsUsed..];
        }

        static int EncodeUtf8Prefix(
            ReadOnlySpan<char> value,
            Span<byte> destination,
            out int bytesWritten)
        {
            var charsUsed = 0;
            bytesWritten = 0;
            while (charsUsed < value.Length)
            {
                var status = Rune.DecodeFromUtf16(value[charsUsed..], out var rune, out var charsConsumed);
                if (status != OperationStatus.Done)
                {
                    rune = Rune.ReplacementChar;
                    charsConsumed = 1;
                }

                if (rune.Utf8SequenceLength > destination.Length - bytesWritten)
                    break;

                bytesWritten += rune.EncodeToUtf8(destination[bytesWritten..]);
                charsUsed += charsConsumed;
            }

            return charsUsed;
        }
    }

    public ValueTask WriteByteAsync(byte value)
    {
        if (!_isOpen)
            return ValueTask.CompletedTask;
        if (_bufferLength == TargetBufferSize)
            return FlushAndWriteByteAsync(value);

        _buffer[_bufferLength++] = value;
        return ValueTask.CompletedTask;
    }

    private async ValueTask FlushAndWriteByteAsync(byte value)
    {
        await FlushAsync().ConfigureAwait(false);
        if (_isOpen)
            _buffer[_bufferLength++] = value;
    }

    /// <summary>Writes quoted JSON from decoded text, preserving printable UTF-8 bytes.</summary>
    internal async ValueTask WriteJsonStringAsync(ReadOnlyMemory<char> value)
    {
        await WriteByteAsync((byte)'"').ConfigureAwait(false);
        var start = 0;
        for (var i = 0; i < value.Length && _isOpen; i++)
        {
            if ((i & 0x3fff) == 0)
                _cancellationToken.ThrowIfCancellationRequested();
            var c = value.Span[i];
            if (c >= ' ' && c is not ('"' or '\\'))
                continue;
            await WriteUtf8Async(value[start..i]).ConfigureAwait(false);
            var escape = c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => $"\\u{(int)c:x4}"
            };
            await WriteUtf8Async(escape.AsMemory()).ConfigureAwait(false);
            start = i + 1;
        }
        await WriteUtf8Async(value[start..]).ConfigureAwait(false);
        await WriteByteAsync((byte)'"').ConfigureAwait(false);
    }

    /// <summary>Escapes UTF-8 JSON string content without surrounding quotes or a whole-value allocation.</summary>
    /// <remarks>Uses the default JSON escaping and malformed-byte replacement rules.</remarks>
    public async ValueTask WriteJsonStringContentAsync(ReadOnlyMemory<byte> value)
    {
        while (_isOpen && !value.IsEmpty)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var status = JavaScriptEncoder.Default.EncodeUtf8(value.Span,
                _buffer.AsSpan(_bufferLength, TargetBufferSize - _bufferLength),
                out var consumed, out var written, isFinalBlock: true);
            _bufferLength += written;
            value = value[consumed..];
            if (status == OperationStatus.Done)
                break;
            if (status != OperationStatus.DestinationTooSmall)
                throw new InvalidOperationException($"Unexpected JSON encoding status: {status}.");
            await FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Base64 encodes directly into the output buffer, padding only the last chunk.</summary>
    internal async ValueTask WriteBase64Async(ReadOnlyMemory<byte> value)
    {
        while (_isOpen && !value.IsEmpty)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(value.Length, (TargetBufferSize - _bufferLength) / 4 * 3);
            if (length == 0)
            {
                await FlushAsync().ConfigureAwait(false);
                continue;
            }
            var status = Base64.EncodeToUtf8(value.Span[..length], _buffer.AsSpan(_bufferLength),
                out var consumed, out var written);
            if (status != OperationStatus.Done)
                throw new InvalidOperationException($"Unexpected Base64 encoding status: {status}.");
            _bufferLength += written;
            value = value[consumed..];
        }
    }

    public async ValueTask WriteRepeatedByteAsync(byte value, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        while (_isOpen && count > 0)
        {
            if (_bufferLength == TargetBufferSize)
                await FlushAsync().ConfigureAwait(false);
            if (!_isOpen)
                break;

            var batchCount = Math.Min(count, TargetBufferSize - _bufferLength);
            _buffer.AsSpan(_bufferLength, batchCount).Fill(value);
            _bufferLength += batchCount;
            count -= batchCount;
        }
    }

    public async ValueTask WriteIntegerAsync(long value)
    {
        const int MaximumFormattedLength = 20;
        if (!_isOpen)
            return;

        if (_bufferLength > TargetBufferSize - MaximumFormattedLength)
            await FlushAsync().ConfigureAwait(false);
        if (!_isOpen)
            return;

        if (!Utf8Formatter.TryFormat(value, _buffer.AsSpan(_bufferLength), out var bytesWritten))
            throw new InvalidOperationException("The output buffer could not format a 64-bit integer.");

        _bufferLength += bytesWritten;
    }

    /// <summary>Publishes a full buffer before the caller performs further input effects.</summary>
    public ValueTask FlushIfFullAsync() =>
        _bufferLength == TargetBufferSize ? FlushAsync() : ValueTask.CompletedTask;

    public async ValueTask FlushAsync()
    {
        if (!_isOpen || _bufferLength == 0)
            return;

        var result = await _host.WriteAsync(
                _descriptor,
                _buffer.AsMemory(0, _bufferLength),
                _cancellationToken)
            .ConfigureAwait(false);
        if (result.CanAcceptMore)
            BytesWritten += _bufferLength;
        ObserveResult(result);
        _bufferLength = 0;
    }

    /// <summary>Shares the outcome of a write through this buffer's host handle.</summary>
    internal void ObserveResult(DescriptorWriteResult result)
    {
        if (!_isOpen)
            return;
        _isOpen = result.CanAcceptMore;
        Result = result;
    }

    public void Dispose()
    {
        _buffer = Array.Empty<byte>();
        _bufferLength = 0;
        _isOpen = false;
        _memory?.Dispose();
    }
}
