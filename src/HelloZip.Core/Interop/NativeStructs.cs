using System.Runtime.InteropServices;

namespace HelloZip.Core.Interop;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal unsafe struct NativeFormatInfo
{
    public uint Index;
    public int CanUpdate;
    public uint Flags;
    public fixed char Name[64];
    public fixed char Extension[512];
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal unsafe struct NativeMethodInfo
{
    public uint Index;
    public int HasEncoder;
    public fixed char Name[64];
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeEntryInfo
{
    public uint Index;
    public int IsDir;
    public int IsEncrypted;
    public int CrcDefined;
    public uint Attrib;
    public uint Crc32;
    public ulong Size;
    public ulong PackedSize;
    public long MTimeUtcFileTime;
    public IntPtr RelPath;
    public uint RelPathChars;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeControl
{
    public IntPtr CancelFlag;
    public IntPtr PauseFlag;
}

[UnmanagedFunctionPointer(CallingConvention.StdCall)]
internal unsafe delegate int NativePasswordCallback(
    IntPtr userData, char* outPassword, uint maxChars);

[UnmanagedFunctionPointer(CallingConvention.StdCall)]
internal unsafe delegate int NativeProgressCallback(
    IntPtr userData, ulong completed, ulong total, char* currentPath, ulong packedBytes);

[UnmanagedFunctionPointer(CallingConvention.StdCall)]
internal unsafe delegate int NativeOverwriteCallback(
    IntPtr userData,
    char* destPath,
    ulong existingSize,
    long existingTimeUtc,
    ulong newSize,
    long newTimeUtc,
    char* outRenamePath,
    uint maxRenameChars);

[UnmanagedFunctionPointer(CallingConvention.StdCall)]
internal unsafe delegate void NativeFileCommittedCallback(
    IntPtr userData,
    char* finalPath);
