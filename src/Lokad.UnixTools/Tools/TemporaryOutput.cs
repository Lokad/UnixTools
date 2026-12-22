using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tools;

/// <summary>Exclusively claims a sibling for a later rename. The caller owns a
/// successful descriptor and must remove the sibling if publication fails.</summary>
internal readonly record struct TemporaryOutput(ShellPath Path, FileOpenResult Opened)
{
    internal static async Task<TemporaryOutput> CreateAsync(IShellHost host, ShellPath target,
        string suffix, CancellationToken token)
    {
        if (target.Parent is { } parent)
        {
            var name = target.FileName + suffix;
            for (var index = 0; index < 32; index++)
            {
                token.ThrowIfCancellationRequested();
                if (parent.TryChild(index == 0 ? name : $"{name}.{index}") is not { } path)
                    break;
                var opened = await host.OpenWritableFileAsync(new FilePathLookup(path, FileLinkFollowing.NoFollow),
                    WritableFileOpenMode.WriteTruncate, FileCreationMode.CreateNew, FileWriteRetention.ReleaseOnClose,
                    token).ConfigureAwait(false);
                if (opened.Error is not { Kind: OperationErrorKind.AlreadyExists })
                    return new TemporaryOutput(path, opened);
            }
        }
        return new TemporaryOutput(target, FileOpenResult.Failed(new OperationError("Cannot create temporary output\n")));
    }
}
