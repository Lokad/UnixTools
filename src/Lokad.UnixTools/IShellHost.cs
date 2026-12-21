using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Files;

namespace Lokad.UnixTools;

/// <summary>Provides command, descriptor, and filesystem effects for UnixTools.</summary>
/// <remarks>Callers may use a host concurrently. Implementations must allow a pipeline producer
/// and consumer to make progress while either awaits descriptor I/O.</remarks>
public interface IShellHost
{
    /// <summary>The host ownership budget, sharing the process allowance with other scopes.</summary>
    IMemoryBudget MemoryBudget { get; }

    /// <summary>
    /// Resolves command names using the host's command registry or search path.
    /// </summary>
    /// <param name="commandNames">The command names to resolve.</param>
    /// <param name="currentDirectory">The working directory for relative command paths, independent of PWD.</param>
    /// <param name="environment">The environment that would be passed to a command.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>
    /// Exactly one lookup result per requested command name, in the same order.
    /// </returns>
    /// <remarks>
    /// Missing denotes established unavailability. Expected lookup failures return Failed for that operand
    /// and do not prevent resolving other names. Preserve provider detail and known OperationError.Kind values
    /// without command or operand prefixes; callers own diagnostics and exit status. Release probe resources
    /// before completion. Cancellation and unexpected exceptions propagate. Found does not guarantee a later launch.
    /// </remarks>
    Task<IReadOnlyList<CommandLookupResult>> ResolveCommandsAsync(
        IReadOnlyList<string> commandNames,
        ShellPath currentDirectory,
        IReadOnlyList<EnvironmentVariable> environment,
        CancellationToken cancellationToken);

    /// <summary>Executes one command, preserving launch failures separately from its exit code.</summary>
    /// <param name="command">The command invocation to execute.</param>
    /// <param name="failureReporting">Who reports launch failures; tool-emitted stderr is never suppressed.</param>
    /// <param name="cancellationToken">Cancellation aborts execution, without manufacturing a command result.</param>
    /// <returns>The command's execution result, including launch failures.</returns>
    /// <remarks>
    /// Callers control concurrency through overlapping calls. Command-owned descriptors must be closed before
    /// completion, including on failure or cancellation. Host-reported launch diagnostics must precede cleanup.
    /// Caller-reported failures require the caller to retain its diagnostic descriptors; they do not transfer
    /// ownership of command descriptors. Do not infer launch failure from a tool's numeric exit code.
    /// Direct-script open, read and pre-execution close failures return NotExecutable with their original
    /// OperationError detail and kind. NotFound requires established command or path absence.
    /// The result must capture whether this invocation rejected an argument copy before completion. A shared
    /// allocation budget being exhausted does not by itself mean this invocation rejected a copy.
    /// </remarks>
    Task<CommandExecutionResult> RunCommandAsync(
        CommandInvocation command,
        CommandLaunchFailureReporting failureReporting,
        CancellationToken cancellationToken);

    /// <summary>
    /// Writes bytes to a descriptor and reports whether it can accept more content.
    /// </summary>
    /// <param name="fileDescriptor">The descriptor to write to.</param>
    /// <param name="content">The bytes to write.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The write result, preserving downstream closure separately from failure and its known cause.</returns>
    /// <remarks>
    /// File writes advance the shared cursor and preserve bytes outside the written range.
    /// WriteAppend selects EOF for every write; other file modes use the current cursor.
    /// Downstream closure tells the producer to stop; it is not a write failure and does not guarantee
    /// delivery of the entire supplied buffer. Callers decide how the result affects command exit status.
    /// The caller keeps content unchanged until completion; the host must copy any bytes retained afterward.
    /// Every failure supplies a diagnostic; unclassified causes use OperationErrorKind.Unknown.
    /// Command exit status and diagnostic policy belong to callers. Cancellation and underlying I/O exceptions may propagate.
    /// </remarks>
    ValueTask<DescriptorWriteResult> WriteAsync(
        FileDescriptor fileDescriptor,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken);

