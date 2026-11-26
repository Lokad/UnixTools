using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Memory;
using System.Buffers;

namespace Lokad.UnixTools.Helpers;

/// <summary>Bounds buffered content and optionally admits capacity and replacement overlap before allocation.</summary>
public sealed class BoundedMemoryStream(long maxLength, Func<Exception> limitError) : MemoryStream, IBufferWriter<byte>
{
    private IMemoryReservation? _memory;

    /// <summary>Admits buffer capacity and replacement overlap through the caller's allowance.</summary>
    public static BoundedMemoryStream CreateGoverned(long maxLength, Func<Exception> limitError, IMemoryBudget budget) =>
        new(maxLength, limitError) { _memory = budget.Reserve(0) };

    public override int Capacity
    {
        get => base.Capacity;
        set
        {
            if (value > base.Capacity)
                _memory?.Resize(checked((long)base.Capacity + value));
            try { base.Capacity = value; }
            finally { _memory?.Resize(base.Capacity); }
        }
    }

    /// <summary>Admits writable capacity before encoders access it, including replacement overlap.</summary>
    public Memory<byte> GetMemory(int sizeHint)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        var required = checked(Position + Math.Max(1, sizeHint));
        CheckLength(required);
        if (required > Array.MaxLength)
            throw limitError();
        if (required > Capacity)
            Capacity = (int)Math.Min(Math.Min(maxLength, Array.MaxLength),
                Math.Max(required, Math.Max(256L, 2L * Capacity)));
        if (Position > Length)
            SetLength(Position);
        return GetBuffer().AsMemory((int)Position, Capacity - (int)Position);
    }

    public Span<byte> GetSpan(int sizeHint) => GetMemory(sizeHint).Span;

    /// <summary>Commits bytes written into the last admitted buffer.</summary>
    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count > Capacity - Position)
            throw new ArgumentOutOfRangeException(nameof(count));
        CheckLength(Position + count);
        // SetLength would clear newly written bytes. Writing the admitted slice
        // onto itself advances the stream without allocating or clearing it.
        base.Write(GetBuffer().AsSpan((int)Position, count));
    }

    protected override void Dispose(bool disposing)
    {
        try { base.Dispose(disposing); }
        finally { if (disposing) _memory?.Dispose(); }
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        CheckLength(Position + count);
        base.Write(buffer, offset, count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        CheckLength(Position + buffer.Length);
        base.Write(buffer);
    }

    public override void WriteByte(byte value)
    {
        CheckLength(Position + 1);
        base.WriteByte(value);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer, offset, count);
        return Task.CompletedTask;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override void SetLength(long value)
    {
        CheckLength(value);
        base.SetLength(value);
    }

    private void CheckLength(long value)
    {
        if (value < 0 || value > maxLength)
            throw limitError();
    }
}
