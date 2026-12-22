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
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tools;

/// <summary> Shared host and path operations used by the ZIP tools. </summary>
internal static class ZipArchiveOperations
{
    // A DOS timestamp represents an even second. Ignore subsecond precision
    // and round odd seconds up before comparing or writing the local header.
    internal static long DosSeconds(DateTimeOffset modified)
    {
        var seconds = modified.ToUnixTimeSeconds();
        return seconds + (seconds & 1);
    }

    public static readonly DateTimeOffset ZipEpoch = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset ZipMaximumTimestamp = new(2107, 12, 31, 23, 59, 58, TimeSpan.Zero);

    private const string DefaultSuffix = ".zip";

    internal static bool TryResolveInput(string name, ShellPath directory, out ResolvedPath? archive)
    {
        archive = null;
        if (name == "-")
            return true;
        if (!PathResolution.TryResolveReadArgument(name, directory, out var path))
            return false;
        archive = path;
        return true;
    }

    internal static bool TryResolveOutput(string name, ShellPath directory, out ResolvedPath? archive)
    {
        archive = null;
        if (name == "-")
            return true;
        if (!PathResolution.TryResolveArgument(name, directory, out var path))
            return false;
        // Info-ZIP always chooses the suffixed output, even when an
        // extensionless literal exists. Preserve the virtual null device.
        if (ArchiveInputNames.CanAppendSuffix(path) && !path.Absolute.FileName.Contains('.'))
        {
            if (!PathResolution.TryResolveArgument(name + DefaultSuffix, directory, out path))
                return false;
        }
        archive = path;
        return true;
    }

    private static async Task<(ResolvedPath Path, FileOpenResult Opened)> OpenNamedAsync(
        IShellHost host, ResolvedPath original, FileSnapshotResult? captured, CancellationToken ct)
    {
        if (captured != null)
            return (original, await host.OpenInputAsync(original.Lookup, captured, allowFifo: false, ct).ConfigureAwait(false));

        var path = original;
        try
        {
            var (candidate, resolved) = await ArchiveInputNames.ResolveAsync(host, original, [DefaultSuffix, ".ZIP"],
                    FilePathInfoRequest.KindOnly, ct)
                .ConfigureAwait(false);
            path = ArchiveInputNames.IsMissing(resolved) ? original : candidate;

            // Do not retry an access, snapshot, open, or content failure with
            // another name. Open the exact version selected by the lookup.
            if (resolved.Error is { } failure)
                return (path, FileOpenResult.Failed(failure));
            var opened = await host.OpenInputAsync(path.Lookup, resolved.File,
                resolved.Info.Kind == FilePathKind.Fifo, ct).ConfigureAwait(false);
            return (path, opened);
        }
        catch (Exception exception) when (exception is PermissionDeniedException or MissingPathException or IOException)
        {
            return (path, FileOpenResult.Failed(OperationError.FromException(exception)));
        }

    }

    public static async Task<int> ReadArchiveAsync(
        IShellHost host,
        ResolvedPath? archive,
        FileDescriptor standardInput,
        FileDescriptor standardOutput,
        FileDescriptor standardError,
        string errorPrefix,
        FileSnapshotResult? captured,
        Func<IShellHost, ZipArchive, ZipArchiveInput, ShellDiagnosticWriter, ResolvedPath?, CancellationToken, Task<int>> operation,
        CancellationToken ct)
    {
        var diagnostics = new ShellDiagnosticWriter(host, standardError);
        var display = (ReadOnlyMemory<byte>)"-"u8.ToArray();
        FileOpenResult opened;
        if (archive is { } path)
        {
            var result = await OpenNamedAsync(host, path, captured, ct).ConfigureAwait(false);
            archive = result.Path;
            display = result.Path.Display;
            opened = result.Opened;
        }
        else
            opened = FileOpenResult.Opened(standardInput, readSize: null);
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
                var result = await operation(host, zip, input, diagnostics, archive, ct).ConfigureAwait(false);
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
    public static Task CopyVerifiedAsync(ZipArchiveEntry entry, Stream source, Stream destination, byte[] buffer,
        CancellationToken ct) => CopyVerifiedAsync(entry, source, destination, buffer, false, ct);

    internal static async Task CopyVerifiedAsync(ZipArchiveEntry entry, Stream source, Stream destination, byte[] buffer,
        bool convertText, CancellationToken ct)
    {
        var afterCr = false;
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
            // Validate archive bytes before compacting converted text in place.
            if (convertText)
            {
                var written = 0;
                foreach (var value in buffer.AsSpan(0, count))
                {
                    if (value != 0x1a && !(afterCr && value == '\n'))
                        buffer[written++] = value == '\r' ? (byte)'\n' : value;
                    afterCr = value == '\r';
                }
                count = written;
            }
            if (count != 0)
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
