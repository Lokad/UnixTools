using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using B = Lokad.Bash;
using BC = Lokad.Bash.Commands;
using BF = Lokad.Bash.Files;
using BM = Lokad.Bash.Memory;
using U = Lokad.UnixTools.Hosting;
using UC = Lokad.UnixTools.Hosting.Commands;
using UF = Lokad.UnixTools.Hosting.Files;
using UM = Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Examples;

/// <summary>Provides the additional host operations needed by the Bash interpreter.</summary>
public interface IBashHostStreams
{
    Task<IReadOnlyList<bool>> GetTerminalStatusesAsync(IReadOnlyList<U.FileDescriptor> descriptors,
        CancellationToken cancellationToken);

    Task<U.PipeCreationResult> CreatePipeAsync(CancellationToken lifetimeToken, CancellationToken cancellationToken);
}

/// <summary>Runs Bash against a host that already provides UnixTools filesystem and command effects.</summary>
/// <remarks>Share the same adapter with overlapping evaluations on one host.</remarks>
public sealed class BashHostAdapter(IShellHost host, IBashHostStreams streams, B.IShellTiming timing) : B.IBashHost
{
    private readonly ConditionalWeakTable<UF.DescriptorReadBufferOwner, Borrow> _readOwners = new();
    private readonly ConcurrentDictionary<B.FileDescriptor, WeakReference<Borrow>> _descriptorBorrows = new();

    public BM.IMemoryBudget MemoryBudget { get; } = AdaptMemory(host.MemoryBudget);
    public B.IShellTiming Timing { get; } = timing;
    public B.ShellExecutionContext? Execution => null;

    public async Task<IReadOnlyList<BC.CommandLookupResult>> ResolveCommandsAsync(
        IReadOnlyList<string> names, B.ShellPath directory, IReadOnlyList<BC.EnvironmentVariable> environment,
        CancellationToken cancellationToken)
    {
        var result = await host.ResolveCommandsAsync(names, new U.ShellPath(directory.Path),
            Map(environment, FromBash), cancellationToken).ConfigureAwait(false);
        return Map<UC.CommandLookupResult, BC.CommandLookupResult>(result, item => item switch
        {
            UC.CommandLookupResult.Found found => new BC.CommandLookupResult.Found(found.ResolvedName),
            UC.CommandLookupResult.Failed failed => new BC.CommandLookupResult.Failed(ToBash(failed.Error)),
            _ => new BC.CommandLookupResult.Missing()
        });
    }

    public async Task<BC.CommandExecutionResult> RunCommandAsync(BC.CommandInvocation command,
        BC.CommandLaunchFailureReporting reporting, CancellationToken cancellationToken)
    {
        UC.CommandExecutionResult result;
        try
        {
            result = await host.RunCommandAsync(AdaptInvocation(command),
                (UC.CommandLaunchFailureReporting)reporting, cancellationToken).ConfigureAwait(false);
        }
        catch (UM.MemoryBudgetExceededException)
        {
            throw new BM.MemoryBudgetExceededException();
        }
        finally
        {
            foreach (var descriptor in command.DescriptorsToClose)
                _descriptorBorrows.TryRemove(descriptor, out _);
        }
        BC.CommandExecutionResult converted = result switch
        {
            UC.CommandExecutionResult.Completed completed => new BC.CommandExecutionResult.Completed(completed.ExitCode),
            UC.CommandExecutionResult.NotExecutable failed => new BC.CommandExecutionResult.NotExecutable(ToBash(failed.Error)),
            _ => new BC.CommandExecutionResult.NotFound()
        };
        return converted with { ArgumentCopyLimitExceeded = result.ArgumentCopyLimitExceeded };
    }

    public async ValueTask<BF.DescriptorWriteResult> WriteAsync(B.FileDescriptor descriptor,
        ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        UF.DescriptorWriteResult result;
        try
        {
            result = await host.WriteAsync(FromBash(descriptor), content, cancellationToken).ConfigureAwait(false);
        }
        catch (UM.MemoryBudgetExceededException)
        {
            throw new BM.MemoryBudgetExceededException();
        }
        return result.Error is { } error ? BF.DescriptorWriteResult.Failure(ToBash(error))
            : result.CanAcceptMore ? BF.DescriptorWriteResult.Open : BF.DescriptorWriteResult.Closed;
    }

    public async Task<B.FileOpenResult> OpenWritableFileAsync(BF.FilePathLookup path, BF.WritableFileOpenMode mode,
        B.FileCreationMode creation, B.FileWriteRetention retention, CancellationToken cancellationToken)
    {
        try
        {
            return ToBash(await host.OpenWritableFileAsync(FromBash(path), (UF.WritableFileOpenMode)mode,
                (U.FileCreationMode)creation, (U.FileWriteRetention)retention, cancellationToken).ConfigureAwait(false));
        }
        catch (UM.MemoryBudgetExceededException)
        {
            throw new BM.MemoryBudgetExceededException();
        }
    }

