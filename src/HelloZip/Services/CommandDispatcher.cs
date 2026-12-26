namespace HelloZip.Services;

/// <summary>
/// Runs main-window commands through one operation gate and one error boundary.
/// Extracted from MainWindow so busy/lease semantics live in one testable place while the
/// window keeps its existing entry-point methods unchanged.
/// </summary>
internal sealed class CommandDispatcher
{
    private readonly OperationGate _gate;
    private readonly Action _cancelPendingViewRequests;
    private readonly Action<bool> _setBusy;
    private readonly Action<Exception, string> _reportError;
    private readonly Action _showBusy;

    public CommandDispatcher(
        OperationGate gate,
        Action cancelPendingViewRequests,
        Action<bool> setBusy,
        Action<Exception, string> reportError,
        Action showBusy)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _cancelPendingViewRequests = cancelPendingViewRequests ?? throw new ArgumentNullException(nameof(cancelPendingViewRequests));
        _setBusy = setBusy ?? throw new ArgumentNullException(nameof(setBusy));
        _reportError = reportError ?? throw new ArgumentNullException(nameof(reportError));
        _showBusy = showBusy ?? throw new ArgumentNullException(nameof(showBusy));
    }

    /// <summary>Runs one interactive operation exclusively; rejects when another command is busy.</summary>
    public async Task ExecuteSafeAsync(Func<Task> action, string errorTitle = "HelloZip")
    {
#pragma warning disable CA2000 // Ownership of the lease is transferred to RunWithLeaseAsync, which disposes it.
        if (_gate.TryEnter() is not { } lease)
#pragma warning restore CA2000
        {
            _showBusy();
            return;
        }
        await RunWithLeaseAsync(lease, action, errorTitle).ConfigureAwait(true);
    }

    /// <summary>Queues behind the current operation instead of rejecting (forwarded one-shot commands).</summary>
    public async Task ExecuteWhenIdleAsync(Func<Task> action, string errorTitle = "HelloZip")
    {
        IDisposable lease;
        try
        {
            lease = await _gate.EnterAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await RunWithLeaseAsync(lease, action, errorTitle).ConfigureAwait(true);
    }

    /// <summary>Synchronous twin of <see cref="ExecuteSafeAsync"/> for handlers that block in ShowDialog.</summary>
    public void ExecuteExclusive(Action action, string errorTitle = "HelloZip")
    {
#pragma warning disable CA2000 // The lease is consumed by the using block below.
        using var lease = _gate.TryEnter();
#pragma warning restore CA2000
        if (lease is null)
        {
            _showBusy();
            return;
        }
        _cancelPendingViewRequests();
        RunGuarded(action, errorTitle);
    }

    /// <summary>View/navigation entry guard: silently ignored while an operation is underway.</summary>
    public void ExecuteNavigation(Action action)
    {
#pragma warning disable CA2000 // The lease is consumed by the using block below.
        using var lease = _gate.TryEnter();
#pragma warning restore CA2000
        if (lease is null)
            return;
        RunGuarded(action, "HelloZip");
    }

    private async Task RunWithLeaseAsync(IDisposable lease, Func<Task> action, string errorTitle)
    {
        using (lease)
        {
            // A command must not race a background directory/archive load that would change the
            // view underneath it; the pending load is discarded and the current view is kept.
            _cancelPendingViewRequests();
            await RunGuardedAsync(action, errorTitle).ConfigureAwait(true);
        }
    }

    private async Task RunGuardedAsync(Func<Task> action, string errorTitle)
    {
        _setBusy(true);
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            _reportError(exception, errorTitle);
        }
        finally
        {
            _setBusy(false);
        }
    }

    private void RunGuarded(Action action, string errorTitle)
    {
        _setBusy(true);
        try
        {
            action();
        }
        catch (Exception exception)
        {
            _reportError(exception, errorTitle);
        }
        finally
        {
            _setBusy(false);
        }
    }
}
