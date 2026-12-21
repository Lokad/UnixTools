using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

public sealed partial class Split
{
    private enum PartitionMode { Bytes, Records }
    private sealed record Partitions(PartitionMode Mode, int Count, int? Selected, bool ElideEmpty) : SplitPlan;

    private static bool TryParsePartitions(
        ReadOnlySpan<char> spec, bool elideEmpty, [NotNullWhen(true)] out Partitions? result)
    {
        result = null;
        var mode = PartitionMode.Bytes;
        if (spec.StartsWith("l/", StringComparison.Ordinal))
        {
            mode = PartitionMode.Records;
            spec = spec[2..];
        }
        int? selected = null;
        var slash = spec.IndexOf('/');
        if (slash >= 0)
        {
            if (!TryPositive(spec[..slash], out var index))
                return false;
            selected = index;
            spec = spec[(slash + 1)..];
        }
        if (!TryPositive(spec, out var count) || selected > count)
            return false;
        result = new Partitions(mode, count, selected, elideEmpty);
        return true;

        static bool TryPositive(ReadOnlySpan<char> text, out int value) =>
            int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) && value > 0;
    }

    private async Task<bool> WritePartitionsAsync(
        ShellDiagnosticWriter diagnostics, ChunkReader chunks, Partitions plan, long? readSize, Func<Task<bool>> writeChunk,
        CancellationToken token)
    {
        var length = readSize ?? await chunks.MeasureAsync().ConfigureAwait(false);
        if (chunks.ReadFailure.IsError)
            return true; // Caller reports the read error. An incomplete measurement cannot define the partitions.

        var size = Math.DivRem(length, plan.Count, out var extra);
        var kind = plan.Mode == PartitionMode.Records ? ChunkKind.ThroughRecord : ChunkKind.Bytes;
        if (plan.Selected is { } selected)
        {
            // The interval before K can be consumed in one pass, including the
            // remainder of any record which straddles the boundary.
            if (await StartThroughAsync(selected - 1).ConfigureAwait(false))
                await chunks.CopyChunkAsync(Stream.Null).ConfigureAwait(false);
            if (await StartThroughAsync(selected).ConfigureAwait(false))
            {
                using var output = diagnostics.CreateOutputStream(_stdOut, token);
                try
                {
                    await chunks.CopyChunkAsync(output).ConfigureAwait(false);
                }
                catch (ClosedPipeException)
                {
                    token.ThrowIfCancellationRequested();
                }
                catch (ShellDescriptorWriteException error)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("split", default, error.Error), token)
                        .ConfigureAwait(false);
                    return false;
                }
            }
            return true;
        }

        for (long index = 1; index <= plan.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (plan.ElideEmpty)
            {
                if (chunks.Delivered >= length)
                    break;
                // Jump over partitions covered by an earlier long record.
                var offset = chunks.Delivered;
                index = offset < extra * size + extra ? offset / (size + 1) + 1 : (offset - extra) / size + 1;
            }
            var hasContent = await StartThroughAsync(index).ConfigureAwait(false);
            if (!hasContent && (plan.ElideEmpty || chunks.ReadFailure.IsError))
                break;
            if (!await writeChunk().ConfigureAwait(false))
                return false;
        }
        return true;

        ValueTask<bool> StartThroughAsync(long index)
        {
            var end = size * index + Math.Min(index, extra);
            return chunks.StartChunkAsync(new ChunkLimit(kind, Math.Max(0, end - chunks.Delivered)));
        }
    }
}
