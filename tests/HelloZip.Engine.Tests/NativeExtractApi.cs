using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HelloZip.Engine.Tests;

/// <summary>
/// Direct P/Invoke to the native engine, used only where the managed Core surface does not
/// (yet) expose an ABI addition: the file-committed callback of HZ_ExtractArchiveEx.
/// </summary>
internal static class NativeExtractApi
{
    private const string DllName = "HelloZip.Engine.dll";

    static NativeExtractApi()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeExtractApi).Assembly, Resolve);
    }

    private static IntPtr Resolve(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, DllName, StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;
        foreach (var candidate in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "engine", DllName),
                     Path.Combine(AppContext.BaseDirectory, DllName),
                 })
        {
            if (File.Exists(candidate))
                return NativeLibrary.Load(candidate);
        }
        return IntPtr.Zero;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate void FileCommittedCallback(IntPtr userData, IntPtr finalPath);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int PasswordCallback(IntPtr userData, IntPtr outPassword, uint maxChars);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int ProgressCallback(
        IntPtr userData, ulong completed, ulong total, IntPtr currentPath, ulong packedBytes);

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeControl
    {
        public IntPtr CancelFlag;
        public IntPtr PauseFlag;
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern uint HZ_GetAbiVersion();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int HZ_CreateEngine(
        [MarshalAs(UnmanagedType.LPWStr)] string sevenZipDllPath,
        [MarshalAs(UnmanagedType.LPWStr)] string officialSevenZipDllPath,
        out IntPtr engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void HZ_DestroyEngine(IntPtr engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int HZ_OpenArchive(
        IntPtr engine,
        [MarshalAs(UnmanagedType.LPWStr)] string archivePath,
        IntPtr passwordCallback,
        IntPtr userData,
        out IntPtr archive);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int HZ_SetExtractAllowLarge(IntPtr archive, int allowLarge);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void HZ_CloseArchive(IntPtr archive);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int HZ_SetArchiveCodePage(IntPtr archive, uint codePage);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int HZ_ExtractArchiveEx(
        IntPtr archive,
        [In] uint[]? indices,
        uint indexCount,
        [MarshalAs(UnmanagedType.LPWStr)] string? destinationDirectory,
        int testOnly,
        int stripSingleTopFolder,
        IntPtr control,
        IntPtr progressCallback,
        IntPtr passwordCallback,
        IntPtr overwriteCallback,
        IntPtr userData,
        IntPtr fileCommittedCallback,
        IntPtr fileUserData);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern uint HZ_GetLastErrorMessage(
        IntPtr engine, [Out] char[]? buffer, uint maxChars);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern uint HZ_GetArchiveBackendName(
        IntPtr archive, [Out] char[]? buffer, uint maxChars);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern ulong HZ_GetBackendAttemptCount(IntPtr engine, int official);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool GetVolumeNameForVolumeMountPointW(
        string volumeMountPoint, [Out] char[] volumeName, uint bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr module);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetNumberOfMethodsFn(out uint count);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetMethodPropertyFn(uint index, uint propId, IntPtr value);

    /// <summary>
    /// Reads the method IDs registered by a 7z.dll through its exported
    /// GetNumberOfMethods/GetMethodProperty table (MethodPropID::kID = 0).
    /// </summary>
    internal static uint[] ReadSevenZipMethodIds(string dllPath)
    {
        var module = LoadLibraryW(dllPath);
        if (module == IntPtr.Zero)
            throw new IOException($"LoadLibraryW failed for '{dllPath}': {Marshal.GetLastWin32Error()}");
        var buffer = Marshal.AllocHGlobal(64);
        try
        {
            var countPtr = GetProcAddress(module, "GetNumberOfMethods");
            var propPtr = GetProcAddress(module, "GetMethodProperty");
            if (countPtr == IntPtr.Zero || propPtr == IntPtr.Zero)
                throw new InvalidOperationException("7z.dll does not export GetNumberOfMethods/GetMethodProperty");
            var getCount = (GetNumberOfMethodsFn)Marshal.GetDelegateForFunctionPointer(countPtr, typeof(GetNumberOfMethodsFn));
            var getProperty = (GetMethodPropertyFn)Marshal.GetDelegateForFunctionPointer(propPtr, typeof(GetMethodPropertyFn));
            var hr = getCount(out var count);
            if (hr != 0)
                throw new InvalidOperationException($"GetNumberOfMethods failed: 0x{hr:X8}");
            var ids = new uint[count];
            for (uint i = 0; i < count; i++)
            {
                for (var b = 0; b < 64; b++)
                    Marshal.WriteByte(buffer, b, 0);
                hr = getProperty(i, 0, buffer);
                if (hr != 0)
                    throw new InvalidOperationException($"GetMethodProperty({i}) failed: 0x{hr:X8}");
                ids[i] = unchecked((uint)Marshal.ReadInt64(buffer, 8));
            }
            return ids;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            FreeLibrary(module);
        }
    }

    // ---- Native filesystem probes used by the extraction-hardening regressions ----
    // These reproduce the attacker primitive (in-place FSCTL_SET_REPARSE_POINT on an
    // already-guarded empty directory) and the kernel behavior the engine relies on
    // (NtCreateFile with OBJECT_ATTRIBUTES.RootDirectory = validated directory handle).

    private const uint FileListDirectory = 0x0001;
    private const uint FileTraverse = 0x0020;
    private const uint FileReadAttributes = 0x0080;
    private const uint Synchronize = 0x00100000;
    private const uint ShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint FsctlSetSparse = 0x000900C4;
    private const uint IoReparseTagMountPoint = 0xA0000003;
    private const uint ObjCaseInsensitive = 0x40;
    private const uint ObjDontReparse = 0x1000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode, byte[] lpInBuffer, int nInBufferSize,
        IntPtr lpOutBuffer, int nOutBufferSize, out int lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct NtUnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NtObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NtIoStatusBlock
    {
        public IntPtr Status;
        public IntPtr Information;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtCreateFile(
        out IntPtr fileHandle, uint desiredAccess, ref NtObjectAttributes objectAttributes,
        out NtIoStatusBlock ioStatusBlock, IntPtr allocationSize, uint fileAttributes,
        uint shareAccess, uint createDisposition, uint createOptions, IntPtr eaBuffer, uint eaLength);

    /// <summary>Converts an existing (empty) directory in place into a mount-point junction to <paramref name="outside"/>.</summary>
    internal static (bool Ok, int Error) TryConvertDirectoryToJunction(string victim, string outside)
    {
        using var writer = CreateFileW(
            @"\\?\" + victim, 0x40000000 /* GENERIC_WRITE */ | FileReadAttributes,
            ShareReadWrite, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (writer.IsInvalid)
            return (false, Marshal.GetLastWin32Error());
        var substitute = @"\??\" + outside;
        var print = outside;
        var subBytes = Encoding.Unicode.GetBytes(substitute);
        var printBytes = Encoding.Unicode.GetBytes(print);
        const int fixedPart = 8;
        var pathBufferLen = subBytes.Length + 2 + printBytes.Length + 2;
        var dataLen = fixedPart + pathBufferLen;
        var buffer = new byte[8 + dataLen];
        BitConverter.GetBytes(IoReparseTagMountPoint).CopyTo(buffer, 0);
        BitConverter.GetBytes((ushort)dataLen).CopyTo(buffer, 4);
        BitConverter.GetBytes((ushort)0).CopyTo(buffer, 6);
        BitConverter.GetBytes((ushort)0).CopyTo(buffer, 8);
        BitConverter.GetBytes((ushort)subBytes.Length).CopyTo(buffer, 10);
        BitConverter.GetBytes((ushort)(subBytes.Length + 2)).CopyTo(buffer, 12);
        BitConverter.GetBytes((ushort)printBytes.Length).CopyTo(buffer, 14);
        subBytes.CopyTo(buffer, 16);
        printBytes.CopyTo(buffer, 16 + subBytes.Length + 2);
        var ok = DeviceIoControl(writer, FsctlSetReparsePoint, buffer, buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero);
        return (ok, ok ? 0 : Marshal.GetLastWin32Error());
    }

    /// <summary>Opens a guarded directory handle the same way the engine does (share READ|WRITE, no DELETE, OPEN_REPARSE_POINT).</summary>
    internal static SafeFileHandle OpenGuardedDirectory(string path) => CreateFileW(
        @"\\?\" + path,
        FileListDirectory | FileTraverse | FileReadAttributes | Synchronize,
        ShareReadWrite, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);

    /// <summary>
    /// Creates (or truncates) a file, marks it sparse with FSCTL_SET_SPARSE and extends its
    /// logical length to <paramref name="logicalLength"/> bytes without allocating data
    /// clusters. Used to pre-seed a destination file whose logical size is far above the
    /// space it really occupies, so SEC-01 budget credit can be exercised.
    /// </summary>
    internal static void CreateSparseFile(string path, long logicalLength)
    {
        using var handle = CreateFileW(
            TestContext.Extended(path),
            0x40000000 /* GENERIC_WRITE */ | FileReadAttributes,
            ShareReadWrite, IntPtr.Zero, 2 /* CREATE_ALWAYS */, 0x80 /* FILE_ATTRIBUTE_NORMAL */, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new IOException("CreateFileW failed for the sparse fixture: " + Marshal.GetLastWin32Error());
        if (!DeviceIoControl(handle, FsctlSetSparse, Array.Empty<byte>(), 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new IOException("FSCTL_SET_SPARSE failed: " + Marshal.GetLastWin32Error());
        using var stream = new FileStream(handle, FileAccess.Write, bufferSize: 1, isAsync: false);
        stream.SetLength(logicalLength);
        stream.Flush();
    }

    /// <summary>
    /// Calls NtCreateFile with RootDirectory = an already-open directory handle and a leaf-only name.
    /// Returns the NTSTATUS (negative = failure) and the created handle.
    /// </summary>
    internal static (int Status, IntPtr Handle) CreateFileRelative(
        IntPtr rootDirectory, string leafName, bool objectDontReparse, bool openReparsePoint)
    {
        var nameBytes = Encoding.Unicode.GetBytes(leafName);
        var nameBuffer = Marshal.AllocHGlobal(nameBytes.Length + 2);
        Marshal.Copy(nameBytes, 0, nameBuffer, nameBytes.Length);
        Marshal.WriteInt16(nameBuffer, nameBytes.Length, 0);
        var name = new NtUnicodeString
        {
            Length = (ushort)nameBytes.Length,
            MaximumLength = (ushort)(nameBytes.Length + 2),
            Buffer = nameBuffer,
        };
        var nameStruct = Marshal.AllocHGlobal(Marshal.SizeOf<NtUnicodeString>());
        Marshal.StructureToPtr(name, nameStruct, false);
        try
        {
            var attributes = new NtObjectAttributes
            {
                Length = (uint)Marshal.SizeOf<NtObjectAttributes>(),
                RootDirectory = rootDirectory,
                ObjectName = nameStruct,
                Attributes = ObjCaseInsensitive | (objectDontReparse ? ObjDontReparse : 0),
            };
            const uint access = 0x0012019F; // FILE_GENERIC_READ | FILE_GENERIC_WRITE
            const uint optionsBase = 0x40 /* FILE_NON_DIRECTORY_FILE */ | 0x20 /* FILE_SYNCHRONOUS_IO_NONALERT */;
            var options = optionsBase | (openReparsePoint ? OpenReparsePoint : 0);
            var status = NtCreateFile(
                out var handle, access, ref attributes, out _, IntPtr.Zero, 0,
                ShareReadWrite, 2 /* FILE_CREATE */, options, IntPtr.Zero, 0);
            return (status, handle);
        }
        finally
        {
            Marshal.FreeHGlobal(nameStruct);
            Marshal.FreeHGlobal(nameBuffer);
        }
    }
}
