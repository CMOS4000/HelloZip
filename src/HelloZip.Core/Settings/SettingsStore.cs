using System.Globalization;
using HelloZip.Core.Storage;

namespace HelloZip.Core.Settings;

/// <summary>Reads and writes the HKCU\Software\HelloZip schema: FontSettings, FM and Options.</summary>
public sealed class SettingsStore
{
    private readonly IRegistryBackend _backend;
    private readonly string _root;
    private readonly object _sync = new();
    // Normalized settings this store last loaded from / wrote to the backend. SaveDetailed
    // writes only fields that differ from this baseline, so another SettingsStore instance (or
    // process) writing other fields from its own older snapshot is never overwritten.
    private HelloZipSettings? _baseline;

    public SettingsStore(IRegistryBackend backend, string root = HelloZipDefaults.RegistryRoot)
    {
        _backend = backend;
        _root = root.TrimEnd('\\');
    }

    public HelloZipSettings Load()
    {
        lock (_sync)
        {
        var fm = _root + "\\FM";
        var opt = _root + "\\Options";
        var explorerMenuMask = _backend.GetDWord(opt, "ExplorerContextMenuMask");
        if (explorerMenuMask is null)
        {
            // Legacy HelloZip/NanaZip used a differently ordered Options\ContextMenu bitmask.
            var legacyMenuMask = _backend.GetDWord(opt, "ContextMenu");
            explorerMenuMask = legacyMenuMask is { } legacy
                ? MapLegacyExplorerMenuMask(legacy)
                : HelloZipDefaults.DefaultExplorerMenuMask;
        }
        var loaded = new HelloZipSettings
        {
            FontFamily = NormalizeFamily(_backend.GetString(_root + "\\FontSettings", "Family")),
            FontSizeTenths = NormalizeFontSize(_backend.GetDWord(_root + "\\FontSettings", "SizeTenths")),
            FileSizeUnit = NormalizeFileSizeUnit(_backend.GetDWord(fm, "FileSizeUnit")),
            ContextMenuMask = (_backend.GetDWord(fm, "XamlContextMenuMask") ??
                HelloZipDefaults.DefaultContextMenuMask) & HelloZipDefaults.AllContextMenuMask,
            SmartExtractSingleMode = NormalizeSingleMode(_backend.GetDWord(opt, "SmartExtractSingleMode")),
            SmartExtractMultiMode = NormalizeMultiMode(_backend.GetDWord(opt, "SmartExtractMultiMode")),
            SmartExtractLastFolder = _backend.GetString(opt, "SmartExtractLastFolder") ?? string.Empty,
            SmartExtractGroupIntoFolder = (_backend.GetDWord(opt, "SmartExtractGroupIntoFolder") ?? 0) != 0,
            CompressSingleArchive = (_backend.GetDWord(opt, "CompressSingleArchive") ?? 0) != 0,
            // Missing value (fresh install or upgrade from a build before the option existed)
            // keeps the historical, recoverable Recycle Bin behavior. Only an explicit stored 0
            // opts into permanent deletion.
            DeleteSourceToRecycleBin = (_backend.GetDWord(opt, "DeleteSourceToRecycleBin") ?? 1) != 0,

            ShowRealFileIcons = (_backend.GetDWord(fm, "ShowRealFileIcons") ?? 1) != 0,
            ShowTypeColumn = (_backend.GetDWord(fm, "ShowTypeColumn") ?? 0) != 0,
            ShowPackedSizeColumn = (_backend.GetDWord(fm, "ShowPackedSizeColumn") ?? 0) != 0,
            ShowRatioColumn = (_backend.GetDWord(fm, "ShowRatioColumn") ?? 0) != 0,
            ShowCrcColumn = (_backend.GetDWord(fm, "ShowCrcColumn") ?? 0) != 0,
            ShowEncryptedColumn = (_backend.GetDWord(fm, "ShowEncryptedColumn") ?? 0) != 0,
            ShowAttributesColumn = (_backend.GetDWord(fm, "ShowAttributesColumn") ?? 0) != 0,
            ColumnOrder = NormalizeColumnOrder(_backend.GetString(fm, "XamlColumnOrder")),
            ColumnNameWidth = NormalizeColumnWidth(_backend.GetDWord(fm, "XamlColumnNameWidth"), 560, 120),
            ColumnSizeWidth = NormalizeColumnWidth(_backend.GetDWord(fm, "XamlColumnSizeWidth"), 136, 72),
            ColumnModifiedWidth = NormalizeColumnWidth(_backend.GetDWord(fm, "XamlColumnModifiedWidth"), 180, 100),

            ExplorerMenuMask = explorerMenuMask.Value & (uint)ExplorerMenuCommands.All,
            CascadedExplorerMenu = (_backend.GetDWord(opt, "CascadedExplorerMenu") ?? 1) != 0,
            HideExplorerMenuIcons = (_backend.GetDWord(opt, "HideExplorerMenuIcons") ?? 0) != 0,
            SuppressCompressCompletePrompt = (_backend.GetDWord(opt, "SuppressCompressCompletePrompt") ?? 1) != 0,
            SuppressExtractCompletePrompt = (_backend.GetDWord(opt, "SuppressExtractCompletePrompt") ?? 1) != 0,
            OpenFolderAfterExtract = (_backend.GetDWord(opt, "OpenFolderAfterExtract") ?? 0) != 0,
            TestArchiveAfterCompress = (_backend.GetDWord(opt, "TestArchiveAfterCompress") ?? 0) != 0,
            ExcludeThumbsDbOnCompress = (_backend.GetDWord(opt, "ExcludeThumbsDbOnCompress") ?? 0) != 0,
            CompressExcludePatterns = _backend.GetString(opt, "CompressExcludePatterns") ?? string.Empty,
            OneStepExtractCompoundTar = (_backend.GetDWord(opt, "OneStepExtractCompoundTar") ?? 0) != 0,
            OneStepExtractMaxSizeMb = NormalizeOneStepMaxSizeMb(_backend.GetDWord(opt, "OneStepExtractMaxSizeMb")),
            AutoEnterSingleRootFolder = (_backend.GetDWord(opt, "AutoEnterSingleRootFolder") ?? 0) != 0,
            ExitOnEsc = (_backend.GetDWord(opt, "ExitOnEsc") ?? 0) != 0,
            ShowFullPathInTitle = (_backend.GetDWord(opt, "ShowFullPathInTitle") ?? 0) != 0,
            RememberRecentFiles = (_backend.GetDWord(opt, "RememberRecentFiles") ?? 0) != 0,
            RecentFiles = NormalizeRecentFiles(_backend.GetString(opt, "RecentFiles")),
            DefaultCompressFolderMode = NormalizeCompressFolderMode(_backend.GetDWord(opt, "DefaultCompressFolderMode")),
            DefaultCompressFolderPath = _backend.GetString(opt, "DefaultCompressFolderPath") ?? string.Empty,
            LastCompressFolder = _backend.GetString(opt, "LastCompressFolder") ?? string.Empty,
            DefaultCompressLevel = NormalizeDefaultCompressLevel(_backend.GetDWord(opt, "DefaultCompressLevel")),
            ExtractOnOpen = (_backend.GetDWord(opt, "ExtractOnOpen") ?? 0) != 0,
            PropagateZoneId = NormalizeZoneId(
                ReadDWordWithFallback(opt, "PropagateZoneId", opt, "WriteZoneIdExtract")),
            WorkFolderMode = NormalizeWorkFolderMode(
                ReadDWordWithFallback(opt, "WorkFolderMode", opt, "WorkDirType")),
            WorkFolderPath = ReadStringWithFallback(opt, "WorkFolderPath", opt, "WorkDirPath") ?? string.Empty,
            WorkFolderRemovableOnly =
                (ReadDWordWithFallback(opt, "WorkFolderRemovableOnly", opt, "TempRemovableOnly") ?? 0) != 0,
            ViewerPath = ReadStringWithFallback(opt, "ViewerPath", fm, "Viewer") ?? string.Empty,
            EditorPath = ReadStringWithFallback(opt, "EditorPath", fm, "Editor") ?? string.Empty,
            DiffPath = ReadStringWithFallback(opt, "DiffPath", fm, "Diff") ?? string.Empty,
            Language = NormalizeLanguage(
                ReadStringWithFallback(opt, "Language", _root, "Lang")),
            ThemeMode = NormalizeThemeMode(_backend.GetDWord(opt, "ThemeMode")),
            MainWindowLeft = ParsePlacementNumber(_backend.GetString(fm, "MainWindowLeft")),
            MainWindowTop = ParsePlacementNumber(_backend.GetString(fm, "MainWindowTop")),
            MainWindowWidth = ParsePlacementNumber(_backend.GetString(fm, "MainWindowWidth")),
            MainWindowHeight = ParsePlacementNumber(_backend.GetString(fm, "MainWindowHeight")),
            MainWindowIsMaximized = (_backend.GetDWord(fm, "MainWindowIsMaximized") ?? 0) != 0,
        };
        _baseline = Normalize(loaded);
        return loaded;
        }
    }

