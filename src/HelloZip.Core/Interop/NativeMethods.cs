using System.Runtime.InteropServices;

// Q4 (CA5392): every P/Invoke in HelloZip.Core targets Windows system DLLs (or the
// HelloZip.Engine.dll resolved explicitly below), so restrict default DLL search to System32.
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace HelloZip.Core.Interop;

internal static unsafe class NativeMethods
{
    private const string DllName = "HelloZip.Engine.dll";

    static NativeMethods()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, Resolve);
    }

    private static IntPtr Resolve(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, DllName, StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "engine", DllName),
            Path.Combine(baseDir, DllName),
        };
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return NativeLibrary.Load(candidate);
        }
        return IntPtr.Zero;
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern uint HZ_GetAbiVersion();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_CreateEngine(
        [MarshalAs(UnmanagedType.LPWStr)] string sevenZipDllPath,
        [MarshalAs(UnmanagedType.LPWStr)] string officialSevenZipDllPath,
        out IntPtr engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void HZ_DestroyEngine(IntPtr engine);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_GetFormatCount(IntPtr engine, out uint count);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_GetFormatInfo(
        IntPtr engine, uint index, out NativeFormatInfo info);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_GetMethodCount(IntPtr engine, out uint count);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_GetMethodInfo(
        IntPtr engine, uint index, out NativeMethodInfo info);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern uint HZ_GetLastErrorMessage(IntPtr engine, char* buffer, uint maxChars);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern uint HZ_GetStartupError(char* buffer, uint maxChars);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_OpenArchive(
        IntPtr engine,
        [MarshalAs(UnmanagedType.LPWStr)] string archivePath,
        IntPtr passwordCallback,
        IntPtr userData,
        out IntPtr archive);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_OpenArchiveWithFormat(
        IntPtr engine,
        [MarshalAs(UnmanagedType.LPWStr)] string archivePath,
        IntPtr passwordCallback,
        IntPtr userData,
        [MarshalAs(UnmanagedType.LPWStr)] string formatName,
        out IntPtr archive);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_SetArchiveCodePage(IntPtr archive, uint codePage);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_SetExtractAllowLarge(IntPtr archive, int allowLarge);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_GetItemCount(IntPtr archive, out uint count);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_GetItemInfo(
        IntPtr archive, uint index, out NativeEntryInfo info);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_HasSingleTopLevelItem(IntPtr archive, out int isSingle);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern uint HZ_GetArchiveFormatName(IntPtr archive, char* buffer, uint maxChars);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern uint HZ_GetArchiveBackendName(IntPtr archive, char* buffer, uint maxChars);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern ulong HZ_GetBackendAttemptCount(IntPtr engine, int official);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_GetArchiveHeadersEncrypted(IntPtr archive, out int isEncrypted);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void HZ_CloseArchive(IntPtr archive);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_ExtractArchiveEx(
        IntPtr archive,
        [In] uint[]? indices,
        uint indexCount,
        [MarshalAs(UnmanagedType.LPWStr)] string? destinationDirectory,
        int testOnly,
        int stripSingleTopFolder,
        NativeControl* control,
        IntPtr progressCallback,
        IntPtr passwordCallback,
        IntPtr overwriteCallback,
        IntPtr userData,
        IntPtr fileCommittedCallback,
        IntPtr fileUserData);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_CreateOrUpdateArchive(
        IntPtr engine,
        [In] IntPtr[] inputPaths,
        uint inputCount,
        [MarshalAs(UnmanagedType.LPWStr)] string outputArchivePath,
        [MarshalAs(UnmanagedType.LPWStr)] string formatName,
        [MarshalAs(UnmanagedType.LPWStr)] string? optionsKv,
        [MarshalAs(UnmanagedType.LPWStr)] string? password,
        int encryptHeaders,
        NativeControl* control,
        IntPtr progressCallback,
        IntPtr userData);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_DeleteArchiveItemsEx(
        IntPtr engine,
        [MarshalAs(UnmanagedType.LPWStr)] string archivePath,
        [In] uint[] indices,
        uint indexCount,
        [MarshalAs(UnmanagedType.LPWStr)] string? password,
        int encryptHeaders,
        NativeControl* control,
        IntPtr progressCallback,
        IntPtr userData);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_RenameArchiveItemEx(
        IntPtr engine,
        [MarshalAs(UnmanagedType.LPWStr)] string archivePath,
        uint index,
        [MarshalAs(UnmanagedType.LPWStr)] string newRelPath,
        [MarshalAs(UnmanagedType.LPWStr)] string? password,
        int encryptHeaders,
        NativeControl* control,
        IntPtr progressCallback,
        IntPtr userData);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.I4)]
    internal static extern int HZ_ComputeFileHash(
        IntPtr engine,
        [MarshalAs(UnmanagedType.LPWStr)] string filePath,
        int algorithm,
        char* outHex,
        uint maxChars);
}
