using System;
using System.Text;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Examples;

/// <summary>Reusable replacement decoding for POSIX matching. Grep retains the original bytes for output.</summary>
internal sealed class GrepRegexInput(IMemoryBudget budget) : IDisposable
{
    private readonly MemoryCapacity _decoded = new(budget, 0);
    private readonly ByteMemoryBuilder _encoded = new(0, budget);

    // The returned subject is borrowed until the next call or disposal.
    internal ReadOnlyMemory<byte> NormalizeMalformedUtf8(ReadOnlyMemory<byte> text)
    {
        // Admit the worst-case UTF-16 length before invoking replacement fallback,
        // which can itself allocate while counting characters in malformed input.
        _decoded.Resize((long)sizeof(char) * text.Length);
        var decoded = Encoding.UTF8.GetString(text.Span);
        _encoded.Truncate(0);
        var encoded = _encoded.AppendSpan(Encoding.UTF8.GetByteCount(decoded));
        Encoding.UTF8.GetBytes(decoded.AsSpan(), encoded);
        return _encoded.ToMemory();
    }

    public void Dispose()
    {
        _decoded.Dispose();
        _encoded.Dispose();
    }
}