    public RegistryWriteResult LastSaveResult { get; private set; } = RegistryWriteResult.Ok;

    public bool Save(HelloZipSettings input) => SaveDetailed(input).Succeeded;

    public RegistryWriteResult SaveDetailed(HelloZipSettings input)
    {
        ArgumentNullException.ThrowIfNull(input);
        lock (_sync)
        {
            var s = Normalize(input);
            // Baseline: what this store last loaded from / wrote to the backend. Without one
            // (first save on a fresh store) read and normalize the backend's current values so
            // only fields that really differ from what is already persisted get written.
            HelloZipSettings baseline;
            if (_baseline is not null)
            {
                baseline = _baseline;
            }
            else
            {
                // A failed backend read returns empty/default values rather than throwing. If we
                // took those as a baseline, saving the same defaults would report success without
                // ever attempting a write (and a corrupt profile would look writable). Probe the
                // structured read status first so unreadable/read-only backends fail closed.
                var probe = _backend.ReadDWord(_root + "\\FM", "ShowRealFileIcons");
                if (!probe.Succeeded && probe.Status != RegistryOperationStatus.NotFound)
                {
                    LastSaveResult = RegistryWriteResult.Fail(probe.Status, probe.ErrorMessage);
                    return LastSaveResult;
                }
                baseline = Normalize(Load());
            }
            var font = _root + "\\FontSettings";
            var fm = _root + "\\FM";
            var opt = _root + "\\Options";
            var result = RegistryWriteResult.Ok;
            // Conservative baseline for a partial failure: fields whose write succeeded adopt
            // the new value; failed (or not attempted) fields keep the old baseline value so a
            // later save retries the failed ones and never overwrites fields this save did not
            // actually store.
            var next = baseline.Clone();

            void ApplyString(bool changed, string subKey, string valueName, string value, Action<string> commit)
            {
                if (!changed) return;
                var write = _backend.SetString(subKey, valueName, value);
                if (write.Succeeded) commit(value);
                else if (result.Succeeded) result = write;
            }

            void ApplyDWord(bool changed, string subKey, string valueName, uint value, Action<uint> commit)
            {
                if (!changed) return;
                var write = _backend.SetDWord(subKey, valueName, value);
                if (write.Succeeded) commit(value);
                else if (result.Succeeded) result = write;
            }

            void ApplyDouble(bool changed, string subKey, string valueName, double value, Action<double> commit)
            {
                if (!changed) return;
                var write = _backend.SetString(subKey, valueName, value.ToString("R", CultureInfo.InvariantCulture));
                if (write.Succeeded) commit(value);
                else if (result.Succeeded) result = write;
            }

            ApplyString(!string.Equals(s.FontFamily, baseline.FontFamily, StringComparison.Ordinal),
                font, "Family", s.FontFamily, v => next.FontFamily = v);
            ApplyDWord(s.FontSizeTenths != baseline.FontSizeTenths, font, "SizeTenths", s.FontSizeTenths, v => next.FontSizeTenths = v);
            ApplyDWord(s.FileSizeUnit != baseline.FileSizeUnit, fm, "FileSizeUnit", s.FileSizeUnit, v => next.FileSizeUnit = v);
            ApplyDWord(s.ContextMenuMask != baseline.ContextMenuMask, fm, "XamlContextMenuMask", s.ContextMenuMask, v => next.ContextMenuMask = v);
            ApplyDWord(s.ShowRealFileIcons != baseline.ShowRealFileIcons, fm, "ShowRealFileIcons", s.ShowRealFileIcons ? 1u : 0u, v => next.ShowRealFileIcons = v != 0);
            ApplyDWord(s.ShowTypeColumn != baseline.ShowTypeColumn, fm, "ShowTypeColumn", s.ShowTypeColumn ? 1u : 0u, v => next.ShowTypeColumn = v != 0);
            ApplyDWord(s.ShowPackedSizeColumn != baseline.ShowPackedSizeColumn, fm, "ShowPackedSizeColumn", s.ShowPackedSizeColumn ? 1u : 0u, v => next.ShowPackedSizeColumn = v != 0);
            ApplyDWord(s.ShowRatioColumn != baseline.ShowRatioColumn, fm, "ShowRatioColumn", s.ShowRatioColumn ? 1u : 0u, v => next.ShowRatioColumn = v != 0);
            ApplyDWord(s.ShowCrcColumn != baseline.ShowCrcColumn, fm, "ShowCrcColumn", s.ShowCrcColumn ? 1u : 0u, v => next.ShowCrcColumn = v != 0);
            ApplyDWord(s.ShowEncryptedColumn != baseline.ShowEncryptedColumn, fm, "ShowEncryptedColumn", s.ShowEncryptedColumn ? 1u : 0u, v => next.ShowEncryptedColumn = v != 0);
            ApplyDWord(s.ShowAttributesColumn != baseline.ShowAttributesColumn, fm, "ShowAttributesColumn", s.ShowAttributesColumn ? 1u : 0u, v => next.ShowAttributesColumn = v != 0);
            ApplyString(!string.Equals(s.ColumnOrder, baseline.ColumnOrder, StringComparison.Ordinal), fm, "XamlColumnOrder", s.ColumnOrder, v => next.ColumnOrder = v);
            ApplyDWord(s.ColumnNameWidth != baseline.ColumnNameWidth, fm, "XamlColumnNameWidth", s.ColumnNameWidth, v => next.ColumnNameWidth = v);
            ApplyDWord(s.ColumnSizeWidth != baseline.ColumnSizeWidth, fm, "XamlColumnSizeWidth", s.ColumnSizeWidth, v => next.ColumnSizeWidth = v);
            ApplyDWord(s.ColumnModifiedWidth != baseline.ColumnModifiedWidth, fm, "XamlColumnModifiedWidth", s.ColumnModifiedWidth, v => next.ColumnModifiedWidth = v);

            ApplyDWord(s.CompressSingleArchive != baseline.CompressSingleArchive, opt, "CompressSingleArchive", s.CompressSingleArchive ? 1u : 0u, v => next.CompressSingleArchive = v != 0);
            ApplyDWord(s.DeleteSourceToRecycleBin != baseline.DeleteSourceToRecycleBin, opt, "DeleteSourceToRecycleBin", s.DeleteSourceToRecycleBin ? 1u : 0u, v => next.DeleteSourceToRecycleBin = v != 0);
            ApplyDWord(s.SmartExtractSingleMode != baseline.SmartExtractSingleMode, opt, "SmartExtractSingleMode", s.SmartExtractSingleMode, v => next.SmartExtractSingleMode = v);
            ApplyDWord(s.SmartExtractMultiMode != baseline.SmartExtractMultiMode, opt, "SmartExtractMultiMode", s.SmartExtractMultiMode, v => next.SmartExtractMultiMode = v);
            ApplyDWord(s.SmartExtractGroupIntoFolder != baseline.SmartExtractGroupIntoFolder, opt, "SmartExtractGroupIntoFolder", s.SmartExtractGroupIntoFolder ? 1u : 0u, v => next.SmartExtractGroupIntoFolder = v != 0);
            ApplyString(!string.Equals(s.SmartExtractLastFolder, baseline.SmartExtractLastFolder, StringComparison.Ordinal), opt, "SmartExtractLastFolder", s.SmartExtractLastFolder, v => next.SmartExtractLastFolder = v);
            ApplyDWord(s.ExplorerMenuMask != baseline.ExplorerMenuMask, opt, "ExplorerContextMenuMask", s.ExplorerMenuMask, v => next.ExplorerMenuMask = v);
            ApplyDWord(s.CascadedExplorerMenu != baseline.CascadedExplorerMenu, opt, "CascadedExplorerMenu", s.CascadedExplorerMenu ? 1u : 0u, v => next.CascadedExplorerMenu = v != 0);
            ApplyDWord(s.HideExplorerMenuIcons != baseline.HideExplorerMenuIcons, opt, "HideExplorerMenuIcons", s.HideExplorerMenuIcons ? 1u : 0u, v => next.HideExplorerMenuIcons = v != 0);
            ApplyDWord(s.SuppressCompressCompletePrompt != baseline.SuppressCompressCompletePrompt, opt, "SuppressCompressCompletePrompt", s.SuppressCompressCompletePrompt ? 1u : 0u, v => next.SuppressCompressCompletePrompt = v != 0);
            ApplyDWord(s.SuppressExtractCompletePrompt != baseline.SuppressExtractCompletePrompt, opt, "SuppressExtractCompletePrompt", s.SuppressExtractCompletePrompt ? 1u : 0u, v => next.SuppressExtractCompletePrompt = v != 0);
            ApplyDWord(s.OpenFolderAfterExtract != baseline.OpenFolderAfterExtract, opt, "OpenFolderAfterExtract", s.OpenFolderAfterExtract ? 1u : 0u, v => next.OpenFolderAfterExtract = v != 0);
            ApplyDWord(s.TestArchiveAfterCompress != baseline.TestArchiveAfterCompress, opt, "TestArchiveAfterCompress", s.TestArchiveAfterCompress ? 1u : 0u, v => next.TestArchiveAfterCompress = v != 0);
            ApplyDWord(s.ExcludeThumbsDbOnCompress != baseline.ExcludeThumbsDbOnCompress, opt, "ExcludeThumbsDbOnCompress", s.ExcludeThumbsDbOnCompress ? 1u : 0u, v => next.ExcludeThumbsDbOnCompress = v != 0);
            ApplyString(!string.Equals(s.CompressExcludePatterns, baseline.CompressExcludePatterns, StringComparison.Ordinal), opt, "CompressExcludePatterns", s.CompressExcludePatterns, v => next.CompressExcludePatterns = v);
            ApplyDWord(s.OneStepExtractCompoundTar != baseline.OneStepExtractCompoundTar, opt, "OneStepExtractCompoundTar", s.OneStepExtractCompoundTar ? 1u : 0u, v => next.OneStepExtractCompoundTar = v != 0);
            ApplyDWord(s.OneStepExtractMaxSizeMb != baseline.OneStepExtractMaxSizeMb, opt, "OneStepExtractMaxSizeMb", s.OneStepExtractMaxSizeMb, v => next.OneStepExtractMaxSizeMb = v);
            ApplyDWord(s.AutoEnterSingleRootFolder != baseline.AutoEnterSingleRootFolder, opt, "AutoEnterSingleRootFolder", s.AutoEnterSingleRootFolder ? 1u : 0u, v => next.AutoEnterSingleRootFolder = v != 0);
            ApplyDWord(s.ExitOnEsc != baseline.ExitOnEsc, opt, "ExitOnEsc", s.ExitOnEsc ? 1u : 0u, v => next.ExitOnEsc = v != 0);
            ApplyDWord(s.ShowFullPathInTitle != baseline.ShowFullPathInTitle, opt, "ShowFullPathInTitle", s.ShowFullPathInTitle ? 1u : 0u, v => next.ShowFullPathInTitle = v != 0);
            ApplyDWord(s.RememberRecentFiles != baseline.RememberRecentFiles, opt, "RememberRecentFiles", s.RememberRecentFiles ? 1u : 0u, v => next.RememberRecentFiles = v != 0);
            ApplyString(!string.Equals(s.RecentFiles, baseline.RecentFiles, StringComparison.Ordinal), opt, "RecentFiles", s.RecentFiles, v => next.RecentFiles = v);
            ApplyDWord(s.DefaultCompressFolderMode != baseline.DefaultCompressFolderMode, opt, "DefaultCompressFolderMode", s.DefaultCompressFolderMode, v => next.DefaultCompressFolderMode = v);
            ApplyString(!string.Equals(s.DefaultCompressFolderPath, baseline.DefaultCompressFolderPath, StringComparison.Ordinal), opt, "DefaultCompressFolderPath", s.DefaultCompressFolderPath, v => next.DefaultCompressFolderPath = v);
            ApplyString(!string.Equals(s.LastCompressFolder, baseline.LastCompressFolder, StringComparison.Ordinal), opt, "LastCompressFolder", s.LastCompressFolder, v => next.LastCompressFolder = v);
            ApplyDWord(s.DefaultCompressLevel != baseline.DefaultCompressLevel, opt, "DefaultCompressLevel", s.DefaultCompressLevel, v => next.DefaultCompressLevel = v);
            ApplyDWord(s.ExtractOnOpen != baseline.ExtractOnOpen, opt, "ExtractOnOpen", s.ExtractOnOpen ? 1u : 0u, v => next.ExtractOnOpen = v != 0);
            ApplyDWord(s.PropagateZoneId != baseline.PropagateZoneId, opt, "PropagateZoneId", s.PropagateZoneId, v => next.PropagateZoneId = v);
            ApplyDWord(s.WorkFolderMode != baseline.WorkFolderMode, opt, "WorkFolderMode", s.WorkFolderMode, v => next.WorkFolderMode = v);
            ApplyString(!string.Equals(s.WorkFolderPath, baseline.WorkFolderPath, StringComparison.Ordinal), opt, "WorkFolderPath", s.WorkFolderPath, v => next.WorkFolderPath = v);
            ApplyDWord(s.WorkFolderRemovableOnly != baseline.WorkFolderRemovableOnly, opt, "WorkFolderRemovableOnly", s.WorkFolderRemovableOnly ? 1u : 0u, v => next.WorkFolderRemovableOnly = v != 0);
            ApplyString(!string.Equals(s.ViewerPath, baseline.ViewerPath, StringComparison.Ordinal), opt, "ViewerPath", s.ViewerPath, v => next.ViewerPath = v);
            ApplyString(!string.Equals(s.EditorPath, baseline.EditorPath, StringComparison.Ordinal), opt, "EditorPath", s.EditorPath, v => next.EditorPath = v);
            ApplyString(!string.Equals(s.DiffPath, baseline.DiffPath, StringComparison.Ordinal), opt, "DiffPath", s.DiffPath, v => next.DiffPath = v);
            ApplyString(!string.Equals(s.Language, baseline.Language, StringComparison.Ordinal), opt, "Language", s.Language, v => next.Language = v);
            ApplyDWord(s.ThemeMode != baseline.ThemeMode, opt, "ThemeMode", s.ThemeMode, v => next.ThemeMode = v);

            ApplyDouble(s.MainWindowLeft != baseline.MainWindowLeft, fm, "MainWindowLeft", s.MainWindowLeft, v => next.MainWindowLeft = v);
            ApplyDouble(s.MainWindowTop != baseline.MainWindowTop, fm, "MainWindowTop", s.MainWindowTop, v => next.MainWindowTop = v);
            ApplyDouble(s.MainWindowWidth != baseline.MainWindowWidth, fm, "MainWindowWidth", s.MainWindowWidth, v => next.MainWindowWidth = v);
            ApplyDouble(s.MainWindowHeight != baseline.MainWindowHeight, fm, "MainWindowHeight", s.MainWindowHeight, v => next.MainWindowHeight = v);
            ApplyDWord(s.MainWindowIsMaximized != baseline.MainWindowIsMaximized, fm, "MainWindowIsMaximized", s.MainWindowIsMaximized ? 1u : 0u, v => next.MainWindowIsMaximized = v != 0);

            _baseline = next;
            LastSaveResult = result;
            return result;
        }
    }

