using Lokad.UnixTools.Hosting;
namespace Lokad.UnixTools.Tree;

public sealed partial class FileTree
{
    /// <summary>Keeps shared entry validation independent of the caller's diagnostic context.</summary>
    private readonly record struct EntryValidationError(string Path, OperationError Error)
    {
        // Direct tree mutations may include path context in exceptions.
        // Host results use Error and let callers describe the operand.
        public OperationError WithPath() => new(Error.Kind == OperationErrorKind.PermissionDenied
            ? $"You do not have write permissions on {Path}\n"
            : $"{Path}: {Error.Message}") { Kind = Error.Kind };
    }
}
