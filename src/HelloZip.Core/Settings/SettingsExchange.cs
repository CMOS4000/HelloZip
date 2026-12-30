using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HelloZip.Core.Utilities;

namespace HelloZip.Core.Settings;

/// <summary>Result of importing a JSON settings document.</summary>
public sealed record SettingsImportResult(
    bool Succeeded,
    HelloZipSettings? Settings,
    string? ErrorMessage);

/// <summary>
/// Safe JSON export/import for non-sensitive HelloZip preferences. Passwords, DPAPI blobs,
/// recent-file history, window placement, and external tool executable paths are intentionally
/// excluded so sharing or importing a preset can never leak secrets or hijack command execution.
/// </summary>
public static class SettingsExchange
{
    public const int SchemaVersion = 1;
    public const long MaxImportBytes = 256 * 1024;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private sealed class SettingsEnvelope
    {
        public int SchemaVersion { get; set; } = SettingsExchange.SchemaVersion;
        public string? Language { get; set; }
        public uint? ThemeMode { get; set; }
        public string? FontFamily { get; set; }
        public uint? FontSizeTenths { get; set; }
        public uint? FileSizeUnit { get; set; }
        public uint? ContextMenuMask { get; set; }
        public uint? ExplorerMenuMask { get; set; }
        public bool? CascadedExplorerMenu { get; set; }
        public bool? HideExplorerMenuIcons { get; set; }
        public bool? SuppressCompressCompletePrompt { get; set; }
        public bool? SuppressExtractCompletePrompt { get; set; }
        public bool? OpenFolderAfterExtract { get; set; }
        public bool? TestArchiveAfterCompress { get; set; }
        public bool? ExcludeThumbsDbOnCompress { get; set; }
        public string? CompressExcludePatterns { get; set; }
        public bool? OneStepExtractCompoundTar { get; set; }
        public uint? OneStepExtractMaxSizeMb { get; set; }
        public bool? AutoEnterSingleRootFolder { get; set; }
        public bool? ExitOnEsc { get; set; }
        public bool? ShowFullPathInTitle { get; set; }
        public bool? RememberRecentFiles { get; set; }
        public uint? DefaultCompressFolderMode { get; set; }
        public string? DefaultCompressFolderPath { get; set; }
        public uint? DefaultCompressLevel { get; set; }
        public bool? ExtractOnOpen { get; set; }
        public bool? DeleteSourceToRecycleBin { get; set; }
        public uint? PropagateZoneId { get; set; }
        public uint? SmartExtractSingleMode { get; set; }
        public uint? SmartExtractMultiMode { get; set; }
        public bool? SmartExtractGroupIntoFolder { get; set; }
        public bool? CompressSingleArchive { get; set; }
        public uint? WorkFolderMode { get; set; }
        public string? WorkFolderPath { get; set; }
        public bool? WorkFolderRemovableOnly { get; set; }
        public bool? ShowRealFileIcons { get; set; }
        public bool? ShowTypeColumn { get; set; }
        public bool? ShowPackedSizeColumn { get; set; }
        public bool? ShowRatioColumn { get; set; }
        public bool? ShowCrcColumn { get; set; }
        public bool? ShowEncryptedColumn { get; set; }
        public bool? ShowAttributesColumn { get; set; }
        public string? ColumnOrder { get; set; }
        public uint? ColumnNameWidth { get; set; }
        public uint? ColumnSizeWidth { get; set; }
        public uint? ColumnModifiedWidth { get; set; }
    }

