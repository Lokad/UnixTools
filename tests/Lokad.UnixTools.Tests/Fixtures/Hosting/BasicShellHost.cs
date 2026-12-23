using ShellPipeWaitKind = Lokad.Bash.ShellPipeWaitKind;
using IShellPipeMonitor = Lokad.Bash.IShellPipeMonitor;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.ContentAddr;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools;

/// <summary>
/// Provides a basic host implementation backed by an in-memory <see cref="FileTree"/>.
/// </summary>
/// <remarks>
/// Runs registered tools against a deterministic tree. Its standard streams, files and pipes are never terminals.
/// </remarks>
public sealed partial class BasicShellHost : IShellHost, Examples.IBashHostStreams, IAsyncDisposable
{
    /// <inheritdoc />

    // Per-host handle budget, including standard streams and in-flight opens.
    // Independent of monotonic IDs; closing handles restores capacity, not IDs.
    internal const int MaxDescriptorCount = 256;

    private readonly Dictionary<FileDescriptor, SharedFileDescriptor> _descriptors = new();
    // Closing handles are unavailable for I/O, but concurrent closes must await their cleanup.
    private readonly Dictionary<FileDescriptor, PendingDescriptorClose> _closingDescriptors = new();
    // Reservations span asynchronous opens and own no physical resources.
    private readonly HashSet<FileDescriptor> _reservedDescriptors = new();
    private readonly Lock _descriptorsLock = new();
    private readonly FileTreeAccess _fileTreeAccess;
    private readonly IMemoryScope _memory;
    private readonly bool _ownsFileTree;
    private bool _disposed;
    private int _nextDescriptor = FileDescriptor.StdErr.Id + 1;
    private InMemoryDescriptor _standardInput;

