using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

internal sealed record NamedOutput(ResolvedPath Path, string Key)
{
    // Preserve directory requirements and parent traversals in the sharing key.
    internal NamedOutput(ResolvedPath path) : this(path,
        path.Lookup.Path.EndsWith('/') || path.Lookup.Path.EndsWith("/.", StringComparison.Ordinal)
            ? path.Lookup.Path : PathResolution.GetTraversalKey(path.Lookup, path.Absolute)) { }

    internal static NamedOutput BySpelling(ResolvedPath path) => new(path, Utf8Text.Decode(path.Display));
}

/// <summary>Truncating outputs opened once per selected key in script order.</summary>
/// <remarks>Each action borrows the shared buffer until it flushes and disposes its writer.
/// Always call CloseAsync, including after a partial open. Standard streams belong to the caller.</remarks>
internal sealed class NamedOutputs(IShellHost host)
{
    private readonly Dictionary<string, (ResolvedPath Path, FileDescriptor Descriptor)> _owned = new(StringComparer.Ordinal);
    private IMemoryReservation? _reservation;
    private byte[] _buffer = [];

    internal async Task<bool> OpenAsync(IReadOnlyList<NamedOutput> outputs, string command,
        ShellDiagnosticWriter diagnostics, CancellationToken token)
    {
        if (outputs.Count == 0)
            return true;
        _reservation = host.MemoryBudget.Reserve(ShellOutputBuffer.TargetBufferSize + 192L * outputs.Count);
        _buffer = new byte[ShellOutputBuffer.TargetBufferSize];
        _owned.EnsureCapacity(outputs.Count);
        foreach (var target in outputs)
        {
            token.ThrowIfCancellationRequested();
            if (_owned.ContainsKey(target.Key))
                continue;
            var path = target.Path;
            var open = await host.OpenWritableFileAsync(path.Lookup, WritableFileOpenMode.WriteTruncate,
                FileCreationMode.OpenOrCreate, FileWriteRetention.ReleaseOnClose, token).ConfigureAwait(false);
            if (open.FileDescriptor is not { } descriptor)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError(command, path.Display, open.Error), token)
                    .ConfigureAwait(false);
                return false;
            }
            _owned.Add(target.Key, (path, descriptor));
        }
        return true;
    }

    internal ShellOutputBuffer Borrow(NamedOutput target, CancellationToken token) =>
        new(host, _owned[target.Key].Descriptor, _buffer, token);

    internal async Task<(ResolvedPath Path, DescriptorCloseResult Result)?> CloseAsync()
    {
        (ResolvedPath Path, DescriptorCloseResult Result)? failure = null;
        foreach (var (path, descriptor) in _owned.Values)
        {
            var result = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, descriptor).ConfigureAwait(false);
            if (!result.Closed)
                failure ??= (path, result);
        }
        _owned.Clear();
        _buffer = [];
        _reservation?.Dispose();
        _reservation = null;
        return failure;
    }
}