    public static string ExportToJson(HelloZipSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var s = SettingsStore.Normalize(settings);
        var envelope = new SettingsEnvelope
        {
            SchemaVersion = SchemaVersion,
            Language = s.Language,
            ThemeMode = s.ThemeMode,
            FontFamily = s.FontFamily,
            FontSizeTenths = s.FontSizeTenths,
            FileSizeUnit = s.FileSizeUnit,
            ContextMenuMask = s.ContextMenuMask,
            ExplorerMenuMask = s.ExplorerMenuMask,
            CascadedExplorerMenu = s.CascadedExplorerMenu,
            HideExplorerMenuIcons = s.HideExplorerMenuIcons,
            SuppressCompressCompletePrompt = s.SuppressCompressCompletePrompt,
            SuppressExtractCompletePrompt = s.SuppressExtractCompletePrompt,
            OpenFolderAfterExtract = s.OpenFolderAfterExtract,
            TestArchiveAfterCompress = s.TestArchiveAfterCompress,
            ExcludeThumbsDbOnCompress = s.ExcludeThumbsDbOnCompress,
            CompressExcludePatterns = s.CompressExcludePatterns,
            OneStepExtractCompoundTar = s.OneStepExtractCompoundTar,
            OneStepExtractMaxSizeMb = s.OneStepExtractMaxSizeMb,
            AutoEnterSingleRootFolder = s.AutoEnterSingleRootFolder,
            ExitOnEsc = s.ExitOnEsc,
            ShowFullPathInTitle = s.ShowFullPathInTitle,
            RememberRecentFiles = s.RememberRecentFiles,
            DefaultCompressFolderMode = s.DefaultCompressFolderMode,
            DefaultCompressFolderPath = s.DefaultCompressFolderPath,
            DefaultCompressLevel = s.DefaultCompressLevel,
            ExtractOnOpen = s.ExtractOnOpen,
            DeleteSourceToRecycleBin = s.DeleteSourceToRecycleBin,
            PropagateZoneId = s.PropagateZoneId,
            SmartExtractSingleMode = s.SmartExtractSingleMode,
            SmartExtractMultiMode = s.SmartExtractMultiMode,
            SmartExtractGroupIntoFolder = s.SmartExtractGroupIntoFolder,
            CompressSingleArchive = s.CompressSingleArchive,
            WorkFolderMode = s.WorkFolderMode,
            WorkFolderPath = s.WorkFolderPath,
            WorkFolderRemovableOnly = s.WorkFolderRemovableOnly,
            ShowRealFileIcons = s.ShowRealFileIcons,
            ShowTypeColumn = s.ShowTypeColumn,
            ShowPackedSizeColumn = s.ShowPackedSizeColumn,
            ShowRatioColumn = s.ShowRatioColumn,
            ShowCrcColumn = s.ShowCrcColumn,
            ShowEncryptedColumn = s.ShowEncryptedColumn,
            ShowAttributesColumn = s.ShowAttributesColumn,
            ColumnOrder = s.ColumnOrder,
            ColumnNameWidth = s.ColumnNameWidth,
            ColumnSizeWidth = s.ColumnSizeWidth,
            ColumnModifiedWidth = s.ColumnModifiedWidth,
        };
        return JsonSerializer.Serialize(envelope, SerializerOptions);
    }

    /// <summary>
    /// Merges validated preferences from JSON onto a clone of <paramref name="baseline"/>.
    /// Sensitive fields (external tool paths, recent history, window placement, password book)
    /// are always kept from <paramref name="baseline"/>.
    /// </summary>
    public static SettingsImportResult ImportFromJson(string json, HelloZipSettings baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        if (string.IsNullOrWhiteSpace(json))
            return new SettingsImportResult(false, null, CoreText.L("配置文件内容为空。", "Settings file is empty."));
        if (Encoding.UTF8.GetByteCount(json) > MaxImportBytes)
            return new SettingsImportResult(false, null, CoreText.L("配置文件过大（超过 256 KB 限制）。", "Settings file exceeds the 256 KB size limit."));

        SettingsEnvelope? envelope;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new SettingsImportResult(false, null, CoreText.L("配置文件格式无效：根节点必须是 JSON 对象。", "Invalid settings file: root must be a JSON object."));
            if (!doc.RootElement.TryGetProperty("schemaVersion", out var versionProp) ||
                versionProp.ValueKind != JsonValueKind.Number ||
                !versionProp.TryGetInt32(out var version) ||
                version != SchemaVersion)
            {
                return new SettingsImportResult(false, null, CoreText.L("不支持的配置文件版本。", "Unsupported settings file schema version."));
            }
            envelope = JsonSerializer.Deserialize<SettingsEnvelope>(doc.RootElement.GetRawText(), SerializerOptions);
        }
        catch (JsonException ex)
        {
            return new SettingsImportResult(false, null, CoreText.L($"无法解析配置文件：{ex.Message}", $"Could not parse settings file: {ex.Message}"));
        }
        if (envelope is null)
            return new SettingsImportResult(false, null, CoreText.L("配置文件内容无效。", "Settings file content is invalid."));

