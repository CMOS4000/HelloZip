using System.Runtime.InteropServices;
using System.Text;

namespace HelloZip.ShellExtension.Tests;

internal static class Program
{
    private static readonly Guid ClsidRootMenu = new("6f2d8c10-3a41-4b9e-9c11-417209551001");
    private static readonly Guid ClsidOpen = new("6f2d8c10-3a41-4b9e-9c11-417209551002");
    private static readonly Guid ClsidTest = new("6f2d8c10-3a41-4b9e-9c11-417209551003");
    private static readonly Guid ClsidSmartExtract = new("6f2d8c10-3a41-4b9e-9c11-417209551004");
    private static readonly Guid ClsidSmartExtractFolder = new("6f2d8c10-3a41-4b9e-9c11-417209551005");
    private static readonly Guid ClsidCompress = new("6f2d8c10-3a41-4b9e-9c11-417209551006");
    private static readonly Guid ClsidHash = new("6f2d8c10-3a41-4b9e-9c11-417209551007");
    private static readonly Guid IidIUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid IidClassFactory = new("00000001-0000-0000-C000-000000000046");
    private static readonly Guid IidExplorerCommand = new("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DllGetClassObjectProc(ref Guid rclsid, ref Guid riid, out IntPtr ppv);

    [ComImport]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig] int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);
        [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
    }

    [ComImport]
    [Guid("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IExplorerCommand
    {
        [PreserveSig] int GetTitle(IntPtr psiItemArray, out IntPtr ppszName);
        [PreserveSig] int GetIcon(IntPtr psiItemArray, out IntPtr ppszIcon);
        [PreserveSig] int GetToolTip(IntPtr psiItemArray, out IntPtr ppszInfotip);
        [PreserveSig] int GetCanonicalName(out Guid pguidCommandName);
        [PreserveSig] int GetState(IntPtr psiItemArray, [MarshalAs(UnmanagedType.Bool)] bool fOkToBeSlow, out int pCmdState);
        [PreserveSig] int Invoke(IntPtr psiItemArray, IntPtr pbc);
        [PreserveSig] int GetFlags(out uint pFlags);
        [PreserveSig] int EnumSubCommands(out IntPtr ppEnum);
    }

    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "HelloZip.ShellExtension.dll"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "native", "x64", "Release", "HelloZip.ShellExtension.dll")),
        };
        var dll = candidates.FirstOrDefault(File.Exists);
        if (dll is null)
        {
            Console.Error.WriteLine("HelloZip.ShellExtension.dll not found for in-process COM smoke test.");
            return 2;
        }
        var module = NativeLibrary.Load(dll);
        var getClassObject = Marshal.GetDelegateForFunctionPointer<DllGetClassObjectProc>(
            NativeLibrary.GetExport(module, "DllGetClassObject"));
        var commands = new[]
        {
            (ClsidRootMenu, "HelloZip", "HelloZip", true),
            (ClsidOpen, "打开压缩包", "Open archive", false),
            (ClsidTest, "测试压缩包", "Test archive", false),
            (ClsidSmartExtract, "智能解压", "Smart extract", false),
            (ClsidSmartExtractFolder, "智能解压到文件夹", "Smart extract to folder", false),
            (ClsidCompress, "新建压缩包", "New archive", false),
            (ClsidHash, "哈希校验", "File hashes", false),
        };
        foreach (var (clsid, titleZh, titleEn, isRoot) in commands)
        {
            Run(clsid.ToString(), () => CheckCommand(getClassObject, clsid, titleZh, titleEn, isRoot));
        }
        Run("unknown CLSID is rejected", () =>
        {
            var unknown = new Guid("6f2d8c10-3a41-4b9e-9c11-4172095510ff");
            var iid = IidClassFactory;
            var hr = getClassObject(ref unknown, ref iid, out var factory);
            Check(hr < 0 && factory == IntPtr.Zero, $"unknown CLSID should fail without output, hr=0x{hr:X8}");
        });
        Run("selection filtering enforces all-archives rule on all 4 archive verbs", () =>
            CheckSelectionFiltering(getClassObject));
        Console.WriteLine($"Result: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(uint cidl, IntPtr[] rgpidl, out IntPtr ppsiItemArray);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegGetValueW(
        IntPtr hkey, string lpSubKey, string lpValue, uint dwFlags,
        out uint pdwType, out uint pvData, ref uint pcbData);

    private static readonly IntPtr HkeyCurrentUser = new(unchecked((int)0x80000001));

    private static (bool Cascaded, uint Mask) ReadShellMenuOptions()
    {
        uint size = 4;
        var cascaded = true;
        if (RegGetValueW(HkeyCurrentUser, @"Software\HelloZip\Options", "CascadedExplorerMenu", 0x10, out _, out var cascVal, ref size) == 0)
            cascaded = cascVal != 0;
        size = 4;
        var mask = 0x3Fu;
        if (RegGetValueW(HkeyCurrentUser, @"Software\HelloZip\Options", "ExplorerContextMenuMask", 0x10, out _, out var maskVal, ref size) == 0)
            mask = maskVal & 0x3Fu;
        return (cascaded, mask);
    }

    private static void CheckSelectionFiltering(DllGetClassObjectProc getClassObject)
    {
        var temp = Path.Combine(Path.GetTempPath(), "HelloZip.ShellExt.SelTest." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var zip1 = Path.Combine(temp, "one.zip");
            var zip2 = Path.Combine(temp, "two.7z");
            var txt = Path.Combine(temp, "note.txt");
            var dir = Path.Combine(temp, "folder.zip"); // directory named like archive must still be non-archive
            File.WriteAllText(zip1, "stub");
            File.WriteAllText(zip2, "stub");
            File.WriteAllText(txt, "hello");
            Directory.CreateDirectory(dir);

            var (cascaded, mask) = ReadShellMenuOptions();
            var archiveVerbs = new[]
            {
                (ClsidOpen, 1u << 0, "Open"),
                (ClsidTest, 1u << 1, "Test"),
                (ClsidSmartExtract, 1u << 2, "SmartExtract"),
                (ClsidSmartExtractFolder, 1u << 3, "SmartExtractToFolder"),
            };

            IntPtr CreateArray(params string[] paths)
            {
                var pidls = new IntPtr[paths.Length];
                try
                {
                    for (var i = 0; i < paths.Length; i++)
                    {
                        var hr = SHParseDisplayName(paths[i], IntPtr.Zero, out pidls[i], 0, out _);
                        Check(hr == 0 && pidls[i] != IntPtr.Zero, $"SHParseDisplayName failed for {paths[i]}: 0x{hr:X8}");
                    }
                    var arrayHr = SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out var arrayPtr);
                    Check(arrayHr == 0 && arrayPtr != IntPtr.Zero, $"SHCreateShellItemArrayFromIDLists failed: 0x{arrayHr:X8}");
                    return arrayPtr;
                }
                finally
                {
                    foreach (var pidl in pidls)
                        if (pidl != IntPtr.Zero) CoTaskMemFree(pidl);
                }
            }

            IExplorerCommand CreateCommand(Guid clsid)
            {
                var fid = IidClassFactory;
                Check(getClassObject(ref clsid, ref fid, out var fp) == 0 && fp != IntPtr.Zero, "DllGetClassObject");
                var factory = (IClassFactory)Marshal.GetObjectForIUnknown(fp);
                Marshal.Release(fp);
                try
                {
                    var iid = IidExplorerCommand;
                    Check(factory.CreateInstance(IntPtr.Zero, ref iid, out var cp) == 0 && cp != IntPtr.Zero, "CreateInstance");
                    var cmd = (IExplorerCommand)Marshal.GetObjectForIUnknown(cp);
                    Marshal.Release(cp);
                    return cmd;
                }
                finally
                {
                    Marshal.FinalReleaseComObject(factory);
                }
            }

            void AssertArchiveVerbStates(string caseName, string[] paths, bool expectAllArchives)
            {
                var arrayPtr = CreateArray(paths);
                try
                {
                    foreach (var (clsid, bit, name) in archiveVerbs)
                    {
                        var cmd = CreateCommand(clsid);
                        try
                        {
                            Check(cmd.GetState(arrayPtr, false, out var state) == 0, $"GetState {name} ({caseName})");
                            var expectedVisible = !cascaded && (mask & bit) != 0 && expectAllArchives;
                            var expectedState = expectedVisible ? 0 /* ECS_ENABLED */ : 2 /* ECS_HIDDEN */;
                            Check(state == expectedState,
                                $"{name} on {caseName}: expected state={expectedState}, got {state} (cascaded={cascaded}, mask=0x{mask:X})");
                        }
                        finally
                        {
                            Marshal.FinalReleaseComObject(cmd);
                        }
                    }

                    // Also check cascaded subcommands via RootMenu EnumSubCommands when present.
                    var rootCmd = CreateCommand(ClsidRootMenu);
                    try
                    {
                        Check(rootCmd.EnumSubCommands(out var enumPtr) == 0 && enumPtr != IntPtr.Zero, "EnumSubCommands");
                        try
                        {
                            var enumerator = (IEnumExplorerCommand)Marshal.GetObjectForIUnknown(enumPtr);
                            var batch = new IntPtr[1];
                            var found = new HashSet<Guid>();
                            while (enumerator.Next(1, batch, out var fetched) == 0 && fetched == 1)
                            {
                                var sub = (IExplorerCommand)Marshal.GetObjectForIUnknown(batch[0]);
                                Marshal.Release(batch[0]);
                                try
                                {
                                    Check(sub.GetCanonicalName(out var subClsid) == 0, "sub GetCanonicalName");
                                    found.Add(subClsid);
                                    var match = archiveVerbs.FirstOrDefault(v => v.Item1 == subClsid);
                                    if (match.Item1 != Guid.Empty)
                                    {
                                        Check(sub.GetState(arrayPtr, false, out var subState) == 0, $"sub GetState {match.Item3}");
                                        var expectedSubState = expectAllArchives ? 0 : 2;
                                        Check(subState == expectedSubState,
                                            $"subcommand {match.Item3} on {caseName}: expected state={expectedSubState}, got {subState}");
                                    }
                                }
                                finally
                                {
                                    Marshal.FinalReleaseComObject(sub);
                                }
                            }
                            foreach (var (clsid, bit, name) in archiveVerbs)
                                Check(found.Contains(clsid) == ((mask & bit) != 0), $"subcommand presence for {name} must match mask=0x{mask:X}");
                        }
                        finally
                        {
                            Marshal.Release(enumPtr);
                        }
                    }
                    finally
                    {
                        Marshal.FinalReleaseComObject(rootCmd);
                    }
                }
                finally
                {
                    Marshal.Release(arrayPtr);
                }
            }

            AssertArchiveVerbStates("single archive", [zip1], expectAllArchives: true);
            AssertArchiveVerbStates("multiple archives only", [zip1, zip2], expectAllArchives: true);
            AssertArchiveVerbStates("mixed archive + txt", [zip1, txt], expectAllArchives: false);
            AssertArchiveVerbStates("mixed archive + folder.zip", [zip1, dir], expectAllArchives: false);
            AssertArchiveVerbStates("single txt", [txt], expectAllArchives: false);
            AssertArchiveVerbStates("single folder.zip", [dir], expectAllArchives: false);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    [ComImport]
    [Guid("a88826f8-186f-4987-aade-ea0cef8fbfe8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumExplorerCommand
    {
        [PreserveSig] int Next(uint celt, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] pUICommand, out uint pceltFetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IntPtr ppenum);
    }

    private static void CheckCommand(DllGetClassObjectProc getClassObject, Guid clsid, string titleZh, string titleEn, bool isRoot)
    {
        var factoryId = IidClassFactory;
        var hr = getClassObject(ref clsid, ref factoryId, out var factoryPointer);
        Check(hr == 0 && factoryPointer != IntPtr.Zero, $"DllGetClassObject failed for {clsid}: 0x{hr:X8}");
        var factory = (IClassFactory)Marshal.GetObjectForIUnknown(factoryPointer);
        Marshal.Release(factoryPointer);
        try
        {
            var iid = IidExplorerCommand;
            var createHr = factory.CreateInstance(IntPtr.Zero, ref iid, out var commandPointer);
            Check(createHr == 0 && commandPointer != IntPtr.Zero, $"IClassFactory.CreateInstance failed: 0x{createHr:X8}");
            var command = (IExplorerCommand)Marshal.GetObjectForIUnknown(commandPointer);
            Marshal.Release(commandPointer);
            try
            {
                Check(command.GetTitle(IntPtr.Zero, out var titlePointer) == 0, "GetTitle S_OK");
                try
                {
                    var actualTitle = Marshal.PtrToStringUni(titlePointer);
                    Check(actualTitle == titleZh || actualTitle == titleEn,
                        $"title '{actualTitle}' must match '{titleZh}' or '{titleEn}'");
                }
                finally { if (titlePointer != IntPtr.Zero) Marshal.FreeCoTaskMem(titlePointer); }

                var iconHr = command.GetIcon(IntPtr.Zero, out var iconPointer);
                if (iconHr == 0)
                {
                    try
                    {
                        var icon = Marshal.PtrToStringUni(iconPointer) ?? string.Empty;
                        Check(icon.EndsWith("HelloZip.exe,0", StringComparison.OrdinalIgnoreCase), "icon points at sibling HelloZip.exe");
                    }
                    finally { if (iconPointer != IntPtr.Zero) Marshal.FreeCoTaskMem(iconPointer); }
                }
                else
                {
                    // When HideExplorerMenuIcons=1 is set in HKCU\Software\HelloZip\Options,
                    // GetIcon must return E_NOTIMPL with a null output pointer.
                    Check(iconHr == unchecked((int)0x80004001) && iconPointer == IntPtr.Zero,
                        $"unexpected GetIcon result hr=0x{iconHr:X8}, ptr=0x{iconPointer:X}");
                }

                Check(command.GetCanonicalName(out var canonical) == 0 && canonical == clsid, "GetCanonicalName echoes CLSID");
                Check(command.GetFlags(out var flags) == 0, "GetFlags S_OK");
                Check(isRoot ? (flags & 0x1) != 0 : flags == 0, $"GetFlags root subcommands={isRoot}, flags=0x{flags:X}");
                Check(command.Invoke(IntPtr.Zero, IntPtr.Zero) == 0, "Invoke with empty selection is a no-op");
            }
            finally
            {
                Marshal.FinalReleaseComObject(command);
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(factory);
        }
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine("PASS  " + name);
        }
        catch (Exception exception)
        {
            _failed++;
            Console.WriteLine("FAIL  " + name + ": " + exception.Message);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