    /// <summary>
    /// Opens a file for truncation, append, or read/write access.
    /// </summary>
    /// <param name="path">The preserved absolute traversal and final-link policy.</param>
    /// <param name="mode">WriteTruncate, WriteAppend, or ReadWrite; read-only access uses a resolved snapshot.</param>
    /// <param name="creationMode">Whether opening requires an existing file, a new file, or accepts either.</param>
    /// <param name="retention">Whether completed output may remain in host file buffers, independently of access and creation.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>Opened or Failed with an operation error. ReadSize is null.</returns>
    /// <remarks>
    /// Resolve components in traversal order before creating or truncating a file. Intermediate links
    /// and trailing slashes obey FilePathLookup semantics. Reject invalid traversal without changing files.
    /// OpenOrCreate accepts an existing file or creates a missing file. OpenExisting requires an existing
    /// file and fails with NotFound without creating a missing one. Both obey the requested access mode;
    /// NoFollow rejects a final symbolic link, including a dangling one. CreateNew atomically claims an absent
    /// name and starts with empty content. Any occupied destination, including a final symbolic link under
    /// either link policy, fails with AlreadyExists without changing it or returning a descriptor.
    /// Enforce creation policy within opening; rejection leaves the destination unchanged and returns no descriptor.
    /// Validate traversal as part of opening, without a separate caller-side metadata check.
    /// ReadWrite preserves existing content and starts one read/write cursor at zero. Reads advance
    /// it only by consumed bytes, never read-ahead. Independent opens have independent cursors;
    /// aliases of one handle share its cursor. Creation policy is independent of these access modes.
    /// Every expected failure supplies a diagnostic and an established OperationError.Kind, or Unknown.
    /// Supply diagnostic detail without command or operand prefixes; callers format the original path.
    /// Retain provider details, including whitespace; do not infer the cause from diagnostic text.
    /// A failed open alone does not establish path absence. The caller closes every successful descriptor.
    /// Allocations use the host's shared MemoryBudget; refusal throws MemoryBudgetExceededException.
    /// Close after failed writes to publish accepted content and release temporary storage.
    /// ReleaseOnClose permits bounded buffering while writing but publishes new output to backing storage
    /// on close, including small outputs. Existing input content and storage-owned buffers are outside
    /// this policy. Writes retain their access and ordering semantics; this is not an atomic replacement.
    /// Reject unsupported retention, access or creation modes before any side effects.
    /// Storage I/O and cancellation retain their usual behavior.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">A retention, access or creation mode is unsupported.</exception>
    Task<FileOpenResult> OpenWritableFileAsync(
        FilePathLookup path, WritableFileOpenMode mode, FileCreationMode creationMode, FileWriteRetention retention,
        CancellationToken cancellationToken);

    /// <summary>Opens one explicit FIFO operand as an owned sequential input.</summary>
    /// <remarks>
    /// ResolvePathsAsync reports Fifo and FileSnapshotResult.NotFile(Fifo) without opening the stream.
    /// Commands call this operation only when they reach that operand. Preserve traversal and link policy
    /// and fail if the path no longer names a FIFO. Never substitute regular file content or retry an open.
    /// Opening may wait for a writer. Honor cancellation and release any resources acquired before failure.
    /// Return Failed with the provider diagnostic on expected failure. On success leave ReadSize null,
    /// report sequential access and transfer ownership to the caller until CloseDescriptorAsync.
    /// Hosts without live inputs retain the default rejection of non-regular files.
    /// </remarks>
    Task<FileOpenResult> OpenFifoAsync(FilePathLookup path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(FileOpenResult.Failed(new OperationError("Not a regular file\n")));
    }

    /// <summary>Opens a snapshot resolved by this host as an owned, read-only descriptor.</summary>
    /// <remarks>
    /// Independent opens must overlap without holding a filesystem lock during content retrieval.
    /// Expected access failures use FileOpenResult.Failed with a diagnostic and an established
    /// OperationError.Kind, or Unknown. Cancellation and unexpected failures propagate.
    /// Supply diagnostic detail without command or operand prefixes; callers format the original path.
    /// Preserve provider text, including whitespace. An open failure does not establish path absence.
    /// ReadSize describes the selected version and remains null when unknown without reading content.
    /// The caller closes every successful descriptor through CloseDescriptorAsync.
    /// Each open has an independent cursor. If the selected version is unavailable, fail without resolving the path again.
    /// </remarks>
    /// <param name="file">A snapshot captured by this host through path resolution or directory listing.</param>
    /// <param name="mode">Whether retrieval may be deferred or must start before the open completes.</param>
    /// <param name="cancellationToken">Cancellation for acquiring the descriptor.</param>
    Task<FileOpenResult> OpenReadAsync(
        FileSnapshot file, FileReadOpenMode mode, CancellationToken cancellationToken);

