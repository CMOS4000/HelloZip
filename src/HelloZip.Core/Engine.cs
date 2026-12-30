using System.Runtime.InteropServices;
using HelloZip.Core.Interop;
using HelloZip.Core.Utilities;

namespace HelloZip.Core;

/// <summary>Managed entry point over HelloZip.Engine.dll and its two mandatory 7z.dll backends.</summary>
public sealed class Engine : IDisposable
{
    private IntPtr _handle;

    private Engine(IntPtr handle, string backendPath, string officialBackendPath)
    {
        _handle = handle;
        BackendPath = backendPath;
        OfficialBackendPath = officialBackendPath;
    }

    public string BackendPath { get; }
    public string OfficialBackendPath { get; }

    /// <summary>Engine ABI version this managed wrapper was compiled against.</summary>
    public const uint SupportedAbiVersion = 3;

    public static uint AbiVersion => NativeMethods.HZ_GetAbiVersion();

    public static Engine Create(string sevenZipDllPath, string officialSevenZipDllPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sevenZipDllPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(officialSevenZipDllPath);
        var abiVersion = NativeMethods.HZ_GetAbiVersion();
        if (abiVersion != SupportedAbiVersion)
        {
            throw new HelloZipException(
                $"Unsupported HelloZip engine ABI version {abiVersion}; expected ABI version {SupportedAbiVersion}.",
                unchecked((int)0x80004005),
                ReadStartupError());
        }
        var hr = NativeMethods.HZ_CreateEngine(sevenZipDllPath, officialSevenZipDllPath, out var handle);
        if (hr < 0 || handle == IntPtr.Zero)
            throw new HelloZipException("Could not initialize the paired 7-Zip backends.", hr, ReadStartupError());
        return new Engine(handle, Path.GetFullPath(sevenZipDllPath), Path.GetFullPath(officialSevenZipDllPath));
    }

    public unsafe IReadOnlyList<FormatInfo> GetFormats()
    {
        var handle = RequireHandle();
        var hr = NativeMethods.HZ_GetFormatCount(handle, out var count);
        ThrowIfFailed(hr, "Could not read archive format count");
        var formats = new List<FormatInfo>((int)Math.Min(count, 1024u));
        for (uint i = 0; i < count; i++)
        {
            hr = NativeMethods.HZ_GetFormatInfo(handle, i, out var info);
            ThrowIfFailed(hr, $"Could not read archive format {i}");
            formats.Add(new FormatInfo(
                info.Index,
                ReadFixed(info.Name, 64),
                ReadFixed(info.Extension, 512),
                info.CanUpdate != 0,
                info.Flags));
        }
        return formats;
    }

    public unsafe IReadOnlyList<MethodInfo> GetMethods()
    {
        var handle = RequireHandle();
        var hr = NativeMethods.HZ_GetMethodCount(handle, out var count);
        ThrowIfFailed(hr, "Could not read codec method count");
        var methods = new List<MethodInfo>((int)Math.Min(count, 1024u));
        for (uint i = 0; i < count; i++)
        {
            hr = NativeMethods.HZ_GetMethodInfo(handle, i, out var info);
            ThrowIfFailed(hr, $"Could not read codec method {i}");
            methods.Add(new MethodInfo(info.Index, ReadFixed(info.Name, 64), info.HasEncoder != 0));
        }
        return methods;
    }

