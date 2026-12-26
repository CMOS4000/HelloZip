using HelloZip.Core.Storage;

namespace HelloZip.Core.Settings;

/// <summary>Reads and writes the HKCU\Software\HelloZip schema: FontSettings, FM and Options.</summary>
public sealed class SettingsStore
{
    private readonly IRegistryBackend _backend;
    private readonly string _root;

    public SettingsStore(IRegistryBackend backend, string root = HelloZipDefaults.RegistryRoot)
    {
        _backend = backend;
        _root = root.TrimEnd('\\');
    }

    public HelloZipSettings Load()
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
        return new HelloZipSettings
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
            ColumnOrder = NormalizeColumnOrder(_backend.GetString(fm, "XamlColumnOrder")),
            ColumnNameWidth = NormalizeColumnWidth(_backend.GetDWord(fm, "XamlColumnNameWidth"), 560, 120),
            ColumnSizeWidth = NormalizeColumnWidth(_backend.GetDWord(fm, "XamlColumnSizeWidth"), 136, 72),
            ColumnModifiedWidth = NormalizeColumnWidth(_backend.GetDWord(fm, "XamlColumnModifiedWidth"), 180, 100),

            ExplorerMenuMask = explorerMenuMask.Value & (uint)ExplorerMenuCommands.All,
            CascadedExplorerMenu = (_backend.GetDWord(opt, "CascadedExplorerMenu") ?? 1) != 0,
            HideExplorerMenuIcons = (_backend.GetDWord(opt, "HideExplorerMenuIcons") ?? 0) != 0,
            SuppressCompressCompletePrompt = (_backend.GetDWord(opt, "SuppressCompressCompletePrompt") ?? 1) != 0,
            SuppressExtractCompletePrompt = (_backend.GetDWord(opt, "SuppressExtractCompletePrompt") ?? 1) != 0,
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
        };
    }

    public RegistryWriteResult LastSaveResult { get; private set; } = RegistryWriteResult.Ok;

    public bool Save(HelloZipSettings input) => SaveDetailed(input).Succeeded;

    public RegistryWriteResult SaveDetailed(HelloZipSettings input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var s = Normalize(input);
        var fm = _root + "\\FM";
        var opt = _root + "\\Options";
        var result = RegistryWriteResult.Ok;
        void Apply(RegistryWriteResult write)
        {
            if (result.Succeeded && !write.Succeeded)
                result = write;
        }
        Apply(_backend.SetString(_root + "\\FontSettings", "Family", s.FontFamily));
        Apply(_backend.SetDWord(_root + "\\FontSettings", "SizeTenths", s.FontSizeTenths));
        Apply(_backend.SetDWord(fm, "FileSizeUnit", s.FileSizeUnit));
        Apply(_backend.SetDWord(fm, "XamlContextMenuMask", s.ContextMenuMask));
        Apply(_backend.SetDWord(fm, "ShowRealFileIcons", s.ShowRealFileIcons ? 1u : 0u));
        Apply(_backend.SetDWord(fm, "ShowTypeColumn", s.ShowTypeColumn ? 1u : 0u));
        Apply(_backend.SetString(fm, "XamlColumnOrder", s.ColumnOrder));
        Apply(_backend.SetDWord(fm, "XamlColumnNameWidth", s.ColumnNameWidth));
        Apply(_backend.SetDWord(fm, "XamlColumnSizeWidth", s.ColumnSizeWidth));
        Apply(_backend.SetDWord(fm, "XamlColumnModifiedWidth", s.ColumnModifiedWidth));

        Apply(_backend.SetDWord(opt, "CompressSingleArchive", s.CompressSingleArchive ? 1u : 0u));
        Apply(_backend.SetDWord(opt, "DeleteSourceToRecycleBin", s.DeleteSourceToRecycleBin ? 1u : 0u));
        Apply(_backend.SetDWord(opt, "SmartExtractSingleMode", s.SmartExtractSingleMode));
        Apply(_backend.SetDWord(opt, "SmartExtractMultiMode", s.SmartExtractMultiMode));
        Apply(_backend.SetDWord(opt, "SmartExtractGroupIntoFolder", s.SmartExtractGroupIntoFolder ? 1u : 0u));
        Apply(_backend.SetString(opt, "SmartExtractLastFolder", s.SmartExtractLastFolder));
        Apply(_backend.SetDWord(opt, "ExplorerContextMenuMask", s.ExplorerMenuMask));
        Apply(_backend.SetDWord(opt, "CascadedExplorerMenu", s.CascadedExplorerMenu ? 1u : 0u));
        Apply(_backend.SetDWord(opt, "HideExplorerMenuIcons", s.HideExplorerMenuIcons ? 1u : 0u));
        Apply(_backend.SetDWord(opt, "SuppressCompressCompletePrompt", s.SuppressCompressCompletePrompt ? 1u : 0u));
        Apply(_backend.SetDWord(opt, "SuppressExtractCompletePrompt", s.SuppressExtractCompletePrompt ? 1u : 0u));
        Apply(_backend.SetDWord(opt, "ExtractOnOpen", s.ExtractOnOpen ? 1u : 0u));
        Apply(_backend.SetDWord(opt, "PropagateZoneId", s.PropagateZoneId));
        Apply(_backend.SetDWord(opt, "WorkFolderMode", s.WorkFolderMode));
        Apply(_backend.SetString(opt, "WorkFolderPath", s.WorkFolderPath));
        Apply(_backend.SetDWord(opt, "WorkFolderRemovableOnly", s.WorkFolderRemovableOnly ? 1u : 0u));
        Apply(_backend.SetString(opt, "ViewerPath", s.ViewerPath));
        Apply(_backend.SetString(opt, "EditorPath", s.EditorPath));
        Apply(_backend.SetString(opt, "DiffPath", s.DiffPath));
        Apply(_backend.SetString(opt, "Language", s.Language));
        LastSaveResult = result;
        return result;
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
        r.PropagateZoneId = NormalizeZoneId(r.PropagateZoneId);
        r.WorkFolderMode = NormalizeWorkFolderMode(r.WorkFolderMode);
        r.WorkFolderPath ??= string.Empty;
        r.ViewerPath ??= string.Empty;
        r.EditorPath ??= string.Empty;
        r.DiffPath ??= string.Empty;
        r.Language = NormalizeLanguage(r.Language);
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
    private static uint NormalizeWorkFolderMode(uint? mode) => mode is <= 2 ? mode.Value : 0;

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

    private static string NormalizeColumnOrder(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "0,1,2";
        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var seen = new List<int>();
        foreach (var part in parts)
        {
            if (part.Length == 1 && part[0] >= '0' && part[0] <= '2')
            {
                var idx = part[0] - '0';
                if (!seen.Contains(idx))
                    seen.Add(idx);
            }
        }
        return seen.Contains(0) ? string.Join(",", seen) : "0,1,2";
    }
}
