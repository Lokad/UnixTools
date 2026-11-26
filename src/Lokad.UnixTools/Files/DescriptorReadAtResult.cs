using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Files;

/// <summary>A positional read outcome, including partial failures; the default denotes unsupported access.</summary>
public readonly record struct DescriptorReadAtResult
{
    private DescriptorReadAtResult(ByteReadResult read) => Read = read;

    /// <summary>Null only when positional reads are unsupported; no bytes were read in that case.</summary>
    public ByteReadResult? Read { get; }
    public bool IsUnsupported => !Read.HasValue;

    public static DescriptorReadAtResult FromRead(ByteReadResult read) => new(read);
    public static DescriptorReadAtResult Failure(OperationError error) => new(ByteReadResult.Failure(0, error, reachedEoF: false));
}
