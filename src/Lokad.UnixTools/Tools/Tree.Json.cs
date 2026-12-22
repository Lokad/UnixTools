using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Tree
{
    private async Task WriteJsonAsync(ShellOutputBuffer output, IReadOnlyList<Node> roots,
        long directories, long files, DateTimeOffset now, CancellationToken token)
    {
        var newline = _args.NoIndent ? "" : "\n";
        await WriteAsync("[").ConfigureAwait(false);
        await WriteEntriesAsync(roots, 1).ConfigureAwait(false);
        await WriteAsync(newline).ConfigureAwait(false);
        if (!_args.NoReport && output.IsOpen)
        {
            if (roots.Count > 0)
                await WriteAsync(",").ConfigureAwait(false);
            await IndentAsync(1).ConfigureAwait(false);
            await WriteAsync("{\"type\":\"report\",\"directories\":").ConfigureAwait(false);
            await output.WriteIntegerAsync(directories).ConfigureAwait(false);
            if (!_args.DirsOnly)
            {
                await WriteAsync(",\"files\":").ConfigureAwait(false);
                await output.WriteIntegerAsync(files).ConfigureAwait(false);
            }
            await WriteAsync("}").ConfigureAwait(false);
        }
        await WriteAsync(newline).ConfigureAwait(false);
        await WriteAsync("]\n").ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);

        ValueTask WriteAsync(string text) => output.WriteUtf8Async(text.AsMemory());
        ValueTask IndentAsync(int depth) => _args.NoIndent ? ValueTask.CompletedTask
            : output.WriteRepeatedByteAsync((byte)' ', 4 * depth);

        async Task WriteEntriesAsync(IReadOnlyList<Node> entries, int depth)
        {
            if (_args.FromFile && depth % 128 == 0)
                await Task.Yield();
            for (var index = 0; index < entries.Count && output.IsOpen; index++)
            {
                token.ThrowIfCancellationRequested();
                var node = entries[index];
                if (index > 0)
                    await WriteAsync(",").ConfigureAwait(false);
                await WriteAsync(newline).ConfigureAwait(false);
                await IndentAsync(depth).ConfigureAwait(false);
                await WriteAsync("{\"type\":\"").ConfigureAwait(false);
                await WriteAsync(node.Kind switch
                {
                    FilePathKind.Directory => "directory",
                    FilePathKind.File => "file",
                    FilePathKind.SymbolicLink => "link",
                    FilePathKind.Fifo => "fifo",
                    FilePathKind.Socket => "socket",
                    FilePathKind.BlockDevice => "block",
                    FilePathKind.CharacterDevice => "char",
                    _ => "unknown"
                }).ConfigureAwait(false);
                await WriteAsync("\",\"name\":").ConfigureAwait(false);
                await output.WriteJsonStringAsync(System.Text.Encoding.UTF8.GetString(node.Name.Span).AsMemory()).ConfigureAwait(false);
                if (ShowSize && node.Details.Size is { } size)
                {
                    await WriteAsync(",\"size\":").ConfigureAwait(false);
                    if (_args.HumanSize)
                        await output.WriteJsonStringAsync(FormatHumanSize(size).AsMemory()).ConfigureAwait(false);
                    else
                        await output.WriteIntegerAsync(size).ConfigureAwait(false);
                }

                if (_args.ShowTime && node.Kind != FilePathKind.Missing)
                {
                    await WriteAsync(",\"time\":").ConfigureAwait(false);
                    await output.WriteJsonStringAsync(FormatTime(node.Details.ModifiedAt, now).AsMemory()).ConfigureAwait(false);
                }

                var annotation = Annotation(node, depth == 1);
                if (annotation != null || node.Children is { Count: > 0 })
                {
                    await WriteAsync(",\"contents\":[").ConfigureAwait(false);
                    if (annotation != null)
                    {
                        await WriteAsync("{\"error\": ").ConfigureAwait(false);
                        await output.WriteJsonStringAsync(annotation.AsMemory()).ConfigureAwait(false);
                        await WriteAsync("}").ConfigureAwait(false);
                    }
                    else if (node.Children != null)
                        await WriteEntriesAsync(node.Children, depth + 1).ConfigureAwait(false);
                    await WriteAsync(newline).ConfigureAwait(false);
                    await IndentAsync(depth).ConfigureAwait(false);
                    await WriteAsync("]").ConfigureAwait(false);
                }
                await WriteAsync("}").ConfigureAwait(false);
            }
        }
    }
}
