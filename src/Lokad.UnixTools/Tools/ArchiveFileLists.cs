using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Loads literal LF-delimited archive input paths before the output is opened.</summary>
internal static class ArchiveFileLists
{
    // Per path: objects and collection growth, plus UTF-8/UTF-16 copies and normalized segments.
    private const int FileListPathOverheadBytes = 512;
    private const int FileListPathByteFactor = 16;

    public static async Task<IReadOnlyList<ResolvedPath>?> TryLoadAsync(
        IShellHost host,
        IReadOnlyList<ResolvedPath> paths,
        IReadOnlyList<TextInputOperand> filesFrom,
        ShellPath currentDirectory,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        string toolName,
        MemoryCapacity memory,
        CancellationToken ct)
    {
        // Validate every list before opening the output, including when it is a list itself.
        try
        {
            ReserveMemory((long)FileListPathOverheadBytes * paths.Count);
            var listedPaths = new List<ResolvedPath>(paths);
            foreach (var operand in filesFrom)
            {
                var inputs = await TextToolIO.OpenInputsAsync(
                    host, [operand], stdIn, stdOut, stdErr, toolName, TextInputErrorMode.Report,
                    ReserveMemory, ct).ConfigureAwait(false);
                if (inputs is null)
                    return null;
                TextInputFailure? listCloseError = null;
                var listCompleted = false;
                try
                {
                    var input = inputs[0];
                    while (await input.ReadRecordAsync().ConfigureAwait(false) is { } record)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (record.Content.IsEmpty)
                            continue;

                        ReserveMemory(FileListPathOverheadBytes
                            + (long)FileListPathByteFactor * (record.Content.Length + currentDirectory.Path.Length));
                        var name = Utf8Text.Decode(record.Content);
                        var prefix = name.StartsWith('/') ? ReadOnlySpan<char>.Empty : currentDirectory.Path;
                        if (!PathResolution.FitsPathLimits(prefix, name))
                            return await ReportAsync(
                                $"{toolName}: file list {PathResolution.PathLimitMessage}\n", ct).ConfigureAwait(false);
                        if (!PathResolution.TryResolveArgument(name, currentDirectory, out var resolved))
                            return await ReportAsync(
                                $"{toolName}: invalid path in file list\n", ct).ConfigureAwait(false);
                        listedPaths.Add(resolved);
                    }
                    if (input.RecordReadFailure.Error is { } readError)
                    {
                        await host.WriteAsync(stdErr, ShellToolErrors.FormatReadError(toolName, input.DisplayName, readError), ct)
                            .ConfigureAwait(false);
                        return null;
                    }
                    listCompleted = true;
                }
                finally
                {
                    listCloseError = await TextToolIO.CloseInputsAsync(host, inputs, operationFailed: !listCompleted).ConfigureAwait(false);
                }
                if (listCloseError is { } listFailure)
                {
                    await host.WriteAsync(stdErr, ShellToolErrors.FormatPathError(toolName, listFailure.Input.DisplayName, listFailure.Error), ct).ConfigureAwait(false);
                    return null;
                }
            }
            return listedPaths;
        }
        catch (MemoryBudgetExceededException)
        {
            return await ReportAsync(
                $"{toolName}: shared memory budget exhausted\n", ct).ConfigureAwait(false);
        }
        catch (DecoderFallbackException)
        {
            return await ReportAsync(
                $"{toolName}: invalid UTF-8 in file list\n", ct).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            return await ReportAsync($"{toolName}: {ex.Message}\n", ct).ConfigureAwait(false);
        }

        void ReserveMemory(long bytes)
        {
            ct.ThrowIfCancellationRequested();
            memory.Grow(bytes);
        }

        async Task<IReadOnlyList<ResolvedPath>?> ReportAsync(string message, CancellationToken token)
        {
            await host.WriteAsync(stdErr, message, token).ConfigureAwait(false);
            return null;
        }
    }
}