    /// <summary>
    /// Releases a host handle and awaits its cleanup.
    /// </summary>
    /// <remarks>
    /// The evaluator owns logical aliases; this method closes their underlying host handle.
    /// Calls arriving while cleanup is in progress await that cleanup and observe the same result or failure.
    /// Once cleanup has finished, closing the retired handle succeeds, including after a failed close.
    /// Calling close transfers cleanup ownership to the host, even after command cancellation.
    /// Cleanup is non-cancellable; failure never restores the handle or requires a retry.
    /// Expected failures preserve provider detail and established OperationError.Kind values, otherwise Unknown.
    /// The returned task represents complete cleanup and publication. Descriptor state must no longer
    /// be mutated by cleanup after completion, including when joining an in-progress close.
    /// </remarks>
    /// <param name="descriptor">The host handle to close.</param>
    /// <returns>Null on success, or the expected cleanup/publication failure without command or operand prefixes.
    /// Already-retired handles complete successfully. Unexpected cleanup exceptions, including cancellation
    /// originating in the provider, propagate after cleanup has terminated.</returns>
    Task<OperationError?> CloseDescriptorAsync(FileDescriptor descriptor);

    /// <summary>
    /// Lists directories, returning a complete listing, known subset or failure for each requested path in order.
    /// </summary>
    /// <param name="paths">Directory lookup paths and final-link policies; duplicates retain their positions.</param>
    /// <param name="metadata">Whether to include already available child metadata, independently of read-ahead.</param>
    /// <param name="snapshots">Whether to capture available regular-file versions, independently of read-ahead.</param>
    /// <param name="accessPattern">Advisory metadata access pattern; hosts may ignore it.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>One result per path, or an empty list for an empty request.</returns>
    /// <remarks>
    /// Resolve preserved components in traversal order. NoFollow rejects a final symbolic link with
    /// NotDirectory; a trailing slash requires a directory and follows the final link under either policy.
    /// Missing and non-directory paths are failures, not empty listings. Describe the failure from
    /// the listing operation itself; an earlier path lookup does not establish listing success.
    /// Returned entries remain immutable and describe the entries themselves, without following child links.
    /// Include dangling links as SymbolicLink. The lookup's final-link policy applies only to the directory
    /// being listed; callers resolve child targets explicitly when needed.
    /// A snapshot request of None returns no snapshots. CaptureAvailable may include regular-file
    /// snapshots already available during listing; do not load lazy children, retrieve file bytes or
    /// open descriptors just to provide one.
    /// A metadata request of None supplies no metadata. Available may include metadata for entries
    /// without following child links, loading lazy children or reading content. Unknown sizes remain
    /// null. Missing metadata is not a listing failure; callers request any missing information
    /// separately. Metadata uses separate optional storage in the result, aligned with the entries,
    /// and describes the same selected entries as their kinds.
    /// When a file has both metadata and a snapshot, they describe the same selected version.
    /// Callers own diagnostic and exit-status policy.
    /// If additional children may exist, return Incomplete with the known entries and an explanation,
    /// even when the known subset is empty. Use Failure when no listing is available. Both carry an
    /// Error so consumers that require completeness can reject either outcome. Only complete listings
    /// establish absence. Affected directories do not invalidate other results in the batch.
    /// Hosts may batch metadata retrieval; the results need not represent one atomic filesystem view.
    /// Both access patterns return immediate children only and must not retrieve file bytes.
    /// RecursiveTraversal permits metadata read-ahead; callers still control traversal, pruning and stopping.
    /// Expected read-ahead failures must not fail an otherwise readable directory: fall back to ordinary listing.
    /// Reject unsupported metadata requests, snapshot requests and access patterns before loading paths, even for an empty request.
    /// Use OperationError.Kind for established failure causes; a provider failure alone does not
    /// establish that the requested directory is absent.
    /// Cancellation and unexpected provider exceptions propagate.
    /// </remarks>
    Task<IReadOnlyList<DirectoryListingResult>> ListDirectoriesAsync(
        IReadOnlyList<FilePathLookup> paths, DirectoryMetadataRequest metadata, DirectorySnapshotRequest snapshots,
        DirectoryAccessPattern accessPattern, CancellationToken cancellationToken);

