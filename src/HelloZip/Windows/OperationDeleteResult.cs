using HelloZip.Services;

namespace HelloZip.Windows;

/// <summary>Outcome of one delete/recycle attempt triggered from the completion dialog (R2-03).</summary>
public readonly record struct OperationDeleteResult(bool Succeeded, int DeletedCount, int RemainingCount)
{
    /// <summary>
    /// Projects a <see cref="SourceDeletionResult"/>: items that are already missing are neither
    /// deleted nor remaining, so only failures still have to be retried.
    /// </summary>
    public static OperationDeleteResult FromDeletion(SourceDeletionResult result)
        => result.Succeeded
            ? new OperationDeleteResult(true, result.DeletedCount, 0)
            : new OperationDeleteResult(false, result.DeletedCount, result.FailedCount);
}

/// <summary>
/// Tracks what remains of the completion dialog's delete action across retries. WPF-free so the
/// "any deletion refreshes the list" and "confirm with the current remaining count" rules can be
/// unit-tested (R2-03).
/// </summary>
public sealed class OperationDeleteState
{
    public OperationDeleteState(int itemCount) => RemainingCount = Math.Max(0, itemCount);

    /// <summary>Items still expected on disk before the next attempt.</summary>
    public int RemainingCount { get; private set; }

    /// <summary>True when any attempt deleted or recycled at least one item, even if others failed.</summary>
    public bool DeletedAny { get; private set; }

    /// <summary>True when the latest attempt removed every remaining item.</summary>
    public bool Completed { get; private set; }

    public void Record(OperationDeleteResult outcome)
    {
        if (outcome.DeletedCount > 0)
            DeletedAny = true;
        if (outcome.Succeeded)
        {
            Completed = true;
            RemainingCount = 0;
        }
        else
        {
            RemainingCount = Math.Max(0, outcome.RemainingCount);
        }
    }
}
