namespace Lokad.UnixTools.Tools;

/// <summary>Shared parsing allowances for all -e and -f sources in one sed invocation.</summary>
internal sealed class SedScriptBudget
{
    internal const int MaximumScriptBytes = 4 * 1024 * 1024;
    internal const int MaximumNodes = 65536;

    private int _remainingNodes = MaximumNodes;
    internal int RemainingScriptBytes { get; private set; } = MaximumScriptBytes;

    internal bool TryReserveScript(int bytes)
    {
        if (bytes > RemainingScriptBytes) return false;
        RemainingScriptBytes -= bytes;
        return true;
    }

    /// <summary>
    /// Reserve before constructing a syntax node. Each node produces at most one command
    /// and selector state. Group guards avoid copying enclosing selectors into leaves.
    /// These limits cover parser storage, not allocations inside the regex engine.
    /// </summary>
    internal bool TryReserveNode()
    {
        if (_remainingNodes == 0) return false;
        _remainingNodes--;
        return true;
    }
}
