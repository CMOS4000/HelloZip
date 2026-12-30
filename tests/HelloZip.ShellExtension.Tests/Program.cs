using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace HelloZip.ShellExtension.Tests;

internal static class Program
{
    private static readonly Guid ClsidContextMenu = new("6f2d8c10-3a41-4b9e-9c11-417209551008");
    private static readonly Guid IidIUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid IidShellExtInit = new("000214e8-0000-0000-C000-000000000046");
    private static readonly Guid IidContextMenu = new("000214e4-0000-0000-C000-000000000046");
    private static readonly Guid IidDataObject = new("0000010e-0000-0000-C000-000000000046");
    private static readonly Guid BhidDataObject = new("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4");

    private const string OptionsKey = @"Software\HelloZip\Options";
    private const int HkeyCurrentUser = unchecked((int)0x80000001);
    private const int KeyAllAccess = 0xF003F;
    private const int KeyRead = 0x20019;
    private const uint FlagOpen = 1u << 0;
    private const uint FlagTest = 1u << 1;
    private const uint FlagSmartExtract = 1u << 2;
    private const uint FlagSmartExtractToFolder = 1u << 3;
    private const uint FlagCompress = 1u << 4;
    private const uint FlagHash = 1u << 5;
    private const uint FlagExtractHere = 1u << 6;
    private const uint FlagExtractToFolder = 1u << 7;
    private const uint FlagQuickCompressZip = 1u << 8;
    private const uint FlagQuickCompress7z = 1u << 9;
    private const uint FlagAll = 0x3Fu;
    private const uint FlagAllWithOptIn = 0x3FFu;

    private const uint MiiId = 0x00000002;
    private const uint MiiSubMenu = 0x00000004;
    private const uint MiiBitmap = 0x00000080;
    private const uint MfByPosition = 0x00000400;
    private const uint CmfDefaultOnly = 0x00000001;
    private const uint GcsHelpText = 0x00000001;
    private const uint GcsHelpTextW = 0x00000005;
    private const uint GcsValidateW = 0x00000006;

    private static string _dllDirectory = string.Empty;
    private static int _passed;
    private static int _failed;
    private static bool _currentTestFailed;
    private static readonly List<string> _currentEvidence = new();
    private static readonly List<string> _cleanupFailures = new();

    private static bool MarkFailed()
    {
        _currentTestFailed = true;
        return true;
    }

