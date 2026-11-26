using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Files;

/// <summary> Extension helpers for <see cref="IFileDescriptor"/>. </summary>
public static class FileDescriptorExtensions
{
    /// <summary>
    /// Completes one terminal physical close attempt without caller cancellation.
    /// </summary>
    internal static async ValueTask CloseOwnedAsync(this IFileDescriptor descriptor)
    {
        _ = await descriptor.CloseAsync(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Copies a bounded byte read into caller-owned storage.</summary>
    public static ValueTask<ByteReadResult> ReadBytes(this IFileDescriptor descriptor,
        Memory<byte> buffer, CancellationToken cancellationToken) =>
        DescriptorReader.CopyAsync(descriptor, static (source, request, token) => source.ReadAsync(request, token),
            buffer, cancellationToken);

    /// <summary>Frames retained LF-delimited batches above the descriptor's byte-read contract.</summary>
    public static ValueTask<ReadResult> ReadLines(this IFileDescriptor descriptor,
        int limit, CancellationToken cancellationToken) =>
        DescriptorReader.ReadLinesAsync(descriptor, static (source, request, token) => source.ReadAsync(request, token),
            limit, destinationBudget: null, cancellationToken);

    /// <summary>
    /// Reads a single line from a descriptor, preserving the previous single-line behavior.
    /// </summary>
    public static ValueTask<ReadResult> ReadLine(
        this IFileDescriptor descriptor,
        CancellationToken cancellationToken) =>
        descriptor.ReadLines(1, cancellationToken);
}
