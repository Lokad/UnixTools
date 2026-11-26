using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Files;

namespace Lokad.UnixTools;

/// <summary>Logs Bash effects and utility file operations.</summary>
public sealed class LoggingShellHost(IShellHost inner) : LoggingCommandHost(inner), IShellHost, IBashHostStreams
{
    private readonly IShellHost _shell = inner;
    private IBashHostStreams BashStreams => _shell as IBashHostStreams
        ?? throw new InvalidOperationException("The wrapped host must provide Bash streams.");

    public Task<IReadOnlyList<bool>> GetTerminalStatusesAsync(IReadOnlyList<FileDescriptor> descriptors,
        CancellationToken cancellationToken) =>
        LogAsync("GetTerminalStatusesAsync", () => BashStreams.GetTerminalStatusesAsync(descriptors, cancellationToken));

    public Task<PipeCreationResult> CreatePipeAsync(CancellationToken lifetimeToken, CancellationToken cancellationToken) =>
        LogAsync("CreatePipeAsync", () => BashStreams.CreatePipeAsync(lifetimeToken, cancellationToken));

    public ValueTask<DescriptorReadInfo> GetReadInfoAsync(FileDescriptor descriptor, CancellationToken cancellationToken) =>
        new(LogAsync("GetReadInfoAsync", () => _shell.GetReadInfoAsync(descriptor, cancellationToken).AsTask()));

    public ValueTask<DescriptorReadAtResult> ReadAtAsync(FileDescriptor descriptor, long offset, System.Memory<byte> destination, CancellationToken cancellationToken) =>
        new(LogAsync("ReadAtAsync", () => _shell.ReadAtAsync(descriptor, offset, destination, cancellationToken).AsTask()));

    public Task<DirectoryCreationResult> CreateDirectoryAsync(FilePathLookup path, CancellationToken cancellationToken) =>
        LogAsync("CreateDirectoryAsync", () => _shell.CreateDirectoryAsync(path, cancellationToken));

    public Task<OperationError?> DeleteDirectoryAsync(FileEntryPath path, CancellationToken cancellationToken) =>
        LogAsync("DeleteDirectoryAsync", () => _shell.DeleteDirectoryAsync(path, cancellationToken));

    public Task<OperationError?> DeleteFileAsync(FileEntryPath path, CancellationToken cancellationToken) =>
        LogAsync("DeleteFileAsync", () => _shell.DeleteFileAsync(path, cancellationToken));

    public Task<FileTransferError?> CopyFileAsync(FilePathLookup sourcePath, FilePathLookup destinationPath, FileOverwriteMode mode, CancellationToken cancellationToken) =>
        LogAsync("CopyFileAsync", () => _shell.CopyFileAsync(sourcePath, destinationPath, mode, cancellationToken));

    public Task<FileTransferError?> RenameEntryAsync(FileEntryPath sourcePath, FileEntryPath destinationPath, FileOverwriteMode mode, CancellationToken cancellationToken) =>
        LogAsync("RenameEntryAsync", () => _shell.RenameEntryAsync(sourcePath, destinationPath, mode, cancellationToken));

}