    /// <summary>
    /// Maps the legacy Options\ContextMenu bitmask (7-Zip/NanaZip ordering) to the new
    /// ExplorerMenuMask bits. Old Extract/ExtractHere/ExtractHereSmart become SmartExtract,
    /// old ExtractTo becomes SmartExtractToFolder, and old CRC/CascadedCRC become Hash.
    /// </summary>
    public static uint MapLegacyExplorerMenuMask(uint legacyMask)
    {
        const uint oldExtract = 1u << 0;
        const uint oldExtractHere = 1u << 1;
        const uint oldExtractTo = 1u << 2;
        const uint oldSmartExtract = 1u << 3;
        const uint oldTest = 1u << 4;
        const uint oldOpen = 1u << 5;
        const uint oldCompress = 1u << 8;
        const uint oldCrcCascaded = 1u << 30;
        const uint oldCrc = 1u << 31;

        var mapped = 0u;
        if ((legacyMask & oldOpen) != 0)
            mapped |= (uint)ExplorerMenuCommands.Open;
        if ((legacyMask & oldTest) != 0)
            mapped |= (uint)ExplorerMenuCommands.Test;
        if ((legacyMask & (oldExtract | oldExtractHere | oldSmartExtract)) != 0)
            mapped |= (uint)ExplorerMenuCommands.SmartExtract;
        if ((legacyMask & oldExtractTo) != 0)
            mapped |= (uint)ExplorerMenuCommands.SmartExtractToFolder;
        if ((legacyMask & oldCompress) != 0)
            mapped |= (uint)ExplorerMenuCommands.Compress;
        if ((legacyMask & (oldCrc | oldCrcCascaded)) != 0)
            mapped |= (uint)ExplorerMenuCommands.Hash;
        return mapped & (uint)ExplorerMenuCommands.All;
    }

