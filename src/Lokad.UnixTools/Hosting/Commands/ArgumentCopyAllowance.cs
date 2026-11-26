using System;

namespace Lokad.UnixTools.Hosting.Commands;

/// <summary>
/// Spends prepaid argument copies once, then charges the shared allocation budget.
/// Name aliases share this state; child commands have their own credit and failure latch.
/// </summary>
public class ArgumentCopyAllowance(CommandAllocationBudget allocationBudget, long reservedCharacters)
{
    private long _reservedCharacters = reservedCharacters;

    public CommandAllocationBudget AllocationBudget { get; } = allocationBudget;
    public bool LimitExceeded { get; private set; }

    public bool TryCharge(long characters)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(characters);
        if (LimitExceeded)
            return false;
        if (TryChargeCore(characters))
            return true;
        LimitExceeded = true;
        return false;
    }

    /// <summary>Charges preflighted argument copies. Interpreter adapters can share an existing allowance.</summary>
    protected virtual bool TryChargeCore(long characters)
    {
        var prepaid = Math.Min(characters, _reservedCharacters);
        if (!AllocationBudget.Values.TryCharge(0, characters - prepaid))
            return false;
        _reservedCharacters -= prepaid;
        return true;
    }
}
