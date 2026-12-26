using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using ComIDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using ComIStream = System.Runtime.InteropServices.ComTypes.IStream;

namespace HelloZip.Services;

/// <summary>
/// Represents a single virtual file offered during drag-out from an open archive.
/// </summary>
public sealed record VirtualFileItem(
    string FileName,
    ulong Length,
    DateTime LastWriteTimeUtc,
    Func<Stream> OpenStream,
    bool IsDirectory = false);

/// <summary>
/// COM IDataObject implementing CFSTR_FILEDESCRIPTORW + CFSTR_FILECONTENTS (TYMED_ISTREAM)
/// so entries can be dragged directly out of an open archive into Windows Explorer.
/// </summary>
public sealed class VirtualFileDataObject : ComIDataObject
{
    private const int S_OK = 0;
    private const int S_FALSE = 1;
    private const int DV_E_FORMATETC = unchecked((int)0x80040064);
    private const int DV_E_LINDEX = unchecked((int)0x80040068);
    private const int DV_E_TYMED = unchecked((int)0x80040069);
    private const int OLE_E_ADVISENOTSUPPORTED = unchecked((int)0x80040003);
    private const int E_NOTIMPL = unchecked((int)0x80004001);

    private const uint FD_ATTRIBUTES = 0x00000004;
    private const uint FD_WRITESTIME = 0x00000020;
    private const uint FD_FILESIZE = 0x00000040;
    private const uint FD_UNICODE = 0x80000000;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

    private static readonly short CfFileDescriptorW = (short)RegisterClipboardFormat("FileGroupDescriptorW");
    private static readonly short CfFileContents = (short)RegisterClipboardFormat("FileContents");
    private static readonly short CfPreferredDropEffect = (short)RegisterClipboardFormat("Preferred DropEffect");

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    private const uint GMEM_MOVEABLE = 0x0002;
    private const uint GMEM_ZEROINIT = 0x0040;

    private readonly IReadOnlyList<VirtualFileItem> _items;
    private readonly List<FORMATETC> _formats;
    private readonly uint _preferredDropEffect;

