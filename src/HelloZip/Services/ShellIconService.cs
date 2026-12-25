using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HelloZip.Services;

/// <summary>
/// Loads and caches native Windows Shell icons (16x16 / 32x32) for HelloZip's
/// ShowRealFileIcons experience, with zero leaks and frozen BitmapSource instances.
/// </summary>
public static class ShellIconService
{
    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_SMALLICON = 0x000000001;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfoW(
        string pszPath,
        uint dwFileAttributes,
        out SHFILEINFO psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    // Maps archive extensions to bundled MoreModern7Zip crisp color-coded icons (MIT licensed).
    private static readonly Dictionary<string, string> FormatIconMap = new(StringComparer.OrdinalIgnoreCase)
    {
        [".7z"] = "7z", [".cb7"] = "7z",
        [".zip"] = "zip", [".cbz"] = "zip", [".zipx"] = "zip", [".nupkg"] = "zip",
        [".rar"] = "rar", [".cbr"] = "rar", [".r00"] = "rar",
        [".tar"] = "tar", [".ova"] = "tar",
        [".gz"] = "gz", [".gzip"] = "gz", [".tgz"] = "gz", [".tpz"] = "gz",
        [".bz2"] = "bz2", [".bzip2"] = "bz2", [".tbz"] = "bz2", [".tbz2"] = "bz2",
        [".xz"] = "xz", [".txz"] = "xz",
        [".zst"] = "zst", [".zstd"] = "zst", [".tzst"] = "zst", [".tzstd"] = "zst",
        [".z"] = "z", [".taz"] = "z", [".tz"] = "z",
        [".lzma"] = "lzma", [".lzma2"] = "lzma", [".lzma86"] = "lzma", [".tlz"] = "lzma", [".lz"] = "lzma", [".lz4"] = "lzma", [".lz5"] = "lzma",
        [".lzh"] = "lzh", [".lha"] = "lzh",
        [".arj"] = "arj",
        [".cab"] = "cab",
        [".cpio"] = "cpio",
        [".deb"] = "deb",
        [".rpm"] = "rpm",
        [".jar"] = "jar", [".xpi"] = "jar",
        [".war"] = "war",
        [".iso"] = "iso", [".udf"] = "iso",
        [".dmg"] = "dmg",
        [".wim"] = "wim", [".esd"] = "wim", [".swm"] = "wim",
        [".vhd"] = "vhd", [".vhdx"] = "vhd", [".avhdx"] = "vhd", [".vmdk"] = "vhd", [".vdi"] = "vhd",
        [".apfs"] = "apfs",
        [".hfs"] = "hfs", [".hfsx"] = "hfs",
        [".fat"] = "fat",
        [".ntfs"] = "ntfs",
        [".squashfs"] = "squashfs", [".sfs"] = "squashfs",
        [".xar"] = "xar",
        [".001"] = "split", [".z01"] = "split",
    };

    public static ImageSource? GetFolderIcon(bool large = false)
        => Cache.GetOrAdd(large ? "::dir:L" : "::dir:S", _ =>
            LoadByAttributes("folder", FILE_ATTRIBUTE_DIRECTORY, large));

    public static ImageSource? GetGenericFileIcon(bool large = false)
        => Cache.GetOrAdd(large ? "::file:L" : "::file:S", _ =>
            LoadByAttributes("file", FILE_ATTRIBUTE_NORMAL, large));

    public static ImageSource? GetIconForPath(string nameOrPath, bool isDirectory, bool isRealPath, bool large = false)
    {
        if (isDirectory)
            return GetFolderIcon(large);

        var extension = Path.GetExtension(nameOrPath);
        var sizeTag = large ? ":L" : ":S";
        if (!string.IsNullOrEmpty(extension) && FormatIconMap.TryGetValue(extension, out var iconKey))
        {
            return Cache.GetOrAdd("::fmt:" + iconKey + sizeTag, _ =>
                LoadBundledFormatIcon(iconKey, large ? 48 : 20)
                ?? LoadByAttributes("file" + extension, FILE_ATTRIBUTE_NORMAL, large)
                ?? GetGenericFileIcon(large));
        }

        var perFile = isRealPath && (
            string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".ico", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase));

        string stamp = string.Empty;
        if (perFile)
        {
            try { stamp = File.GetLastWriteTimeUtc(nameOrPath).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture); }
            catch { stamp = "missing"; }
            // Per-path icons (exe/ico/lnk) are unbounded in principle; drop the cache
            // before it can grow without limit over long sessions.
            if (Cache.Count >= 4096)
                Cache.Clear();
        }
        var key = perFile
            ? "::path:" + nameOrPath + ":" + stamp + sizeTag
            : "::ext:" + (string.IsNullOrEmpty(extension) ? "<none>" : extension.ToLowerInvariant()) + sizeTag;

        return Cache.GetOrAdd(key, _ =>
        {
            if (perFile && File.Exists(nameOrPath))
            {
                var real = LoadByRealPath(nameOrPath, large);
                if (real is not null)
                    return real;
            }
            var dummy = string.IsNullOrEmpty(extension) ? "file" : "file" + extension;
            return LoadByAttributes(dummy, FILE_ATTRIBUTE_NORMAL, large) ?? GetGenericFileIcon(large);
        });
    }

    private static ImageSource? LoadBundledFormatIcon(string iconKey, int preferredPx)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/HelloZip;component/Assets/FormatIcons/{iconKey}.ico", UriKind.Absolute);
            var streamInfo = Application.GetResourceStream(uri);
            if (streamInfo?.Stream is null)
                return null;
            using var stream = streamInfo.Stream;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
                return null;
            var best = decoder.Frames
                .OrderBy(f => f.PixelWidth >= preferredPx ? 0 : 1)
                .ThenBy(f => Math.Abs(f.PixelWidth - preferredPx))
                .First();
            best.Freeze();
            return best;
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? LoadByRealPath(string fullPath, bool large)
    {
        var flags = SHGFI_ICON | (large ? SHGFI_LARGEICON : SHGFI_SMALLICON);
        var result = SHGetFileInfoW(fullPath, 0, out var info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
        if (result == 0 || info.hIcon == 0)
            return null;
        return ConvertAndDestroy(info.hIcon);
    }

    private static ImageSource? LoadByAttributes(string dummyName, uint attributes, bool large)
    {
        var flags = SHGFI_ICON | SHGFI_USEFILEATTRIBUTES | (large ? SHGFI_LARGEICON : SHGFI_SMALLICON);
        var result = SHGetFileInfoW(dummyName, attributes, out var info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
        if (result == 0 || info.hIcon == 0)
            return null;
        return ConvertAndDestroy(info.hIcon);
    }

    private static ImageSource? ConvertAndDestroy(nint hIcon)
    {
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}
