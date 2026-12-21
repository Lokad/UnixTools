using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

public sealed partial class Split
{
    private enum PartitionMode { Bytes, Records, RoundRobin }
    private sealed record Partitions(PartitionMode Mode, int Count, int? Selected, bool ElideEmpty) : SplitPlan;

    private static bool TryParsePartitions(
        ReadOnlySpan<char> spec, bool elideEmpty, [NotNullWhen(true)] out Partitions? result)
    {
        result = null;
        var mode = PartitionMode.Bytes;
        if (spec.Length >= 2 && spec[1] == '/' && spec[0] is 'l' or 'r')
        {
            mode = spec[0] == 'l' ? PartitionMode.Records : PartitionMode.RoundRobin;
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

    private async Task<bool> WriteRoundsAsync(
        IShellHost host, ShellDiagnosticWriter diagnostics, ChunkReader chunks, Partitions plan,
        Func<Task<ChunkFile?>> nextFile, Func<Task<bool>> writeChunk, CancellationToken token)
    {
        // Open destinations lazily on the first round and keep them until EOF.
        // Selection borrows stdout only, even when N exceeds the file limit.
        var capacity = plan.Selected == null ? Math.Min(MaximumOutputFiles, plan.Count) : 0;
        using var memory = host.MemoryBudget.Reserve(32L * capacity);
        var outputs = new List<(FileDescriptor Descriptor, string Name)>(capacity);
        var line = new ChunkLimit(ChunkKind.Lines, 1);
        var index = 0;
        var close = default(DescriptorCloseResult);
        string? failedName = null;
        try
        {
            while (await chunks.StartChunkAsync(line).ConfigureAwait(false))
            {
                var wanted = plan.Selected == null || plan.Selected == index + 1;
                if (plan.Selected == null && index == outputs.Count)
                {
                    if (await nextFile().ConfigureAwait(false) is not { } file)
                        return false;
                    var opened = await host.OpenWritableFileAsync(file.Path, WritableFileOpenMode.WriteTruncate,
                        file.Mode, FileWriteRetention.ReleaseOnClose, token).ConfigureAwait(false);
                    if (opened.FileDescriptor is not { } owned)
                        return await FileErrorAsync(file.Name, opened.Error).ConfigureAwait(false);
                    outputs.Add((owned, file.Name));
                }

                while (await chunks.ReadPieceAsync().ConfigureAwait(false) is { IsEmpty: false } piece)
                {
                    if (!wanted)
                        continue;
                    var descriptor = plan.Selected.HasValue ? _stdOut : outputs[index].Descriptor;
                    var result = await host.WriteAsync(descriptor, piece, token).ConfigureAwait(false);
                    if (result.CanAcceptMore)
                        continue;
                    token.ThrowIfCancellationRequested();
                    if (plan.Selected.HasValue)
                    {
                        await diagnostics.ReportOutputFailureAsync("split", descriptor, result, token).ConfigureAwait(false);
                        return !result.IsError;
                    }
                    return await FileErrorAsync(outputs[index].Name, result.Error
                        ?? new OperationError("Output closed before the file was written\n")).ConfigureAwait(false);
                }
                if (++index == plan.Count)
                    index = 0;
            }
        }
        finally
        {
            foreach (var output in outputs)
            {
                var result = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, output.Descriptor).ConfigureAwait(false);
                if (!result.Closed)
                {
                    failedName ??= output.Name;
                    close = DescriptorCloseResult.FirstFailure(close, result);
                }
            }
        }

        token.ThrowIfCancellationRequested();
        if (chunks.ReadFailure.IsError)
            return true; // Let the caller report the earlier read failure.
        close.Exception?.Throw();
        if (failedName != null)
            return await FileErrorAsync(failedName, close.Error).ConfigureAwait(false);
        if (!plan.ElideEmpty && plan.Selected == null)
        {
            // Empty trailing parts need only a single open descriptor at a time.
            for (var i = outputs.Count; i < plan.Count; i++)
                if (!await writeChunk().ConfigureAwait(false))
                    return false;
        }
        return true;

        async Task<bool> FileErrorAsync(string name, OperationError? error)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("split", Utf8Text.Encode(name), error), token)
                .ConfigureAwait(false);
            return false;
        }
    }
}
