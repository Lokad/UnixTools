using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>File command resources shared by all cycles and input files of one invocation.</summary>
internal sealed partial class SedFiles(IShellHost host, SedInvocation invocation, ShellDiagnosticWriter diagnostics)
{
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
        return await _outputs.OpenAsync(outputs, "sed", diagnostics, token).ConfigureAwait(false);
    }

    internal async Task<bool> WriteAsync(NamedOutput target, ReadOnlyMemory<byte> content, bool terminated,
        CancellationToken token)
    {
        using var writer = _outputs.Borrow(target, token);
        if (_unterminated.Remove(target.Key))
            await writer.WriteAsync(_separator).ConfigureAwait(false);
        await writer.WriteAsync(content).ConfigureAwait(false);
        if (terminated)
            await writer.WriteAsync(_separator).ConfigureAwait(false);
        else
            _unterminated.Add(target.Key);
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
