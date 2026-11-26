using System;

namespace Lokad.UnixTools.Hosting.Helpers;

/// <summary>
/// Retains per-character glob activity metadata; empty storage means every position is active.
/// </summary>
public sealed class GlobMask(ReadOnlyMemory<byte> mask)
{
    /// <summary> Byte value meaning glob metacharacters are active at this position. </summary>
    public const byte Active = 1;

    public ReadOnlyMemory<byte> Memory => mask;

    public GlobMaskSpan AsSpan() => new(mask.Span);


}

/// <summary>
/// Stack-only view over glob activity metadata; the default view makes every position active.
/// </summary>
public readonly ref struct GlobMaskSpan(ReadOnlySpan<byte> mask)
{
    private readonly ReadOnlySpan<byte> _mask = mask;

    public byte this[int index] => _mask.IsEmpty ? GlobMask.Active : _mask[index];
}