    /// <summary>Borrows a bounded byte window from a descriptor without consuming it.</summary>
    /// <remarks>
    /// Waits only for the request's minimum, or EOF/failure. Increasing the minimum reads ahead while
    /// preserving unconsumed bytes, including when a refill throws. A successful buffer is non-empty;
    /// EOF and failures retain their distinct outcomes. Mark a consumed prefix and dispose the borrow
    /// before awaiting another operation on this descriptor. Unconsumed bytes remain available through aliases.
    /// Content is valid until disposal; use Retain to keep an immutable prefix. Disposal commits without cancellation.
    /// Hosts serialize borrows and cleanup per descriptor while allowing other descriptors to progress.
    /// Failures carry an OperationError and may include usable bytes; callers choose exit status and diagnostics.
    /// Cancellation and underlying I/O exceptions propagate; no borrow transfers on a thrown failure.
    /// </remarks>
    ValueTask<DescriptorReadBuffer> ReadAsync(
        FileDescriptor descriptor, DescriptorReadRequest request, CancellationToken cancellationToken);

    /// <summary>Resolves paths to requested information and optional stable file snapshots.</summary>
    /// <param name="paths">Absolute lookup paths and final-link policies; duplicates retain their positions.</param>
    /// <param name="request">Kind only, metadata without reading contents, or metadata with an exact size.</param>
    /// <param name="snapshots">Whether to capture a file version independently of the information detail.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <remarks>
    /// Returns one result per path in request order, or an empty list for an empty request.
    /// Resolve each preserved path in traversal order, following intermediate symbolic links before '..'.
    /// Follow inspects the final target; NoFollow inspects the final link, including a dangling link.
    /// A trailing slash requires a directory and follows the final link under either policy.
    /// Metadata, when supplied, describes the selected entry, not an unfollowed link's target.
    /// Validate traversal before reading contents for MetadataWithExactSize. An unfollowed link's size
    /// describes the link itself and must not require opening its target.
    /// Check Error before accessing Info; a missing path is a successful lookup with Kind.Missing.
    /// A non-directory traversal component reports NotDirectory through Error, independently of capture.
    /// KindOnly reports existence and kind without requiring metadata; HasMetadata is false.
    /// Report devices, FIFOs, and sockets by their specific kind; Other is for unclassified existing entries.
    /// Metadata requests supply metadata for existing entries; missing paths have no metadata.
    /// EffectiveAccess reports resolved rights in the host's execution context; hosts retain enforcement.
    /// AccessedAt is null when unknown; do not substitute other timestamps.
    /// StatusChangedAt is the last status/path change time, or null when unknown; do not substitute ModifiedAt.
    /// SpecialModeBits is null when unknown and None when known unset, independent of effective access.
    /// OwnershipMatch is null when unknown and None when known non-matching, independent of access rights.
    /// Identity is null when unknown; equal identities denote the same filesystem object, regardless of content.
    /// Expected access and unavailable-content failures affect only their corresponding paths.
    /// Hosts may combine metadata requests; results need not represent one atomic filesystem view.
    /// KindOnly and Metadata must not read file contents. Metadata returns a null size when unknown.
    /// MetadataWithExactSize may retrieve and cache content, and must return a known size for an
    /// existing entry or report failure. Reject unsupported requests before loading any paths.
    /// Capture supplies File for every result, including non-files and lookup failures; None leaves it null.
    /// File reports a snapshot or capture failure independently of Error and Info. Capture failure must
    /// preserve successful path information; metadata failure must not discard an available snapshot.
    /// Info supplies the entry's kind; snapshot success alone does not classify it as a regular file.
    /// Use the NotFile capture outcome only for rejection by entry kind, not traversal or access failures.
    /// Live FIFOs return NotFile(FilePathKind.Fifo). Explicit input operands use OpenFifoAsync.
    /// Capture itself fetches no content bytes and allocates no streams or descriptors. Select the version
    /// during the same lookup, before any exact-size retrieval; path edits and deletion never change it.
    /// NoFollow rejects final links for capture, including dangling links; their path information remains available.
    /// Hosts may batch traversal and metadata retrieval. Results need not share an atomic filesystem view.
    /// Cancellation and unexpected provider, storage, and I/O exceptions propagate.
    /// </remarks>
    Task<IReadOnlyList<FilePathResolutionResult>> ResolvePathsAsync(
        IReadOnlyList<FilePathLookup> paths, FilePathInfoRequest request, FileSnapshotRequest snapshots, CancellationToken cancellationToken);

