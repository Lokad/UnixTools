using System;
using System.Threading;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Provides atomic close ownership and closed-state validation for physical descriptors.
/// </summary>
internal struct FileDescriptorState
{
    private const int Open = 0;
    private const int Closing = 1;
    private const int ClosedSuccessfully = 2;
    private const int CloseFailed = 3;

    private int _state;

    /// <summary>Gets whether close ownership has been claimed.</summary>
    public bool IsClosed => Volatile.Read(ref _state) != Open;

    /// <summary>Closes a descriptor and records whether its synchronous cleanup succeeded.</summary>
    public bool Close(CancellationToken cancellationToken, Action cleanup)
    {
        if (!TryBeginClose(cancellationToken))
            return false;

        try
        {
            cleanup();
            CompleteClose();
            return true;
        }
        catch
        {
            FailClose();
            throw;
        }
    }

    /// <summary>Claims the one terminal close attempt after observing cancellation.</summary>
    public bool TryBeginClose(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Interlocked.CompareExchange(ref _state, Closing, Open) == Open;
    }

    /// <summary>Records successful completion of the claimed close.</summary>
    public void CompleteClose() =>
        Volatile.Write(ref _state, ClosedSuccessfully);

    /// <summary>Records that cleanup failed after close ownership was claimed.</summary>
    public void FailClose() =>
        Volatile.Write(ref _state, CloseFailed);

    /// <summary>Requires a close operation to have completed successfully.</summary>
    public void RequireClosedSuccessfully(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _state) != ClosedSuccessfully)
        {
            throw new InvalidOperationException(
                "Descriptor must close successfully before retrieving final content.");
        }
    }
}