    public async Task<B.FileOpenResult> OpenReadAsync(B.FileSnapshot snapshot, B.FileReadOpenMode mode,
        CancellationToken cancellationToken)
    {
        if (snapshot is not Snapshot captured || !ReferenceEquals(captured.Host, host))
            throw new ArgumentException("The file snapshot belongs to another host.", nameof(snapshot));
        return ToBash(await host.OpenReadAsync(captured.Value, (U.FileReadOpenMode)mode, cancellationToken)
            .ConfigureAwait(false));
    }

    public async Task<B.OperationError?> CloseDescriptorAsync(B.FileDescriptor descriptor)
    {
        _descriptorBorrows.TryRemove(descriptor, out _);
        return await host.CloseDescriptorAsync(FromBash(descriptor)).ConfigureAwait(false) is { } error ? ToBash(error) : null;
    }

    public async Task<IReadOnlyList<B.DirectoryListingResult>> ListDirectoriesAsync(
        IReadOnlyList<BF.FilePathLookup> paths, B.DirectoryMetadataRequest metadata, B.DirectorySnapshotRequest snapshots,
        B.DirectoryAccessPattern access, CancellationToken cancellationToken)
    {
        var results = await host.ListDirectoriesAsync(Map(paths, FromBash), (U.DirectoryMetadataRequest)metadata,
            (U.DirectorySnapshotRequest)snapshots, (U.DirectoryAccessPattern)access, cancellationToken)
            .ConfigureAwait(false);
        return Map(results, Convert);

        B.DirectoryListingResult Convert(U.DirectoryListingResult result)
        {
            // Bash's listing contract requires completeness, including for glob expansion.
            if (result.Error is { } error)
                return B.DirectoryListingResult.Failure(ToBash(error));
            var entries = Map(result.Entries, entry => new BF.DirectoryEntry(entry.Name, (BF.FilePathKind)entry.Kind)
            {
                Snapshot = entry.Snapshot is { } value ? new Snapshot(host, value) : null
            });
            return result.Metadata is { } info
                ? B.DirectoryListingResult.Success(entries, Map(info, item => item is { } value ? ToBash(value) : (BF.FileMetadata?)null))
                : B.DirectoryListingResult.Success(entries);
        }
    }

