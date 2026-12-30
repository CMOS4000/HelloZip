using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HelloZip.Core.Utilities;

namespace HelloZip.Core.Settings;

/// <summary>Result of importing a JSON settings document.</summary>
public sealed record SettingsImportResult(
    bool Succeeded,
    HelloZipSettings? Settings,
    string? ErrorMessage,
    IReadOnlyList<string>? SkippedKeys = null);

/// <summary>
/// Safe JSON export/import for non-sensitive HelloZip preferences. Passwords, DPAPI blobs,
/// recent-file history, window placement, and external tool executable paths are intentionally
/// excluded so sharing or importing a preset can never leak secrets or hijack command execution.
/// </summary>
public static class SettingsExchange
{
    public const int SchemaVersion = 1;
    public const long MaxImportBytes = 256 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static readonly HashSet<string> KnownPropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "schemaVersion",
        "language", "themeMode", "fontFamily", "fontSizeTenths", "fileSizeUnit",
        "contextMenuMask", "explorerMenuMask", "cascadedExplorerMenu", "hideExplorerMenuIcons",
        "suppressCompressCompletePrompt", "suppressExtractCompletePrompt",
        "openFolderAfterExtract", "testArchiveAfterCompress",
        "excludeThumbsDbOnCompress", "compressExcludePatterns",
        "oneStepExtractCompoundTar", "oneStepExtractMaxSizeMb",
        "autoEnterSingleRootFolder", "exitOnEsc", "showFullPathInTitle", "rememberRecentFiles",
        "defaultCompressFolderMode", "defaultCompressFolderPath", "defaultCompressLevel",
        "extractOnOpen", "deleteSourceToRecycleBin", "propagateZoneId",
        "smartExtractSingleMode", "smartExtractMultiMode", "smartExtractGroupIntoFolder",
        "compressSingleArchive", "workFolderMode", "workFolderPath", "workFolderRemovableOnly",
        "showRealFileIcons", "showTypeColumn", "showPackedSizeColumn", "showRatioColumn",
        "showCrcColumn", "showEncryptedColumn", "showAttributesColumn",
        "columnOrder", "columnNameWidth", "columnSizeWidth", "columnModifiedWidth",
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
    /// are always kept from <paramref name="baseline"/>. Rejects duplicate keys, invalid UTF-8,
    /// UNC/device folder paths, and out-of-range enum/numeric values (fail-closed).
    /// </summary>
    public static SettingsImportResult ImportFromJson(string json, HelloZipSettings baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        if (string.IsNullOrWhiteSpace(json))
            return new SettingsImportResult(false, null, CoreText.L("配置文件内容为空。", "Settings file is empty."));
        if (Encoding.UTF8.GetByteCount(json) > MaxImportBytes)
            return new SettingsImportResult(false, null, CoreText.L("配置文件过大（超过 256 KB 限制）。", "Settings file exceeds the 256 KB size limit."));

        SettingsEnvelope? envelope;
        var skippedKeys = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new SettingsImportResult(false, null, CoreText.L("配置文件格式无效：根节点必须是 JSON 对象。", "Invalid settings file: root must be a JSON object."));

            // Detect duplicate keys (case-insensitive) and collect unknown/excluded keys.
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            JsonProperty? schemaVersionProp = null;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!seenKeys.Add(prop.Name))
                    return new SettingsImportResult(false, null, CoreText.L($"配置文件包含重复字段：{prop.Name}。", $"Settings file contains duplicate key: {prop.Name}."));
                if (string.Equals(prop.Name, "schemaVersion", StringComparison.OrdinalIgnoreCase))
                    schemaVersionProp = prop;
                else if (!KnownPropertyNames.Contains(prop.Name))
                    skippedKeys.Add(prop.Name);
            }

            if (schemaVersionProp is not { } versionProp ||
                versionProp.Value.ValueKind != JsonValueKind.Number ||
                !versionProp.Value.TryGetInt32(out var version) ||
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

        // Validate enums, ranges, and reject remote UNC/device paths (fail-closed).
        if (ValidateEnvelope(envelope) is { } validationError)
            return new SettingsImportResult(false, null, validationError);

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

        return new SettingsImportResult(
            true,
            SettingsStore.Normalize(merged),
            null,
            skippedKeys.Count > 0 ? skippedKeys : null);
    }

    public static SettingsImportResult ImportFromFile(string filePath, HelloZipSettings baseline)
    {
        try
        {
            // Single handle, bounded read: existence check, size limit, and decode share one
            // stream, and FileShare.Read blocks writers while it is held.
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxImportBytes)
                return new SettingsImportResult(false, null, CoreText.L("配置文件过大（超过 256 KB 限制）。", "Settings file exceeds the 256 KB size limit."));
            var expectedLength = checked((int)stream.Length);
            var bytes = new byte[expectedLength];
            var readTotal = 0;
            while (readTotal < expectedLength)
            {
                var read = stream.Read(bytes, readTotal, expectedLength - readTotal);
                if (read == 0)
                    break;
                readTotal += read;
            }
            if (readTotal == expectedLength)
            {
                var probe = new byte[1];
                if (stream.Read(probe, 0, 1) > 0)
                    return new SettingsImportResult(false, null, CoreText.L("配置文件过大（超过 256 KB 限制）。", "Settings file exceeds the 256 KB size limit."));
            }
            // Strip UTF-8 BOM if present, then decode with strict UTF-8 validation.
            var start = readTotal >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            var json = StrictUtf8.GetString(bytes, start, readTotal - start);
            return ImportFromJson(json, baseline);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new SettingsImportResult(false, null, CoreText.L("找不到指定的配置文件。", "Settings file was not found."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new SettingsImportResult(false, null, CoreText.L($"无法读取配置文件：{ex.Message}", $"Could not read settings file: {ex.Message}"));
        }
    }

    private static string? ValidateEnvelope(SettingsEnvelope e)
    {
        if (IsRemoteOrDevicePath(e.WorkFolderPath))
            return CoreText.L("配置文件中的工作文件夹路径不允许为网络 UNC 或设备路径。", "Work folder path in settings file must not be a UNC or device path.");
        if (IsRemoteOrDevicePath(e.DefaultCompressFolderPath))
            return CoreText.L("配置文件中的默认压缩保存文件夹路径不允许为网络 UNC 或设备路径。", "Default compress folder path in settings file must not be a UNC or device path.");
        if (e.ThemeMode is > 2)
            return CoreText.L("配置文件中的 themeMode 值无效。", "Invalid themeMode value in settings file.");
        if (e.FileSizeUnit is > 3)
            return CoreText.L("配置文件中的 fileSizeUnit 值无效。", "Invalid fileSizeUnit value in settings file.");
        if (e.FontSizeTenths is { } fs && (fs < HelloZipDefaults.MinimumFontSizeTenths || fs > HelloZipDefaults.MaximumFontSizeTenths))
            return CoreText.L("配置文件中的 fontSizeTenths 超出允许范围。", "fontSizeTenths in settings file is out of range.");
        if (e.DefaultCompressFolderMode is > 2)
            return CoreText.L("配置文件中的 defaultCompressFolderMode 值无效。", "Invalid defaultCompressFolderMode value in settings file.");
        if (e.DefaultCompressLevel is > 6)
            return CoreText.L("配置文件中的 defaultCompressLevel 值无效。", "Invalid defaultCompressLevel value in settings file.");
        if (e.PropagateZoneId is > 2)
            return CoreText.L("配置文件中的 propagateZoneId 值无效。", "Invalid propagateZoneId value in settings file.");
        if (e.WorkFolderMode is > 2)
            return CoreText.L("配置文件中的 workFolderMode 值无效。", "Invalid workFolderMode value in settings file.");
        if (e.SmartExtractSingleMode is > 1)
            return CoreText.L("配置文件中的 smartExtractSingleMode 值无效。", "Invalid smartExtractSingleMode value in settings file.");
        if (e.SmartExtractMultiMode is > 2)
            return CoreText.L("配置文件中的 smartExtractMultiMode 值无效。", "Invalid smartExtractMultiMode value in settings file.");
        if (e.OneStepExtractMaxSizeMb is > 65536u)
            return CoreText.L("配置文件中的 oneStepExtractMaxSizeMb 超出允许范围。", "oneStepExtractMaxSizeMb in settings file is out of range.");
        if (e.Language is { } lang && lang.Length > 0 &&
            (lang.Length > 16 || lang.Any(c => !char.IsLetterOrDigit(c) && c != '-')))
            return CoreText.L("配置文件中的 language 值无效。", "Invalid language value in settings file.");
        return null;
    }

    private static bool IsRemoteOrDevicePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        var trimmed = raw.Trim();
        return trimmed.Length >= 2 &&
               (trimmed[0] == '\\' || trimmed[0] == '/') &&
               (trimmed[1] == '\\' || trimmed[1] == '/');
    }
}
