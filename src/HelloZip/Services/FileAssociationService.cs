using System.IO;
using System.Runtime.InteropServices;
using HelloZip.Core.Utilities;
using Microsoft.Win32;

namespace HelloZip.Services;

public sealed record FileAssociationBatchResult(
    int AssociatedCount,
    int UnassociatedCount,
    IReadOnlyList<string> ProtectedExtensions,
    IReadOnlyList<string> FailedExtensions,
    string? ErrorMessage);

/// <summary>
/// Manages per-user (<c>HKCU</c>) archive file associations without requiring administrator
/// elevation. Windows 10/11 <c>UserChoice</c> entries are only inspected read-only and never
/// forged or bypassed: extensions already locked to another default app are reported honestly so
/// the user can confirm them in Windows Settings.
/// </summary>
public static class FileAssociationService
{
    private const int ShcneAssocChanged = 0x08000000;
    private const int ShcnfIdList = 0x0000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, int uFlags, nint dwItem1, nint dwItem2);

    public static string? ResolveExecutablePath(string? overridePath = null)
    {
        var candidate = !string.IsNullOrWhiteSpace(overridePath)
            ? overridePath
            : Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate))
            return null;
        return Path.GetFullPath(candidate);
    }

    public static FileAssociationStatus QueryStatus(string extension)
    {
        var entry = FileAssociationCatalog.FindByExtension(extension);
        if (entry is null)
            return new FileAssociationStatus(false, false, null);

        var dotExt = "." + entry.Extension;
        string? userChoice = null;
        string? hkcuProgId = null;
        string? hkcrProgId = null;
        try
        {
            using var choiceKey = Registry.CurrentUser.OpenSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\{dotExt}\UserChoice");
            userChoice = choiceKey?.GetValue("ProgId") as string;
        }
        catch
        {
            // Non-fatal: unreadable UserChoice falls back to HKCU/HKCR class default.
        }
        try
        {
            using var hkcuKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{dotExt}");
            hkcuProgId = hkcuKey?.GetValue(null) as string;
        }
        catch
        {
            // Best effort.
        }
        try
        {
            using var hkcrKey = Registry.ClassesRoot.OpenSubKey(dotExt);
            hkcrProgId = hkcrKey?.GetValue(null) as string;
        }
        catch
        {
            // Best effort.
        }
        return FileAssociationCatalog.EvaluateStatus(userChoice, hkcuProgId, hkcrProgId);
    }

    public static IReadOnlyDictionary<string, FileAssociationStatus> QueryAllStatuses()
    {
        var map = new Dictionary<string, FileAssociationStatus>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in FileAssociationCatalog.Entries)
            map[entry.Extension] = QueryStatus(entry.Extension);
        return map;
    }

    /// <summary>
    /// Ensures HelloZip's ProgIDs, <c>Capabilities\FileAssociations</c>, and
    /// <c>RegisteredApplications\HelloZip</c> exist under <c>HKCU</c> so HelloZip appears cleanly
    /// in Windows Settings → Default Apps.
    /// </summary>
    public static bool EnsureCapabilitiesRegistered(string? exePath, out string? errorMessage)
    {
        errorMessage = null;
        var resolvedExe = ResolveExecutablePath(exePath);
        if (resolvedExe is null)
        {
            errorMessage = LocalizationService.T("Settings.AssocExeMissing", "无法定位 HelloZip.exe 路径。");
            return false;
        }
        var installDir = Path.GetDirectoryName(resolvedExe) ?? AppContext.BaseDirectory;
        var openCommand = $"\"{resolvedExe}\" -- \"%1\"";

        try
        {
            foreach (var (progId, description, iconFile) in FileAssociationCatalog.ProgIds)
            {
                using var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}");
                progKey.SetValue(null, description, RegistryValueKind.String);

                var iconPath = resolvedExe;
                if (!string.IsNullOrEmpty(iconFile))
                {
                    var candidateIcon = Path.Combine(installDir, "icons", iconFile);
                    if (File.Exists(candidateIcon))
                        iconPath = candidateIcon;
                }
                using var iconKey = progKey.CreateSubKey("DefaultIcon");
                iconKey.SetValue(null, $"{iconPath},0", RegistryValueKind.String);

                using var cmdKey = progKey.CreateSubKey(@"shell\open\command");
                cmdKey.SetValue(null, openCommand, RegistryValueKind.String);
            }

            using var capKey = Registry.CurrentUser.CreateSubKey(FileAssociationCatalog.CapabilitiesKeyPath);
            capKey.SetValue("ApplicationName", FileAssociationCatalog.RegisteredAppName, RegistryValueKind.String);
            capKey.SetValue("ApplicationDescription", "HelloZip Modern Archive Manager", RegistryValueKind.String);

            using var assocKey = capKey.CreateSubKey("FileAssociations");
            foreach (var entry in FileAssociationCatalog.Entries)
                assocKey.SetValue("." + entry.Extension, entry.ProgId, RegistryValueKind.String);

            using var regApps = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications");
            regApps.SetValue(
                FileAssociationCatalog.RegisteredAppName,
                FileAssociationCatalog.CapabilitiesKeyPath,
                RegistryValueKind.String);
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public static FileAssociationBatchResult RegisterExtensions(
        IEnumerable<string> extensions,
        string? exePath = null)
    {
        var normalized = FileAssociationCatalog.NormalizeExtensions(extensions);
        if (normalized.Count == 0)
            return new FileAssociationBatchResult(0, 0, [], [], null);

        if (!EnsureCapabilitiesRegistered(exePath, out var capError))
            return new FileAssociationBatchResult(0, 0, [], normalized, capError);

        var associated = 0;
        var protectedList = new List<string>();
        var failed = new List<string>();
        string? firstError = null;
        var changed = false;

        foreach (var ext in normalized)
        {
            var entry = FileAssociationCatalog.FindByExtension(ext)!;
            var dotExt = "." + entry.Extension;
            try
            {
                using (var extKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{dotExt}"))
                {
                    extKey.SetValue(null, entry.ProgId, RegistryValueKind.String);
                    using var openWith = extKey.CreateSubKey("OpenWithProgids");
                    openWith.SetValue(entry.ProgId, string.Empty, RegistryValueKind.String);
                }
                changed = true;

                var status = QueryStatus(entry.Extension);
                if (status.IsAssociated)
                    associated++;
                else if (status.IsOverriddenByUserChoice)
                    protectedList.Add(entry.Extension);
                else
                    failed.Add(entry.Extension);
            }
            catch (Exception ex)
            {
                failed.Add(entry.Extension);
                firstError ??= ex.Message;
            }
        }

        if (changed)
            NotifyShellChanged();

        return new FileAssociationBatchResult(associated, 0, protectedList, failed, firstError);
    }

    public static FileAssociationBatchResult UnregisterExtensions(IEnumerable<string> extensions)
    {
        var normalized = FileAssociationCatalog.NormalizeExtensions(extensions);
        if (normalized.Count == 0)
            return new FileAssociationBatchResult(0, 0, [], [], null);

        var unassociated = 0;
        var protectedList = new List<string>();
        var failed = new List<string>();
        string? firstError = null;
        var changed = false;

        foreach (var ext in normalized)
        {
            var entry = FileAssociationCatalog.FindByExtension(ext)!;
            var dotExt = "." + entry.Extension;
            try
            {
                using (var extKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{dotExt}", writable: true))
                {
                    if (extKey is not null)
                    {
                        var current = extKey.GetValue(null) as string;
                        if (FileAssociationCatalog.IsHelloZipProgId(current))
                        {
                            extKey.DeleteValue(string.Empty, throwOnMissingValue: false);
                            changed = true;
                        }
                        using var openWith = extKey.OpenSubKey("OpenWithProgids", writable: true);
                        if (openWith?.GetValue(entry.ProgId) is not null)
                        {
                            openWith.DeleteValue(entry.ProgId, throwOnMissingValue: false);
                            changed = true;
                        }
                    }
                }

                var status = QueryStatus(entry.Extension);
                if (!status.IsAssociated)
                    unassociated++;
                else if (status.IsOverriddenByUserChoice)
                    protectedList.Add(entry.Extension);
            }
            catch (Exception ex)
            {
                failed.Add(entry.Extension);
                firstError ??= ex.Message;
            }
        }

        if (changed)
            NotifyShellChanged();

        return new FileAssociationBatchResult(0, unassociated, protectedList, failed, firstError);
    }

    public static FileAssociationBatchResult RegisterCommon(string? exePath = null)
        => RegisterExtensions(FileAssociationCatalog.CommonExtensions, exePath);

    public static FileAssociationBatchResult RegisterAll(string? exePath = null)
        => RegisterExtensions(FileAssociationCatalog.Entries.Select(e => e.Extension), exePath);

    public static FileAssociationBatchResult UnregisterAll()
        => UnregisterExtensions(FileAssociationCatalog.Entries.Select(e => e.Extension));

    public static FileAssociationBatchResult SetAssociated(string extension, bool associated, string? exePath = null)
        => associated
            ? RegisterExtensions([extension], exePath)
            : UnregisterExtensions([extension]);

    public static void NotifyShellChanged()
    {
        try
        {
            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, 0, 0);
        }
        catch
        {
            // Non-fatal shell refresh hint.
        }
    }
}
