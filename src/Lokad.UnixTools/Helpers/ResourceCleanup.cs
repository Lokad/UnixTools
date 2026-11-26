using System;
using System.Threading.Tasks;

namespace Lokad.UnixTools.Helpers;

/// <summary>Releases a resource without replacing an earlier operation failure.</summary>
internal static class ResourceCleanup
{
    public static void Dispose(IDisposable resource, bool operationFailed)
    {
        try
        {
            resource.Dispose();
        }
        catch when (operationFailed)
        {
            // The caller retains the operation's failure or exception.
        }
    }

    public static async ValueTask DisposeAsync(IAsyncDisposable resource, bool operationFailed)
    {
        try
        {
            await resource.DisposeAsync().ConfigureAwait(false);
        }
        catch when (operationFailed)
        {
            // The caller retains the operation's failure or exception.
        }
    }
}
