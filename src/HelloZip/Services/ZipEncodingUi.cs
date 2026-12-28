using HelloZip.Core.Utilities;

namespace HelloZip.Services;

internal static class ZipEncodingUi
{
    public readonly record struct Option(uint CodePage, string Label);

    public static IReadOnlyList<Option> CreateOptions() =>
    [
        new(ZipEncodingCatalog.Auto, LocalizationService.T("Encoding.Auto", "自动（默认）")),
        new(65001u, LocalizationService.T("Encoding.Utf8", "UTF-8")),
        new(936u, LocalizationService.T("Encoding.Gbk", "GBK（简体中文）")),
        new(932u, LocalizationService.T("Encoding.ShiftJis", "Shift-JIS（日文）")),
        new(950u, LocalizationService.T("Encoding.Big5", "Big5（繁体中文）")),
        new(949u, LocalizationService.T("Encoding.EucKr", "EUC-KR（韩文）")),
        new(437u, LocalizationService.T("Encoding.Cp437", "CP437（DOS 西欧）")),
        new(1252u, LocalizationService.T("Encoding.Windows1252", "Windows-1252（西欧）")),
    ];

    public static string LabelFor(uint codePage) => codePage switch
    {
        ZipEncodingCatalog.Auto => LocalizationService.T("Encoding.Auto", "自动（默认）"),
        65001u => LocalizationService.T("Encoding.Utf8", "UTF-8"),
        936u => LocalizationService.T("Encoding.Gbk", "GBK（简体中文）"),
        932u => LocalizationService.T("Encoding.ShiftJis", "Shift-JIS（日文）"),
        950u => LocalizationService.T("Encoding.Big5", "Big5（繁体中文）"),
        949u => LocalizationService.T("Encoding.EucKr", "EUC-KR（韩文）"),
        437u => LocalizationService.T("Encoding.Cp437", "CP437（DOS 西欧）"),
        1252u => LocalizationService.T("Encoding.Windows1252", "Windows-1252（西欧）"),
        _ => LocalizationService.T("Encoding.Auto", "自动（默认）"),
    };
}
