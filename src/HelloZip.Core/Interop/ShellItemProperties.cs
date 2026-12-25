using System.Runtime.InteropServices;

namespace HelloZip.Core.Interop;

/// <summary>
/// Opens the same Explorer-style property sheet that Windows shows for one or more
/// file-system items. This is a pure shell (COM) integration and does not require
/// HelloZip to be installed, registered, or to write any registry values.
/// </summary>
public static class ShellItemProperties
{
    private static readonly Guid ShellFolderId = new("000214E6-0000-0000-C000-000000000046");
    private static readonly Guid ContextMenuId = new("000214E4-0000-0000-C000-000000000046");

    /// <summary>
    /// Shows the Windows property sheet for the given existing file-system items.
    /// Returns false when the shell could not provide its context menu (for example
    /// an item disappeared before the dialog could be created).
    /// </summary>
    public static bool TryShow(IntPtr ownerWindow, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || paths.Count > 4096)
            return false;

        var fullPaths = new List<string>(paths.Count);
        string? parentDirectory = null;
        foreach (var raw in paths)
        {
            string full;
            try
            {
                full = Path.GetFullPath(raw);
            }
            catch
            {
                return false;
            }
            if (!File.Exists(full) && !Directory.Exists(full))
                return false;
            var parent = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(parent))
                return false;
            if (parentDirectory is null)
                parentDirectory = parent;
            else if (!string.Equals(parentDirectory, parent, StringComparison.OrdinalIgnoreCase))
                return false;
            fullPaths.Add(full);
        }

        var fullPidls = new List<IntPtr>(fullPaths.Count);
        var childPidls = new IntPtr[fullPaths.Count];
        var parents = new List<IShellFolder>(fullPaths.Count);
        IContextMenu? contextMenu = null;
        var verbPointer = IntPtr.Zero;
        var commandPointer = IntPtr.Zero;
        try
        {
            for (var i = 0; i < fullPaths.Count; i++)
            {
                var hr = SHParseDisplayName(fullPaths[i], IntPtr.Zero, out var pidl, 0, out _);
                if (hr < 0 || pidl == IntPtr.Zero)
                    return false;
                fullPidls.Add(pidl);

                var folderId = ShellFolderId;
                hr = SHBindToParent(pidl, ref folderId, out var parent, out var child);
                if (hr < 0 || parent is null || child == IntPtr.Zero)
                    return false;
                parents.Add(parent);
                childPidls[i] = child;
            }

            var menuId = ContextMenuId;
            var menuHr = parents[0].GetUIObjectOf(
                ownerWindow, (uint)childPidls.Length, childPidls, ref menuId, IntPtr.Zero, out var menuPointer);
            if (menuHr < 0 || menuPointer == IntPtr.Zero)
                return false;
            try
            {
                contextMenu = (IContextMenu)Marshal.GetObjectForIUnknown(menuPointer);
            }
            finally
            {
                Marshal.Release(menuPointer);
            }

            verbPointer = Marshal.StringToHGlobalAnsi("properties");
            var info = new CMINVOKECOMMANDINFO
            {
                cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                fMask = 0,
                hwnd = ownerWindow,
                lpVerb = verbPointer,
                lpParameters = IntPtr.Zero,
                lpDirectory = IntPtr.Zero,
                nShow = 1,
                dwHotKey = 0,
                hIcon = IntPtr.Zero,
            };
            commandPointer = Marshal.AllocHGlobal(info.cbSize);
            Marshal.StructureToPtr(info, commandPointer, false);
            var invokeHr = contextMenu.InvokeCommand(commandPointer);
            return invokeHr >= 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (commandPointer != IntPtr.Zero)
                Marshal.FreeHGlobal(commandPointer);
            if (verbPointer != IntPtr.Zero)
                Marshal.FreeHGlobal(verbPointer);
            if (contextMenu is not null)
                Marshal.FinalReleaseComObject(contextMenu);
            foreach (var parent in parents)
                Marshal.FinalReleaseComObject(parent);
            foreach (var pidl in fullPidls)
                Marshal.FreeCoTaskMem(pidl);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHParseDisplayName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszName,
        IntPtr pbc,
        out IntPtr ppidl,
        uint sfgaoIn,
        out uint psfgaoOut);

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHBindToParent(
        IntPtr pidl,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellFolder ppv,
        out IntPtr ppidlLast);

    [StructLayout(LayoutKind.Sequential)]
    private struct CMINVOKECOMMANDINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
    }

    [ComImport]
    [Guid("000214E6-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        [PreserveSig]
        int ParseDisplayName(IntPtr hwnd, IntPtr pbc, IntPtr pszDisplayName, IntPtr pchEaten, IntPtr ppidl, IntPtr pdwAttributes);

        [PreserveSig]
        int EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr ppenumIDList);

        [PreserveSig]
        int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);

        [PreserveSig]
        int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);

        [PreserveSig]
        int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);

        [PreserveSig]
        int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);

        [PreserveSig]
        int GetAttributesOf(uint cidl, IntPtr apidl, IntPtr rgfInOut);

        [PreserveSig]
        int GetUIObjectOf(
            IntPtr hwndOwner,
            uint cidl,
            [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.SysUInt, SizeParamIndex = 1)] IntPtr[] apidl,
            ref Guid riid,
            IntPtr rgfReserved,
            out IntPtr ppv);
    }

    [ComImport]
    [Guid("000214E4-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig]
        int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);

        [PreserveSig]
        int InvokeCommand(IntPtr pici);

        [PreserveSig]
        int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
    }
}
