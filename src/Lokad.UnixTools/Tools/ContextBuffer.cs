using System;

namespace Lokad.UnixTools.Tools;

internal static class ContextBuffer
{
    // Only the queue owns an evicted array. Reuse an exact fit so the charged
    // payload stays accurate and one long line cannot inflate later windows.
    public static byte[] Copy(ReadOnlySpan<byte> line, byte[]? evicted)
    {
        if (evicted == null || evicted.Length != line.Length)
            return line.ToArray();
        line.CopyTo(evicted);
        return evicted;
    }
}
