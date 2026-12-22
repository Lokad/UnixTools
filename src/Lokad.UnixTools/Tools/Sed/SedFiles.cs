using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>File command resources shared by all cycles and input files of one invocation.</summary>
internal sealed partial class SedFiles(IShellHost host, SedInvocation invocation, ShellDiagnosticWriter diagnostics)
{
    // GNU sed has one stdio stream per spelling. Only lexical aliases need
    // independent pending blocks for the reverse flush order to be observable.
    private const int BlockSize = 4096;
    private sealed class PendingOutput(NamedOutput target)
    {
        internal NamedOutput Target { get; } = target;
        internal byte[] Buffer { get; } = new byte[BlockSize];
        internal int Used;
    }
    private readonly Dictionary<string, PendingOutput> _aliases = new(StringComparer.Ordinal);
    private PendingOutput[] _flushOrder = [];
    private IMemoryReservation? _aliasMemory;
    private readonly NamedOutputs _outputs = new(host);
    private readonly HashSet<string> _unterminated = new(StringComparer.Ordinal);
    private readonly ReadOnlyMemory<byte> _separator = new byte[] { invocation.Terminator };
    internal bool Failed { get; private set; }

    internal async Task<bool> OpenAsync(IReadOnlyList<SedCommand> commands, CancellationToken token)
    {
        var outputs = commands.Select(command => command switch
        {
            SedCommand.Write write => write.Target,
            SedCommand.Substitute substitution => substitution.Target,
            _ => null
        }).OfType<NamedOutput>().ToArray();
        if (outputs.Length == 0)
            return true;

        // A truncating writer must never erase a named input before it is read.
        var protectedPaths = new HashSet<ShellPath>();
        foreach (var operand in invocation.Paths)
        {
            if (operand is not { } input || !invocation.InPlace && input.Display.Span.SequenceEqual("-"u8))
                continue;
            protectedPaths.Add(input.Absolute);
            if (invocation.Edit is not { } edit)
                continue;
            using var memory = host.MemoryBudget.CreateScope();
            if (edit.ResolveBackup(input, memory, out var backup) is { } failure)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("sed", input.Display, failure), token)
                    .ConfigureAwait(false);
                return false;
            }
            if (backup is { } path)
                protectedPaths.Add(path.Absolute);
        }
        foreach (var target in outputs)
        {
            if (protectedPaths.Contains(target.Path.Absolute))
            {
                await diagnostics.WriteAsync("sed: write command would overwrite an input or its backup\n"u8.ToArray(), token)
                    .ConfigureAwait(false);
                return false;
            }
        }
        if (outputs.Length > 1)
        {
            var aliases = outputs.DistinctBy(output => output.Key).GroupBy(output => output.Path.Absolute)
                .Where(group => group.Count() > 1).SelectMany(group => group).ToArray();
            if (aliases.Length > 0)
            {
                _aliasMemory = host.MemoryBudget.Reserve((BlockSize + 192L) * aliases.Length);
                _flushOrder = new PendingOutput[aliases.Length];
                for (var i = 0; i < aliases.Length; i++)
                {
                    var pending = new PendingOutput(aliases[i]);
                    _aliases.Add(aliases[i].Key, pending);
                    _flushOrder[aliases.Length - i - 1] = pending;
                }
            }
        }
        return await _outputs.OpenAsync(outputs, "sed", diagnostics, token).ConfigureAwait(false);
    }

    internal async Task<bool> WriteAsync(NamedOutput target, ReadOnlyMemory<byte> content, bool terminated,
        CancellationToken token)
    {
        using var writer = _outputs.Borrow(target, token);
        _aliases.TryGetValue(target.Key, out var pending);
        if (_unterminated.Remove(target.Key))
            await AppendAsync(_separator).ConfigureAwait(false);
        await AppendAsync(content).ConfigureAwait(false);
        if (terminated)
            await AppendAsync(_separator).ConfigureAwait(false);
        else
            _unterminated.Add(target.Key);
        return await PublishAsync(target, writer, token).ConfigureAwait(false);

        async ValueTask AppendAsync(ReadOnlyMemory<byte> bytes)
        {
            if (pending == null)
            {
                await writer.WriteAsync(bytes).ConfigureAwait(false);
                return;
            }
            while (!bytes.IsEmpty && writer.IsOpen)
            {
                if (pending.Used == BlockSize)
                {
                    await writer.WriteAsync(pending.Buffer).ConfigureAwait(false);
                    pending.Used = 0;
                }
                var count = Math.Min(bytes.Length, BlockSize - pending.Used);
                bytes.Span[..count].CopyTo(pending.Buffer.AsSpan(pending.Used));
                pending.Used += count;
                bytes = bytes[count..];
            }
        }
    }

    internal async Task<bool> FlushAliasesAsync(CancellationToken token)
    {
        if (_aliases.Count == 0 || Failed)
            return !Failed;
        foreach (var pending in _flushOrder)
        {
            if (pending.Used == 0)
                continue;
            using var writer = _outputs.Borrow(pending.Target, token);
            await writer.WriteAsync(pending.Buffer.AsMemory(0, pending.Used)).ConfigureAwait(false);
            pending.Used = 0;
            if (!await PublishAsync(pending.Target, writer, token).ConfigureAwait(false))
                return false;
        }
        return true;
    }

    private async Task<bool> PublishAsync(NamedOutput target, ShellOutputBuffer writer, CancellationToken token)
    {
        await writer.FlushAsync().ConfigureAwait(false);
        if (writer.IsOpen)
            return true;
        Failed = true;
        var error = writer.Result.Error ?? new OperationError("Output closed before write completed\n");
        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("sed", target.Path.Display, error), token)
            .ConfigureAwait(false);
        return false;
    }

    internal async Task<bool> CloseAsync(bool failed, CancellationToken token)
    {
        _flushOrder = [];
        _aliases.Clear();
        _aliasMemory?.Dispose();
        _queueMemory.Dispose();
        var inputFailure = await CloseReadersAsync().ConfigureAwait(false);
        var outputFailure = await _outputs.CloseAsync().ConfigureAwait(false);
        var failure = inputFailure ?? outputFailure;
        if (failed || failure is not { } close)
            return true;
        close.Result.Exception?.Throw();
        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("sed", close.Path.Display, close.Result.Error), token)
            .ConfigureAwait(false);
        return false;
    }
}
