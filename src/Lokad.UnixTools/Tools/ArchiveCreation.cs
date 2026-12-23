using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

internal enum ArchiveInputResult { Written, Unavailable, OpenFailed, Failed }

/// <summary>Owns archive and source descriptors for one sequential creation operation.</summary>
/// <remarks>The format writer owns finalization and borrows the streams only during its callbacks.
/// An unnamed archive borrows stdout. Always retire owned descriptors without cancellation.</remarks>
internal sealed class ArchiveCreation(
    IShellHost host, string command, ResolvedPath? archive, ShellDiagnosticWriter diagnostics, CancellationToken token)
{
    private bool _inputFailed;

    /// <summary>Set by a writer that can finish a valid archive after skipping inaccessible inputs.</summary>
    public bool Incomplete { get; set; }

    private FileDescriptor? _descriptor;
    private Stream? _output;

    public Task<int> WriteAsync(FileDescriptor descriptor, Func<Stream, Task<bool>> generate) =>
        WriteAsync(() => generate(BeginOutput(descriptor)));

    // A rewrite may determine that no output is needed. Once attached, the
    // stream and its owned descriptor are retired by WriteAsync on all paths.
    internal Stream BeginOutput(FileDescriptor descriptor)
    {
        if (_descriptor != null)
            throw new InvalidOperationException("Archive output is already open.");
        _descriptor = descriptor;
        return _output = diagnostics.CreateOutputStream(descriptor, token);
    }

    internal async Task<int> WriteAsync(Func<Task<bool>> generate)
    {
        var completed = false;
        OperationError? closeError;
        try
        {
            bool success;
            try
            {
                success = await generate().ConfigureAwait(false);
            }
            finally
            {
                if (_output != null)
                    await _output.DisposeAsync().ConfigureAwait(false);
            }
            if (!success)
                return 1;
            token.ThrowIfCancellationRequested();
            completed = true;
        }
        catch (ClosedPipeException)
        {
            token.ThrowIfCancellationRequested();
            if (_inputFailed)
                return 1;
            if (archive is not { } file)
                return Incomplete ? 2 : 0;
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError(command, file.Display,
                new OperationError("Output closed before the file was written\n")), token).ConfigureAwait(false);
            return 1;
        }
        catch (ShellDescriptorWriteException error)
        {
            token.ThrowIfCancellationRequested();
            if (archive == null && _descriptor is { } output)
                diagnostics.Observe(output, DescriptorWriteResult.Failure(error.Error));
            if (!_inputFailed)
                await ReportAsync(error.Error).ConfigureAwait(false);
            return 1;
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            await diagnostics.WriteAsync($"{command}: {error.Message}\n", token).ConfigureAwait(false);
            return 1;
        }
        finally
        {
            closeError = archive == null || _descriptor is not { } descriptor ? null :
                await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !completed).ConfigureAwait(false);
        }

        token.ThrowIfCancellationRequested();
        if (closeError is { } failure)
        {
            await ReportAsync(failure).ConfigureAwait(false);
            return 1;
        }
        return Incomplete ? 2 : 0;

        ValueTask<DescriptorWriteResult> ReportAsync(OperationError error) =>
            diagnostics.WriteAsync(ShellToolErrors.FormatReadError(command,
                archive?.Display ?? ReadOnlyMemory<byte>.Empty, error), token);
    }

    /// <summary>Opens the version captured by traversal. Unavailable and OpenFailed precede the writer callback.</summary>
    public async Task<ArchiveInputResult> CopyAsync(ResolvedPath root, FileTreeEntry entry, Func<Stream, Task> copy)
    {
        var opened = await host.OpenFileAsync(entry.Lookup, entry.Captured, token).ConfigureAwait(false);
        if (opened.FileDescriptor is not { } descriptor)
        {
            await ReportAsync(opened.Error).ConfigureAwait(false);
            return opened.Error?.Kind is OperationErrorKind.NotFound or OperationErrorKind.PermissionDenied
                or OperationErrorKind.NotDirectory ? ArchiveInputResult.Unavailable : ArchiveInputResult.OpenFailed;
        }

        return await CopyDescriptorAsync(descriptor, owned: true, copy, ReportAsync).ConfigureAwait(false);

        ValueTask<DescriptorWriteResult> ReportAsync(OperationError? error) =>
            diagnostics.WriteAsync(ShellToolErrors.FormatPathError(command,
                entry.Path == root.Absolute ? root.Display : Utf8Text.Encode(entry.Path.Path), error), token);
    }

    /// <summary>Streams borrowed stdin. The invoking shell retains the descriptor on every outcome.</summary>
    public Task<ArchiveInputResult> CopyStandardInputAsync(FileDescriptor descriptor, Func<Stream, Task> copy) =>
        CopyDescriptorAsync(descriptor, owned: false, copy, error =>
            diagnostics.WriteAsync(ShellToolErrors.FormatPathError(command, "-"u8.ToArray(), error), token));

    private async Task<ArchiveInputResult> CopyDescriptorAsync(FileDescriptor descriptor, bool owned,
        Func<Stream, Task> copy, Func<OperationError?, ValueTask<DescriptorWriteResult>> report)
    {
        var checkClose = false;
        using var input = new HostDescriptorReadStream(host, descriptor, token);
        try
        {
            await copy(input).ConfigureAwait(false);
            input.ReadFailure.ThrowIfError();
            checkClose = true;
        }
        catch (ClosedPipeException) when (archive == null && !token.IsCancellationRequested)
        {
            // The writer can stop before another read exposes a partial failure.
            if (input.ReadFailure.Error is { } error)
            {
                _inputFailed = true;
                await report(error).ConfigureAwait(false);
            }
            else
                checkClose = true; // Quiet closure succeeds, so a failed close still matters.
            throw;
        }
        catch (ShellDescriptorReadException error)
        {
            _inputFailed = true;
            await report(error.Error).ConfigureAwait(false);
        }
        finally
        {
            var close = owned ? await ShellDescriptorCleanup.TryCloseOwnedAsync(host, descriptor).ConfigureAwait(false) : default;
            if (owned && checkClose)
            {
                token.ThrowIfCancellationRequested();
                close.Exception?.Throw();
                if (close.Error is { } error)
                {
                    _inputFailed = true;
                    await report(error).ConfigureAwait(false);
                }
            }
        }
        return _inputFailed ? ArchiveInputResult.Failed : ArchiveInputResult.Written;
    }
}
