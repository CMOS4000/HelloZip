using System.IO;
using System.Windows;
using HelloZip.Services;
using HelloZip.Core.Utilities;

namespace HelloZip.Windows;

public partial class ArchiveInfoWindow : Window
{
    public ArchiveInfoWindow(
        Window? owner, string path, string formatName, int itemCount, int fileCount, int directoryCount,
        ulong unpackedSize, ulong packedSize, bool singleTopFolder, bool hasEncryptedEntries, uint sizeUnit)
    {
        InitializeComponent();
        WindowAppearanceHelper.ApplyModernChrome(this);
        // The info card scrolls in the star row; the Close button stays fixed in the footer.
        WindowAppearanceHelper.ConstrainToWorkArea(this, capHeight: true);
        WindowAppearanceHelper.ApplyDialogOwner(this, owner);
        PathText.Text = path;
        FormatText.Text = formatName;
        CountsText.Text = LocalizationService.F("ArchiveInfo.ItemsFmt", "{0} 个项目（{1} 个文件，{2} 个文件夹）", itemCount, fileCount, directoryCount);
        UnpackedText.Text = FileSizeFormatter.Format(unpackedSize, sizeUnit);
        PackedText.Text = FileSizeFormatter.Format(packedSize, sizeUnit);
        LayoutText.Text = singleTopFolder
            ? LocalizationService.T("ArchiveInfo.SingleTop", "单一顶层文件夹")
            : LocalizationService.T("ArchiveInfo.MultiTop", "多顶层项目");
        EncryptedText.Text = hasEncryptedEntries
            ? LocalizationService.T("Common.Yes", "是")
            : LocalizationService.T("Common.No", "否");
        ModifiedText.Text = File.Exists(path) ? File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss") : "—";
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
