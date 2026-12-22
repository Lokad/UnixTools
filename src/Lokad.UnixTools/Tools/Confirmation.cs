using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>One explicit interactive session. Never read past a single LF or
/// authorize a mutation after a prompt or input failure.</summary>
internal sealed class Confirmation(IShellHost host, FileDescriptor input, ShellDiagnosticWriter diagnostics, string command)
{
    internal bool Failed { get; private set; }

    internal async ValueTask<bool> AskAsync(string question, CancellationToken token)
    {
        if (Failed || !(await diagnostics.WriteAsync($"{command}: {question}? ", token).ConfigureAwait(false)).CanAcceptMore)
        {
            Failed = true;
            return false;
        }

        bool? yes = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            ByteReadResult result;
            int newline;
            using (var read = await host.ReadAsync(input, DescriptorReadRequest.UpTo(4096), token).ConfigureAwait(false))
            {
                result = read.Result;
                if (!read.Content.IsEmpty)
                    yes ??= read.Content.Span[0] is (byte)'y' or (byte)'Y';
                newline = read.Content.Span.IndexOf((byte)'\n');
                read.Consume(newline < 0 ? read.Content.Length : newline + 1);
            }
            token.ThrowIfCancellationRequested();
            if (result.Error is { } error)
            {
                Failed = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatReadError(command, ReadOnlyMemory<byte>.Empty, error),
                    token).ConfigureAwait(false);
                return false;
            }
            if (newline >= 0 || result.ReachedEoF)
                return yes == true;
        }
    }

    // The prompt may block for an arbitrary time. Refuse a changed target.
    internal async ValueTask<bool> StillCurrentAsync(ResolvedPath path, FilePathInfo expected, CancellationToken token)
    {
        var current = (await host.ResolvePathsAsync([path.Lookup], FilePathInfoRequest.Metadata,
            FileSnapshotRequest.None, token).ConfigureAwait(false))[0];
        if (current.Error == null && current.Info.Kind == expected.Kind && current.Info.HasMetadata && expected.HasMetadata)
        {
            var before = expected.Metadata;
            var after = current.Info.Metadata;
            if (before.Identity == after.Identity && before.ModifiedAt == after.ModifiedAt &&
                before.StatusChangedAt == after.StatusChangedAt && before.Size == after.Size)
                return true;
        }
        Failed = true;
        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError(command, path.Display,
            current.Error ?? new OperationError("File changed during confirmation\n")), token).ConfigureAwait(false);
        return false;
    }
}
