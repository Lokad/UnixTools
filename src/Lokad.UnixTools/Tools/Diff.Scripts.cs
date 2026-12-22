using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Diff
{
    private async Task<bool> WriteScriptAsync(ShellOutputBuffer output,
        IReadOnlyList<SequenceDiffOperation<DelimitedRecord>> operations, int originalOffset,
        DiffComparison rules, Func<DelimitedRecord, ValueTask> writeLine, DiffTextWriter? textWriter,
        CancellationToken token)
    {
        var hunks = SequenceDiff.BuildHunks(operations, 0, token);
        var macro = _args.Defines.FirstOrDefault();
        var cursor = 0;
        var changed = false;
        for (var i = 0; i < hunks.Count && output.IsOpen; i++)
        {
            token.ThrowIfCancellationRequested();
            // ed edits the file in place, so later line addresses go first.
            var hunk = hunks[_args.Ed ? hunks.Count - 1 - i : i];
            var end = hunk.Start + hunk.Length;
            if (rules.IgnoreChanges(operations, hunk.Start, end))
                continue;
            changed = true;
            var first = originalOffset + hunk.OriginalStart;
            var last = first + Math.Max(0, hunk.OriginalCount - 1);
            if (macro != null || _formats != null)
            {
                await CommonAsync(hunk.Start).ConfigureAwait(false);
                if (hunk.OriginalCount > 0)
                {
                    if (macro != null)
                        await TextAsync($"#ifndef {macro}\n").ConfigureAwait(false);
                    await LinesAsync(SequenceDiffKind.Delete).ConfigureAwait(false);
                }
                if (hunk.CurrentCount > 0)
                {
                    if (macro != null)
                        await TextAsync(hunk.OriginalCount == 0 ? $"#ifdef {macro}\n" : $"#else /* {macro} */\n")
                            .ConfigureAwait(false);
                    await LinesAsync(SequenceDiffKind.Insert).ConfigureAwait(false);
                }
                if (macro != null)
                    await TextAsync(hunk.CurrentCount == 0 ? $"#endif /* ! {macro} */\n" : $"#endif /* {macro} */\n")
                        .ConfigureAwait(false);
                cursor = end;
            }
            else if (_args.Rcs)
            {
                if (hunk.OriginalCount > 0)
                    await RcsCommandAsync((byte)'d', first, hunk.OriginalCount).ConfigureAwait(false);
                if (hunk.CurrentCount > 0)
                {
                    await RcsCommandAsync((byte)'a', last, hunk.CurrentCount).ConfigureAwait(false);
                    await LinesAsync(SequenceDiffKind.Insert).ConfigureAwait(false);
                }
            }
            else
            {
                await output.WriteIntegerAsync(first).ConfigureAwait(false);
                if (first != last)
                {
                    await output.WriteByteAsync((byte)',').ConfigureAwait(false);
                    await output.WriteIntegerAsync(last).ConfigureAwait(false);
                }
                if (hunk.CurrentCount == 0)
                    await TextAsync("d\n").ConfigureAwait(false);
                else
                {
                    await TextAsync(hunk.OriginalCount == 0 ? "a\n" : "c\n").ConfigureAwait(false);
                    await LinesAsync(SequenceDiffKind.Insert).ConfigureAwait(false);
                }
            }

            async ValueTask LinesAsync(SequenceDiffKind kind)
            {
                var appending = true;
                for (var index = hunk.Start; index < end && output.IsOpen; index++)
                {
                    token.ThrowIfCancellationRequested();
                    var operation = operations[index];
                    if (operation.Kind != kind)
                        continue;
                    if (!appending)
                        await TextAsync("a\n").ConfigureAwait(false);
                    // A standalone dot ends ed input. Insert two, finish the
                    // command, then remove the extra dot before resuming.
                    appending = !_args.Ed || !rules.Comparer.GetLineContent(operation.Value).Span.SequenceEqual("."u8);
                    if (appending)
                        await EmitAsync(operation, kind).ConfigureAwait(false);
                    else
                        await TextAsync("..\n.\ns/.//\n").ConfigureAwait(false);
                }
                if (_args.Ed && appending)
                    await TextAsync(".\n").ConfigureAwait(false);
            }
        }
        if (macro != null || _formats != null)
            await CommonAsync(operations.Count).ConfigureAwait(false);
        return changed;

        ValueTask EmitAsync(SequenceDiffOperation<DelimitedRecord> item, SequenceDiffKind kind) =>
            _formats == null ? writeLine(item.Value)
                : _formats.WriteAsync(output, textWriter, rules.Comparer.GetLineContent(item.Value), item.Value.HasTerminator,
                    kind, (kind == SequenceDiffKind.Insert ? item.CurrentIndex : item.OriginalIndex) + 1, token);

        ValueTask TextAsync(string text) => output.WriteUtf8Async(text.AsMemory());

        async ValueTask CommonAsync(int end)
        {
            // An ignored change keeps the original side in merged output.
            while (cursor < end && output.IsOpen)
            {
                token.ThrowIfCancellationRequested();
                var item = operations[cursor++];
                if (item.Kind != SequenceDiffKind.Insert)
                    await EmitAsync(item, SequenceDiffKind.Equal).ConfigureAwait(false);
            }
        }

        async ValueTask RcsCommandAsync(byte command, int start, int count)
        {
            await output.WriteByteAsync(command).ConfigureAwait(false);
            await output.WriteIntegerAsync(start).ConfigureAwait(false);
            await output.WriteByteAsync((byte)' ').ConfigureAwait(false);
            await output.WriteIntegerAsync(count).ConfigureAwait(false);
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
        }
    }
}
