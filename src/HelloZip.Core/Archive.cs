using System.Runtime.InteropServices;
using HelloZip.Core.Interop;

namespace HelloZip.Core;

/// <summary>A live archive opened through <see cref="Engine.OpenArchive"/>.</summary>
public sealed class Archive : IDisposable
{
    private readonly Engine _engine;
    private IntPtr _handle;

    internal Archive(Engine engine, IntPtr handle)
    {
        _engine = engine;
        _handle = handle;
    }

    public int Count
    {
        get
        {
            var handle = RequireHandle();
            var hr = NativeMethods.HZ_GetItemCount(handle, out var count);
            _engine.ThrowIfFailed(hr, "Could not read archive item count");
            return checked((int)count);
        }
    }

    public bool HasSingleTopLevelItem
    {
        get
        {
            var handle = RequireHandle();
            var hr = NativeMethods.HZ_HasSingleTopLevelItem(handle, out var value);
            _engine.ThrowIfFailed(hr, "Could not inspect archive top-level layout");
            return value != 0;
        }
    }

    public unsafe string FormatName
    {
        get
        {
            var handle = RequireHandle();
            const int capacity = 128;
            var buffer = stackalloc char[capacity];
            var length = NativeMethods.HZ_GetArchiveFormatName(handle, buffer, capacity);
            return new string(buffer, 0, (int)Math.Min(length, capacity - 1));
        }
    }

    public unsafe string BackendName
    {
        get
        {
            var handle = RequireHandle();
            const int capacity = 32;
            var buffer = stackalloc char[capacity];
            var length = NativeMethods.HZ_GetArchiveBackendName(handle, buffer, capacity);
            return new string(buffer, 0, (int)Math.Min(length, capacity - 1));
        }
    }

    public bool HeadersEncrypted
    {
        get
        {
            var handle = RequireHandle();
            var hr = NativeMethods.HZ_GetArchiveHeadersEncrypted(handle, out var encrypted);
            _engine.ThrowIfFailed(hr, "Could not inspect archive header encryption state");
            return encrypted != 0;
        }
    }

    public IReadOnlyList<EntryInfo> GetEntries()
    {
        var handle = RequireHandle();
        var hr = NativeMethods.HZ_GetItemCount(handle, out var count);
        _engine.ThrowIfFailed(hr, "Could not read archive item count");
        var result = new List<EntryInfo>((int)Math.Min(count, 100_000u));
        for (uint i = 0; i < count; i++)
        {
            result.Add(GetEntryCore(handle, i));
        }
        return result;
    }

    /// <summary>Reads one entry without materializing the entire archive entry list.</summary>
    public EntryInfo GetEntry(uint index)
    {
        var handle = RequireHandle();
        return GetEntryCore(handle, index);
    }

    private EntryInfo GetEntryCore(IntPtr handle, uint index)
    {
        var hr = NativeMethods.HZ_GetItemInfo(handle, index, out var info);
        _engine.ThrowIfFailed(hr, $"Could not read archive item {index}");
        var path = info.RelPath == IntPtr.Zero
            ? string.Empty
            : Marshal.PtrToStringUni(info.RelPath, checked((int)info.RelPathChars)) ?? string.Empty;
        return new EntryInfo(
            info.Index,
            path,
            info.IsDir != 0,
            info.IsEncrypted != 0,
            info.Attrib,
            info.Crc32,
            info.CrcDefined != 0,
            info.Size,
            info.PackedSize,
            info.MTimeUtcFileTime);
    }

    public void Extract(string destinationDirectory, ExtractOptions? options = null)
    {
        ExtractCore(destinationDirectory, options, forceTest: false);
    }

    public void Test(ExtractOptions? options = null)
    {
        ExtractCore(null, options, forceTest: true);
    }

    private unsafe void ExtractCore(
        string? destinationDirectory, ExtractOptions? options, bool forceTest)
    {
        var handle = RequireHandle();
        options ??= new ExtractOptions();
        var testOnly = forceTest || options.TestOnly;
        if (!testOnly)
            ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        uint[]? indices;
        if (options.Indices is null)
        {
            indices = null; // null explicitly means "all items"
        }
        else
        {
            // An empty selection is never "all items"; fail loudly so the App cannot turn a
            // selection that matched nothing into a full-archive extraction.
            if (options.Indices.Count == 0)
                throw new ArgumentException(
                    "Indices must be null (all items) or contain at least one entry index.",
                    nameof(options));
            indices = options.Indices.ToArray();
        }
        var callbacks = options.Callbacks;
        var passwordPointer = NativeCallbackBridge.CreatePassword(
            callbacks?.PasswordProvider, out var nativePassword, out var passwordValidation);
        var progressPointer = NativeCallbackBridge.CreateProgress(
            callbacks?.Progress, out var nativeProgress);
        var overwritePointer = NativeCallbackBridge.CreateOverwrite(
            callbacks?.Overwrite, out var nativeOverwrite);
        var fileCommittedPointer = NativeCallbackBridge.CreateFileCommitted(
            callbacks?.FileCommitted, out var nativeFileCommitted);

        NativeControl nativeControl = default;
        NativeControl* controlPointer = null;
        if (options.Control is { } control)
        {
            nativeControl = control.ToNative();
            controlPointer = &nativeControl;
        }

        var policyHr = NativeMethods.HZ_SetExtractAllowLarge(handle, options.AllowLarge ? 1 : 0);
        _engine.ThrowIfFailed(policyHr, "Could not configure extraction policy");

        var hr = NativeMethods.HZ_ExtractArchiveEx(
            handle,
            indices,
            (uint)(indices?.Length ?? 0),
            destinationDirectory,
            testOnly ? 1 : 0,
            options.StripSingleTopFolder ? 1 : 0,
            controlPointer,
            progressPointer,
            passwordPointer,
            overwritePointer,
            IntPtr.Zero,
            fileCommittedPointer,
            IntPtr.Zero);

        GC.KeepAlive(nativePassword);
        GC.KeepAlive(nativeProgress);
        GC.KeepAlive(nativeOverwrite);
        GC.KeepAlive(nativeFileCommitted);
        GC.KeepAlive(options.Control);
        if (passwordValidation.InvalidNullCharacter)
            throw PasswordValidation.CreateException();
        _engine.ThrowIfFailed(hr, testOnly ? "Archive test failed" : "Archive extraction failed");
    }

    private IntPtr RequireHandle()
    {
        var handle = Volatile.Read(ref _handle);
        ObjectDisposedException.ThrowIf(handle == IntPtr.Zero, nameof(Archive));
        return handle;
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
            NativeMethods.HZ_CloseArchive(handle);
    }
}
