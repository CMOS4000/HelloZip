namespace HelloZip.Core.Settings;

[Flags]
public enum ContextMenuCommands : uint
{
    None = 0,
    Open = 1u << 0,
    Rename = 1u << 1,
    Delete = 1u << 2,
    Copy = 1u << 3,
    Cut = 1u << 4,
    Paste = 1u << 5,
    NewFolder = 1u << 6,
    NewFile = 1u << 7,
    AddToArchive = 1u << 8,
    Extract = 1u << 9,
    ExtractHere = 1u << 10,
    TestArchive = 1u << 11,
    CopyTo = 1u << 12,
    MoveTo = 1u << 13,
    Hash = 1u << 14,
    View = 1u << 15,
    MoreCommands = 1u << 16,
    Properties = 1u << 17,
}

[Flags]
public enum ExplorerMenuCommands : uint
{
    None = 0,
    Open = 1u << 0,
    Test = 1u << 1,
    SmartExtract = 1u << 2,
    SmartExtractToFolder = 1u << 3,
    Compress = 1u << 4,
    Hash = 1u << 5,
    ExtractHere = 1u << 6,
    ExtractToFolder = 1u << 7,
    QuickCompressZip = 1u << 8,
    QuickCompress7z = 1u << 9,
    DefaultMask = 0x3Fu,
    All = 0x3FFu,
}

public sealed record ContextMenuCommandItem(
    ContextMenuCommands Flag,
    string Key,
    string DefaultLabelZhHans,
    string DefaultLabelEn);

public static class HelloZipDefaults
{
    public const string RegistryRoot = "Software\\HelloZip";
    public const string DefaultFontFamily = "Segoe UI";
    public const uint DefaultFontSizeTenths = 100;
    public const uint MinimumFontSizeTenths = 60;
    public const uint MaximumFontSizeTenths = 320;
    public const uint DefaultFileSizeUnit = 1; // KB

    public const uint AllContextMenuMask = 0x0003FFFFu;
    public const uint DefaultContextMenuMask = AllContextMenuMask &
        ~((uint)ContextMenuCommands.NewFile |
          (uint)ContextMenuCommands.CopyTo |
          (uint)ContextMenuCommands.MoveTo |
          (uint)ContextMenuCommands.View);

    public const uint DefaultExplorerMenuMask = (uint)ExplorerMenuCommands.DefaultMask;

    public static IReadOnlyList<ContextMenuCommandItem> ContextMenuCatalog { get; } =
    [
        new(ContextMenuCommands.Open, "open", "打开", "Open"),
        new(ContextMenuCommands.Rename, "rename", "重命名", "Rename"),
        new(ContextMenuCommands.Delete, "delete", "删除", "Delete"),
        new(ContextMenuCommands.Copy, "copy", "复制", "Copy"),
        new(ContextMenuCommands.Cut, "cut", "剪切", "Cut"),
        new(ContextMenuCommands.Paste, "paste", "粘贴", "Paste"),
        new(ContextMenuCommands.NewFolder, "newfolder", "新建文件夹", "New folder"),
        new(ContextMenuCommands.AddToArchive, "addtoarchive", "添加到压缩包...", "Add to archive..."),
        new(ContextMenuCommands.Extract, "extract", "解压到...", "Extract to..."),
        new(ContextMenuCommands.ExtractHere, "extracthere", "解压到当前文件夹", "Extract here"),
        new(ContextMenuCommands.TestArchive, "testarchive", "测试压缩包", "Test archive"),
        new(ContextMenuCommands.Hash, "hash", "哈希校验...", "File hashes..."),
        new(ContextMenuCommands.Properties, "properties", "属性", "Properties"),
    ];
}