    /// <summary>Inspects the opened version's read capabilities and available length without consuming bytes.</summary>
    /// <remarks>
    /// May open a deferred source, but must not seek, scan, or materialize it to discover capabilities.
    /// Unknown length is distinct from unsupported positional access. Never resolve the path again.
    /// Expected failures carry a diagnostic; cancellation and unexpected failures propagate.
    /// </remarks>
    ValueTask<DescriptorReadInfo> GetReadInfoAsync(FileDescriptor descriptor, CancellationToken cancellationToken);

    /// <summary>Reads bytes at an absolute offset in the opened version without advancing its sequential cursor.</summary>
    /// <remarks>
    /// Preserve sequential lookahead and continuations, including after cancellation or failure.
    /// Serialize with outstanding borrows and close; implementations need not run reads concurrently.
    /// The caller owns and admits nonempty destination storage. Short reads, EOF and partial failures follow ByteReadResult.
    /// The default result denotes unsupported access and consumes no bytes. Do not implicitly scan or buffer
    /// a sequential source. Expected failures retain their diagnostic; cancellation and unexpected failures propagate.
    /// A thrown read may overwrite destination bytes; only bytes reported by a returned result are usable.
    /// </remarks>
    ValueTask<DescriptorReadAtResult> ReadAtAsync(
        FileDescriptor descriptor, long offset, Memory<byte> destination, CancellationToken cancellationToken);

