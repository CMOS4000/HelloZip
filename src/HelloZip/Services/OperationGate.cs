namespace HelloZip.Services;

/// <summary>
/// Owns the "one interactive operation at a time" rule for <see cref="MainWindow"/>.
/// Acquisition never blocks: a second entry gets null and the caller decides how to tell the
/// user. The lease carries a unique token, so disposing a stale lease can never release an
/// operation that started later. Safe to call from any thread; MainWindow uses it on the UI thread.
/// </summary>
internal sealed class OperationGate
{
    private long _activeToken;
    private long _nextToken;
    private bool _closed;
    private readonly Queue<TaskCompletionSource<IDisposable>> _waiters = new();

    public bool IsBusy
    {
        get
        {
            lock (_waiters)
                return _activeToken != 0;
        }
    }

    public IDisposable? TryEnter()
    {
        lock (_waiters)
            return !_closed && _activeToken == 0 ? new Lease(this, _activeToken = ++_nextToken) : null;
    }

    /// <summary>
    /// Acquires the gate, waiting in FIFO order if it is currently held. Used only by requests
    /// that must not be dropped (a headless command forwarded from a second launch) and can
    /// therefore not answer a "busy" notice.
    /// </summary>
    public Task<IDisposable> EnterAsync()
    {
        lock (_waiters)
        {
            if (_closed)
                return Task.FromCanceled<IDisposable>(new CancellationToken(canceled: true));
            if (_activeToken == 0)
                return Task.FromResult<IDisposable>(new Lease(this, _activeToken = ++_nextToken));
            var waiter = new TaskCompletionSource<IDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Enqueue(waiter);
            return waiter.Task;
        }
    }

    /// <summary>
    /// Marks the owning window as gone: queued waiters are cancelled (so a headless process can
    /// leave its Shutdown path instead of waiting forever) and later acquisitions are refused.
    /// An active lease is left alone; its Dispose still releases the token normally.
    /// </summary>
    public void Close()
    {
        lock (_waiters)
        {
            _closed = true;
            while (_waiters.Count > 0)
                _waiters.Dequeue().TrySetCanceled();
        }
    }

    private void Release(long token)
    {
        lock (_waiters)
        {
            if (_activeToken != token)
                return;
            // Hand the gate directly to the first waiter that is still alive so a TryEnter in
            // between cannot steal it. A waiter cancelled by Close() is skipped: TrySetResult
            // returns false and its lease is never handed out (no token leak).
            while (_waiters.Count > 0)
            {
                var nextToken = _nextToken + 1;
                // CA2000: ownership of the new Lease is transferred to the awaiting caller.
#pragma warning disable CA2000
                if (_waiters.Dequeue().TrySetResult(new Lease(this, nextToken)))
#pragma warning restore CA2000
                {
                    _nextToken = nextToken;
                    _activeToken = nextToken;
                    return;
                }
            }
            _activeToken = 0;
        }
    }

    private sealed class Lease : IDisposable
    {
        private OperationGate? _owner;
        private readonly long _token;

        public Lease(OperationGate owner, long token)
        {
            _owner = owner;
            _token = token;
        }

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release(_token);
    }
}
