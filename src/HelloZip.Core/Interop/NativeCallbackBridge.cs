using System.Runtime.InteropServices;

namespace HelloZip.Core.Interop;

internal static unsafe class NativeCallbackBridge
{
    internal static IntPtr CreatePassword(
        Func<string?>? provider, out NativePasswordCallback? callback)
    {
        callback = null;
        if (provider is null)
            return IntPtr.Zero;
        NativePasswordCallback local = (IntPtr _, char* outPassword, uint maxChars) =>
        {
            if (outPassword is null || maxChars == 0)
                return 0;
            try
            {
                var value = provider();
                return value is not null && TryWriteUnicode(outPassword, maxChars, value) ? 1 : 0;
            }
            catch
            {
                return 0;
            }
        };
        callback = local;
        return Marshal.GetFunctionPointerForDelegate(local);
    }

    internal static IntPtr CreateProgress(
        Action<ArchiveProgress>? handler, out NativeProgressCallback? callback)
    {
        callback = null;
        if (handler is null)
            return IntPtr.Zero;
        NativeProgressCallback local = (
            IntPtr _, ulong completed, ulong total, char* currentPath, ulong packedBytes) =>
        {
            try
            {
                var path = currentPath is null ? null : Marshal.PtrToStringUni((IntPtr)currentPath);
                handler(new ArchiveProgress(completed, total, path, packedBytes));
            }
            catch
            {
                // Managed progress handlers cannot throw across the native boundary.
            }
            return 0;
        };
        callback = local;
        return Marshal.GetFunctionPointerForDelegate(local);
    }

    internal static IntPtr CreateOverwrite(
        Func<OverwriteContext, OverwriteDecision>? handler, out NativeOverwriteCallback? callback)
    {
        callback = null;
        if (handler is null)
            return IntPtr.Zero;
        NativeOverwriteCallback local = (
            IntPtr _,
            char* destinationPath,
            ulong existingSize,
            long existingTimeUtc,
            ulong newSize,
            long newTimeUtc,
            char* outRenamePath,
            uint maxRenameChars) =>
        {
            try
            {
                var path = Marshal.PtrToStringUni((IntPtr)destinationPath) ?? string.Empty;
                var decision = handler(new OverwriteContext(
                    path, existingSize, existingTimeUtc, newSize, newTimeUtc));
                if (decision.Action == OverwriteAction.Rename)
                {
                    if (string.IsNullOrEmpty(decision.RenamePath) || outRenamePath is null ||
                        !TryWriteUnicode(outRenamePath, maxRenameChars, decision.RenamePath))
                        return (int)OverwriteAction.Cancel;
                }
                return (int)decision.Action;
            }
            catch
            {
                return (int)OverwriteAction.Cancel;
            }
        };
        callback = local;
        return Marshal.GetFunctionPointerForDelegate(local);
    }

    internal static IntPtr CreateFileCommitted(
        Action<string>? handler, out NativeFileCommittedCallback? callback)
    {
        callback = null;
        if (handler is null)
            return IntPtr.Zero;
        NativeFileCommittedCallback local = (IntPtr _, char* finalPath) =>
        {
            try
            {
                if (finalPath is null)
                    return;
                var path = Marshal.PtrToStringUni((IntPtr)finalPath);
                if (!string.IsNullOrEmpty(path))
                    handler(path);
            }
            catch
            {
                // Managed callbacks cannot throw across the native boundary.
            }
        };
        callback = local;
        return Marshal.GetFunctionPointerForDelegate(local);
    }

    private static bool TryWriteUnicode(char* destination, uint maxChars, string value)
    {
        if (destination is null || maxChars == 0 || (long)value.Length >= maxChars)
            return false;
        for (var i = 0; i < value.Length; i++)
            destination[i] = value[i];
        destination[value.Length] = '\0';
        return true;
    }
}