    public Archive OpenArchive(
        string archivePath, Func<string?>? passwordProvider = null, uint codePage = 0,
        string? formatName = null)
    {
        var handle = RequireHandle();
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        var passwordPointer = NativeCallbackBridge.CreatePassword(
            passwordProvider, out var nativePassword, out var passwordValidation);
        var forcedFormat = string.IsNullOrWhiteSpace(formatName) ? null : formatName.Trim();
        int hr;
        IntPtr archiveHandle;
        if (forcedFormat is null)
            hr = NativeMethods.HZ_OpenArchive(
                handle, archivePath, passwordPointer, IntPtr.Zero, out archiveHandle);
        else
            hr = NativeMethods.HZ_OpenArchiveWithFormat(
                handle, archivePath, passwordPointer, IntPtr.Zero, forcedFormat, out archiveHandle);
        GC.KeepAlive(nativePassword);
        if (passwordValidation.InvalidNullCharacter)
            throw PasswordValidation.CreateException();
        if (hr < 0)
            ThrowIfFailed(hr, $"Could not open archive '{archivePath}'");
        if (codePage != 0)
        {
            var setHr = NativeMethods.HZ_SetArchiveCodePage(archiveHandle, codePage);
            if (setHr < 0)
            {
                var nativeDetail = GetLastError();
                NativeMethods.HZ_CloseArchive(archiveHandle);
                var message = setHr == unchecked((int)0x80004001)
                    ? CoreText.L("仅 ZIP 压缩包支持指定文件名编码。", "Specifying a file name encoding is supported only for ZIP archives.")
                    : setHr == unchecked((int)0x80070057)
                        ? CoreText.L("不支持的文件名编码。", "The file name encoding is not supported.")
                        : CoreText.L("无法应用文件名编码。", "Could not apply the file name encoding.");
                throw new HelloZipException(message, setHr, nativeDetail);
            }
        }
        return new Archive(this, archiveHandle);
    }

    /// <summary>Diagnostic for routing tests: handler-open attempts on ZS (false) or official (true).</summary>
    public ulong GetBackendAttemptCount(bool official)
    {
        var handle = RequireHandle();
        return NativeMethods.HZ_GetBackendAttemptCount(handle, official ? 1 : 0);
    }

    public void CreateArchive(
        IEnumerable<string> inputPaths,
        string outputArchivePath,
        string formatName,
        CreateArchiveOptions? options = null)
    {
        var handle = RequireHandle();
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputArchivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(formatName);
        var paths = inputPaths.ToArray();
        if (paths.Length == 0)
            throw new ArgumentException("At least one input path is required.", nameof(inputPaths));
        if (paths.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Input paths cannot be null or empty.", nameof(inputPaths));
        PasswordValidation.ThrowIfInvalid(options?.Password);

        var nativePaths = new IntPtr[paths.Length];
        NativeProgressCallback? nativeProgress = null;
        NativeControl nativeControl = default;
        unsafe
        {
            NativeControl* controlPointer = null;
            try
            {
                for (var i = 0; i < paths.Length; i++)
                    nativePaths[i] = Marshal.StringToHGlobalUni(paths[i]);

                var progressPointer = NativeCallbackBridge.CreateProgress(
                    options?.Progress, out nativeProgress);
                if (options?.Control is { } control)
                {
                    nativeControl = control.ToNative();
                    controlPointer = &nativeControl;
                }

                var hr = NativeMethods.HZ_CreateOrUpdateArchive(
                    handle,
                    nativePaths,
                    (uint)nativePaths.Length,
                    outputArchivePath,
                    formatName,
                    options?.Options,
                    options?.Password,
                    options?.EncryptHeaders == true ? 1 : 0,
                    controlPointer,
                    progressPointer,
                    IntPtr.Zero);
                GC.KeepAlive(options?.Control);
                GC.KeepAlive(nativeProgress);
                ThrowIfFailed(hr, $"Could not create '{outputArchivePath}' as {formatName}");
            }
            finally
            {
                foreach (var pointer in nativePaths)
                {
                    if (pointer != IntPtr.Zero)
                        Marshal.FreeHGlobal(pointer);
                }
            }
        }
    }

    public string GetLastError()
    {
        var handle = Volatile.Read(ref _handle);
        return handle == IntPtr.Zero ? ReadStartupError() : ReadEngineError(handle);
    }

    /// <summary>Deletes entries from a 7z/zip archive atomically (supports encrypted archives when password is supplied).</summary>
    public unsafe void DeleteArchiveItems(
        string archivePath,
        IReadOnlyList<uint> indices,
        ArchiveControl? control = null,
        Action<ArchiveProgress>? progress = null,
        string? password = null,
        int encryptHeaders = -1)
    {
        var handle = RequireHandle();
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(indices);
        if (indices.Count == 0)
            throw new ArgumentException("At least one entry index is required.", nameof(indices));
        PasswordValidation.ThrowIfInvalid(password);
        var array = indices.ToArray();
        var progressPointer = NativeCallbackBridge.CreateProgress(progress, out var nativeProgress);
        NativeControl nativeControl = default;
        NativeControl* controlPointer = null;
        if (control is not null)
        {
            nativeControl = control.ToNative();
            controlPointer = &nativeControl;
        }
        var hr = NativeMethods.HZ_DeleteArchiveItemsEx(
            handle, archivePath, array, (uint)array.Length, password, encryptHeaders,
            controlPointer, progressPointer, IntPtr.Zero);
        GC.KeepAlive(control);
        GC.KeepAlive(nativeProgress);
        ThrowIfFailed(hr, $"Could not delete items from '{archivePath}'");
    }

    /// <summary>Renames an entry (or directory prefix) in a 7z/zip archive atomically (supports encrypted archives when password is supplied).</summary>
    public unsafe void RenameArchiveItem(
        string archivePath,
        uint index,
        string newRelativePath,
        ArchiveControl? control = null,
        Action<ArchiveProgress>? progress = null,
        string? password = null,
        int encryptHeaders = -1)
    {
        var handle = RequireHandle();
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newRelativePath);
        PasswordValidation.ThrowIfInvalid(password);
        var progressPointer = NativeCallbackBridge.CreateProgress(progress, out var nativeProgress);
        NativeControl nativeControl = default;
        NativeControl* controlPointer = null;
        if (control is not null)
        {
            nativeControl = control.ToNative();
            controlPointer = &nativeControl;
        }
        var hr = NativeMethods.HZ_RenameArchiveItemEx(
            handle, archivePath, index, newRelativePath, password, encryptHeaders,
            controlPointer, progressPointer, IntPtr.Zero);
        GC.KeepAlive(control);
        GC.KeepAlive(nativeProgress);
        ThrowIfFailed(hr, $"Could not rename item {index} in '{archivePath}'");
    }

