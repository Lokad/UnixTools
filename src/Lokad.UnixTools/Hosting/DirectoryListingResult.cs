using System;
using System.Collections.Generic;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Hosting;

/// <summary>A complete listing, a known subset with a diagnostic, or a failure without a listing.</summary>
/// <remarks>Only a complete listing proves that unlisted names are absent. The default result
/// is a complete empty listing. Hosts retain immutable entries and aligned metadata.</remarks>
public readonly struct DirectoryListingResult
{
    private readonly IReadOnlyList<DirectoryEntry>? _entries;
    private readonly IReadOnlyList<FileMetadata?>? _metadata;

    private DirectoryListingResult(
        IReadOnlyList<DirectoryEntry>? entries, IReadOnlyList<FileMetadata?>? metadata, OperationError? error)
    {
        if (metadata != null && metadata.Count != entries?.Count)
            throw new ArgumentException("Metadata must contain one slot per entry.", nameof(metadata));
        _entries = entries;
        _metadata = metadata;
        Error = error;
    }

    /// <summary>True when all children are known, including an established empty directory.</summary>
    public bool IsComplete => Error is null;

    /// <summary>True if the host supplied a complete or partial listing, possibly with zero known entries.</summary>
    public bool HasListing => IsComplete || _entries is not null;

    /// <summary>Why enumeration failed or is incomplete. Null exactly when the listing is complete.</summary>
    public OperationError? Error { get; }

    /// <summary>The known children, which may be a subset when Error is present.</summary>
    /// <exception cref="InvalidOperationException">HasListing is false.</exception>
    public IReadOnlyList<DirectoryEntry> Entries => HasListing
        ? _entries ?? Array.Empty<DirectoryEntry>()
        : throw new InvalidOperationException("A failed directory listing has no entries.");

    /// <summary>
    /// Optional metadata in entry order, with one slot per entry; a null slot means unavailable metadata.
    /// Null means no metadata was supplied. Metadata describes the entry itself, without following child links.
    /// </summary>
    /// <exception cref="InvalidOperationException">HasListing is false.</exception>
    public IReadOnlyList<FileMetadata?>? Metadata => HasListing
        ? _metadata : throw new InvalidOperationException("A failed directory listing has no metadata.");

    /// <summary>Retains a completed listing without metadata; entries must not be mutated after publication.</summary>
    public static DirectoryListingResult Success(IReadOnlyList<DirectoryEntry> entries) =>
        new(entries ?? throw new ArgumentNullException(nameof(entries)), null, null);

    /// <summary>Retains entries and equally sized metadata in the same order; neither collection may be mutated.</summary>
    public static DirectoryListingResult Success(IReadOnlyList<DirectoryEntry> entries, IReadOnlyList<FileMetadata?> metadata) =>
        new(entries ?? throw new ArgumentNullException(nameof(entries)),
            metadata ?? throw new ArgumentNullException(nameof(metadata)), null);

    /// <summary>Retains the known children and the reason additional names may be missing.</summary>
    public static DirectoryListingResult Incomplete(IReadOnlyList<DirectoryEntry> entries, OperationError error) =>
        new(entries ?? throw new ArgumentNullException(nameof(entries)), null, error);

    /// <summary>Retains a known subset and one metadata slot per known child, in the same order.</summary>
    public static DirectoryListingResult Incomplete(
        IReadOnlyList<DirectoryEntry> entries, IReadOnlyList<FileMetadata?> metadata, OperationError error) =>
        new(entries ?? throw new ArgumentNullException(nameof(entries)),
            metadata ?? throw new ArgumentNullException(nameof(metadata)), error);

    /// <summary>Reports an expected failure without publishing partial entries.</summary>
    public static DirectoryListingResult Failure(OperationError error) => new(null, null, error);
}