    public async ValueTask<BF.DescriptorReadBuffer> ReadAsync(B.FileDescriptor descriptor,
        BF.DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        UF.DescriptorReadBuffer result;
        try
        {
            result = await host.ReadAsync(FromBash(descriptor),
                new UF.DescriptorReadRequest(request.MaximumBytes, ReadMinimum), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (UM.MemoryBudgetExceededException)
        {
            throw new BM.MemoryBudgetExceededException();
        }
        if (result.Position.Owner is not { } owner)
            return result.Result.IsError ? BF.DescriptorReadBuffer.Failure(ToBash(result.Result)) : BF.DescriptorReadBuffer.EndOfFile;
        try
        {
            var cursor = _readOwners.GetValue(owner, static value => new Borrow(value));
            var borrowed = cursor.Attach(result);
            _descriptorBorrows[descriptor] = cursor.Reference;
            return borrowed;
        }
        catch
        {
            result.Dispose();
            throw;
        }

        int ReadMinimum()
        {
            // The host evaluates this callback under descriptor serialization. An alias can
            // advance the native cursor while this read waits for that serialization.
            if (_descriptorBorrows.TryGetValue(descriptor, out var reference) && reference.TryGetTarget(out var cursor))
                cursor.RefreshPosition();
            return request.MinimumBytes;
        }
    }

    public Task<IReadOnlyList<bool>> GetTerminalStatusesAsync(IReadOnlyList<B.FileDescriptor> descriptors,
        CancellationToken cancellationToken) =>
        streams.GetTerminalStatusesAsync(Map(descriptors, FromBash), cancellationToken);

    public async Task<B.PipeCreationResult> CreatePipeAsync(CancellationToken lifetimeToken, CancellationToken cancellationToken)
    {
        var result = await streams.CreatePipeAsync(lifetimeToken, cancellationToken).ConfigureAwait(false);
        return result.Descriptors is { } pipe
            ? B.PipeCreationResult.Created(new BF.PipeDescriptors(ToBash(pipe.Read), ToBash(pipe.Write)))
            : B.PipeCreationResult.Failed(ToBash(result.Error.GetValueOrDefault()));
    }

    public async Task<IReadOnlyList<B.FilePathResolutionResult>> ResolvePathsAsync(IReadOnlyList<BF.FilePathLookup> paths,
        BF.FilePathInfoRequest request, B.FileSnapshotRequest snapshots, CancellationToken cancellationToken)
    {
        var results = await host.ResolvePathsAsync(Map(paths, FromBash), (UF.FilePathInfoRequest)request,
            (U.FileSnapshotRequest)snapshots, cancellationToken).ConfigureAwait(false);
        return Map(results, result => (result.Error is { } error
            ? B.FilePathResolutionResult.Failure(ToBash(error))
            : B.FilePathResolutionResult.Success(ToBash(result.Info))) with { File = ConvertSnapshot(result.File) });

        B.FileSnapshotResult? ConvertSnapshot(U.FileSnapshotResult? file) => file switch
        {
            { Snapshot: { } snapshot } => B.FileSnapshotResult.Success(new Snapshot(host, snapshot)),
            { Outcome: U.FileSnapshotOutcome.NotFile, Error: { } rejected } =>
                B.FileSnapshotResult.NotFile(rejected.Kind switch
                {
                    U.OperationErrorKind.NotFound => BF.FilePathKind.Missing,
                    U.OperationErrorKind.IsDirectory => BF.FilePathKind.Directory,
                    _ => BF.FilePathKind.Other
                }),
            { Error: { } error } => B.FileSnapshotResult.Failure(ToBash(error)),
            _ => null
        };
    }

    /// <summary>Translates an invocation and shares the interpreter's argument-copy allowance.</summary>
    public static UC.CommandInvocation AdaptInvocation(BC.CommandInvocation command) =>
        new(command.CommandName, Map(command.Arguments, FromBash), new U.ShellPath(command.CurrentDirectory.Path),
            Map(command.Environment, FromBash), FromBash(command.StdIn), FromBash(command.StdOut), FromBash(command.StdErr),
            new InvocationContext(command, Map(command.DescriptorsToClose, FromBash),
                Map(command.BorrowedDescriptors, FromBash), isChild: false));

    /// <summary>Recovers the original interpreter invocation for a host that launches nested Bash.</summary>
    public static BC.CommandInvocation InterpreterInvocation(UC.CommandInvocation command)
    {
        if (command.Context is InvocationContext { IsChild: false } root)
            return root.Invocation.WithCommandName(command.CommandName);

        var arguments = Map(command.Arguments, AdaptValue);
        var environment = Map(command.Environment, static item =>
            new BC.EnvironmentVariable(B.BindingName.FromValue(AdaptValue(item.Name.ToValue())), AdaptValue(item.Value)));
        var stdIn = ToBash(command.StdIn);
        var stdOut = ToBash(command.StdOut);
        var stdErr = ToBash(command.StdErr);
        return command.Context is InvocationContext child
            ? child.Invocation.CreateChild(command.CommandName, arguments, environment, stdIn, stdOut, stdErr)
            : BC.CommandInvocation.CreateWithBorrowedDescriptors(command.CommandName, arguments,
                new B.ShellPath(command.CurrentDirectory.Path), environment, stdIn, stdOut, stdErr,
                Map(command.BorrowedDescriptors, ToBash));
    }

    public static BM.IMemoryBudget AdaptMemory(UM.IMemoryBudget budget) => new Budget(budget);
    public static B.ShellValue AdaptValue(U.ShellValue value) => B.ShellValue.FromBytes(value.Bytes);
    private static U.ShellValue FromBash(B.ShellValue value) => U.ShellValue.FromBytes(value.Bytes);

    private static UC.EnvironmentVariable FromBash(BC.EnvironmentVariable item) =>
        new(U.BindingName.FromValue(FromBash(item.Name.ToValue())), FromBash(item.Value));

    private static U.FileDescriptor FromBash(B.FileDescriptor descriptor) => new(descriptor.Id);
    private static B.FileDescriptor ToBash(U.FileDescriptor descriptor) => new(descriptor.Id);
    private static B.OperationError ToBash(U.OperationError error) => new(error.Message) { Kind = (B.OperationErrorKind)error.Kind };
    private static UF.FilePathLookup FromBash(BF.FilePathLookup lookup) => new(
        U.RawShellPath.Parse(lookup.Path), U.ShellPath.Root, (UF.FileLinkFollowing)lookup.LinkFollowing);
    private static B.FileOpenResult ToBash(U.FileOpenResult result) => result.FileDescriptor is { } descriptor
        ? B.FileOpenResult.Opened(ToBash(descriptor), result.ReadSize)
        : B.FileOpenResult.Failed(ToBash(result.Error.GetValueOrDefault()));

    private static BF.ByteReadResult ToBash(UF.ByteReadResult result) =>
        result.Error is { } error ? BF.ByteReadResult.Failure(result.BytesRead, ToBash(error), result.ReachedEoF)
        : result.BytesRead == 0 ? BF.ByteReadResult.EndOfFile : BF.ByteReadResult.Success(result.BytesRead, result.ReachedEoF);

    private BF.FileMetadata ToBash(UF.FileMetadata metadata) => new(metadata.Size, metadata.ModifiedAt,
        (BF.FileAccessRights)metadata.EffectiveAccess, metadata.StatusChangedAt, metadata.AccessedAt,
        (BF.FileSpecialModeBits?)metadata.SpecialModeBits, (BF.FileOwnershipMatch?)metadata.OwnershipMatch,
        metadata.Identity is { } identity ? new BF.FileIdentity(host, identity) : null);

    private BF.FilePathInfo ToBash(UF.FilePathInfo value) => value.HasMetadata
        ? new BF.FilePathInfo((BF.FilePathKind)value.Kind, ToBash(value.Metadata))
        : BF.FilePathInfo.FromKind((BF.FilePathKind)value.Kind);

    private static TTo[] Map<TFrom, TTo>(IReadOnlyList<TFrom> input, Func<TFrom, TTo> convert)
    {
        if (input.Count == 0)
            return [];
        var result = new TTo[input.Count];
        for (var index = 0; index < input.Count; index++)
            result[index] = convert(input[index]);
        return result;
    }

    private sealed class Snapshot(IShellHost host, U.FileSnapshot value) : B.FileSnapshot(value.Size, value.IsBuffered)
    {
        public IShellHost Host { get; } = host;
        public U.FileSnapshot Value { get; } = value;
        public override bool TryGetKnownMd5(Span<byte> destination) => false;
        public override bool Equals(object? obj) => obj is Snapshot other
            && ReferenceEquals(Host, other.Host) && Value.Equals(other.Value);
        public override int GetHashCode() => HashCode.Combine(Host, Value);
    }

    private sealed class Borrow
    {
        private readonly BF.DescriptorReadBufferOwner _owner;
        private readonly UF.DescriptorReadBufferOwner _source;
        private readonly Action _release;
        private UF.DescriptorReadBuffer _active;
        private long _sourcePosition;

        public Borrow(UF.DescriptorReadBufferOwner source)
        {
            _source = source;
            _sourcePosition = source.Position;
            _owner = new BF.DescriptorReadBufferOwner(Consume, AdaptMemory(source.MemoryBudget));
            _release = Release;
            Reference = new WeakReference<Borrow>(this);
        }

        public WeakReference<Borrow> Reference { get; }

        public void RefreshPosition()
        {
            var position = _source.Position;
            if (position == _sourcePosition)
                return;
            _sourcePosition = position;
            // Bash uses this position as a checkpoint for its already-scanned prefix.
            _owner.AdvancePosition(1);
        }

        public BF.DescriptorReadBuffer Attach(UF.DescriptorReadBuffer buffer)
        {
            RefreshPosition();
            _active = buffer;
            var borrowed = _owner.Borrow(buffer.Content, ToBash(buffer.Result), canRetain: false);
            borrowed.ReleaseWith(_release);
            return borrowed;
        }

        private void Consume(int count)
        {
            _active.Consume(count);
            _sourcePosition += count;
        }
        private void Release()
        {
            var buffer = _active;
            _active = default;
            buffer.Dispose();
        }
    }

    private sealed class InvocationContext(BC.CommandInvocation invocation, IReadOnlyList<U.FileDescriptor> owned,
        IReadOnlyList<U.FileDescriptor> borrowed, bool isChild)
        : UC.CommandContext(owned, borrowed, new UC.CommandAllocationBudget(), 0)
    {
        public BC.CommandInvocation Invocation { get; } = invocation;
        public bool IsChild { get; } = isChild;
        protected override bool TryChargeCore(long characters) => IsChild
            ? Invocation.AllocationBudget.Values.TryCharge(0, characters)
            : Invocation.TryChargeArgumentCopies(characters, out _);

        public override UC.CommandContext CreateChildContext(IReadOnlyList<U.FileDescriptor> owned,
            IReadOnlyList<U.FileDescriptor> borrowed) => new InvocationContext(Invocation, owned, borrowed, isChild: true);
    }

    private class Budget(UM.IMemoryBudget budget) : BM.IMemoryBudget
    {
        public BM.IMemoryScope CreateScope() => new Scope(budget.CreateScope());

        public bool TryReserve(long bytes, [NotNullWhen(true)] out BM.IMemoryReservation? reservation)
        {
            reservation = budget.TryReserve(bytes, out var owned) ? new Reservation(owned) : null;
            return reservation is not null;
        }
    }

    private sealed class Scope(UM.IMemoryScope scope) : Budget(scope), BM.IMemoryScope
    {
        public void Dispose() => scope.Dispose();
    }

    private sealed class Reservation(UM.IMemoryReservation reservation) : BM.IMemoryReservation
    {
        public long Bytes => reservation.Bytes;
        public bool TryResize(long bytes) => reservation.TryResize(bytes);
        public void Dispose() => reservation.Dispose();
    }
}
