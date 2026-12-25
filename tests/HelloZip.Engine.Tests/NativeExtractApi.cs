using System.Runtime.InteropServices;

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
    internal static extern void HZ_CloseArchive(IntPtr archive);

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
}
