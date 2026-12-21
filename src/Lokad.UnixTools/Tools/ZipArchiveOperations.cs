using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary> Shared host and path operations used by the ZIP tools. </summary>
internal static class ZipArchiveOperations
{
    public static readonly DateTimeOffset ZipEpoch = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset ZipMaximumTimestamp = new(2107, 12, 31, 23, 59, 58, TimeSpan.Zero);

    public static async Task<int> ReadArchiveAsync(
        IShellHost host,
        ResolvedPath? archive,
        FileDescriptor standardInput,
        FileDescriptor standardOutput,
        FileDescriptor standardError,
        string errorPrefix,
        FileSnapshotResult? captured,
        Func<IShellHost, ZipArchive, ZipArchiveInput, ShellDiagnosticWriter, CancellationToken, Task<int>> operation,
        CancellationToken ct)
    {
        var diagnostics = new ShellDiagnosticWriter(host, standardError);
        var display = archive?.Display ?? ReadOnlyMemory<byte>.Empty;
        var opened = archive is { } path
            ? await host.OpenInputAsync(path.Lookup, captured, allowFifo: captured == null, ct).ConfigureAwait(false)
            : FileOpenResult.Opened(standardInput, readSize: null);
        if (opened.FileDescriptor is not { } descriptor)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError(errorPrefix, display, opened.Error), ct).ConfigureAwait(false);
            return 1;
        }

        var completed = false;
        OperationError? closeError = null;
        var exitCode = await ProcessArchiveAsync().ConfigureAwait(false);
        if (closeError is { } closeFailure)
        {
            await diagnostics.WriteAsync(ShellToolErrors.FormatReadError(errorPrefix, display, closeFailure), ct).ConfigureAwait(false);
            return 1;
        }
        return exitCode;

        async Task<int> ProcessArchiveAsync()
        {
            try
            {
                using var input = await ZipArchiveInput.ReadAsync(host, descriptor, allowSeeking: archive is not null, ct).ConfigureAwait(false);
                await using var zip = await ZipArchive.CreateAsync(input.Stream, ZipArchiveMode.Read,
                    leaveOpen: true, entryNameEncoding: null, ct).ConfigureAwait(false);
                var result = await operation(host, zip, input, diagnostics, ct).ConfigureAwait(false);
                if (input.Stream is HostDescriptorReadStream source)
                    source.ReadFailure.ThrowIfError();
                completed = result == 0;
                return result;
            }
            catch (ShellDescriptorReadException exception)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatReadError(errorPrefix, display, exception.Error), ct).ConfigureAwait(false);
                return 1;
            }
            catch (ShellDescriptorWriteException exception)
            {
                await diagnostics.ReportOutputFailureAsync(errorPrefix, standardOutput,
                    DescriptorWriteResult.Failure(exception.Error), ct).ConfigureAwait(false);
                return 1;
            }
            catch (ClosedPipeException)
            {
                ct.ThrowIfCancellationRequested();
                completed = true;
                return 0;
            }
            catch (MemoryBudgetExceededException)
            {
                return await ErrorAsync(diagnostics, $"{errorPrefix}: shared memory budget exhausted\n", ct).ConfigureAwait(false);
            }
            catch (InvalidDataException ex)
            {
                return await ErrorAsync(diagnostics, $"{errorPrefix}: {ex.Message}\n", ct).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                return await ErrorAsync(diagnostics, $"{errorPrefix}: {ex.Message}\n", ct).ConfigureAwait(false);
            }
            finally
            {
                if (archive is not null)
                    closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !completed).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Copies one member, validating its uncompressed size and IEEE CRC-32 through EOF.</summary>
    public static async Task CopyVerifiedAsync(ZipArchiveEntry entry, Stream destination, byte[] buffer,
        CancellationToken ct)
    {
        using var source = await entry.OpenAsync(ct).ConfigureAwait(false);
        var crc = uint.MaxValue;
        var remaining = entry.Length;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var count = await source.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (count == 0)
                break;
            if (count > remaining)
                throw new InvalidDataException($"invalid length for {entry.FullName}");
            remaining -= count;
            foreach (var value in buffer.AsSpan(0, count))
                crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
            await destination.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
        }

        if (remaining != 0)
            throw new InvalidDataException($"invalid length for {entry.FullName}");
        if (~crc != entry.Crc32)
            throw new InvalidDataException($"bad CRC for {entry.FullName}");
    }

    private static readonly uint[] CrcTable = CreateCrcTable();

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) == 0 ? value >> 1 : (value >> 1) ^ 0xedb88320u;
            table[index] = value;
        }
        return table;
    }

    public static async Task<int> ErrorAsync(
        ShellDiagnosticWriter diagnostics,
        string message,
        CancellationToken ct)
    {
        await diagnostics.WriteAsync(message, ct).ConfigureAwait(false);
        return 1;
    }
}
