using System;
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

internal enum ArchiveListResult { Completed, OpenFailed, Failed }

/// <summary>Reads one literal path list before archive processing begins.</summary>
internal static class ArchiveFileLists
{
    // Per path: objects and collection growth, plus UTF-8/UTF-16 copies and normalized segments.
    internal const int FileListPathOverheadBytes = 512;
    private const int FileListPathByteFactor = 16;

    public static Task<ArchiveListResult> VisitAsync(
        IShellHost host,
        TextInputOperand operand,
        byte terminator,
        Action<string, ResolvedPath> append,
        ResolvedPath currentDirectory,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        string toolName,
        MemoryCapacity memory,
        CancellationToken ct)
    {
        return ReadRecordsAsync(host, operand, terminator, AppendPath, currentDirectory.Lookup.Path.Length,
            stdIn, stdOut, stdErr, toolName, memory, ct);

        string? AppendPath(string name)
        {
            var prefix = name.StartsWith('/') ? ReadOnlySpan<char>.Empty : currentDirectory.Lookup.Path;
            if (!PathResolution.FitsPathLimits(prefix, name))
                return $"{toolName}: file list {PathResolution.PathLimitMessage}\n";
            if (!PathResolution.TryResolveArgument(name, currentDirectory, out var resolved))
                return $"{toolName}: invalid path in file list\n";
            append(name, resolved);
            return null;
        }
    }

    /// <summary>The callback retains the decoded name or returns a validation diagnostic.</summary>
    public static async Task<ArchiveListResult> ReadRecordsAsync(
        IShellHost host,
        TextInputOperand operand,
        byte terminator,
        Func<string, string?> append,
        int prefixLength,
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
            var inputs = await TextToolIO.OpenInputsAsync(
                host, [operand], stdIn, stdOut, stdErr, toolName, TextInputErrorMode.Report,
                ReserveMemory, terminator, ct).ConfigureAwait(false);
            if (inputs is null)
                return ArchiveListResult.OpenFailed;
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
                        + (long)FileListPathByteFactor * (record.Content.Length + prefixLength));
                    if (append(Utf8Text.Decode(record.Content)) is { } diagnostic)
                        return await ReportAsync(diagnostic, ct).ConfigureAwait(false);
                }
                if (input.RecordReadFailure.Error is { } readError)
                {
                    await host.WriteAsync(stdErr, ShellToolErrors.FormatReadError(toolName, input.DisplayName, readError), ct)
                        .ConfigureAwait(false);
                    return ArchiveListResult.Failed;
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
                return ArchiveListResult.Failed;
            }
            return ArchiveListResult.Completed;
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

        async Task<ArchiveListResult> ReportAsync(string message, CancellationToken token)
        {
            await host.WriteAsync(stdErr, message, token).ConfigureAwait(false);
            return ArchiveListResult.Failed;
        }
    }
}
