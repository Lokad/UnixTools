using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class FileInspection
{
    private enum ListFailureKind { Open, Processing }
    private readonly record struct ListFailure(ListFailureKind Kind, string Message);

    // One list at a time. Alignment needs the widest name, so retain admitted
    // names across reads but release the descriptor before inspecting them.
    // A blank line has no operand and produces an empty-name description.
    private async Task<ListFailure?> ReadListAsync(IShellHost host, FileList list, List<TextInputOperand?> inputs,
        MemoryCapacity memory, CancellationToken token)
    {
        var descriptor = _stdIn;
        var source = "-";
        if (list.Source.Path is { } path)
        {
            source = Utf8Text.Decode(path.Display);
            var opened = await host.OpenFileAsync(path.Lookup, token).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } owned)
                return new ListFailure(ListFailureKind.Open, $"file: Cannot open `{source}' ({opened.Error?.MessageWithoutTerminator ?? "No such file or directory"})\n");
            descriptor = owned;
        }

        string? failure = null;
        var completed = false;
        try
        {
            using var scratch = new MemoryCapacity(host.MemoryBudget, 0);
            using var reader = new DelimitedRecordReader(host, descriptor, (byte)'\n',
                DelimitedRecordStorage.Reusable, scratch.Grow, keepBorrow: true, token);
            while (await reader.ReadNextBoundedAsync(3 * PathResolution.MaximumPathCharacters)
                .ConfigureAwait(false) is { } record)
            {
                token.ThrowIfCancellationRequested();
                if (record.ExceedsLimit)
                    return new ListFailure(ListFailureKind.Processing, $"file: {source}: {PathResolution.PathLimitMessage}\n");
                if (reader.ReadFailure.IsError && !record.HasTerminator)
                    break;
                // Include decoded strings, lookup and display paths, collection
                // growth and the snapshot selected when this list is processed.
                memory.Grow(896 + 16L * (record.Content.Length + _directory.Path.Length));
                if (record.Content.IsEmpty)
                    inputs.Add(null);
                else if (record.Content.Span.SequenceEqual("-"u8))
                    inputs.Add(TextInputOperand.StandardInput);
                else if (ShellValue.FromBytes(record.Content).TryGetUtf8Text(out var name)
                    && PathResolution.TryResolveReadArgument(name, _directory, out var input))
                    inputs.Add(new TextInputOperand(input.WithLinkFollowing(list.Links)));
                else
                    return new ListFailure(ListFailureKind.Processing, $"file: {source}: invalid path in file list\n");
                scratch.Resize(DelimitedRecordReader.RawReadBufferMemoryBytes);
            }
            if (reader.ReadFailure.Error is { } readError)
                failure = $"file: {source}: {readError.Message}";
            completed = failure == null;
        }
        catch (MemoryBudgetExceededException)
        {
            failure = "file: shared memory budget exhausted\n";
        }
        finally
        {
            if (!list.Source.IsStandardInput &&
                await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !completed).ConfigureAwait(false) is { } error)
                failure ??= $"file: {source}: {error.Message}";
        }
        return failure == null ? null : new ListFailure(ListFailureKind.Processing, failure);
    }
}
