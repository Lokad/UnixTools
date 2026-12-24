using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

public sealed partial class Sort
{
    /// <summary>
    /// Keep one pending record per source. Stage merged records because the destination can alias a source.
    /// A directory simulates Linux's delayed read failure after all input opens succeed.
    /// </summary>
    private async Task<int> MergeAsync(IShellHost host, IReadOnlyList<TextInputOperand> paths,
        KeyReader keyReader, byte terminator, List<LineEntry> staged, MemoryCapacity memory,
        CancellationToken cancellationToken)
    {
        using var live = new MemoryCapacity(host.MemoryBudget, 0);
        // Admit the reader set before opening descriptors. A repeated stdin operand denotes
        // the same stream and cannot support an independent pending record.
        live.Grow(512L * Math.Max(1, paths.Count));
        var sources = new List<TextInputOperand>(paths.Count);
        var hasStdin = false;
        foreach (var path in paths)
        {
            if (path.IsStandardInput && hasStdin)
                continue;
            hasStdin |= path.IsStandardInput;
            sources.Add(path);
        }
        if (sources.Count == 0)
            sources.Add(TextInputOperand.StandardInput);

        var queue = new PriorityQueue<int, LineEntry>(sources.Count, Comparer<LineEntry>.Create(CompareEntries));
        var charges = new long[sources.Count];
        var staging = _output.HasValue;
        var retained = staging ? memory : live;
        var windows = live.Bytes + sources.Count * (long)DelimitedRecordReader.RawReadBufferMemoryBytes;
        live.Resize(windows);
        using var output = staging ? null : new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var inputs = await TextToolIO.OpenInputsAsync(host, sources, _stdIn, _stdOut, _stdErr, "sort: cannot read",
            TextInputErrorMode.DeferDirectory, retained.Grow, terminator, cancellationToken).ConfigureAwait(false);
        if (inputs == null)
            return 2;

        var failed = true;
        TextInputFailure? closeFailure;
        var pending = 0L;
        var lastCharge = 0L;
        LineEntry? last = null;
        try
        {
            foreach (var input in inputs)
            {
                if (input.RecordReadFailure.Error is not { Kind: OperationErrorKind.IsDirectory } directory)
                    continue;
                if (_output is { } path && await TextToolIO.OpenEmptyOutputAsync(
                        host, path, FileCreationMode.OpenOrCreate, cancellationToken)
                        .ConfigureAwait(false) is { } failure)
                    await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "sort", path.Display, failure, cancellationToken)
                        .ConfigureAwait(false);
                else
                    await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "sort: read failed", input.DisplayName,
                        directory, cancellationToken).ConfigureAwait(false);
                return 2;
            }
            for (var index = 0; index < sources.Count; index++)
                await EnqueueAsync(index).ConfigureAwait(false);

            while (queue.TryDequeue(out var index, out var current))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (output == null)
                {
                    // EmitAsync applies uniqueness after the inputs have closed.
                    staged.Add(current);
                }
                else if (!_unique || last is not { } previous || CompareSelectedKeys(previous, current) != 0)
                {
                    await output.WriteAsync(current.Line).ConfigureAwait(false);
                    await output.WriteByteAsync(terminator).ConfigureAwait(false);
                    if (!output.IsOpen)
                        break;
                    if (_unique)
                    {
                        last = current;
                        lastCharge = charges[index];
                    }
                }
                pending -= charges[index];
                live.Resize(windows + pending + lastCharge);
                await EnqueueAsync(index).ConfigureAwait(false);
            }
            if (output != null)
                await output.FlushAsync().ConfigureAwait(false);
            var readFailed = await TextToolIO.ReportRecordReadFailuresAsync(host, inputs, _stdOut,
                output?.Result ?? DescriptorWriteResult.Open, _stdErr, "sort", cancellationToken).ConfigureAwait(false);
            failed = readFailed || output?.Result.IsError == true;
        }
        finally
        {
            closeFailure = await TextToolIO.CloseInputsAsync(host, inputs, failed).ConfigureAwait(false);
        }
        if (closeFailure is { } closed)
        {
            if (_stdOut != _stdErr || output is not { IsOpen: false })
                await ShellToolErrors.WritePathErrorAsync(host, _stdErr, "sort", closed.Input.DisplayName,
                    closed.Error, cancellationToken).ConfigureAwait(false);
            return 2;
        }
        return failed ? 2 : 0;

        async ValueTask EnqueueAsync(int index)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = await inputs[index].ReadRecordAsync().ConfigureAwait(false);
            if (next is { } record)
            {
                var before = retained.Bytes;
                var entry = keyReader.Create(record.Content, index, retained);
                if (!staging)
                {
                    charges[index] = retained.Bytes - before + DelimitedRecordReader.GetRetainedMemoryBytes(entry.Line);
                    pending += charges[index];
                }
                queue.Enqueue(index, entry);
            }
            live.Resize(windows + pending + lastCharge);
        }
    }
}