    private static bool TryDeleteTree(string path, int attempts = 100)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (!Directory.Exists(full))
                return true;
            var extended = @"\\?\" + full;
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(extended, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                    }
                    foreach (var dir in Directory.EnumerateDirectories(extended, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(dir, FileAttributes.Normal); } catch { }
                    }
                    Directory.Delete(extended, recursive: true);
                    return true;
                }
                catch (Exception) when (attempt < attempts - 1)
                {
                    Thread.Sleep(50);
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static void CleanupOwnedRoot(string root)
    {
        if (_currentTestFailed)
        {
            _currentEvidence.Add(root);
            return;
        }
        if (!TryDeleteTree(root))
        {
            _cleanupFailures.Add(root);
            Console.WriteLine($"TEMP_CLEANUP_FAILED {root}");
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DllGetClassObjectProc(ref Guid rclsid, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DllCanUnloadNowProc();

    [ComImport]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig] int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);
        [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
    }

    [ComImport]
    [Guid("000214e8-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellExtInit
    {
        [PreserveSig] int Initialize(IntPtr pidlFolder, IntPtr pdtobj, IntPtr hkeyProgID);
    }

    [ComImport]
    [Guid("000214e4-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(IntPtr pici);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
    }

    [ComImport]
    [Guid("b63ea76d-1f85-456f-a19c-48159efa858b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppvOut);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CMINVOKECOMMANDINFO
    {
        public uint cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MENUITEMINFOW
    {
        public uint cbSize;
        public uint fMask;
        public uint fType;
        public uint fState;
        public uint wID;
        public IntPtr hSubMenu;
        public IntPtr hbmpChecked;
        public IntPtr hbmpUnchecked;
        public IntPtr dwItemData;
        public IntPtr dwTypeData;
        public uint cch;
        public IntPtr hbmpItem;
    }

    private sealed class MenuNode
    {
        public uint Id;
        public string Text = string.Empty;
        public IntPtr SubMenu;
        public IntPtr Bitmap;
        public List<MenuNode> Children = new();
    }

    private sealed record QueryResult(int Hr, List<MenuNode> Top)
    {
        public bool Succeeded => Hr >= 0;
        public int Count => Hr & 0xFFFF;
    }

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
        _dllDirectory = Path.GetDirectoryName(dll) ?? AppContext.BaseDirectory;
        // Snapshot the real per-user Options key before any redirection, and compare it
        // again after the redirect is removed: the default test run must never change it.
        var realOptionsBefore = SnapshotRealOptions();
        RegistryOverride? registryIsolation = null;
        string? harnessError = null;
        try
        {
            var module = NativeLibrary.Load(dll);
            var getClassObject = Marshal.GetDelegateForFunctionPointer<DllGetClassObjectProc>(
                NativeLibrary.GetExport(module, "DllGetClassObject"));
            var canUnloadNow = Marshal.GetDelegateForFunctionPointer<DllCanUnloadNowProc>(
                NativeLibrary.GetExport(module, "DllCanUnloadNow"));

            // Process-wide HKCU redirection: the shell extension reads and the test writes
            // land in a disposable temporary root. If the redirect cannot be proven, Enter()
            // throws and NO registry-writing test is run. A hard kill can only leave the
            // harmless temporary root key, never test values under the real
            // Software\HelloZip\Options key. A normal exit removes the temp root and only
            // the empty parent keys this run created.
            registryIsolation = RegistryOverride.Enter();

            Run("Factory, interfaces and unload counting", () => FactoryAndInterfaceContract(getClassObject, canUnloadNow));
            Run("Cascaded menu selection rules", () => SelectionRules(getClassObject, cascaded: true));
            Run("Flat menu selection rules", () => SelectionRules(getClassObject, cascaded: false));
            Run("Mask filtering", () => MaskFiltering(getClassObject));
            Run("Opt-in extract and quick-compress verbs", () => OptInExtractAndQuickCompressVerbs(getClassObject));
            Run("Localized titles and icon visibility", () => LocalizedTitlesAndIconVisibility(getClassObject));
            Run("GetCommandString reports titles and validates ids", () => CommandString(getClassObject));
            Run("InvokeCommand rejects invalid ids", () => InvokeValidation(getClassObject));
            Run("Large multi-selection hands paths through --paths-file", () => LargeSelectionPathsFileHandoff(getClassObject));
            Run("Empty selection and CMF_DEFAULTONLY insert nothing", () => EmptyAndDefaultOnly(getClassObject));
        }
        catch (Exception exception)
        {
            harnessError = exception.Message;
            Console.Error.WriteLine("ShellExtension test harness failed: " + exception.Message);
        }
        finally
        {
            registryIsolation?.Dispose();
        }

        // Everything below runs after HKCU has been restored to the real user hive.
        var realOptionsAfter = SnapshotRealOptions();
        if (harnessError is not null)
        {
            _failed++;
            Console.WriteLine("FAIL  Harness aborted before all tests ran: " + harnessError);
        }
        if (!string.Equals(realOptionsBefore, realOptionsAfter, StringComparison.Ordinal))
        {
            _failed++;
            Console.WriteLine("FAIL  Real HKCU\\Software\\HelloZip\\Options changed during the test run");
        }
        else
        {
            Console.WriteLine("Registry isolation: HKCU was redirected to a temp root; real HKCU\\Software\\HelloZip\\Options is unchanged");
        }
        if (registryIsolation is not null)
        {
            if (registryIsolation.CleanupSucceeded && registryIsolation.TempRootRemoved)
            {
                Console.WriteLine("Registry cleanup: HKCU mapping restored; temporary root removed; newly created empty parent keys cleaned (pre-existing parents untouched)");
            }
            else
            {
                _failed++;
                var detail = string.IsNullOrEmpty(registryIsolation.CleanupError) ? "temporary root still exists" : registryIsolation.CleanupError;
                Console.WriteLine("FAIL  Registry cleanup: " + detail);
            }
        }
        if (_cleanupFailures.Count > 0)
        {
            _failed += _cleanupFailures.Count;
            foreach (var path in _cleanupFailures)
                Console.WriteLine("FAIL  temp cleanup failed: " + path);
        }
        Console.WriteLine($"Result: {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void FactoryAndInterfaceContract(DllGetClassObjectProc getClassObject, DllCanUnloadNowProc canUnloadNow)
    {
        foreach (var legacyClsid in new[]
        {
            new Guid("6f2d8c10-3a41-4b9e-9c11-417209551001"),
            new Guid("6f2d8c10-3a41-4b9e-9c11-417209551002"),
            new Guid("6f2d8c10-3a41-4b9e-9c11-417209551003"),
            new Guid("6f2d8c10-3a41-4b9e-9c11-417209551004"),
            new Guid("6f2d8c10-3a41-4b9e-9c11-417209551005"),
            new Guid("6f2d8c10-3a41-4b9e-9c11-417209551006"),
            new Guid("6f2d8c10-3a41-4b9e-9c11-417209551007"),
            new Guid("6f2d8c10-3a41-4b9e-9c11-4172095510ff"),
        })
        {
            var clsid = legacyClsid;
            var iid = IidIUnknown;
            var hr = getClassObject(ref clsid, ref iid, out var pointer);
            Check(hr < 0 && pointer == IntPtr.Zero, $"legacy/unknown CLSID must be rejected: {legacyClsid} hr=0x{hr:X8}");
        }

        Check(canUnloadNow() == 0, "DllCanUnloadNow returns S_OK when no objects exist");
        using (var session = new HandlerSession(getClassObject, IntPtr.Zero))
        {
            Check(canUnloadNow() == 1 /* S_FALSE */, "DllCanUnloadNow returns S_FALSE while a handler is alive");
        }
        Check(canUnloadNow() == 0, "handler release returns DllCanUnloadNow to S_OK");
    }

    private static void SelectionRules(DllGetClassObjectProc getClassObject, bool cascaded)
    {
        using var fixture = new SelectionFixture();
        using var options = UseOptions(cascaded, mask: FlagAll, compressSingle: 0, hideIcons: 1, language: "zh-CN");

        string[] archiveTitles = ["打开压缩包", "测试压缩包", "智能解压", "智能解压到文件夹", "哈希校验"];
        string[] archiveWithCompress = ["打开压缩包", "测试压缩包", "智能解压", "智能解压到文件夹", "新建压缩包", "哈希校验"];
        string[] multiArchive = ["打开压缩包", "测试压缩包", "智能解压", "智能解压到文件夹", "新建压缩包"];
        string[] compressOnly = ["新建压缩包"];
        string[] txtTitles = ["新建压缩包", "哈希校验"];

        CheckSelection(getClassObject, cascaded, [fixture.Zip1], archiveTitles, "single archive");
        CheckSelection(getClassObject, cascaded, [fixture.Zip1, fixture.Zip2], multiArchive, "multiple archives");
        CheckSelection(getClassObject, cascaded, [fixture.Zip1, fixture.Txt], compressOnly, "mixed archive + txt");
        CheckSelection(getClassObject, cascaded, [fixture.Txt], txtTitles, "single txt");
        CheckSelection(getClassObject, cascaded, [fixture.FolderNamedZip], compressOnly, "single folder named .zip");
        CheckSelection(getClassObject, cascaded, [fixture.Zip1, fixture.FolderNamedZip], compressOnly, "archive + folder named .zip");
        CheckSelection(getClassObject, cascaded, [fixture.Txt, fixture.Txt2], ["新建压缩包"], "multiple txt files");

        using (UseOptions(cascaded, mask: FlagAll, compressSingle: 1, hideIcons: 1, language: "zh-CN"))
        {
            CheckSelection(getClassObject, cascaded, [fixture.Zip1], archiveWithCompress, "single archive with CompressSingleArchive");
            CheckSelection(getClassObject, cascaded, [fixture.Zip1, fixture.Zip2], multiArchive, "multiple archives with CompressSingleArchive");
            CheckSelection(getClassObject, cascaded, [fixture.FolderNamedZip], compressOnly, "folder with CompressSingleArchive");
        }
    }

    private static void MaskFiltering(DllGetClassObjectProc getClassObject)
    {
        using var fixture = new SelectionFixture();
        foreach (var cascaded in new[] { true, false })
        {
            using (UseOptions(cascaded, mask: FlagHash, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
            {
                CheckSelection(getClassObject, cascaded, [fixture.Txt], ["哈希校验"], "mask=Hash txt");
                CheckSelection(getClassObject, cascaded, [fixture.Zip1], ["哈希校验"], "mask=Hash archive");
            }
            using (UseOptions(cascaded, mask: FlagCompress | FlagHash, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
            {
                CheckSelection(getClassObject, cascaded, [fixture.Txt], ["新建压缩包", "哈希校验"], "mask=Compress|Hash txt");
            }
            using (UseOptions(cascaded, mask: FlagOpen | FlagHash, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
            {
                CheckSelection(getClassObject, cascaded, [fixture.Zip1], ["打开压缩包", "哈希校验"], "mask=Open|Hash archive");
            }
            using (UseOptions(cascaded, mask: 0, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
            {
                CheckSelection(getClassObject, cascaded, [fixture.Txt], Array.Empty<string>(), "mask=0");
            }
            using (UseOptions(cascaded, mask: FlagOpen, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
            {
                CheckSelection(getClassObject, cascaded, [fixture.Txt], Array.Empty<string>(), "mask=Open with non-archive");
            }
        }
    }

    private static void OptInExtractAndQuickCompressVerbs(DllGetClassObjectProc getClassObject)
    {
        using var fixture = new SelectionFixture();
        foreach (var cascaded in new[] { true, false })
        {
            using (UseOptions(cascaded, mask: FlagAllWithOptIn, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
            {
                CheckSelection(getClassObject, cascaded, [fixture.Zip1],
                    ["打开压缩包", "测试压缩包", "智能解压", "智能解压到文件夹", "解压到此处", "解压到文件夹", "哈希校验"],
                    "opt-in all zh archive");
                CheckSelection(getClassObject, cascaded, [fixture.Txt],
                    ["新建压缩包", "压缩为 .zip", "压缩为 .7z", "哈希校验"],
                    "opt-in all zh txt");
                CheckSelection(getClassObject, cascaded, [fixture.Zip1, fixture.Txt],
                    ["新建压缩包", "压缩为 .zip", "压缩为 .7z"],
                    "opt-in all zh mixed");
                CheckSelection(getClassObject, cascaded, [fixture.FolderNamedZip],
                    ["新建压缩包", "压缩为 .zip", "压缩为 .7z"],
                    "opt-in all zh folder named .zip");
            }
            using (UseOptions(cascaded, mask: FlagAllWithOptIn, compressSingle: 1, hideIcons: 1, language: "en"))
            {
                CheckSelection(getClassObject, cascaded, [fixture.Zip1],
                    ["Open archive", "Test archive", "Smart extract", "Smart extract to folder",
                     "Extract here", "Extract to folder", "New archive", "Compress to .zip", "Compress to .7z", "File hashes"],
                    "opt-in all en single archive + CompressSingleArchive");
                CheckSelection(getClassObject, cascaded, [fixture.Txt],
                    ["New archive", "Compress to .zip", "Compress to .7z", "File hashes"],
                    "opt-in all en txt");
            }
            using (UseOptions(cascaded, mask: FlagExtractHere | FlagExtractToFolder, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
            {
                CheckSelection(getClassObject, cascaded, [fixture.Zip1], ["解压到此处", "解压到文件夹"], "plain extract only archive");
                CheckSelection(getClassObject, cascaded, [fixture.Txt], Array.Empty<string>(), "plain extract only txt");
            }
            using (UseOptions(cascaded, mask: FlagQuickCompressZip | FlagQuickCompress7z, compressSingle: 0, hideIcons: 1, language: "en"))
            {
                CheckSelection(getClassObject, cascaded, [fixture.Txt], ["Compress to .zip", "Compress to .7z"], "quick compress only txt");
                CheckSelection(getClassObject, cascaded, [fixture.Zip1], Array.Empty<string>(), "quick compress hidden on single archive by default");
            }
        }

        // Verify GetCommandString titles for all 4 new verbs in both zh-CN and en.
        using (UseOptions(cascaded: false, mask: FlagExtractHere | FlagExtractToFolder, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
        {
            var data = CreateDataObject(fixture.Zip1);
            try
            {
                using var session = new HandlerSession(getClassObject, data);
                var menu = CreatePopupMenu();
                try
                {
                    var hr = session.Query(menu, 1, 1000, 0);
                    Check(hr >= 0 && (hr & 0xFFFF) == 2, $"zh plain extract query hr=0x{hr:X8}");
                    Equal("解压到此处", ReadCommandString(session, 0, GcsHelpTextW), "zh ExtractHere help text");
                    Equal("解压到文件夹", ReadCommandString(session, 1, GcsHelpTextW), "zh ExtractToFolder help text");
                }
                finally { DestroyMenu(menu); }
            }
            finally { Marshal.Release(data); }
        }
        using (UseOptions(cascaded: false, mask: FlagExtractHere | FlagExtractToFolder, compressSingle: 0, hideIcons: 1, language: "en"))
        {
            var data = CreateDataObject(fixture.Zip1);
            try
            {
                using var session = new HandlerSession(getClassObject, data);
                var menu = CreatePopupMenu();
                try
                {
                    var hr = session.Query(menu, 1, 1000, 0);
                    Check(hr >= 0 && (hr & 0xFFFF) == 2, $"en plain extract query hr=0x{hr:X8}");
                    Equal("Extract here", ReadCommandString(session, 0, GcsHelpTextW), "en ExtractHere help text");
                    Equal("Extract to folder", ReadCommandString(session, 1, GcsHelpTextW), "en ExtractToFolder help text");
                }
                finally { DestroyMenu(menu); }
            }
            finally { Marshal.Release(data); }
        }
        using (UseOptions(cascaded: false, mask: FlagQuickCompressZip | FlagQuickCompress7z, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
        {
            var data = CreateDataObject(fixture.Txt);
            try
            {
                using var session = new HandlerSession(getClassObject, data);
                var menu = CreatePopupMenu();
                try
                {
                    var hr = session.Query(menu, 1, 1000, 0);
                    Check(hr >= 0 && (hr & 0xFFFF) == 2, $"zh quick compress query hr=0x{hr:X8}");
                    Equal("压缩为 .zip", ReadCommandString(session, 0, GcsHelpTextW), "zh QuickCompressZip help text");
                    Equal("压缩为 .7z", ReadCommandString(session, 1, GcsHelpTextW), "zh QuickCompress7z help text");
                }
                finally { DestroyMenu(menu); }
            }
            finally { Marshal.Release(data); }
        }
        using (UseOptions(cascaded: false, mask: FlagQuickCompressZip | FlagQuickCompress7z, compressSingle: 0, hideIcons: 1, language: "en"))
        {
            var data = CreateDataObject(fixture.Txt);
            try
            {
                using var session = new HandlerSession(getClassObject, data);
                var menu = CreatePopupMenu();
                try
                {
                    var hr = session.Query(menu, 1, 1000, 0);
                    Check(hr >= 0 && (hr & 0xFFFF) == 2, $"en quick compress query hr=0x{hr:X8}");
                    Equal("Compress to .zip", ReadCommandString(session, 0, GcsHelpTextW), "en QuickCompressZip help text");
                    Equal("Compress to .7z", ReadCommandString(session, 1, GcsHelpTextW), "en QuickCompress7z help text");
                }
                finally { DestroyMenu(menu); }
            }
            finally { Marshal.Release(data); }
        }

        // idCmdLast - idCmdFirst == 2 allows at most 3 commands when 7 would otherwise match.
        using (UseOptions(cascaded: false, mask: FlagAllWithOptIn, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
        {
            var data = CreateDataObject(fixture.Zip1);
            try
            {
                using var session = new HandlerSession(getClassObject, data);
                var menu = CreatePopupMenu();
                try
                {
                    var hr = session.Query(menu, 1000, 1002, 0);
                    Check(hr >= 0 && (hr & 0xFFFF) == 3, $"truncated idCmdLast-idCmdFirst=2 must emit 3 items, got hr=0x{hr:X8}");
                }
                finally { DestroyMenu(menu); }
            }
            finally { Marshal.Release(data); }
        }

        // Missing ExplorerContextMenuMask registry value must default to the 6 legacy verbs (0x3Fu).
        using (new OptionsScope()
                   .SetDword("CascadedExplorerMenu", 0u)
                   .SetDword("CompressSingleArchive", 0u)
                   .SetDword("HideExplorerMenuIcons", 1u)
                   .SetString("Language", "zh-CN"))
        {
            CheckSelection(getClassObject, cascaded: false, [fixture.Zip1],
                ["打开压缩包", "测试压缩包", "智能解压", "智能解压到文件夹", "哈希校验"],
                "missing mask defaults to 0x3Fu on archive (opt-in verbs hidden)");
            CheckSelection(getClassObject, cascaded: false, [fixture.Txt],
                ["新建压缩包", "哈希校验"],
                "missing mask defaults to 0x3Fu on txt (opt-in verbs hidden)");
        }

        // Isolated DLL InvokeCommand check: every new opt-in verb offset is accepted and attempts
        // to launch HelloZip.exe (returning ERROR_FILE_NOT_FOUND = 0x80070002 with no exe present).
        var isolatedRoot = Path.Combine(Path.GetTempPath(), "HelloZip.ShellExt.OptInInvoke." + Guid.NewGuid().ToString("N"));
        var isolatedDir = Path.Combine(isolatedRoot, "flat");
        Directory.CreateDirectory(isolatedDir);
        try
        {
            var isolatedDll = Path.Combine(isolatedDir, "HelloZip.ShellExtension.dll");
            File.Copy(Path.Combine(_dllDirectory, "HelloZip.ShellExtension.dll"), isolatedDll);
            var isolatedModule = NativeLibrary.Load(isolatedDll);
            try
            {
                var isolatedGetClassObject = Marshal.GetDelegateForFunctionPointer<DllGetClassObjectProc>(
                    NativeLibrary.GetExport(isolatedModule, "DllGetClassObject"));
                using (UseOptions(cascaded: false, mask: FlagExtractHere | FlagExtractToFolder, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
                {
                    var data = CreateDataObject(fixture.Zip1);
                    try
                    {
                        using var session = new HandlerSession(isolatedGetClassObject, data);
                        var menu = CreatePopupMenu();
                        try
                        {
                            var hr = session.Query(menu, 1, 1000, 0);
                            Check(hr >= 0 && (hr & 0xFFFF) == 2, $"isolated plain extract query hr=0x{hr:X8}");
                            Equal(unchecked((int)0x80070002), session.InvokeOffset(0), "ExtractHere offset 0 dispatches LaunchApp");
                            Equal(unchecked((int)0x80070002), session.InvokeOffset(1), "ExtractToFolder offset 1 dispatches LaunchApp");
                        }
                        finally { DestroyMenu(menu); }
                    }
                    finally { Marshal.Release(data); }
                }
                using (UseOptions(cascaded: false, mask: FlagQuickCompressZip | FlagQuickCompress7z, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
                {
                    var data = CreateDataObject(fixture.Txt);
                    try
                    {
                        using var session = new HandlerSession(isolatedGetClassObject, data);
                        var menu = CreatePopupMenu();
                        try
                        {
                            var hr = session.Query(menu, 1, 1000, 0);
                            Check(hr >= 0 && (hr & 0xFFFF) == 2, $"isolated quick compress query hr=0x{hr:X8}");
                            Equal(unchecked((int)0x80070002), session.InvokeOffset(0), "QuickCompressZip offset 0 dispatches LaunchApp");
                            Equal(unchecked((int)0x80070002), session.InvokeOffset(1), "QuickCompress7z offset 1 dispatches LaunchApp");
                        }
                        finally { DestroyMenu(menu); }
                    }
                    finally { Marshal.Release(data); }
                }
            }
            finally
            {
                NativeLibrary.Free(isolatedModule);
            }
        }
        finally
        {
            CleanupOwnedRoot(isolatedRoot);
        }
    }

    private static void LocalizedTitlesAndIconVisibility(DllGetClassObjectProc getClassObject)
    {
        using var fixture = new SelectionFixture();
        var fakeExe = Path.Combine(_dllDirectory, "HelloZip.exe");
        var createdFakeExe = false;
        if (!File.Exists(fakeExe))
        {
            var iconSource = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            File.Copy(File.Exists(iconSource) ? iconSource : Environment.ProcessPath!, fakeExe);
            createdFakeExe = true;
        }
        try
        {
            foreach (var cascaded in new[] { true, false })
            {
                using (UseOptions(cascaded, mask: FlagAll, compressSingle: 0, hideIcons: 1, language: "en"))
                {
                    CheckSelection(getClassObject, cascaded, [fixture.Txt], ["New archive", "File hashes"], "English txt");
                    CheckSelection(getClassObject, cascaded, [fixture.Zip1],
                        ["Open archive", "Test archive", "Smart extract", "Smart extract to folder", "File hashes"], "English archive");
                }
            }

            using (UseOptions(cascaded: true, mask: FlagAll, compressSingle: 0, hideIcons: 0, language: "zh-CN"))
            {
                var data = CreateDataObject(fixture.Txt);
                try
                {
                    var result = Query(getClassObject, data);
                    CheckMenu(result, cascaded: true, ["新建压缩包", "哈希校验"], "icons enabled cascaded");
                    var root = result.Top[0];
                    Check(root.Bitmap != IntPtr.Zero, "cascaded root has a bitmap when icons are enabled");
                    Check(root.Children.All(n => n.Bitmap != IntPtr.Zero), "cascaded children have bitmaps when icons are enabled");
                }
                finally { Marshal.Release(data); }
            }
            using (UseOptions(cascaded: false, mask: FlagAll, compressSingle: 0, hideIcons: 0, language: "zh-CN"))
            {
                var data = CreateDataObject(fixture.Txt);
                try
                {
                    var result = Query(getClassObject, data);
                    CheckMenu(result, cascaded: false, ["新建压缩包", "哈希校验"], "icons enabled flat");
                    Check(result.Top.All(n => n.Bitmap != IntPtr.Zero), "flat items have bitmaps when icons are enabled");
                }
                finally { Marshal.Release(data); }
            }
            using (UseOptions(cascaded: false, mask: FlagAll, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
            {
                var data = CreateDataObject(fixture.Txt);
                try
                {
                    var result = Query(getClassObject, data);
                    CheckMenu(result, cascaded: false, ["新建压缩包", "哈希校验"], "icons hidden flat");
                    Check(result.Top.All(n => n.Bitmap == IntPtr.Zero), "flat items have no bitmap when icons are hidden");
                }
                finally { Marshal.Release(data); }
            }
        }
        finally
        {
            if (createdFakeExe)
            {
                try { File.Delete(fakeExe); } catch { }
            }
        }
    }

    private static void CommandString(DllGetClassObjectProc getClassObject)
    {
        using var fixture = new SelectionFixture();
        using var options = UseOptions(cascaded: false, mask: FlagAll, compressSingle: 0, hideIcons: 1, language: "zh-CN");
        var data = CreateDataObject(fixture.Txt);
        try
        {
            using var session = new HandlerSession(getClassObject, data);
            var menu = CreatePopupMenu();
            Check(menu != IntPtr.Zero, "CreatePopupMenu");
            try
            {
                var hr = session.Query(menu, 1, 1000, 0);
                Check(hr >= 0 && (hr & 0xFFFF) == 2, $"QueryContextMenu for CommandString hr=0x{hr:X8}");
                Check(session.GetCommandString(0, GcsValidateW, IntPtr.Zero, IntPtr.Zero, 0) == 0, "valid id 0 validates");
                Check(session.GetCommandString(1, GcsValidateW, IntPtr.Zero, IntPtr.Zero, 0) == 0, "valid id 1 validates");
                Check(session.GetCommandString(2, GcsValidateW, IntPtr.Zero, IntPtr.Zero, 0) != 0, "out-of-range id rejected");

                Equal("新建压缩包", ReadCommandString(session, 0, GcsHelpTextW), "help text for command 0");
                Equal("哈希校验", ReadCommandString(session, 1, GcsHelpTextW), "help text for command 1");
                Check(session.GetCommandString(0, GcsHelpTextW, IntPtr.Zero, 0, 0) != 0, "null buffer rejected");
            }
            finally
            {
                DestroyMenu(menu);
            }
        }
        finally
        {
            Marshal.Release(data);
        }
    }

    private static void InvokeValidation(DllGetClassObjectProc getClassObject)
    {
        using var fixture = new SelectionFixture();
        using var options = UseOptions(cascaded: false, mask: FlagAll, compressSingle: 0, hideIcons: 1, language: "zh-CN");
        var data = CreateDataObject(fixture.Txt);
        try
        {
            using var session = new HandlerSession(getClassObject, data);
            var menu = CreatePopupMenu();
            try
            {
                var hr = session.Query(menu, 1, 1000, 0);
                Check(hr >= 0 && (hr & 0xFFFF) == 2, $"QueryContextMenu for Invoke hr=0x{hr:X8}");
                Equal(unchecked((int)0x80070057), session.InvokeOffset(99), "out-of-range offset rejected");
                var verb = Marshal.StringToHGlobalAnsi("open");
                try
                {
                    Equal(unchecked((int)0x80070057), session.InvokeVerb(verb), "string verb rejected");
                }
                finally
                {
                    Marshal.FreeHGlobal(verb);
                }
            }
            finally
            {
                DestroyMenu(menu);
            }
        }
        finally
        {
            Marshal.Release(data);
        }

        // Command offset 0 is passed as a null lpVerb (MAKEINTRESOURCEA(0)); it must be
        // accepted as the first visible verb rather than rejected as an invalid argument.
        // Never depend on whether the real test output directory happens to contain
        // HelloZip.exe (that would either skip this regression or launch an app): load an
        // isolated copy of the DLL from a fresh temp tree with no possible sibling/parent
        // HelloZip.exe, then assert that the accepted command reaches CreateProcess and
        // reports the missing executable as HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND).
        var isolatedRoot = Path.Combine(Path.GetTempPath(), "HelloZip.ShellExt.Invoke." + Guid.NewGuid().ToString("N"));
        var isolatedDir = Path.Combine(isolatedRoot, "one", "two");
        Directory.CreateDirectory(isolatedDir);
        try
        {
            var sourceDll = Path.Combine(_dllDirectory, "HelloZip.ShellExtension.dll");
            var isolatedDll = Path.Combine(isolatedDir, "HelloZip.ShellExtension.dll");
            File.Copy(sourceDll, isolatedDll);
            Check(!File.Exists(Path.Combine(isolatedDir, "HelloZip.exe")) &&
                  !File.Exists(Path.Combine(isolatedRoot, "HelloZip.exe")),
                "the isolated invoke fixture must not provide a sibling or versioned-parent HelloZip.exe");
            var isolatedModule = NativeLibrary.Load(isolatedDll);
            try
            {
                var isolatedGetClassObject = Marshal.GetDelegateForFunctionPointer<DllGetClassObjectProc>(
                    NativeLibrary.GetExport(isolatedModule, "DllGetClassObject"));
                var isolatedData = CreateDataObject(fixture.Txt);
                try
                {
                    using var isolatedSession = new HandlerSession(isolatedGetClassObject, isolatedData);
                    var isolatedMenu = CreatePopupMenu();
                    try
                    {
                        var isolatedHr = isolatedSession.Query(isolatedMenu, 1, 1000, 0);
                        Check(isolatedHr >= 0 && (isolatedHr & 0xFFFF) == 2,
                            $"QueryContextMenu for isolated Invoke hr=0x{isolatedHr:X8}");
                        Equal(unchecked((int)0x80070002), isolatedSession.InvokeVerb(IntPtr.Zero),
                            "offset 0 (null lpVerb) is accepted, attempts to launch the isolated sibling app, and reports missing HelloZip.exe as ERROR_FILE_NOT_FOUND");
                    }
                    finally
                    {
                        DestroyMenu(isolatedMenu);
                    }
                }
                finally
                {
                    Marshal.Release(isolatedData);
                }
            }
            finally
            {
                // Unload the isolated DLL before removing the temp tree so its file lock
                // does not leave the fixture directory behind.
                NativeLibrary.Free(isolatedModule);
            }
        }
        finally
        {
            CleanupOwnedRoot(isolatedRoot);
        }
    }

    /// <summary>
    /// SHELL-01/SHELL-03: a 300+ file selection parsed directly from DROPFILES exceeds the
    /// 32,760-character inline command line. LaunchApp must write an hz-paths-*.lst UTF-8
    /// handoff file (one verbatim path per line) and invoke HelloZip.exe with --paths-file.
    /// A sibling copy of a fast-exiting system executable is used as a fake HelloZip.exe so
    /// the test never launches the real app or leaves windows behind.
    /// </summary>
    private static void LargeSelectionPathsFileHandoff(DllGetClassObjectProc getClassObject)
    {
        var isolatedRoot = Path.Combine(Path.GetTempPath(), "HelloZip.ShellExt.Large." + Guid.NewGuid().ToString("N"));
        var isolatedDir = Path.Combine(isolatedRoot, "flat");
        var selectionDir = Path.Combine(isolatedRoot, "selection");
        Directory.CreateDirectory(isolatedDir);
        Directory.CreateDirectory(selectionDir);
        var sourceDll = Path.Combine(_dllDirectory, "HelloZip.ShellExtension.dll");
        var isolatedDll = Path.Combine(isolatedDir, "HelloZip.ShellExtension.dll");
        File.Copy(sourceDll, isolatedDll);
        File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), Path.Combine(isolatedDir, "HelloZip.exe"));
        var paths = new List<string>();
        for (var i = 0; i < 320; i++)
        {
            var name = i switch
            {
                0 => "--leading-" + new string('a', 60) + ".txt",
                1 => "中文路径 " + new string('b', 60) + ".txt",
                2 => "spaces in name " + new string('c', 60) + ".txt",
                _ => $"item-{i:D3}-" + new string('d', 70) + ".txt",
            };
            var full = Path.Combine(selectionDir, name);
            File.WriteAllText(full, "fixture");
            paths.Add(full);
        }
        Check(paths.Sum(p => p.Length + 3) > 30000,
            "the fixture selection must exceed the inline command-line threshold");
        var module = NativeLibrary.Load(isolatedDll);
        try
        {
            var isolatedGetClassObject = Marshal.GetDelegateForFunctionPointer<DllGetClassObjectProc>(
                NativeLibrary.GetExport(module, "DllGetClassObject"));
            using (UseOptions(cascaded: false, mask: FlagAll, compressSingle: 0, hideIcons: 1, language: "zh-CN"))
            {
                // Small selection still uses the inline command line (no temp handoff file).
                var beforeSmall = Directory.EnumerateFiles(Path.GetTempPath(), "hz-paths-*.lst")
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var smallData = CreateDataObject(paths[3]);
                try
                {
                    using var smallSession = new HandlerSession(isolatedGetClassObject, smallData);
                    var smallMenu = CreatePopupMenu();
                    try
                    {
                        var smallQuery = smallSession.Query(smallMenu, 1, 1000, 0);
                        Check(smallQuery >= 0 && (smallQuery & 0xFFFF) == 2,
                            $"single txt should expose Compress+Hash, hr=0x{smallQuery:X8}");
                        Equal(0, smallSession.InvokeOffset(0), "small selection launches inline");
                    }
                    finally
                    {
                        DestroyMenu(smallMenu);
                    }
                }
                finally
                {
                    Marshal.Release(smallData);
                }
                Thread.Sleep(300);
                Check(!Directory.EnumerateFiles(Path.GetTempPath(), "hz-paths-*.lst")
                        .Any(path => !beforeSmall.Contains(path)),
                    "small selection must not create a temp paths-file");

                var beforeLarge = Directory.EnumerateFiles(Path.GetTempPath(), "hz-paths-*.lst")
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var largeData = CreateDataObject(paths.ToArray());
                try
                {
                    using var largeSession = new HandlerSession(isolatedGetClassObject, largeData);
                    var largeMenu = CreatePopupMenu();
                    try
                    {
                        var largeQuery = largeSession.Query(largeMenu, 1, 1000, 0);
                        Check(largeQuery >= 0 && (largeQuery & 0xFFFF) == 1,
                            $"multi txt selection should expose only Compress, hr=0x{largeQuery:X8}, count={largeQuery & 0xFFFF}");
                        Equal(0, largeSession.InvokeOffset(0),
                            "oversized selection must launch via --paths-file instead of failing");
                    }
                    finally
                    {
                        DestroyMenu(largeMenu);
                    }
                }
                finally
                {
                    Marshal.Release(largeData);
                }

                string? listFile = null;
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < deadline && listFile is null)
                {
                    listFile = Directory.EnumerateFiles(Path.GetTempPath(), "hz-paths-*.lst")
                        .FirstOrDefault(path => !beforeLarge.Contains(path));
                    if (listFile is null)
                        Thread.Sleep(20);
                }
                Check(listFile is not null, "oversized launch must create an hz-paths-*.lst handoff file");
                try
                {
                    var isInsideTemp = string.Equals(
                        Path.GetDirectoryName(listFile)!.TrimEnd('\\'),
                        Path.GetTempPath().TrimEnd('\\'),
                        StringComparison.OrdinalIgnoreCase);
                    Check(isInsideTemp, "handoff path list must live directly in the user's temp directory");
                    var listed = File.ReadAllLines(listFile!, new UTF8Encoding(false, true));
                    Check(listed.SequenceEqual(paths),
                        "handoff list must contain every selected path verbatim (including -- prefix, Unicode and spaces)");
                }
                finally
                {
                    if (_currentTestFailed)
                    {
                        Console.WriteLine($"EVIDENCE_FILE={listFile}");
                    }
                    else
                    {
                        try { File.Delete(listFile!); } catch { }
                    }
                }
            }
        }
        finally
        {
            NativeLibrary.Free(module);
            CleanupOwnedRoot(isolatedRoot);
        }
    }

    private static void EmptyAndDefaultOnly(DllGetClassObjectProc getClassObject)
    {
        using var fixture = new SelectionFixture();
        using var options = UseOptions(cascaded: false, mask: FlagAll, compressSingle: 0, hideIcons: 1, language: "zh-CN");

        using (var emptySession = new HandlerSession(getClassObject, IntPtr.Zero))
        {
            var menu = CreatePopupMenu();
            try
            {
                var hr = emptySession.Query(menu, 1, 1000, 0);
                Check(hr == 0 && ReadMenu(menu).Count == 0, "empty selection inserts no items");
            }
            finally { DestroyMenu(menu); }
        }

        var data = CreateDataObject(fixture.Txt);
        try
        {
            using var session = new HandlerSession(getClassObject, data);
            var menu = CreatePopupMenu();
            try
            {
                var hr = session.Query(menu, 1, 1000, CmfDefaultOnly);
                Check(hr == 0 && ReadMenu(menu).Count == 0, "CMF_DEFAULTONLY inserts no items");
            }
            finally { DestroyMenu(menu); }
        }
        finally { Marshal.Release(data); }
    }

    private static void CheckSelection(
        DllGetClassObjectProc getClassObject, bool cascaded, string[] paths, string[] expectedTitles, string context)
    {
        var data = CreateDataObject(paths);
        try
        {
            CheckMenu(Query(getClassObject, data), cascaded, expectedTitles, context);
        }
        finally
        {
            Marshal.Release(data);
        }
    }

    private static QueryResult Query(DllGetClassObjectProc getClassObject, IntPtr dataObject, uint flags = 0)
    {
        using var session = new HandlerSession(getClassObject, dataObject);
        var menu = CreatePopupMenu();
        Check(menu != IntPtr.Zero, "CreatePopupMenu");
        try
        {
            var hr = session.Query(menu, 1, 1000, flags);
            var top = ReadMenu(menu);
            foreach (var node in top)
            {
                if (node.SubMenu != IntPtr.Zero)
                    node.Children = ReadMenu(node.SubMenu);
            }
            return new QueryResult(hr, top);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static void CheckMenu(QueryResult result, bool cascaded, string[] expectedTitles, string context)
    {
        Check(result.Succeeded, $"{context}: QueryContextMenu failed hr=0x{result.Hr:X8}");
        Equal(expectedTitles.Length, result.Count, $"{context}: returned command count");
        if (expectedTitles.Length == 0)
        {
            Equal(0, result.Top.Count, $"{context}: no items are inserted when nothing applies");
            return;
        }
        if (cascaded)
        {
            Equal(1, result.Top.Count, $"{context}: cascaded menu has exactly one root item");
            var root = result.Top[0];
            Equal("HelloZip", root.Text, $"{context}: root title");
            Check(root.SubMenu != IntPtr.Zero, $"{context}: root has a submenu");
            Check(root.Children.Select(n => n.Text).SequenceEqual(expectedTitles),
                $"{context}: submenu titles [{string.Join(",", root.Children.Select(n => n.Text))}]");
            Check(root.Children.All(n => n.SubMenu == IntPtr.Zero), $"{context}: submenu children are leaves");
            Check(root.Children.Select(n => n.Id).SequenceEqual(Enumerable.Range(1, expectedTitles.Length).Select(i => (uint)i)),
                $"{context}: submenu command ids are sequential");
        }
        else
        {
            Equal(expectedTitles.Length, result.Top.Count, $"{context}: flat item count");
            Check(result.Top.Select(n => n.Text).SequenceEqual(expectedTitles),
                $"{context}: flat titles [{string.Join(",", result.Top.Select(n => n.Text))}]");
            Check(result.Top.All(n => n.SubMenu == IntPtr.Zero), $"{context}: flat items are leaves");
            Check(result.Top.Select(n => n.Id).SequenceEqual(Enumerable.Range(1, expectedTitles.Length).Select(i => (uint)i)),
                $"{context}: flat command ids are sequential");
        }
    }

    private static IntPtr CreateDataObject(params string[] paths)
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
            var array = (IShellItemArray)Marshal.GetObjectForIUnknown(arrayPtr);
            Marshal.Release(arrayPtr);
            try
            {
                var bhid = BhidDataObject;
                var iid = IidDataObject;
                var hr = array.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out var dataObjectPtr);
                Check(hr == 0 && dataObjectPtr != IntPtr.Zero, $"BindToHandler(BHID_DataObject) failed: 0x{hr:X8}");
                return dataObjectPtr;
            }
            finally
            {
                Marshal.FinalReleaseComObject(array);
            }
        }
        finally
        {
            foreach (var pidl in pidls)
            {
                if (pidl != IntPtr.Zero)
                    CoTaskMemFree(pidl);
            }
        }
    }

    private static List<MenuNode> ReadMenu(IntPtr menu)
    {
        var count = GetMenuItemCount(menu);
        Check(count >= 0, "GetMenuItemCount failed");
        var nodes = new List<MenuNode>(count);
        for (uint i = 0; i < (uint)count; i++)
        {
            var info = new MENUITEMINFOW
            {
                cbSize = (uint)Marshal.SizeOf<MENUITEMINFOW>(),
                fMask = MiiId | MiiSubMenu | MiiBitmap,
            };
            Check(GetMenuItemInfoW(menu, i, true, ref info), $"GetMenuItemInfoW failed at position {i}");
            var text = new StringBuilder(256);
            var length = GetMenuStringW(menu, i, text, text.Capacity, MfByPosition);
            nodes.Add(new MenuNode
            {
                Id = info.wID,
                Text = length > 0 ? text.ToString() : string.Empty,
                SubMenu = info.hSubMenu,
                Bitmap = info.hbmpItem,
            });
        }
        return nodes;
    }

    private static string ReadCommandString(HandlerSession session, uint id, uint type)
    {
        var buffer = Marshal.AllocHGlobal(512 * 2);
        try
        {
            Marshal.Copy(new byte[512 * 2], 0, buffer, 512 * 2);
            var hr = session.GetCommandString(id, type, IntPtr.Zero, buffer, 512);
            Check(hr == 0, $"GetCommandString id={id} type=0x{type:X} failed hr=0x{hr:X8}");
            return Marshal.PtrToStringUni(buffer) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static OptionsScope UseOptions(bool cascaded, uint mask, uint compressSingle, uint hideIcons, string language)
        => new OptionsScope()
            .SetDword("CascadedExplorerMenu", cascaded ? 1u : 0u)
            .SetDword("ExplorerContextMenuMask", mask)
            .SetDword("CompressSingleArchive", compressSingle)
            .SetDword("HideExplorerMenuIcons", hideIcons)
            .SetString("Language", language);

    private static string SnapshotRealOptions()
    {
        // Only called while no RegistryOverride is active, so this reads the real key.
        using var key = Registry.CurrentUser.OpenSubKey(OptionsKey, false);
        if (key is null)
            return "<absent>";
        var lines = new List<string>();
        foreach (var name in key.GetValueNames().OrderBy(n => n, StringComparer.Ordinal))
        {
            var kind = key.GetValueKind(name);
            var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            var rendered = kind switch
            {
                RegistryValueKind.DWord => Convert.ToUInt32(value, CultureInfo.InvariantCulture).ToString("X8", CultureInfo.InvariantCulture),
                RegistryValueKind.QWord => Convert.ToUInt64(value, CultureInfo.InvariantCulture).ToString("X16", CultureInfo.InvariantCulture),
                RegistryValueKind.Binary => Convert.ToHexString((byte[])value!),
                RegistryValueKind.MultiString => string.Join("|", (string[])value!),
                _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "<null>",
            };
            lines.Add(name + "|" + kind + "|" + rendered);
        }
        return string.Join("\n", lines);
    }

    private static void Run(string name, Action body)
    {
        _currentTestFailed = false;
        _currentEvidence.Clear();
        try
        {
            body();
            _passed++;
            Console.WriteLine("PASS  " + name);
        }
        catch (Exception exception) when (MarkFailed())
        {
            _failed++;
            Console.WriteLine("FAIL  " + name + ": " + exception.Message);
            foreach (var path in _currentEvidence)
                Console.WriteLine($"EVIDENCE_DIR={path}");
        }
        finally
        {
            _currentEvidence.Clear();
            _currentTestFailed = false;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"Assertion failed ({message}): expected '{expected}', got '{actual}'");
    }

    private sealed class HandlerSession : IDisposable
    {
        private readonly object _rcw;
        private readonly IShellExtInit _init;
        private readonly IContextMenu _menu;

        public HandlerSession(DllGetClassObjectProc getClassObject, IntPtr dataObject)
        {
            var clsid = ClsidContextMenu;
            var iid = IidIUnknown;
            var hr = getClassObject(ref clsid, ref iid, out var factoryPtr);
            Check(hr == 0 && factoryPtr != IntPtr.Zero, $"DllGetClassObject(ContextMenu) failed hr=0x{hr:X8}");
            var factory = (IClassFactory)Marshal.GetObjectForIUnknown(factoryPtr);
            Marshal.Release(factoryPtr);
            try
            {
                var unknownIid = IidIUnknown;
                Check(factory.CreateInstance(IntPtr.Zero, ref unknownIid, out var objectPtr) == 0 && objectPtr != IntPtr.Zero,
                    "IClassFactory.CreateInstance failed");
                _rcw = Marshal.GetObjectForIUnknown(objectPtr);
                Marshal.Release(objectPtr);
                _init = (IShellExtInit)_rcw;
                _menu = (IContextMenu)_rcw;
                var initHr = _init.Initialize(IntPtr.Zero, dataObject, IntPtr.Zero);
                Check(initHr == 0, $"IShellExtInit.Initialize failed hr=0x{initHr:X8}");
            }
            finally
            {
                Marshal.FinalReleaseComObject(factory);
            }
        }

        public int Query(IntPtr menu, uint idFirst, uint idLast, uint flags)
            => _menu.QueryContextMenu(menu, 0, idFirst, idLast, flags);

        public int GetCommandString(UIntPtr id, uint type, IntPtr reserved, IntPtr buffer, uint cchMax)
            => _menu.GetCommandString(id, type, reserved, buffer, cchMax);

        public int InvokeOffset(uint offset)
            => InvokeVerb(new IntPtr(offset));

        public int InvokeVerb(IntPtr verb)
        {
            var info = new CMINVOKECOMMANDINFO
            {
                cbSize = (uint)Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                lpVerb = verb,
                nShow = 1,
            };
            var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<CMINVOKECOMMANDINFO>());
            try
            {
                Marshal.StructureToPtr(info, pointer, false);
                return _menu.InvokeCommand(pointer);
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
            }
        }

        public void Dispose()
        {
            Marshal.FinalReleaseComObject(_rcw);
        }
    }

    private sealed class SelectionFixture : IDisposable
    {
        private readonly string _root;

        public string Zip1 { get; }
        public string Zip2 { get; }
        public string Txt { get; }
        public string Txt2 { get; }
        public string FolderNamedZip { get; }

        public SelectionFixture()
        {
            _root = Path.Combine(Path.GetTempPath(), "HelloZip.ShellExt.SelTest." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
            Zip1 = Path.Combine(_root, "one.zip");
            Zip2 = Path.Combine(_root, "two.7z");
            Txt = Path.Combine(_root, "note.txt");
            Txt2 = Path.Combine(_root, "second.txt");
            FolderNamedZip = Path.Combine(_root, "folder.zip");
            File.WriteAllText(Zip1, "stub");
            File.WriteAllText(Zip2, "stub");
            File.WriteAllText(Txt, "hello");
            File.WriteAllText(Txt2, "world");
            Directory.CreateDirectory(FolderNamedZip);
        }

        public void Dispose()
        {
            CleanupOwnedRoot(_root);
        }
    }

    private sealed class OptionsScope : IDisposable
    {
        private readonly Dictionary<string, (bool Exists, object? Value, RegistryValueKind Kind)> _saved = new(StringComparer.OrdinalIgnoreCase);
        private readonly bool _keyExisted;

        public OptionsScope()
        {
            using var key = Registry.CurrentUser.OpenSubKey(OptionsKey, false);
            _keyExisted = key is not null;
        }

        public OptionsScope SetDword(string name, uint value)
        {
            Save(name);
            using var key = Registry.CurrentUser.CreateSubKey(OptionsKey, true);
            key.SetValue(name, value, RegistryValueKind.DWord);
            return this;
        }

        public OptionsScope SetString(string name, string value)
        {
            Save(name);
            using var key = Registry.CurrentUser.CreateSubKey(OptionsKey, true);
            key.SetValue(name, value, RegistryValueKind.String);
            return this;
        }

        private void Save(string name)
        {
            if (_saved.ContainsKey(name))
                return;
            using var key = Registry.CurrentUser.OpenSubKey(OptionsKey, false);
            if (key is null || !key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                _saved[name] = (false, null, RegistryValueKind.Unknown);
                return;
            }
            _saved[name] = (true, key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), key.GetValueKind(name));
        }

        public void Dispose()
        {
            using (var key = Registry.CurrentUser.CreateSubKey(OptionsKey, true))
            {
                foreach (var (name, saved) in _saved)
                {
                    if (saved.Exists)
                        key.SetValue(name, saved.Value!, saved.Kind);
                    else
                        key.DeleteValue(name, false);
                }
            }
            if (!_keyExisted)
            {
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(OptionsKey, false);
                    if (key is not null && key.ValueCount == 0 && key.SubKeyCount == 0)
                        Registry.CurrentUser.DeleteSubKey(OptionsKey, false);
                }
                catch
                {
                    // Best-effort cleanup of the options key created by the test.
                }
            }
        }
    }

    /// <summary>
    /// Process-wide HKCU redirection for the duration of the test run. The real
    /// HKCU\Software\HelloZip\Options key is never written; all test values and the
    /// OptionsScope snapshots/restores operate on a disposable tree under
    /// HKCU\Software\HelloZip\Tests\ShellExtension-&lt;pid&gt;-&lt;guid&gt;. If the process is
    /// killed, only that harmless temporary key can remain (no user option is touched).
    /// </summary>
    private sealed class RegistryOverride : IDisposable
    {
        private const int ErrorFileNotFound = 2;
        private const string ProductParentPath = @"Software\HelloZip";
        private const string TestsParentPath = @"Software\HelloZip\Tests";

        private readonly string _tempPath;
        private readonly IntPtr _tempRoot;
        private readonly bool _productParentExisted;
        private readonly bool _testsParentExisted;
        private bool _active;

        public bool CleanupSucceeded { get; private set; }
        public bool TempRootRemoved { get; private set; }
        public string CleanupError { get; private set; } = string.Empty;

        private RegistryOverride(string tempPath, IntPtr tempRoot, bool productParentExisted, bool testsParentExisted)
        {
            _tempPath = tempPath;
            _tempRoot = tempRoot;
            _productParentExisted = productParentExisted;
            _testsParentExisted = testsParentExisted;
            _active = true;
        }

        public static RegistryOverride Enter()
        {
            // Record the actual pre-state: only parent keys that did not exist before this
            // run (and are empty afterwards) may be removed. User-owned parents are untouched.
            var productParentExisted = RegistryKeyExists(ProductParentPath);
            var testsParentExisted = RegistryKeyExists(TestsParentPath);
            var path = TestsParentPath + @"\ShellExtension-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N");
            var rc = RegCreateKeyExW(new IntPtr(HkeyCurrentUser), path, 0, null, 0, KeyAllAccess, IntPtr.Zero, out var tempRoot, out _);
            if (rc != 0)
                throw new InvalidOperationException($"RegCreateKeyExW failed for the isolated test root (Win32 error {rc}).");
            var overrideRc = RegOverridePredefKey(new IntPtr(HkeyCurrentUser), tempRoot);
            if (overrideRc != 0)
            {
                RegCloseKey(tempRoot);
                var cleanupIssues = CleanupTemporaryRoot(path, productParentExisted, testsParentExisted);
                var message = $"RegOverridePredefKey(HKEY_CURRENT_USER) failed (Win32 error {overrideRc}); refusing to run registry-writing tests against the real user hive.";
                if (cleanupIssues.Count != 0)
                    message += " Cleanup of the just-created temporary key reported: " + string.Join("; ", cleanupIssues);
                throw new InvalidOperationException(message);
            }
            var isolation = new RegistryOverride(path, tempRoot, productParentExisted, testsParentExisted);
            try
            {
                isolation.VerifyRedirect();
                return isolation;
            }
            catch (Exception exception)
            {
                isolation.Dispose();
                // If Registry.CurrentUser had not followed the redirect, the probe could have
                // landed in the real hive; remove only that harmless probe key.
                try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\HelloZip.RegistryIsolationProbe", throwOnMissingSubKey: false); } catch { }
                if (!productParentExisted)
                    RegDeleteKeyW(new IntPtr(HkeyCurrentUser), ProductParentPath);
                var detail = isolation.CleanupSucceeded
                    ? "temporary root removed and HKCU restored"
                    : "cleanup problem: " + isolation.CleanupError;
                throw new InvalidOperationException(exception.Message + " (" + detail + ")", exception);
            }
        }

        private void VerifyRedirect()
        {
            // Prove that Microsoft.Win32.Registry.CurrentUser (used by OptionsScope for
            // writes and restores) follows the process-wide redirect before any test runs.
            using (var probe = Registry.CurrentUser.CreateSubKey(@"Software\HelloZip.RegistryIsolationProbe", writable: true))
            {
                if (probe is null)
                    throw new InvalidOperationException("Could not create the registry redirection probe under Registry.CurrentUser.");
                probe.SetValue("Probe", 1u, RegistryValueKind.DWord);
            }
            var rc = RegOpenKeyExW(_tempRoot, @"Software\HelloZip.RegistryIsolationProbe", 0, KeyRead, out var probeKey);
            if (rc != 0)
                throw new InvalidOperationException($"Registry redirection self-check failed: Registry.CurrentUser did not land under the temporary root (Win32 error {rc}).");
            RegCloseKey(probeKey);
        }

        private static bool RegistryKeyExists(string subKey)
        {
            var rc = RegOpenKeyExW(new IntPtr(HkeyCurrentUser), subKey, 0, KeyRead, out var handle);
            if (rc != 0)
                return false;
            RegCloseKey(handle);
            return true;
        }

        private static List<string> CleanupTemporaryRoot(string path, bool productParentExisted, bool testsParentExisted)
        {
            var issues = new List<string>();
            var treeRc = RegDeleteTreeW(new IntPtr(HkeyCurrentUser), path);
            if (treeRc != 0 && treeRc != ErrorFileNotFound)
                issues.Add($"RegDeleteTreeW('{path}') failed with Win32 error {treeRc}");
            // RegDeleteTreeW removes values/subkeys but does not reliably remove the key
            // itself on every Windows build; delete the now-empty key explicitly.
            var keyRc = RegDeleteKeyW(new IntPtr(HkeyCurrentUser), path);
            if (keyRc != 0 && keyRc != ErrorFileNotFound)
                issues.Add($"RegDeleteKeyW('{path}') failed with Win32 error {keyRc}");
            if (RegistryKeyExists(path))
                issues.Add("temporary test root still exists: " + path);
            // Only parents that did not exist before this run may be removed, and only when
            // empty: RegDeleteKeyW refuses non-empty keys. Existing user keys are never deleted.
            if (!testsParentExisted)
            {
                var parentRc = RegDeleteKeyW(new IntPtr(HkeyCurrentUser), TestsParentPath);
                if (parentRc != 0 && parentRc != ErrorFileNotFound)
                    issues.Add($"newly created '{TestsParentPath}' parent could not be removed (Win32 error {parentRc}); it was not forced");
            }
            if (!productParentExisted && !RegistryKeyExists(TestsParentPath))
            {
                var productRc = RegDeleteKeyW(new IntPtr(HkeyCurrentUser), ProductParentPath);
                if (productRc != 0 && productRc != ErrorFileNotFound)
                    issues.Add($"newly created '{ProductParentPath}' parent could not be removed (Win32 error {productRc}); it was not forced");
            }
            return issues;
        }

        public void Dispose()
        {
            if (!_active)
                return;
            _active = false;
            // Restore the real HKCU mapping first, then remove only the temporary test root.
            var restoreRc = RegOverridePredefKey(new IntPtr(HkeyCurrentUser), IntPtr.Zero);
            RegCloseKey(_tempRoot);
            if (restoreRc != 0)
            {
                // Without a verified restore, path-based deletion through HKEY_CURRENT_USER
                // could hit the redirected view. Report failure instead of guessing.
                TempRootRemoved = false;
                CleanupSucceeded = false;
                CleanupError = $"RegOverridePredefKey restore failed with Win32 error {restoreRc}; the temporary key was not deleted through the un-restored mapping";
                return;
            }
            var issues = CleanupTemporaryRoot(_tempPath, _productParentExisted, _testsParentExisted);
            TempRootRemoved = !RegistryKeyExists(_tempPath);
            CleanupSucceeded = issues.Count == 0 && TempRootRemoved;
            CleanupError = CleanupSucceeded ? string.Empty : string.Join("; ", issues);
            if (!CleanupSucceeded && string.IsNullOrEmpty(CleanupError))
                CleanupError = "temporary test root still exists";
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegCreateKeyExW(
        IntPtr hKey, string lpSubKey, uint reserved, string? lpClass, uint options, int samDesired,
        IntPtr lpSecurityAttributes, out IntPtr phkResult, out uint lpdwDisposition);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegOverridePredefKey(IntPtr hKey, IntPtr hNewKey);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegCloseKey(IntPtr hKey);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegDeleteTreeW(IntPtr hKey, string? lpSubKey);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegDeleteKeyW(IntPtr hKey, string lpSubKey);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegOpenKeyExW(IntPtr hKey, string lpSubKey, uint options, int samDesired, out IntPtr phkResult);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(uint cidl, IntPtr[] rgpidl, out IntPtr ppsiItemArray);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern int GetMenuItemCount(IntPtr hMenu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetMenuStringW(IntPtr hMenu, uint uIDItem, StringBuilder lpString, int cchMax, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMenuItemInfoW(IntPtr hMenu, uint uItem, [MarshalAs(UnmanagedType.Bool)] bool fByPosition, ref MENUITEMINFOW lpmii);
}
