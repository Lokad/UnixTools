using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>A pattern source positioned between inline arguments, before splitting their contents.</summary>
internal readonly record struct SearchPatternFile(ResolvedPath Path, int PrecedingInlineCount);

/// <summary>Loads LF-separated patterns and admits compilation under the search owner's memory scope.</summary>
internal sealed class SearchPatternLoader
{
    // Bound compiler work separately from admission of the retained storage below.
    public const int MaximumBytes = 1024 * 1024;
    public const int MaximumCount = 4096;
    private const int ReadBufferSize = 4096;
    private const int PatternListEntryBytes = 64;
    private const int CompilationWorkspaceBytes = 1024;
    private const int CompiledPatternOverheadBytes = 1024;
    // Covers decoded/combined patterns, trie nodes, edges, transition maps, compiler
    // workspace and overlapping collection growth. Keep this estimate until search ends.
    // Providers can reserve additional match buffers through the borrowed budget.
    private const int CompiledBytesPerPatternByte = 128;

    private readonly IMemoryBudget _memoryBudget;
    private byte[]? _buffer;
    private int _remainingBytes = MaximumBytes;

    private int _remainingCount = MaximumCount;
    private readonly List<ReadOnlyMemory<byte>> _patterns = [];

    public SearchPatternLoader(IMemoryBudget memoryBudget) => _memoryBudget = memoryBudget;

    /// <summary>Reserves every inline pattern before opening files and preserves source order for the matcher.</summary>
    public async Task<(ResolvedPath Path, OperationError Error)?> LoadAsync(
        IShellHost host, FileDescriptor standardInput, IReadOnlyList<ReadOnlyMemory<byte>> inlinePatterns,
        IReadOnlyList<SearchPatternFile> files, bool splitInline, CancellationToken cancellationToken)
    {
        foreach (var pattern in inlinePatterns)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _remainingBytes -= pattern.Length;
            _remainingCount -= splitInline ? 1 + pattern.Span.Count((byte)'\n') : 1;
            if (_remainingBytes < 0 || _remainingCount < 0)
                throw new LimitExceededException();
        }
        var inlineCount = MaximumCount - _remainingCount;
        _memoryBudget.Reserve((long)PatternListEntryBytes * inlineCount);
        _patterns.EnsureCapacity(inlineCount);
        var inlineIndex = 0;
        foreach (var file in files)
        {
            AppendInline(file.PrecedingInlineCount);
            var path = file.Path;
            if (path.Display.Span.SequenceEqual("-"u8))
            {
                if (await ReadFileAsync(host, standardInput, cancellationToken).ConfigureAwait(false) is { } failure)
                    return (path, failure);
                continue;
            }

            var opened = await host.OpenFileAsync(path.Lookup, cancellationToken).ConfigureAwait(false);
            if (await LoadOwnedAsync(host, opened, cancellationToken).ConfigureAwait(false) is { } error)
                return (path, error);
        }
        AppendInline(inlinePatterns.Count);
        return null;

        void AppendInline(int end)
        {
            while (inlineIndex < end)
            {
                var pattern = inlinePatterns[inlineIndex++];
                if (splitInline)
                {
                    // GNU grep appends a separator after each argument, even after a trailing LF.
                    int separator;
                    while ((separator = pattern.Span.IndexOf((byte)'\n')) >= 0)
                    {
                        _patterns.Add(pattern[..separator]);
                        pattern = pattern[(separator + 1)..];
                    }
                }
                _patterns.Add(pattern);
            }
        }
    }

    /// <summary>Reads an opened pattern file and closes its owned descriptor on every exit.</summary>
    internal async Task<OperationError?> LoadOwnedAsync(
        IShellHost host, FileOpenResult opened, CancellationToken cancellationToken)
    {
        if (opened.FileDescriptor is not { } descriptor)
            return opened.Error ?? new OperationError("Cannot open file\n");

        var loaded = false;
        OperationError? closeError;
        try
        {
            if (await ReadFileAsync(host, descriptor, cancellationToken).ConfigureAwait(false) is { } error)
                return error;
            loaded = true;
        }
        finally
        {
            closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: !loaded).ConfigureAwait(false);
        }
        return closeError;
    }

    /// <summary>Admits compilation and hands the ordered list to the matcher for in-place deduplication.</summary>
    public List<ReadOnlyMemory<byte>> ReserveCompilation()
    {
        _memoryBudget.Reserve(CompilationWorkspaceBytes
            + (long)CompiledPatternOverheadBytes * _patterns.Count
            + (long)CompiledBytesPerPatternByte * (MaximumBytes - _remainingBytes));
        return _patterns;
    }

    /// <summary>
    /// Appends patterns from an already-open descriptor, returning null on success or its read error. The caller owns
    /// the descriptor. File bytes include LF separators, matching the retained backing buffers.
    /// </summary>
    private async Task<OperationError?> ReadFileAsync(
        IShellHost host,
        FileDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        _buffer ??= ScopedMemory.Allocate(ReadBufferSize, _memoryBudget);
        using var builder = new BoundedByteMemoryBuilder(0, _remainingBytes, _memoryBudget);
        while (true)
        {
            var result = await host.ReadBytesAsync(descriptor, _buffer, cancellationToken).ConfigureAwait(false);
            if (result.IsError)
                return result.Error;
            if (!builder.TryAppend(_buffer.AsSpan(0, result.BytesRead)))
                throw new LimitExceededException();
            if (result.ReachedEoF)
                break;
        }

        var bytes = builder.ToMemory();
        var patternCount = bytes.Span.Count((byte)'\n');
        if (!bytes.IsEmpty && bytes.Span[^1] != (byte)'\n')
            patternCount++;
        if (patternCount > _remainingCount)
            throw new LimitExceededException();

        // Admit this file's list entries and resize overlap together before adding any patterns.
        _memoryBudget.Reserve((long)PatternListEntryBytes * patternCount);
        _remainingCount -= patternCount;
        _patterns.EnsureCapacity(MaximumCount - _remainingCount);
        _remainingBytes -= builder.Length;
        var content = builder.DetachSnapshot();
        while (!content.IsEmpty)
        {
            var newline = content.Span.IndexOf((byte)'\n');
            var length = newline < 0 ? content.Length : newline + 1;
            _patterns.Add(new ByteLine(content[..length]).Content);
            content = content[length..];
        }

        return null;
    }

    internal sealed class LimitExceededException : Exception;
}