    public VirtualFileDataObject(IReadOnlyList<VirtualFileItem> items, uint preferredDropEffect = 1 /* DROPEFFECT_COPY */)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            throw new ArgumentException("At least one virtual file item is required.", nameof(items));
        _items = items;
        _preferredDropEffect = preferredDropEffect;
        _formats =
        [
            new FORMATETC
            {
                cfFormat = CfFileDescriptorW,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = -1,
                tymed = TYMED.TYMED_HGLOBAL,
            },
            new FORMATETC
            {
                cfFormat = CfFileContents,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = 0,
                tymed = TYMED.TYMED_ISTREAM,
            },
            new FORMATETC
            {
                cfFormat = CfPreferredDropEffect,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = -1,
                tymed = TYMED.TYMED_HGLOBAL,
            },
        ];
    }

    public int ItemCount => _items.Count;

    public void GetData(ref FORMATETC format, out STGMEDIUM medium)
    {
        medium = default;
        if (format.cfFormat == CfFileDescriptorW && (format.tymed & TYMED.TYMED_HGLOBAL) != 0)
        {
            var bytes = BuildFileGroupDescriptor(_items);
            medium = new STGMEDIUM
            {
                tymed = TYMED.TYMED_HGLOBAL,
                unionmember = AllocHGlobalCopy(bytes),
            };
            return;
        }
        if (format.cfFormat == CfPreferredDropEffect && (format.tymed & TYMED.TYMED_HGLOBAL) != 0)
        {
            medium = new STGMEDIUM
            {
                tymed = TYMED.TYMED_HGLOBAL,
                unionmember = AllocHGlobalCopy(BitConverter.GetBytes(_preferredDropEffect)),
            };
            return;
        }
        if (format.cfFormat == CfFileContents)
        {
            if ((format.tymed & TYMED.TYMED_ISTREAM) == 0)
                Marshal.ThrowExceptionForHR(DV_E_TYMED);
            var index = format.lindex;
            if (index < 0 || index >= _items.Count)
                Marshal.ThrowExceptionForHR(DV_E_LINDEX);
            if (_items[index].IsDirectory)
                Marshal.ThrowExceptionForHR(DV_E_FORMATETC);
            // CA2000: ownership of ManagedComStream is handed to OLE through the STGMEDIUM
            // interface pointer; the caller releases it with ReleaseStgMedium.
#pragma warning disable CA2000
            var comStream = new ManagedComStream(_items[index]);
#pragma warning restore CA2000
            var unk = Marshal.GetComInterfaceForObject<ManagedComStream, ComIStream>(comStream);
            medium = new STGMEDIUM
            {
                tymed = TYMED.TYMED_ISTREAM,
                unionmember = unk,
            };
            return;
        }
        Marshal.ThrowExceptionForHR(DV_E_FORMATETC);
    }

    public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium)
        => Marshal.ThrowExceptionForHR(E_NOTIMPL);

    public int QueryGetData(ref FORMATETC format)
    {
        if (format.dwAspect != DVASPECT.DVASPECT_CONTENT)
            return DV_E_FORMATETC;
        if (format.cfFormat == CfFileDescriptorW || format.cfFormat == CfPreferredDropEffect)
            return (format.tymed & TYMED.TYMED_HGLOBAL) != 0 ? S_OK : DV_E_TYMED;
        if (format.cfFormat == CfFileContents)
        {
            if ((format.tymed & TYMED.TYMED_ISTREAM) == 0)
                return DV_E_TYMED;
            // Must agree with GetData, which only serves concrete non-directory item indices
            // (a wildcard lindex of -1 would be accepted here and then rejected there).
            return format.lindex >= 0 && format.lindex < _items.Count && !_items[format.lindex].IsDirectory
                ? S_OK : DV_E_LINDEX;
        }
        return DV_E_FORMATETC;
    }

    public int GetCanonicalFormatEtc(ref FORMATETC formatIn, out FORMATETC formatOut)
    {
        formatOut = formatIn;
        formatOut.ptd = IntPtr.Zero;
        return 0x00040130; // DATA_S_SAMEFORMATETC
    }

    public void SetData(ref FORMATETC formatIn, ref STGMEDIUM medium, bool release)
    {
        if (release)
            ReleaseStgMedium(ref medium);
    }

    public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
    {
        if (direction != DATADIR.DATADIR_GET)
            Marshal.ThrowExceptionForHR(E_NOTIMPL);
        return new FormatEtcEnumerator(_formats);
    }

    public int DAdvise(ref FORMATETC pFormatetc, ADVF advf, IAdviseSink adviseSink, out int connection)
    {
        connection = 0;
        return OLE_E_ADVISENOTSUPPORTED;
    }

    public void DUnadvise(int connection) => Marshal.ThrowExceptionForHR(OLE_E_ADVISENOTSUPPORTED);

    public int EnumDAdvise(out IEnumSTATDATA? enumAdvise)
    {
        enumAdvise = null;
        return OLE_E_ADVISENOTSUPPORTED;
    }

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM pmedium);

    public static byte[] BuildFileGroupDescriptor(IReadOnlyList<VirtualFileItem> items)
    {
        // FILEGROUPDESCRIPTORW: uint32 cItems + FILEDESCRIPTORW[cItems]
        // FILEDESCRIPTORW size on Windows = 592 bytes (72 bytes header + 260 * 2 UTF-16 cFileName)
        const int descSize = 592;
        var buffer = new byte[4 + items.Count * descSize];
        BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), (uint)items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var offset = 4 + i * descSize;
            var flags = FD_ATTRIBUTES | FD_WRITESTIME | FD_UNICODE | (item.IsDirectory ? 0u : FD_FILESIZE);
            BitConverter.TryWriteBytes(buffer.AsSpan(offset, 4), flags);
            BitConverter.TryWriteBytes(buffer.AsSpan(offset + 36, 4),
                item.IsDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL);
            long fileTime = 0;
            try
            {
                if (item.LastWriteTimeUtc > DateTime.FromFileTimeUtc(0))
                    fileTime = item.LastWriteTimeUtc.ToFileTimeUtc();
            }
            catch
            {
                fileTime = 0;
            }
            BitConverter.TryWriteBytes(buffer.AsSpan(offset + 56, 8), fileTime);
            // nFileSizeHigh at +64, nFileSizeLow at +68 (directory descriptors leave them zero)
            if (!item.IsDirectory)
            {
                BitConverter.TryWriteBytes(buffer.AsSpan(offset + 64, 4), (uint)(item.Length >> 32));
                BitConverter.TryWriteBytes(buffer.AsSpan(offset + 68, 4), (uint)(item.Length & 0xFFFFFFFFUL));
            }
            // cFileName (WCHAR[260]) at +72
            var name = item.FileName ?? string.Empty;
            if (name.Length > 259)
                name = name[..259];
            Encoding.Unicode.GetBytes(name, buffer.AsSpan(offset + 72, 259 * 2));
        }
        return buffer;
    }

    private static IntPtr AllocHGlobalCopy(byte[] data)
    {
        var handle = GlobalAlloc(GMEM_MOVEABLE | GMEM_ZEROINIT, (UIntPtr)Math.Max(1, data.Length));
        if (handle == IntPtr.Zero)
            throw new OutOfMemoryException("GlobalAlloc failed for virtual drag data.");
        var ptr = GlobalLock(handle);
        if (ptr == IntPtr.Zero)
        {
            GlobalFree(handle);
            throw new OutOfMemoryException("GlobalLock failed for virtual drag data.");
        }
        try
        {
            Marshal.Copy(data, 0, ptr, data.Length);
        }
        finally
        {
            GlobalUnlock(handle);
        }
        return handle;
    }

    private sealed class FormatEtcEnumerator : IEnumFORMATETC
    {
        private readonly IReadOnlyList<FORMATETC> _formats;
        private int _index;

        public FormatEtcEnumerator(IReadOnlyList<FORMATETC> formats, int index = 0)
        {
            _formats = formats;
            _index = index;
        }

        public int Next(int celt, FORMATETC[] rgelt, int[]? pceltFetched)
        {
            var fetched = 0;
            while (fetched < celt && _index < _formats.Count)
                rgelt[fetched++] = _formats[_index++];
            if (pceltFetched is { Length: > 0 })
                pceltFetched[0] = fetched;
            return fetched == celt ? S_OK : S_FALSE;
        }

        public int Skip(int celt)
        {
            _index = Math.Min(_formats.Count, _index + Math.Max(0, celt));
            return _index < _formats.Count ? S_OK : S_FALSE;
        }

        public int Reset()
        {
            _index = 0;
            return S_OK;
        }

        public void Clone(out IEnumFORMATETC newEnum)
            => newEnum = new FormatEtcEnumerator(_formats, _index);
    }

    private sealed class ManagedComStream : ComIStream, IDisposable
    {
        private readonly VirtualFileItem _item;
        private Stream? _stream;
        private bool _disposed;

        public ManagedComStream(VirtualFileItem item) => _item = item;

        private Stream EnsureOpen()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _stream ??= _item.OpenStream();
        }

        public void Read(byte[] pv, int cb, IntPtr pcbRead)
        {
            var stream = EnsureOpen();
            var read = stream.Read(pv, 0, cb);
            if (pcbRead != IntPtr.Zero)
                Marshal.WriteInt32(pcbRead, read);
        }

        public void Write(byte[] pv, int cb, IntPtr pcbWritten)
            => Marshal.ThrowExceptionForHR(unchecked((int)0x80030005)); // STG_E_ACCESSDENIED

        public void Seek(long dlibMove, int dwOrigin, IntPtr plibNewPosition)
        {
            var stream = EnsureOpen();
            var origin = dwOrigin switch
            {
                0 => SeekOrigin.Begin,
                1 => SeekOrigin.Current,
                2 => SeekOrigin.End,
                _ => throw new ArgumentOutOfRangeException(nameof(dwOrigin)),
            };
            var pos = stream.Seek(dlibMove, origin);
            if (plibNewPosition != IntPtr.Zero)
                Marshal.WriteInt64(plibNewPosition, pos);
        }

        public void SetSize(long libNewSize)
            => Marshal.ThrowExceptionForHR(unchecked((int)0x80030005));

        public void CopyTo(ComIStream pstm, long cb, IntPtr pcbRead, IntPtr pcbWritten)
        {
            var stream = EnsureOpen();
            var buffer = new byte[64 * 1024];
            long remaining = cb;
            long totalRead = 0;
            while (remaining > 0)
            {
                var chunk = (int)Math.Min(buffer.Length, remaining);
                var read = stream.Read(buffer, 0, chunk);
                if (read <= 0)
                    break;
                pstm.Write(buffer, read, IntPtr.Zero);
                totalRead += read;
                remaining -= read;
            }
            if (pcbRead != IntPtr.Zero)
                Marshal.WriteInt64(pcbRead, totalRead);
            if (pcbWritten != IntPtr.Zero)
                Marshal.WriteInt64(pcbWritten, totalRead);
        }

        public void Commit(int grfCommitFlags) { }
        public void Revert() => Marshal.ThrowExceptionForHR(E_NOTIMPL);
        public void LockRegion(long libOffset, long cb, int dwLockType) => Marshal.ThrowExceptionForHR(E_NOTIMPL);
        public void UnlockRegion(long libOffset, long cb, int dwLockType) => Marshal.ThrowExceptionForHR(E_NOTIMPL);

        public void Stat(out STATSTG pstatstg, int grfStatFlag)
        {
            pstatstg = new STATSTG
            {
                type = 2, // STGTY_STREAM
                cbSize = (long)Math.Min(_item.Length, long.MaxValue),
                pwcsName = (grfStatFlag & 1) != 0 ? null! : _item.FileName,
            };
            try
            {
                if (_item.LastWriteTimeUtc > DateTime.FromFileTimeUtc(0))
                {
                    var ft = _item.LastWriteTimeUtc.ToFileTimeUtc();
                    pstatstg.mtime = new System.Runtime.InteropServices.ComTypes.FILETIME
                    {
                        dwLowDateTime = (int)(ft & 0xFFFFFFFFL),
                        dwHighDateTime = (int)(ft >> 32),
                    };
                }
            }
            catch
            {
                // leave zero FILETIME
            }
        }

        public void Clone(out ComIStream ppstm)
            => ppstm = new ManagedComStream(_item);

        public void Dispose()
        {
            DisposeCore();
            GC.SuppressFinalize(this);
        }

        ~ManagedComStream() => DisposeCore();

        private void DisposeCore()
        {
            if (_disposed)
                return;
            _disposed = true;
            _stream?.Dispose();
            _stream = null;
        }
    }
}