    public static HelloZipSettings Normalize(HelloZipSettings input)
    {
        var r = input.Clone();
        r.FontFamily = NormalizeFamily(r.FontFamily);
        r.FontSizeTenths = NormalizeFontSize(r.FontSizeTenths);
        r.FileSizeUnit = NormalizeFileSizeUnit(r.FileSizeUnit);
        r.ContextMenuMask &= HelloZipDefaults.AllContextMenuMask;
        r.SmartExtractSingleMode = NormalizeSingleMode(r.SmartExtractSingleMode);
        r.SmartExtractMultiMode = NormalizeMultiMode(r.SmartExtractMultiMode);
        r.SmartExtractLastFolder ??= string.Empty;
        r.ColumnOrder = NormalizeColumnOrder(r.ColumnOrder);
        r.ColumnNameWidth = NormalizeColumnWidth(r.ColumnNameWidth, 560, 120);
        r.ColumnSizeWidth = NormalizeColumnWidth(r.ColumnSizeWidth, 136, 72);
        r.ColumnModifiedWidth = NormalizeColumnWidth(r.ColumnModifiedWidth, 180, 100);
        r.ExplorerMenuMask &= (uint)ExplorerMenuCommands.All;
        r.CompressExcludePatterns = (r.CompressExcludePatterns ?? string.Empty).Trim();
        r.OneStepExtractMaxSizeMb = NormalizeOneStepMaxSizeMb(r.OneStepExtractMaxSizeMb);
        r.RecentFiles = NormalizeRecentFiles(r.RecentFiles);
        r.DefaultCompressFolderMode = NormalizeCompressFolderMode(r.DefaultCompressFolderMode);
        r.DefaultCompressFolderPath = (r.DefaultCompressFolderPath ?? string.Empty).Trim();
        r.LastCompressFolder = (r.LastCompressFolder ?? string.Empty).Trim();
        r.DefaultCompressLevel = NormalizeDefaultCompressLevel(r.DefaultCompressLevel);
        r.PropagateZoneId = NormalizeZoneId(r.PropagateZoneId);
        r.WorkFolderMode = NormalizeWorkFolderMode(r.WorkFolderMode);
        r.WorkFolderPath ??= string.Empty;
        r.ViewerPath ??= string.Empty;
        r.EditorPath ??= string.Empty;
        r.DiffPath ??= string.Empty;
        r.Language = NormalizeLanguage(r.Language);
        r.ThemeMode = NormalizeThemeMode(r.ThemeMode);
        r.MainWindowLeft = double.IsFinite(r.MainWindowLeft) ? r.MainWindowLeft : 0;
        r.MainWindowTop = double.IsFinite(r.MainWindowTop) ? r.MainWindowTop : 0;
        r.MainWindowWidth = double.IsFinite(r.MainWindowWidth) && r.MainWindowWidth > 0 && r.MainWindowWidth <= 1_000_000
            ? r.MainWindowWidth
            : 0;
        r.MainWindowHeight = double.IsFinite(r.MainWindowHeight) && r.MainWindowHeight > 0 && r.MainWindowHeight <= 1_000_000
            ? r.MainWindowHeight
            : 0;
        if (r.MainWindowWidth <= 0 || r.MainWindowHeight <= 0)
        {
            r.MainWindowLeft = 0;
            r.MainWindowTop = 0;
            r.MainWindowWidth = 0;
            r.MainWindowHeight = 0;
            r.MainWindowIsMaximized = false;
        }
        return r;
    }

