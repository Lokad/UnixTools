using System;

namespace Lokad.UnixTools;

/// <summary>Maximum bytes retained from each host output stream, independently of presentation formatting.</summary>
public readonly record struct ShellCaptureLimits
{
    /// <summary>Creates capture limits. Zero discards all bytes from the corresponding stream.</summary>
    public ShellCaptureLimits(int standardOutputBytes, int standardErrorBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(standardOutputBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(standardErrorBytes);
        StandardOutputBytes = standardOutputBytes;
        StandardErrorBytes = standardErrorBytes;
    }

    /// <summary>The standard configuration retains up to 1 MiB per stream.</summary>
    public static ShellCaptureLimits Standard { get; } = new(1024 * 1024, 1024 * 1024);

    /// <summary>Maximum retained stdout bytes.</summary>
    public int StandardOutputBytes { get; }

    /// <summary>Maximum retained stderr bytes.</summary>
    public int StandardErrorBytes { get; }
}
