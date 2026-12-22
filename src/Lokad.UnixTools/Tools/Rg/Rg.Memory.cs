using System;
using System.Threading;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private const string ErrorPatternLimit = "rg: patterns exceed the limit of 1MiB or 4096 patterns\n";

    /// <summary>
    /// Accounts for one search owner's buffers and records against the shared allowance.
    /// Each pending load or active file search owns a separate scope, released on completion.
    /// Streaming operations refund temporary allocations after use.
    /// This bounds rg's collections, not the process heap or regex engine allocations.
    /// </summary>
    internal sealed class SearchBudget : IDisposable
    {
        private readonly IMemoryScope _scope;
        private readonly MemoryCapacity _memory;

        public SearchBudget(IMemoryBudget budget)
        {
            _scope = budget.CreateScope();
            _memory = new MemoryCapacity(_scope, 0);
        }

        public IMemoryBudget MemoryBudget => _scope;

        private ShellOutputBuffer? _output;

        // Each search owner writes to one stdout, sequentially. Reuse its physical buffer
        // across records so formatting does not make an admission call for every match.
        public long BytesPrinted => _output?.BytesWritten ?? 0;
        public ShellOutputBuffer GetOutput(IShellHost host, FileDescriptor descriptor, CancellationToken cancellationToken) =>
            _output ??= new ShellOutputBuffer(host, descriptor, cancellationToken);

        public void Release(long bytes) => _memory.Resize(_memory.Bytes - bytes);

        public void Charge(long bytes)
        {
            _memory.Grow(bytes);
        }

        // Allow for list growth (including old arrays during resize), match indices, the output
        // selection mask, and retained read buffers/newline copies. Check before adding a record.
        public void AddLine(int length) => Charge(GetLineMemoryBytes(1, length));

        public static long GetLineMemoryBytes(int capacity, long contentLength)
        {
            const int LineOverheadBytes = 96;
            const int ContentCopies = 2;
            return (long)LineOverheadBytes * capacity + ContentCopies * contentLength;
        }

        public void Dispose() { _output?.Dispose(); _memory.Dispose(); _scope.Dispose(); }

        public SearchBudget CreateFileBudget() => new(_scope);

        public TemporaryAllocation BeginTemporaryAllocation() => new(this);

        /// <summary>Restores the allowance when a streaming operation releases its buffers.</summary>
        public readonly struct TemporaryAllocation(SearchBudget budget) : IDisposable
        {
            private readonly long _bytes = budget._memory.Bytes;

            public void Dispose() => budget._memory.Resize(_bytes);
        }
    }

    private sealed class SearchLimitException(string message) : Exception(message);
}