    /// <summary>
    /// Creates one directory whose parent already exists, without creating ancestors.
    /// </summary>
    /// <param name="path">The preserved directory lookup and final-link policy.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <remarks>
    /// The host resolves traversal and creates the directory as one operation. Intermediate components
    /// must exist as directories; only the final named directory may be missing, even with trailing slashes.
    /// Final '.' and '..' components require existing directories. Intermediate links are followed.
    /// An existing final link to a directory returns AlreadyExistsAsDirectory when followed, otherwise Failed;
    /// trailing slashes follow that link regardless of policy. Dangling links fail without creating their targets.
    /// Recursive creation belongs to callers.
    /// Cancellation and unexpected failures propagate to the caller.
    /// </remarks>
    /// <returns>
    /// Created, AlreadyExistsAsDirectory, or Failed with an operation error for a missing or non-directory
    /// parent, an existing non-directory, or denied permissions. Only Created changes the filesystem. The outcome
    /// describes this operation; callers decide whether an existing directory is acceptable.
    /// Classify established causes through OperationError.Kind; keep uncertain provider failures Unknown.
    /// Supply diagnostic detail without command or operand prefixes; callers format the original path.
    /// Retain provider details, including whitespace, without inferring the cause from diagnostic text.
    /// </returns>
    Task<DirectoryCreationResult> CreateDirectoryAsync(FilePathLookup path, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes one empty directory without deleting descendants.
    /// </summary>
    /// <param name="path">The preserved path of the entry itself.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <remarks>
    /// Resolve intermediate links and validate traversal, permissions and emptiness within deletion,
    /// including when a directory gains entries after the caller inspects it. Reject final symbolic
    /// links even with trailing slashes; never remove their targets. Trailing slashes on directories
    /// are allowed. Reject the root and terminal '.' or '..' components. Recursion belongs to callers.
    /// Cancellation and unexpected failures propagate to the caller.
    /// </remarks>
    /// <returns>
    /// Null on success; otherwise an operation error for expected failures such as a missing path,
    /// a non-directory path, a non-empty directory, or denied permissions. Failures preserve descendants.
    /// Classify established causes through OperationError.Kind; NotFound means the requested path or
    /// an ancestor is absent, not merely that a provider lookup failed. Keep uncertain causes Unknown.
    /// Supply diagnostic detail without adding command or operand prefixes; callers format the original path.
    /// </returns>
    Task<OperationError?> DeleteDirectoryAsync(FileEntryPath path, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes one existing file or final symbolic link, including a dangling link,
    /// subject to the host's entry and parent write permissions.
    /// Missing paths and directories are rejected. Deletion does not retrieve file contents.
    /// Success leaves the path absent, without revealing an older entry beneath a staged file.
    /// </summary>
    /// <param name="path">The preserved path of the entry itself.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <remarks>
    /// Resolve intermediate links and validate traversal and permissions within deletion.
    /// Remove the final entry itself. Trailing slashes require a directory, which is rejected;
    /// they never permit deleting a link's target. Recursion and missing-path suppression belong to callers.
    /// </remarks>
    /// <returns>
    /// Null on success; otherwise the expected operation failure. Validation failures leave the tree
    /// unchanged. Cancellation and unexpected failures propagate as exceptions.
    /// Classify established causes through OperationError.Kind; NotFound means the requested path or
    /// an ancestor is absent, not merely that a provider lookup failed. Keep uncertain causes Unknown.
    /// Supply diagnostic detail without adding command or operand prefixes; callers format the original path.
    /// </returns>
    Task<OperationError?> DeleteFileAsync(FileEntryPath path, CancellationToken cancellationToken);

    /// <summary>
    /// Copies one existing file to the exact destination file path, creating it or overwriting an
    /// existing file subject to the overwrite mode and host's write permissions. The destination parent must already
    /// exist as a directory; this operation never creates directories or appends the source name.
    /// Directory sources are rejected. Replacement rejects directory destinations and copies onto the same filesystem object;
    /// RequireNewDestination reports AlreadyExists for any occupied destination without changing it.
    /// </summary>
    /// <param name="sourcePath">The preserved source traversal and final-link policy.</param>
    /// <param name="destinationPath">The preserved exact destination traversal and final-link policy.</param>
    /// <param name="mode">Check destination collisions within the mutation, not through an earlier lookup.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>
    /// Null on success; otherwise the operation error attributed to Source, Destination, or Operation.
    /// Operation covers failures involving both operands or whose operand cannot be established.
    /// Hosts do not add command or operand prefixes; callers format the original operands.
    /// Validation failures leave the destination unchanged. Cancellation and unexpected failures propagate.
    /// </returns>
    /// <remarks>
    /// Resolve both operands in traversal order before modifying the destination. NoFollow rejects
    /// a final symbolic link, including a dangling one; intermediate links and trailing slashes obey
    /// FilePathLookup semantics. Validate traversal within the copy operation, without caller prechecks.
    /// Hosts may copy content references without transferring bytes. Recursion and directory targeting
    /// belong to callers.
    /// </remarks>
    Task<FileTransferError?> CopyFileAsync(
        FilePathLookup sourcePath,
        FilePathLookup destinationPath,
        FileOverwriteMode mode,
        CancellationToken cancellationToken);

    /// <summary>Atomically renames a file, directory or symbolic link to an exact destination, preserving its identity.</summary>
    /// <remarks>Follow intermediate links; move or replace final links themselves.
    /// Resolve preserved traversal and apply overwrite policy within the operation. The destination parent
    /// must exist. Reject identical entries, root, final dot/dot-dot components, and moving a directory into
    /// its descendants (including through links). A directory can replace only an empty directory; other
    /// entries can replace only non-directories. RequireNewDestination rejects any occupied destination.
    /// Trailing slashes require directories (the destination may be created); reject final links with trailing slashes.
    /// Expected failure or reported cancellation makes no namespace change by this operation;
    /// after publication, return success. Atomicity covers host namespace operations, not backing-service durability.
    /// Existing read snapshots remain stable; source writers follow the renamed entry or subtree and overwritten
    /// destination writers cannot alter its replacement.</remarks>
    /// <returns>Null on success; otherwise a failure attributed as for CopyFileAsync, with
    /// AlreadyExists for a rejected destination collision under RequireNewDestination.</returns>
    Task<FileTransferError?> RenameEntryAsync(
        FileEntryPath sourcePath,
        FileEntryPath destinationPath,
        FileOverwriteMode mode,
        CancellationToken cancellationToken);
}