        var merged = baseline.Clone();
        if (envelope.Language is not null) merged.Language = envelope.Language;
        if (envelope.ThemeMode is { } tm) merged.ThemeMode = tm;
        if (envelope.FontFamily is not null) merged.FontFamily = envelope.FontFamily;
        if (envelope.FontSizeTenths is { } fs) merged.FontSizeTenths = fs;
        if (envelope.FileSizeUnit is { } fsu) merged.FileSizeUnit = fsu;
        if (envelope.ContextMenuMask is { } cmm) merged.ContextMenuMask = cmm;
        if (envelope.ExplorerMenuMask is { } emm) merged.ExplorerMenuMask = emm;
        if (envelope.CascadedExplorerMenu is { } cem) merged.CascadedExplorerMenu = cem;
        if (envelope.HideExplorerMenuIcons is { } hemi) merged.HideExplorerMenuIcons = hemi;
        if (envelope.SuppressCompressCompletePrompt is { } scc) merged.SuppressCompressCompletePrompt = scc;
        if (envelope.SuppressExtractCompletePrompt is { } sec) merged.SuppressExtractCompletePrompt = sec;
        if (envelope.OpenFolderAfterExtract is { } ofa) merged.OpenFolderAfterExtract = ofa;
        if (envelope.TestArchiveAfterCompress is { } tac) merged.TestArchiveAfterCompress = tac;
        if (envelope.ExcludeThumbsDbOnCompress is { } etd) merged.ExcludeThumbsDbOnCompress = etd;
        if (envelope.CompressExcludePatterns is not null) merged.CompressExcludePatterns = envelope.CompressExcludePatterns;
        if (envelope.OneStepExtractCompoundTar is { } ost) merged.OneStepExtractCompoundTar = ost;
        if (envelope.OneStepExtractMaxSizeMb is { } osm) merged.OneStepExtractMaxSizeMb = osm;
        if (envelope.AutoEnterSingleRootFolder is { } aer) merged.AutoEnterSingleRootFolder = aer;
        if (envelope.ExitOnEsc is { } eoe) merged.ExitOnEsc = eoe;
        if (envelope.ShowFullPathInTitle is { } sfp) merged.ShowFullPathInTitle = sfp;
        if (envelope.RememberRecentFiles is { } rrf) merged.RememberRecentFiles = rrf;
        if (envelope.DefaultCompressFolderMode is { } dcfm) merged.DefaultCompressFolderMode = dcfm;
        if (envelope.DefaultCompressFolderPath is not null) merged.DefaultCompressFolderPath = envelope.DefaultCompressFolderPath;
        if (envelope.DefaultCompressLevel is { } dcl) merged.DefaultCompressLevel = dcl;
        if (envelope.ExtractOnOpen is { } eoo) merged.ExtractOnOpen = eoo;
        if (envelope.DeleteSourceToRecycleBin is { } dsr) merged.DeleteSourceToRecycleBin = dsr;
        if (envelope.PropagateZoneId is { } pz) merged.PropagateZoneId = pz;
        if (envelope.SmartExtractSingleMode is { } ssm) merged.SmartExtractSingleMode = ssm;
        if (envelope.SmartExtractMultiMode is { } smm) merged.SmartExtractMultiMode = smm;
        if (envelope.SmartExtractGroupIntoFolder is { } sg) merged.SmartExtractGroupIntoFolder = sg;
        if (envelope.CompressSingleArchive is { } csa) merged.CompressSingleArchive = csa;
        if (envelope.WorkFolderMode is { } wfm) merged.WorkFolderMode = wfm;
        if (envelope.WorkFolderPath is not null) merged.WorkFolderPath = envelope.WorkFolderPath;
        if (envelope.WorkFolderRemovableOnly is { } wfr) merged.WorkFolderRemovableOnly = wfr;
        if (envelope.ShowRealFileIcons is { } sri) merged.ShowRealFileIcons = sri;
        if (envelope.ShowTypeColumn is { } stc) merged.ShowTypeColumn = stc;
        if (envelope.ShowPackedSizeColumn is { } sps) merged.ShowPackedSizeColumn = sps;
        if (envelope.ShowRatioColumn is { } src) merged.ShowRatioColumn = src;
        if (envelope.ShowCrcColumn is { } scc2) merged.ShowCrcColumn = scc2;
        if (envelope.ShowEncryptedColumn is { } senc) merged.ShowEncryptedColumn = senc;
        if (envelope.ShowAttributesColumn is { } satt) merged.ShowAttributesColumn = satt;
        if (envelope.ColumnOrder is not null) merged.ColumnOrder = envelope.ColumnOrder;
        if (envelope.ColumnNameWidth is { } cnw) merged.ColumnNameWidth = cnw;
        if (envelope.ColumnSizeWidth is { } csw) merged.ColumnSizeWidth = csw;
        if (envelope.ColumnModifiedWidth is { } cmw) merged.ColumnModifiedWidth = cmw;

        return new SettingsImportResult(true, SettingsStore.Normalize(merged), null);
    }

    public static SettingsImportResult ImportFromFile(string filePath, HelloZipSettings baseline)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
                return new SettingsImportResult(false, null, CoreText.L("找不到指定的配置文件。", "Settings file was not found."));
            if (info.Length > MaxImportBytes)
                return new SettingsImportResult(false, null, CoreText.L("配置文件过大（超过 256 KB 限制）。", "Settings file exceeds the 256 KB size limit."));
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            return ImportFromJson(json, baseline);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new SettingsImportResult(false, null, CoreText.L($"无法读取配置文件：{ex.Message}", $"Could not read settings file: {ex.Message}"));
        }
    }
}
