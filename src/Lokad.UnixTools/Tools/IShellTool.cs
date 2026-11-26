using System.Threading;
using System.Threading.Tasks;

namespace Lokad.UnixTools.Tools;

/// <summary>
///     Interface implemented by filesystem-agnostic tools invoked by
///     the shell. Lokad.UnixTools comes with a few ready-to-use tools, and more can
///     be implemented.
/// </summary>
public interface IShellTool
{
    /// <summary>
    ///     Execute the tool, using the provided host for any operations concerning file
    ///     access or filesystem access.
    /// </summary>
    Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken);
}
