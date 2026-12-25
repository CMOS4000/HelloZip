using System.Runtime.InteropServices;
using HelloZip.Core.Interop;

namespace HelloZip.Core;

/// <summary>
/// Thread-safe cancellation/pause flags shared with a running native operation.
/// Callers must not dispose the control (or let it be finalized) while a native operation that
/// received the pointer is still running; dispose it only after that operation has returned.
/// </summary>
public sealed class ArchiveControl : IDisposable
{
    private IntPtr _memory;
    private int _disposed;

    public ArchiveControl()
    {
        _memory = Marshal.AllocHGlobal(8);
        Marshal.WriteInt32(_memory, 0, 0);
        Marshal.WriteInt32(_memory, 4, 0);
    }

    public bool IsCancellationRequested
    {
        get => Volatile.Read(ref GetSlot(0)) != 0;
        set
        {
            var next = value ? 1 : 0;
            if (Interlocked.Exchange(ref GetSlot(0), next) != next)
                NotifyStateChanged();
        }
    }

    public bool IsPaused
    {
        get => Volatile.Read(ref GetSlot(4)) != 0;
        set
        {
            var next = value ? 1 : 0;
            if (Interlocked.Exchange(ref GetSlot(4), next) != next)
                NotifyStateChanged();
        }
    }

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    public void Cancel() => IsCancellationRequested = true;
    public void Pause() => IsPaused = true;
    public void Resume() => IsPaused = false;

    internal NativeControl ToNative()
    {
        var memory = _memory;
        if (Volatile.Read(ref _disposed) != 0 || memory == IntPtr.Zero)
            throw new ObjectDisposedException(nameof(ArchiveControl));
        return new NativeControl
        {
            CancelFlag = memory,
            PauseFlag = IntPtr.Add(memory, 4),
        };
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
        var memory = Interlocked.Exchange(ref _memory, IntPtr.Zero);
        if (memory != IntPtr.Zero)
            Marshal.FreeHGlobal(memory);
        GC.SuppressFinalize(this);
    }

    ~ArchiveControl()
    {
        var memory = Interlocked.Exchange(ref _memory, IntPtr.Zero);
        if (memory != IntPtr.Zero)
            Marshal.FreeHGlobal(memory);
    }

    private unsafe ref int GetSlot(int byteOffset)
    {
        var memory = _memory;
        if (Volatile.Read(ref _disposed) != 0 || memory == IntPtr.Zero)
            throw new ObjectDisposedException(nameof(ArchiveControl));
        return ref *(int*)((byte*)memory + byteOffset);
    }

    /// <summary>
    /// Internal notification used by the out-of-process transport to forward state changes
    /// immediately instead of waiting for its polling fallback. Handlers must not block.
    /// </summary>
    internal event Action? StateChanged;

    private void NotifyStateChanged()
    {
        var handler = StateChanged;
        if (handler is null) return;
        try { handler(); }
        catch
        {
            // State notification is advisory; the out-of-process monitor also polls as a fallback.
        }
    }
}
