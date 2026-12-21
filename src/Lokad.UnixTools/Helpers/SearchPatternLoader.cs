using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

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

    public SearchPatternLoader(IReadOnlyList<ReadOnlyMemory<byte>> inlinePatterns, IMemoryBudget memoryBudget)
    {
        _memoryBudget = memoryBudget;
        if (inlinePatterns.Count > MaximumCount)
            throw new LimitExceededException();
        foreach (var pattern in inlinePatterns)
        {
            if (pattern.Length > _remainingBytes)
                throw new LimitExceededException();
            _remainingBytes -= pattern.Length;
        }

        memoryBudget.Reserve((long)PatternListEntryBytes * inlinePatterns.Count);
        Patterns = new List<ReadOnlyMemory<byte>>(inlinePatterns);
    }

    /// <summary>The collected patterns, owned by this loader until handed to the matcher builder.</summary>
    public List<ReadOnlyMemory<byte>> Patterns { get; }

    /// <summary>Admits compilation and retained matchers before either search tool builds them.</summary>
    public void ReserveCompilation() => _memoryBudget.Reserve(CompilationWorkspaceBytes
        + (long)CompiledPatternOverheadBytes * Patterns.Count
        + (long)CompiledBytesPerPatternByte * (MaximumBytes - _remainingBytes));

    /// <summary>
    /// Appends patterns from an already-open descriptor, returning null on success or its read error. The caller owns
    /// the descriptor. File bytes include LF separators, matching the retained backing buffers.
    /// </summary>
    public async Task<OperationError?> ReadFileAsync(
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
        if (patternCount > MaximumCount - Patterns.Count)
            throw new LimitExceededException();

        // Admit this file's list entries and resize overlap together before adding any patterns.
        _memoryBudget.Reserve((long)PatternListEntryBytes * patternCount);
        Patterns.EnsureCapacity(Patterns.Count + patternCount);
        _remainingBytes -= builder.Length;
        var content = builder.DetachSnapshot();
        while (!content.IsEmpty)
        {
            var newline = content.Span.IndexOf((byte)'\n');
            var length = newline < 0 ? content.Length : newline + 1;
            Patterns.Add(new ByteLine(content[..length]).Content);
            content = content[length..];
        }

        return null;
    }

    internal sealed class LimitExceededException : Exception;
}