    /// <summary>Computes CRC32/CRC64/SHA-1/SHA-256 inside the native engine.</summary>
    public unsafe string ComputeFileHash(string filePath, HashKind kind)
    {
        var handle = RequireHandle();
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var algorithm = kind switch
        {
            HashKind.Crc32 => 1,
            HashKind.Crc64 => 2,
            HashKind.Sha1 => 3,
            HashKind.Sha256 => 4,
            _ => throw new NotSupportedException($"Hash kind {kind} is not implemented by the native engine."),
        };
        const int capacity = 130;
        var buffer = stackalloc char[capacity];
        var hr = NativeMethods.HZ_ComputeFileHash(handle, filePath, algorithm, buffer, capacity);
        ThrowIfFailed(hr, $"Could not compute {kind} for '{filePath}'");
        return new string(buffer);
    }

    internal void ThrowIfFailed(int hr, string operation)
    {
        if (hr >= 0)
            return;
        throw new HelloZipException(operation, hr, GetLastError());
    }

    internal string ReadLastError() => GetLastError();

    private IntPtr RequireHandle()
    {
        var handle = Volatile.Read(ref _handle);
        ObjectDisposedException.ThrowIf(handle == IntPtr.Zero, nameof(Engine));
        return handle;
    }

    private static unsafe string ReadFixed(char* buffer, int capacity)
    {
        var length = 0;
        while (length < capacity && buffer[length] != '\0')
            length++;
        return new string(buffer, 0, length);
    }

    private static unsafe string ReadEngineError(IntPtr handle)
    {
        const int capacity = 2048;
        var buffer = stackalloc char[capacity];
        var length = NativeMethods.HZ_GetLastErrorMessage(handle, buffer, capacity);
        return new string(buffer, 0, (int)Math.Min(length, capacity - 1));
    }

    private static unsafe string ReadStartupError()
    {
        const int capacity = 2048;
        var buffer = stackalloc char[capacity];
        var length = NativeMethods.HZ_GetStartupError(buffer, capacity);
        return new string(buffer, 0, (int)Math.Min(length, capacity - 1));
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
            NativeMethods.HZ_DestroyEngine(handle);
    }
}
