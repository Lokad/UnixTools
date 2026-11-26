using System;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Files;

/// <summary>Read capabilities and the known length of an opened version, or an inspection failure.</summary>
public readonly record struct DescriptorReadInfo
{
    private DescriptorReadInfo(bool supportsReadAt, long? length, OperationError? error)
    {
        if (length is < 0)
            throw new ArgumentOutOfRangeException(nameof(length));
        SupportsReadAt = supportsReadAt;
        Length = length;
        Error = error;
    }

    public bool SupportsReadAt { get; }
    public long? Length { get; }
    public OperationError? Error { get; }

    public static DescriptorReadInfo Sequential(long? length) => new(false, length, null);
    public static DescriptorReadInfo RandomAccess(long? length) => new(true, length, null);
    public static DescriptorReadInfo Failure(OperationError error) => new(false, null, error);
}