    public static bool SaveColumnWidths(IRegistryBackend backend, uint nameW, uint sizeW, uint modW, string root = HelloZipDefaults.RegistryRoot)
    {
        var fm = root.TrimEnd('\\') + "\\FM";
        return backend.SetDWord(fm, "XamlColumnNameWidth", Math.Clamp(nameW, 120u, 2400u)).Succeeded
             & backend.SetDWord(fm, "XamlColumnSizeWidth", Math.Clamp(sizeW, 72u, 800u)).Succeeded
             & backend.SetDWord(fm, "XamlColumnModifiedWidth", Math.Clamp(modW, 100u, 800u)).Succeeded;
    }

    public static bool SaveColumnOrder(IRegistryBackend backend, string order, string root = HelloZipDefaults.RegistryRoot)
        => backend.SetString(root.TrimEnd('\\') + "\\FM", "XamlColumnOrder", NormalizeColumnOrder(order)).Succeeded;

    public static bool SaveSmartExtractLastFolder(IRegistryBackend backend, string folder, string root = HelloZipDefaults.RegistryRoot)
        => backend.SetString(root.TrimEnd('\\') + "\\Options", "SmartExtractLastFolder", folder ?? string.Empty).Succeeded;

    public static bool SaveLastCompressFolder(IRegistryBackend backend, string folder, string root = HelloZipDefaults.RegistryRoot)
        => backend.SetString(root.TrimEnd('\\') + "\\Options", "LastCompressFolder", (folder ?? string.Empty).Trim()).Succeeded;