    /// <summary>Creates a host with the selected tools and a store for blob-backed files.</summary>
    public BasicShellHost(IFileTreeSource source, ShellToolRegistry tools, IStore store, ShellCaptureLimits captureLimits, IMemoryBudget memoryBudget)
        : this(source, tools, store, null, captureLimits, memoryBudget) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="BasicShellHost"/> class.
    /// </summary>
    /// <param name="source">The source tree used by the shell host.</param>
    /// <param name="tools">The complete selection of commands available to this host.</param>
    /// <param name="store">The content-addressable store for blob-backed files.</param>
    /// <param name="diffs">Optional diffs to seed into the file tree.</param>
    /// <param name="captureLimits">Maximum stdout and stderr bytes to retain while execution continues.</param>
    public BasicShellHost(
        IFileTreeSource source,
        ShellToolRegistry tools,
        IStore store,
        IReadOnlyList<DiffTreeChange>? diffs,
        ShellCaptureLimits captureLimits,
        IMemoryBudget memoryBudget)
        : this(new FileTree(source, FileTreePermission.ReadWrite, store, memoryBudget), tools, captureLimits)
    {
        _ownsFileTree = true;
        try
        {
            if (diffs is { Count: > 0 })
                FileTree.ApplyDiffsAsync(diffs, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch
        {
            _memory.Dispose();
            FileTree.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BasicShellHost"/> class over an existing file tree.
    /// </summary>
    /// <param name="fileTree">The mutable file tree to expose through the shell host.</param>
    /// <param name="tools">The complete selection of commands available to this host.</param>
    /// <param name="captureLimits">Maximum stdout and stderr bytes to retain while execution continues.</param>
    public BasicShellHost(
        FileTree fileTree,
        ShellToolRegistry tools,
        ShellCaptureLimits captureLimits)
    {
        FileTree = fileTree;
        _memory = fileTree.MemoryBudget.CreateScope();
        CaptureLimits = captureLimits;
        try
        {
            StandardOutput = new AccumulatorWriteDescriptor(new AccumulatorBuffer(captureLimits.StandardOutputBytes, MemoryBudget));
            StandardError = new AccumulatorWriteDescriptor(new AccumulatorBuffer(captureLimits.StandardErrorBytes, MemoryBudget));
        }
        catch
        {
            _memory.Dispose();
            throw;
        }
        _fileTreeAccess = FileTree.Access;
        _standardInput = new InMemoryDescriptor(ReadOnlyMemory<byte>.Empty, includeSourceOnWrite: true, MemoryBudget);
        Tools = tools;

        _descriptors[FileDescriptor.StdIn] = CreateSharedDescriptor(_standardInput, null, null, null);
        _descriptors[FileDescriptor.StdOut] = CreateSharedDescriptor(StandardOutput, null, null, null);
        _descriptors[FileDescriptor.StdErr] = CreateSharedDescriptor(StandardError, null, null, null);
    }

    /// <summary>Gets the immutable command selection, also used by child hosts.</summary>
    public ShellToolRegistry Tools { get; }

    internal HostCounters? Counters { get; init; }
    internal IReadOnlyCollection<FileDescriptor> RegisteredDescriptors => _descriptors.Keys;

    /// <summary>Gets the output capture limits to pass to child hosts.</summary>
    public ShellCaptureLimits CaptureLimits { get; }

    /// <summary>
    /// Gets the mutable file tree backing this host.
    /// </summary>
    public FileTree FileTree { get; }

    /// <inheritdoc />
    public IMemoryBudget MemoryBudget => _memory;

    /// <summary>Closes descriptors and releases this host's captures and retained evaluation data.</summary>
    /// <remarks>
    /// Stop all executions first; captured output and evaluation values must not outlive the host.
    /// A tree supplied by the caller remains caller-owned. A tree created by this host is disposed.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        // Include standard descriptors and pending closes, which evaluation cleanup does not own.
        HashSet<FileDescriptor> descriptors;
        lock (_descriptorsLock)
        {
            descriptors = new HashSet<FileDescriptor>(_descriptors.Keys);
            descriptors.UnionWith(_closingDescriptors.Keys);
        }
        var failure = new DescriptorCloseResult(true, null, null);
        foreach (var descriptor in descriptors)
        {
            var closed = await ShellDescriptorCleanup.TryCloseOwnedAsync(this, descriptor).ConfigureAwait(false);
            failure = DescriptorCloseResult.FirstFailure(failure, closed);
        }
        // SharedFileDescriptor relinquishes ownership even when physical cleanup throws.
        // All closes have been observed, so release accounting on failure as well.
        _memory.Dispose();
        if (_ownsFileTree)
            FileTree.Dispose();
        _disposed = true;
        failure.Exception?.Throw();
        if (failure.Error is { } error)
            throw new IOException(error.MessageWithoutTerminator);
    }

    /// <summary>
    /// Optional monitor for command execution. Configure only while this host is idle.
    /// </summary>


    /// <summary>
    /// Gets the standard input descriptor.
    /// </summary>
    public IFileDescriptor StandardInput => _standardInput;

    /// <summary>
    /// Gets the standard output descriptor.
    /// </summary>
    public AccumulatorWriteDescriptor StandardOutput { get; }

    /// <summary>
    /// Gets the standard error descriptor.
    /// </summary>
    public AccumulatorWriteDescriptor StandardError { get; }

    /// <summary>
    /// Replaces the standard input content with the provided bytes.
    /// </summary>
    /// <remarks>The bytes are detached from caller-owned storage. Call only before execution starts.</remarks>
    /// <param name="content">The input content.</param>
    /// <exception cref="InvalidOperationException">
    /// Reopening standard input would exceed the host handle budget.
    /// </exception>
    public void SetStandardInput(ReadOnlyMemory<byte> content)
    {
        lock (_descriptorsLock)
        {
            _descriptors.TryGetValue(FileDescriptor.StdIn, out var previous);
            if (previous == null && !HasDescriptorCapacity(1))
                throw new InvalidOperationException("host file descriptor limit reached");

            var replacement = new InMemoryDescriptor(ScopedMemory.Copy(content, MemoryBudget), includeSourceOnWrite: true, MemoryBudget);

            // Only this method and the constructor register host handle zero, so
            // cleanup always targets an in-memory descriptor and completes synchronously.
            if (previous != null)
                _ = previous.ReleaseAsync().GetAwaiter().GetResult();

            _standardInput = replacement;
            _descriptors[FileDescriptor.StdIn] = CreateSharedDescriptor(replacement, null, null, null);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CommandLookupResult>> ResolveCommandsAsync(
        IReadOnlyList<string> commandNames,
        ShellPath currentDirectory,
        IReadOnlyList<EnvironmentVariable> environment,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var results = new List<CommandLookupResult>(commandNames.Count);
        foreach (var commandName in commandNames)
        {
            if (Tools.TryResolveName(commandName, out var registryName))
            {
                results.Add(new CommandLookupResult.Found(ShellToolRegistry.VirtualExecutableDirectory + registryName));
            }
            else if (Tools.CommandPaths is { } paths && paths.IsPathInvocation(commandName))
            {
                results.Add(await paths.ResolveAsync(this, commandName, currentDirectory, cancellationToken)
                    .ConfigureAwait(false));
            }
            else
            {
                results.Add(new CommandLookupResult.Missing());
            }
        }

        return results;
    }

    /// <inheritdoc />
    public async Task<CommandExecutionResult> RunCommandAsync(
        CommandInvocation command,
        CommandLaunchFailureReporting failureReporting,
        CancellationToken cancellationToken)
    {
        CommandExecutionResult commandResult;
        var executionFailed = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Tools.TryCreateTool(this, command, out var tool))
            {
                var exitCode = await tool.ExecuteAsync(this, cancellationToken).ConfigureAwait(false);
                executionFailed = exitCode != 0;
                commandResult = new CommandExecutionResult.Completed(exitCode);
            }
            else if (Tools.CommandPaths is { } paths && paths.IsPathInvocation(command.CommandName))
            {
                commandResult = await paths.ExecuteAsync(this, command, failureReporting, cancellationToken).ConfigureAwait(false);
                executionFailed = commandResult.ShellExitCode != 0;
            }
            else
            {
                executionFailed = true;
                if (failureReporting == CommandLaunchFailureReporting.Host)
                    await WriteAsync(
                            command.StdErr,
                            Utf8Text.Encode($"{command.CommandName}: command not found\n"),
                            cancellationToken)
                        .ConfigureAwait(false);
                commandResult = new CommandExecutionResult.NotFound();
            }
        }
        catch (ClosedPipeException) when (!cancellationToken.IsCancellationRequested)
        {
            // A downstream command has enough output; terminate this producer quietly.
            commandResult = new CommandExecutionResult.Completed(0);
        }
        catch (ShellDescriptorReadException)
        {
            // Unhandled descriptor failures use the default command failure status.
            executionFailed = true;
            commandResult = new CommandExecutionResult.Completed(1);
        }
        catch (Exception error) when (error is FileContentUnavailableException or ShellPathInfoException
            or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            executionFailed = true;
            await WriteAsync(command.StdErr,
                Utf8Text.Encode($"{command.CommandName}: {error.Message}\n"), cancellationToken).ConfigureAwait(false);
            commandResult = new CommandExecutionResult.Completed(1);
        }
        catch (MemoryBudgetExceededException)
        {
            executionFailed = true;
            try
            {
                await WriteAsync(command.StdErr,
                    Utf8Text.Encode($"{command.CommandName}: shared memory budget exhausted\n"), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (MemoryBudgetExceededException)
            {
                // Even a redirected diagnostic can require unavailable storage.
                // Preserve the command's failure status without aborting its caller.
            }
            commandResult = new CommandExecutionResult.Completed(1);
        }
        catch (Exception exception)
        {
            executionFailed = true;
            if (exception is ClosedPipeException)
                cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        finally
        {
            var cleanupFailure = new DescriptorCloseResult(true, null, null);
            foreach (var descriptor in command.DescriptorsToClose)
            {
                if (descriptor.Id <= FileDescriptor.StdErr.Id)
                    continue;

                var result = await ShellDescriptorCleanup.TryCloseOwnedAsync(this, descriptor).ConfigureAwait(false);
                cleanupFailure = DescriptorCloseResult.FirstFailure(cleanupFailure, result);
            }
            // Cleanup cannot replace an earlier failed status or exception.
            if (!executionFailed)
            {
                cleanupFailure.Exception?.Throw();
                if (cleanupFailure.Error is { } error)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await WriteAsync(command.StdErr, Utf8Text.Encode($"{command.CommandName}: {error.Message}"), cancellationToken).ConfigureAwait(false);
                    commandResult = new CommandExecutionResult.Completed(1);
                }
            }
        }
        return command.ArgumentCopyLimitExceeded
            ? commandResult with { ArgumentCopyLimitExceeded = true }
            : commandResult;
    }

    /// <inheritdoc />
    public async ValueTask<DescriptorWriteResult> WriteAsync(
        FileDescriptor fileDescriptor,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (fileDescriptor.IsDevNull)
            return fileDescriptor.IsReadOnlyDevNull
                ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Open;

        if (!TryGetDescriptor(fileDescriptor, out var descriptor))
            return DescriptorWriteResult.WriteFailure;
        var result = await descriptor.WriteAsync(content, cancellationToken).ConfigureAwait(false);
        Counters?.OnWrite(result.CanAcceptMore ? content.Length : 0, descriptor is SynchronizedFileDescriptor { IsPipe: true });
        return result;
    }

    /// <inheritdoc />
    public async Task<FileOpenResult> OpenWritableFileAsync(
        FilePathLookup path, WritableFileOpenMode mode, FileCreationMode creationMode, FileWriteRetention retention,
        CancellationToken cancellationToken)
    {
        Counters?.Open();
        if (mode is not (WritableFileOpenMode.WriteTruncate or WritableFileOpenMode.WriteAppend or WritableFileOpenMode.ReadWrite))
            throw new ArgumentOutOfRangeException(nameof(mode));
        if (creationMode is not (FileCreationMode.OpenOrCreate or FileCreationMode.CreateNew or FileCreationMode.OpenExisting))
            throw new ArgumentOutOfRangeException(nameof(creationMode));
        if (retention is not (FileWriteRetention.AllowInMemory or FileWriteRetention.ReleaseOnClose))
            throw new ArgumentOutOfRangeException(nameof(retention));
        cancellationToken.ThrowIfCancellationRequested();
        var (resolved, directories) = path.ResolveWithoutSymbolicLinks();
        var isNullDevice = resolved.Equals(FileDescriptor.DevNullPath);
        if (isNullDevice && directories.Count == 0)
            return OpenNullDevice();

        try
        {
            if (isNullDevice)
            {
                var (_, error) = await ExecuteFileTreeOperationAsync(OpenValidatedAsync, cancellationToken).ConfigureAwait(false);
                return error is { } failure ? FileOpenResult.Failed(failure)
                    : OpenNullDevice();
            }
            return await OpenDescriptorAsync(
                () => ExecuteFileTreeOperationAsync(OpenValidatedAsync, cancellationToken),
                _fileTreeAccess, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is PermissionDeniedException or UnauthorizedAccessException
            or MissingPathException or FileContentUnavailableException)
        {
            return FileOpenResult.Failed(OperationError.FromException(exception));
        }

        FileOpenResult OpenNullDevice() => creationMode == FileCreationMode.CreateNew
            ? FileOpenResult.Failed(new OperationError("File exists\n") { Kind = OperationErrorKind.AlreadyExists })
            : FileOpenResult.Opened(FileDescriptor.ForWritableDevNull(mode), readSize: null);

        async Task<(IFileDescriptor? Descriptor, OperationError? Error)> OpenValidatedAsync()
        {
            var traversalError = await FileTree.CheckTraversalAsync(directories, nullDeviceIsFile: true, cancellationToken)
                .ConfigureAwait(false);
            if (traversalError != null)
                return (null, traversalError);
            if (FileDescriptor.DevNullPath.IsParentOf(resolved))
                return (null, new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory });
            return isNullDevice ? (null, null) : await FileTree.TryOpenWritableFileAsync(resolved.Path, mode, creationMode,
                forceBlobContent: retention == FileWriteRetention.ReleaseOnClose, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<FileOpenResult> OpenDescriptorAsync(
        Func<Task<(IFileDescriptor? Descriptor, OperationError? Error)>> openFile,
        FileTreeAccess? fileTreeAccess,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryReserveDescriptorNumbers(1, out var numbers))
            return FileOpenResult.Failed(new OperationError("host file descriptor limit reached\n"));

        try
        {
            var (descriptor, error) = await openFile().ConfigureAwait(false);
            if (descriptor == null)
                return FileOpenResult.Failed(error ?? new OperationError("Cannot open file\n"));

            lock (_descriptorsLock)
                RegisterReservedDescriptor(numbers[0], descriptor, fileTreeAccess, null, null);
            return FileOpenResult.Opened(numbers[0], readSize: descriptor is ReadOnlyFileDescriptor read ? read.Size : null);
        }
        finally
        {
            ReleaseDescriptorNumbers(numbers);
        }
    }

    /// <inheritdoc />
    public Task<OperationError?> CloseDescriptorAsync(FileDescriptor descriptor)
    {
        if (descriptor.IsDevNull)
            return Task.FromResult<OperationError?>(null);

        SharedFileDescriptor? sharedDescriptor = null;
        PendingDescriptorClose closing;
        lock (_descriptorsLock)
        {
            if (!_closingDescriptors.TryGetValue(descriptor, out closing))
            {
                if (!_descriptors.Remove(descriptor, out sharedDescriptor))
                    return Task.FromResult<OperationError?>(null);
                closing = new PendingDescriptorClose(
                    new TaskCompletionSource<OperationError?>(TaskCreationOptions.RunContinuationsAsynchronously),
                    sharedDescriptor.PipeReader);
                _closingDescriptors.Add(descriptor, closing);
            }
        }

        if (sharedDescriptor != null)
        {
            // Publish the completion before entering physical cleanup, which may itself perform host I/O.
            _ = CompleteCloseAsync(this, descriptor, sharedDescriptor, closing.Completion);
            return closing.Completion.Task;
        }

        // Each joining execution must report its own passive wait, outside the descriptor lock.
        var task = closing.Completion.Task;
        return task.IsCompleted || closing.PipeReader is null
            ? task : WaitForPipeCloseAsync(task, closing.PipeReader);

        static async Task<OperationError?> WaitForPipeCloseAsync(Task<OperationError?> task, IShellPipeMonitor pipeReader)
        {
            using var wait = pipeReader.BeginRead(ShellPipeWaitKind.CloseReader);
            return await task.ConfigureAwait(false);
        }

        static async Task CompleteCloseAsync(
            BasicShellHost host,
            FileDescriptor descriptor,
            SharedFileDescriptor sharedDescriptor,
            TaskCompletionSource<OperationError?> completion)
        {
            OperationError? error = null;
            try
            {
                _ = await sharedDescriptor.ReleaseAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or PermissionDeniedException or UnauthorizedAccessException)
            {
                error = OperationError.FromException(exception);
            }
            catch (Exception exception)
            {
                lock (host._descriptorsLock)
                {
                    host._closingDescriptors.Remove(descriptor);
                    if (exception is OperationCanceledException canceled)
                        completion.SetCanceled(canceled.CancellationToken);
                    else
                        completion.SetException(exception);
                }
                return;
            }

            lock (host._descriptorsLock)
            {
                host._closingDescriptors.Remove(descriptor);
                completion.SetResult(error);
            }
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DirectoryListingResult>> ListDirectoriesAsync(
        IReadOnlyList<FilePathLookup> paths, DirectoryMetadataRequest metadata, DirectorySnapshotRequest snapshots,
        DirectoryAccessPattern accessPattern, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Counters?.List(paths.Count);
        if (metadata is not (DirectoryMetadataRequest.None or DirectoryMetadataRequest.Available))
            throw new ArgumentOutOfRangeException(nameof(metadata));
        if (snapshots is not (DirectorySnapshotRequest.None or DirectorySnapshotRequest.CaptureAvailable))
            throw new ArgumentOutOfRangeException(nameof(snapshots));
        if (accessPattern is not (DirectoryAccessPattern.SingleDirectory or DirectoryAccessPattern.RecursiveTraversal))
            throw new ArgumentOutOfRangeException(nameof(accessPattern));
        if (paths.Count == 0)
            return Task.FromResult<IReadOnlyList<DirectoryListingResult>>(Array.Empty<DirectoryListingResult>());
        return ExecuteFileTreeOperationAsync(
            () => FileTree.ListDirectoriesAsync(paths, metadata, accessPattern,
                snapshots == DirectorySnapshotRequest.None ? null : content => new HostFileSnapshot(this, content), cancellationToken),
            cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<DescriptorReadBuffer> ReadAsync(FileDescriptor descriptor, DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (descriptor.IsDevNull)
            return ValueTask.FromResult(descriptor.IsWriteOnlyDevNull
                ? DescriptorReadBuffer.Failure(ByteReadResult.ReadFailure) : DescriptorReadBuffer.EndOfFile);
        if (!TryGetDescriptor(descriptor, out var physical))
            return ValueTask.FromResult(DescriptorReadBuffer.Failure(ByteReadResult.ReadFailure));
        var read = physical.ReadAsync(request, cancellationToken);
        return Counters?.ObserveAsync(read, physical is SynchronizedFileDescriptor { IsPipe: true }) ?? read;
    }

    /// <inheritdoc />
    public async ValueTask<DescriptorReadInfo> GetReadInfoAsync(FileDescriptor descriptor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (descriptor.IsDevNull)
            return descriptor.IsWriteOnlyDevNull ? DescriptorReadInfo.Failure(OperationError.BadFileDescriptor) : DescriptorReadInfo.Sequential(0);
        if (!TryGetDescriptor(descriptor, out var physical))
            return DescriptorReadInfo.Failure(OperationError.BadFileDescriptor);
        try
        {
            return await physical.GetReadInfoAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or PermissionDeniedException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return DescriptorReadInfo.Failure(OperationError.FromException(exception));
        }
    }

    /// <inheritdoc />
    public async ValueTask<DescriptorReadAtResult> ReadAtAsync(
        FileDescriptor descriptor, long offset, Memory<byte> destination, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (destination.IsEmpty)
            throw new ArgumentException("Destination must not be empty.", nameof(destination));
        cancellationToken.ThrowIfCancellationRequested();
        if (descriptor.IsDevNull)
            return descriptor.IsWriteOnlyDevNull ? DescriptorReadAtResult.Failure(OperationError.BadFileDescriptor) : default;
        if (!TryGetDescriptor(descriptor, out var physical))
            return DescriptorReadAtResult.Failure(OperationError.BadFileDescriptor);
        try
        {
            var result = await physical.ReadAtAsync(offset, destination, cancellationToken).ConfigureAwait(false);
            Counters?.OnRead(result.Read?.BytesRead ?? 0, pipe: false);
            return result;
        }
        catch (Exception exception) when (exception is IOException or PermissionDeniedException or UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return DescriptorReadAtResult.Failure(OperationError.FromException(exception));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<bool>> GetTerminalStatusesAsync(IReadOnlyList<FileDescriptor> descriptors, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The VFS has no terminal descriptors.
        return Task.FromResult<IReadOnlyList<bool>>(new bool[descriptors.Count]);
    }

    /// <inheritdoc />
    public Task<PipeCreationResult> CreatePipeAsync(CancellationToken lifetimeToken, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryReserveDescriptorNumbers(2, out var numbers))
            return Task.FromResult(PipeCreationResult.Failed(new OperationError("host file descriptor limit reached\n")));

        try
        {
            IShellPipeMonitor? monitor = null;
            var pipe = PipeDescriptorPair.Create(lifetimeToken, monitor, MemoryBudget);
            lock (_descriptorsLock)
            {
                RegisterReservedDescriptor(numbers[0], pipe.Read, null, pipeWriter: null, pipeReader: monitor);
                RegisterReservedDescriptor(numbers[1], pipe.Write, null, pipeWriter: monitor, pipeReader: null);
            }
            return Task.FromResult(PipeCreationResult.Created(new PipeDescriptors(numbers[0], numbers[1])));
        }
        finally
        {
            ReleaseDescriptorNumbers(numbers);
        }
    }

    /// <summary>Gets the current content reference without reading blob bytes, under the shared tree gate.</summary>
    public Task<FileContentSource> GetFileContentAsync(ShellPath path, CancellationToken cancellationToken) =>
        ExecuteFileTreeOperationAsync(
            () => FileTree.GetFileContentAsync(path.Path, cancellationToken), cancellationToken);

    /// <summary>Installs complete content, validating traversal and replacing the file under the shared tree gate.</summary>
    /// <remarks>Creates ordinary missing parents, rejects directory destinations, and leaves content storage to the caller.</remarks>
    public Task<OperationError?> TrySetFileContentAsync(
        FilePathLookup path, FileContentSource content, CancellationToken cancellationToken)
        => TrySetFileContentAsync(path, content, overwrite: true, cancellationToken);

    /// <summary>Installs complete content, optionally refusing existing files under the shared tree gate.</summary>
    public async Task<OperationError?> TrySetFileContentAsync(
        FilePathLookup path, FileContentSource content, bool overwrite, CancellationToken cancellationToken)
    {
        try
        {
            return await ExecuteFileTreeOperationAsync(SetValidatedAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is PermissionDeniedException or UnauthorizedAccessException)
        {
            return OperationError.FromException(exception);
        }

        async Task<OperationError?> SetValidatedAsync()
        {
            var (resolved, directories) = path.ResolveWithoutSymbolicLinks();
            if (await FileTree.CheckTraversalAsync(directories, nullDeviceIsFile: false, cancellationToken)
                .ConfigureAwait(false) is { } error)
                return error;
            if (path.Path.EndsWith('/') || path.HasFinalDotComponent
                || await FileTree.GetPathKindAsync(resolved.Path, cancellationToken).ConfigureAwait(false) == FilePathKind.Directory)
                return new OperationError("Is a directory\n") { Kind = OperationErrorKind.IsDirectory };
            if (!overwrite && await FileTree.GetPathKindAsync(resolved.Path, cancellationToken).ConfigureAwait(false) != FilePathKind.Missing)
                return new OperationError("Output already exists; use --overwrite to replace it\n");
            if (!await FileTree.SetFileContentAsync(resolved.Path, content, null, cancellationToken).ConfigureAwait(false))
                return new OperationError("Cannot publish file\n");
            return null;
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<FilePathResolutionResult>> ResolvePathsAsync(
        IReadOnlyList<FilePathLookup> paths, FilePathInfoRequest request, FileSnapshotRequest snapshots, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Counters?.Resolve(paths.Count);
        if (request is not (FilePathInfoRequest.KindOnly or FilePathInfoRequest.Metadata or FilePathInfoRequest.MetadataWithExactSize))
            throw new ArgumentOutOfRangeException(nameof(request));
        if (snapshots is not (FileSnapshotRequest.None or FileSnapshotRequest.Capture))
            throw new ArgumentOutOfRangeException(nameof(snapshots));
        if (paths.Count == 0)
            return Task.FromResult<IReadOnlyList<FilePathResolutionResult>>(Array.Empty<FilePathResolutionResult>());
        return ExecuteFileTreeOperationAsync(
            () => FileTree.ResolvePathsAsync(paths, request, snapshots,
                content => new HostFileSnapshot(this, content), CaptureNullDevice, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<DirectoryCreationResult> CreateDirectoryAsync(FilePathLookup path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await ExecuteFileTreeOperationAsync(
                    async () =>
                    {
                        var resolved = path.ResolveDirectoryCreationWithoutSymbolicLinks();
                        if (await FileTree.CheckTraversalAsync(resolved.RequiredDirectories, nullDeviceIsFile: false, cancellationToken)
                            .ConfigureAwait(false) is { } error)
                            return new DirectoryCreationResult.Failed(error);
                        return await FileTree.CreateSingleDirectoryAsync(resolved.Path.Path, cancellationToken).ConfigureAwait(false);
                    },
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PermissionDeniedException or UnauthorizedAccessException or MissingPathException)
        {
            return new DirectoryCreationResult.Failed(OperationError.FromException(ex));
        }
    }

    /// <inheritdoc />
    public async Task<OperationError?> DeleteDirectoryAsync(FileEntryPath path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await ExecuteFileTreeOperationAsync(DeleteValidatedAsync, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PermissionDeniedException ex)
        {
            return OperationError.FromException(ex);
        }
        catch (MissingPathException ex)
        {
            return OperationError.FromException(ex);
        }

        async Task<OperationError?> DeleteValidatedAsync()
        {
            var (resolved, directories) = path.ResolveWithoutSymbolicLinks();
            if (await FileTree.CheckTraversalAsync(directories, nullDeviceIsFile: false, cancellationToken)
                    .ConfigureAwait(false) is { } error)
                return error;
            if (path.HasFinalDotComponent)
                return new OperationError("Cannot delete '.' or '..' directory entries\n") { Kind = OperationErrorKind.PermissionDenied };
            return await FileTree.DeleteEmptyDirectoryAsync(resolved.Path, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<OperationError?> DeleteFileAsync(FileEntryPath path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await ExecuteFileTreeOperationAsync(DeleteValidatedAsync, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PermissionDeniedException ex)
        {
            return OperationError.FromException(ex);
        }
        catch (MissingPathException ex)
        {
            return OperationError.FromException(ex);
        }

        async Task<OperationError?> DeleteValidatedAsync()
        {
            var (resolved, directories) = path.ResolveWithoutSymbolicLinks();
            if (await FileTree.CheckTraversalAsync(directories, nullDeviceIsFile: false, cancellationToken)
                    .ConfigureAwait(false) is { } error)
                return error;
            return await FileTree.DeleteFileAsync(resolved.Path, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<FileTransferError?> CopyFileAsync(
        FilePathLookup sourcePath,
        FilePathLookup destinationPath,
        FileOverwriteMode mode,
        CancellationToken cancellationToken)
    {
        Counters?.Copy();
        return TransferAsync(sourcePath, destinationPath, mode, FileTree.CopyFileAsync, cancellationToken);
    }

    /// <inheritdoc />
    public Task<FileTransferError?> RenameEntryAsync(
        FileEntryPath sourcePath,
        FileEntryPath destinationPath,
        FileOverwriteMode mode,
        CancellationToken cancellationToken)
    {
        Counters?.Rename();
        return TransferAsync(sourcePath, destinationPath, mode, FileTree.RenameEntryAsync, cancellationToken);
    }

    private async Task<FileTransferError?> TransferAsync<TPath>(
        TPath sourcePath, TPath destinationPath, FileOverwriteMode mode,
        Func<TPath, TPath, FileOverwriteMode, CancellationToken, ValueTask<FileTransferError?>> transfer,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await ExecuteFileTreeOperationAsync(
                    () => transfer(sourcePath, destinationPath, mode, cancellationToken).AsTask(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PermissionDeniedException or MissingPathException or FileContentUnavailableException)
        {
            return new FileTransferError(OperationError.FromException(ex), FileTransferOperand.Operation);
        }
    }

    /// <summary>Requires _descriptorsLock; reservations and registered handles share one budget.</summary>
    private bool HasDescriptorCapacity(int count) =>
        _descriptors.Count + _reservedDescriptors.Count <= MaxDescriptorCount - count;

    /// <summary>Reserves capacity and monotonically increasing IDs together or changes nothing; never reuses closed IDs.</summary>
    private bool TryReserveDescriptorNumbers(int count, out FileDescriptor[] numbers)
    {
        lock (_descriptorsLock)
        {
            if (!HasDescriptorCapacity(count))
            {
                numbers = [];
                return false;
            }

            var next = _nextDescriptor;
            numbers = new FileDescriptor[count];
            for (var i = 0; i < count; i++)
            {
                if (next > FileDescriptor.LastAllocatedId)
                {
                    numbers = [];
                    return false;
                }
                numbers[i] = new FileDescriptor(next++);
            }
            _nextDescriptor = next;
            foreach (var number in numbers)
                _reservedDescriptors.Add(number);
            return true;
        }
    }

    /// <summary>Publishes a reserved handle under _descriptorsLock.</summary>
    private void RegisterReservedDescriptor(
        FileDescriptor number, IFileDescriptor descriptor, FileTreeAccess? fileTreeAccess,
        IShellPipeMonitor? pipeWriter, IShellPipeMonitor? pipeReader)
    {
        _descriptors.Add(number, CreateSharedDescriptor(descriptor, fileTreeAccess, pipeWriter, pipeReader));
        _reservedDescriptors.Remove(number);
    }

    private void ReleaseDescriptorNumbers(IReadOnlyList<FileDescriptor> numbers)
    {
        lock (_descriptorsLock)
        {
            foreach (var number in numbers)
                _reservedDescriptors.Remove(number);
        }
    }

    private static SharedFileDescriptor CreateSharedDescriptor(
        IFileDescriptor descriptor,
        FileTreeAccess? fileTreeAccess,
        IShellPipeMonitor? pipeWriter,
        IShellPipeMonitor? pipeReader) =>
        new(new SynchronizedFileDescriptor(descriptor, fileTreeAccess, pipeReader))
        {
            PipeWriter = pipeWriter,
            PipeReader = pipeReader
        };

    private Task<T> ExecuteFileTreeOperationAsync<T>(
        Func<Task<T>> operation,
        CancellationToken cancellationToken) =>
        _fileTreeAccess.ExecuteAsync(operation, cancellationToken);

    private bool TryGetDescriptor(FileDescriptor descriptor, [NotNullWhen(true)] out IFileDescriptor? fileDescriptor)
    {
        lock (_descriptorsLock)
        {
            if (_descriptors.TryGetValue(descriptor, out var sharedDescriptor))
            {
                fileDescriptor = sharedDescriptor.Descriptor;
                return true;
            }

            fileDescriptor = null;
            return false;
        }
    }

    private readonly record struct PendingDescriptorClose(
        TaskCompletionSource<OperationError?> Completion,
        IShellPipeMonitor? PipeReader);
}