public sealed class HelloZipSettings
{
    public string FontFamily { get; set; } = HelloZipDefaults.DefaultFontFamily;
    public uint FontSizeTenths { get; set; } = HelloZipDefaults.DefaultFontSizeTenths;
    public uint FileSizeUnit { get; set; } = HelloZipDefaults.DefaultFileSizeUnit;
    public uint ContextMenuMask { get; set; } = HelloZipDefaults.DefaultContextMenuMask;
    public uint SmartExtractSingleMode { get; set; }
    public uint SmartExtractMultiMode { get; set; } = 1;
    public string SmartExtractLastFolder { get; set; } = string.Empty;
    public bool SmartExtractGroupIntoFolder { get; set; }
    public bool CompressSingleArchive { get; set; }
    public bool DeleteSourceToRecycleBin { get; set; } = true;

    // Display and column layout values persisted under HKCU\Software\HelloZip\FM
    public bool ShowRealFileIcons { get; set; } = true;
    public bool ShowTypeColumn { get; set; }
    public bool ShowPackedSizeColumn { get; set; }
    public bool ShowRatioColumn { get; set; }
    public bool ShowCrcColumn { get; set; }
    public bool ShowEncryptedColumn { get; set; }
    public bool ShowAttributesColumn { get; set; }
    public string ColumnOrder { get; set; } = "0,1,2";
    public uint ColumnNameWidth { get; set; } = 560;
    public uint ColumnSizeWidth { get; set; } = 136;
    public uint ColumnModifiedWidth { get; set; } = 180;

    // Integration and advanced options persisted under HKCU\Software\HelloZip\Options and FM
    public uint ExplorerMenuMask { get; set; } = HelloZipDefaults.DefaultExplorerMenuMask;
    public bool CascadedExplorerMenu { get; set; } = true;
    public bool HideExplorerMenuIcons { get; set; }
    public bool SuppressCompressCompletePrompt { get; set; } = true;
    public bool SuppressExtractCompletePrompt { get; set; } = true;
    public bool OpenFolderAfterExtract { get; set; }
    public bool TestArchiveAfterCompress { get; set; }
    public bool ExcludeThumbsDbOnCompress { get; set; }
    public string CompressExcludePatterns { get; set; } = string.Empty;
    public bool OneStepExtractCompoundTar { get; set; }
    public uint OneStepExtractMaxSizeMb { get; set; } = 512;
    public bool AutoEnterSingleRootFolder { get; set; }
    public bool ExitOnEsc { get; set; }
    public bool ShowFullPathInTitle { get; set; }
    public bool RememberRecentFiles { get; set; }
    public string RecentFiles { get; set; } = string.Empty; // newline-delimited absolute archive paths (max 20)
    public uint DefaultCompressFolderMode { get; set; }     // 0=SourceFolder, 1=LastFolder, 2=SpecifiedFolder
    public string DefaultCompressFolderPath { get; set; } = string.Empty;
    public string LastCompressFolder { get; set; } = string.Empty;
    public uint DefaultCompressLevel { get; set; }          // 0=FormatDefault, 1..6=Store..Max
    public bool ExtractOnOpen { get; set; }
    public uint PropagateZoneId { get; set; } = 1; // 0=No, 1=Yes, 2=OnlyOffice
    public uint WorkFolderMode { get; set; }       // 0=SystemTemp, 1=Current, 2=Specified
    public string WorkFolderPath { get; set; } = string.Empty;
    public bool WorkFolderRemovableOnly { get; set; }
    public string ViewerPath { get; set; } = string.Empty;
    public string EditorPath { get; set; } = string.Empty;
    public string DiffPath { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty; // "" = auto (system UI culture / zh-Hans fallback)
    public uint ThemeMode { get; set; }                  // 0=FollowSystem, 1=Light, 2=Dark

    // Main window restore placement persisted under HKCU\Software\HelloZip\FM.
    // Width/Height <= 0 (including missing values from older configurations) means no saved placement.
    public double MainWindowLeft { get; set; }
    public double MainWindowTop { get; set; }
    public double MainWindowWidth { get; set; }
    public double MainWindowHeight { get; set; }
    public bool MainWindowIsMaximized { get; set; }

    public HelloZipSettings Clone() => (HelloZipSettings)MemberwiseClone();
}