    public static IReadOnlyList<string> ParseRecentFiles(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>(20);
        foreach (var line in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Length == 0 || line.Any(char.IsControl))
                continue;
            if (seen.Add(line))
            {
                list.Add(line);
                if (list.Count >= 20)
                    break;
            }
        }
        return list;
    }

    public static string RecordRecentFile(string? raw, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl))
            return NormalizeRecentFiles(raw);
        var existing = ParseRecentFiles(raw).ToList();
        existing.RemoveAll(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
        existing.Insert(0, path);
        if (existing.Count > 20)
            existing.RemoveRange(20, existing.Count - 20);
        return string.Join("\n", existing);
    }

    private static string NormalizeRecentFiles(string? raw)
        => string.Join("\n", ParseRecentFiles(raw));

    private static uint NormalizeCompressFolderMode(uint? mode) => mode is <= 2 ? mode.Value : 0;
    private static uint NormalizeDefaultCompressLevel(uint? level) => level is <= 6 ? level.Value : 0;

    private static string NormalizeFamily(string? family)
    {
        var candidate = (family ?? string.Empty).Trim();
        if (candidate.Length == 0 || candidate.Length >= 32 || candidate[0] == '@' ||
            candidate.Contains(',') || candidate.Any(char.IsControl))
            return HelloZipDefaults.DefaultFontFamily;
        return candidate;
    }

    private static uint NormalizeFontSize(uint? tenths)
        => tenths is >= HelloZipDefaults.MinimumFontSizeTenths and <= HelloZipDefaults.MaximumFontSizeTenths
            ? tenths.Value
            : HelloZipDefaults.DefaultFontSizeTenths;

    private static uint NormalizeFileSizeUnit(uint? unit) => unit is <= 3 ? unit.Value : 0;
    private static uint NormalizeSingleMode(uint? mode) => mode is <= 1 ? mode.Value : 0;
    private static uint NormalizeMultiMode(uint? mode) => mode is <= 2 ? mode.Value : 1;
    private static uint NormalizeZoneId(uint? mode) => mode is <= 2 ? mode.Value : 1;
    private static uint NormalizeOneStepMaxSizeMb(uint? mb) => mb is <= 65536u ? mb.Value : 512u;
    private static uint NormalizeWorkFolderMode(uint? mode) => mode is <= 2 ? mode.Value : 0;
    private static uint NormalizeThemeMode(uint? mode) => mode is <= 2 ? mode.Value : 0;

    private uint? ReadDWordWithFallback(string subKey, string valueName, string legacySubKey, string legacyValueName)
        => _backend.GetDWord(subKey, valueName) ?? _backend.GetDWord(legacySubKey, legacyValueName);

    private string? ReadStringWithFallback(string subKey, string valueName, string legacySubKey, string legacyValueName)
        => _backend.GetString(subKey, valueName) ?? _backend.GetString(legacySubKey, legacyValueName);

    private static uint NormalizeColumnWidth(uint? width, uint fallback, uint min)
        => width is { } w && w >= min && w <= 2400 ? w : fallback;

    private static string NormalizeLanguage(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (value.Length == 0 || value.Length > 16 || value.Any(c => !char.IsLetterOrDigit(c) && c != '-'))
            return string.Empty;
        return value;
    }

    private static double ParsePlacementNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return 0;
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : 0;
    }

    private static string NormalizeColumnOrder(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "0,1,2";
        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var seen = new List<int>();
        foreach (var part in parts)
        {
            // Columns 0..2 are the historical name/size/modified columns; WPF also persists
            // column 3 (the Type column), so a full permutation such as "3,0,1,2" must survive
            // normalize/save/load unchanged. Column 3 stays optional.
            if (part.Length == 1 && part[0] >= '0' && part[0] <= '3')
            {
                var idx = part[0] - '0';
                if (!seen.Contains(idx))
                    seen.Add(idx);
            }
        }
        return seen.Contains(0) ? string.Join(",", seen) : "0,1,2";
    }
}
