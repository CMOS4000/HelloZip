using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HelloZip.Services;

/// <summary>
/// Builds a crisp horizontal-resize cursor at the current monitor DPI. Stock bitmap
/// cursors can look tiny/blurred when the OS scales them; rendering the arrow at its
/// final physical pixel size avoids resampling and keeps the splitter handle usable.
/// </summary>
public static class DpiResizeCursor
{
    public const string ResourceKey = "AppColumnResizeCursor";

    public static Cursor Create(double dpiScale)
    {
        try
        {
            var scale = double.IsFinite(dpiScale) ? Math.Clamp(dpiScale, 1.0, 4.0) : 1.0;
            // 24 DIP is deliberately a little larger than the system's 16 DIP stock cursor.
            var pixelSize = Math.Clamp((int)Math.Round(24.0 * scale), 24, 128);
            if ((pixelSize & 1) != 0)
                pixelSize++;
            var pixels = RenderArgb(pixelSize);
            var cursorBytes = BuildCursorFile(pixels, pixelSize, pixelSize, pixelSize / 2, pixelSize / 2);
            using var stream = new MemoryStream(cursorBytes, writable: false);
            return new Cursor(stream);
        }
        catch (Exception)
        {
            // The custom cursor is cosmetic. WPF's Cursor(Stream) constructor creates a
            // temporary file, which fails when %TEMP% itself is unwritable (for example
            // the read-only portable fallback). Use the stock horizontal-resize cursor so
            // window startup and its portable fallback notice are never blocked.
            return Cursors.SizeWE;
        }
    }

    public static void ApplyToWindow(Window window)
    {
        void Update()
        {
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            window.Resources[ResourceKey] = Create(scale);
        }
        Update();
        window.DpiChanged += (_, _) => Update();
    }

    private static byte[] RenderArgb(int size)
    {
        var visual = new DrawingVisual();
        var s = (double)size;
        var center = s / 2.0;
        var tip = s * 0.06;
        var head = s * 0.38;
        var shaft = s * 0.075;
        var gap = s * 0.055;
        var wing = s * 0.27;
        var stroke = Math.Max(1.5, s / 18.0);
        var outlinePen = new Pen(Brushes.White, stroke * 1.7)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        outlinePen.Freeze();

        var left = new StreamGeometry();
        using (var ctx = left.Open())
        {
            ctx.BeginFigure(new Point(tip, center), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(head, center - wing), true, true);
            ctx.LineTo(new Point(head, center - shaft), true, true);
            ctx.LineTo(new Point(center - gap, center - shaft), true, true);
            ctx.LineTo(new Point(center - gap, center + shaft), true, true);
            ctx.LineTo(new Point(head, center + shaft), true, true);
            ctx.LineTo(new Point(head, center + wing), true, true);
        }
        left.Freeze();

        var right = new StreamGeometry();
        using (var ctx = right.Open())
        {
            ctx.BeginFigure(new Point(s - tip, center), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(s - head, center - wing), true, true);
            ctx.LineTo(new Point(s - head, center - shaft), true, true);
            ctx.LineTo(new Point(center + gap, center - shaft), true, true);
            ctx.LineTo(new Point(center + gap, center + shaft), true, true);
            ctx.LineTo(new Point(s - head, center + shaft), true, true);
            ctx.LineTo(new Point(s - head, center + wing), true, true);
        }
        right.Freeze();

        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, s, s));
            foreach (var geometry in new[] { left, right })
            {
                dc.DrawGeometry(Brushes.White, outlinePen, geometry);
                dc.DrawGeometry(Brushes.Black, null, geometry);
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var stride = size * 4;
        var pixels = new byte[stride * size];
        bitmap.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static byte[] BuildCursorFile(byte[] topDownBgra, int width, int height, int hotspotX, int hotspotY)
    {
        var xorSize = width * height * 4;
        var maskStride = ((width + 31) / 32) * 4;
        var maskSize = maskStride * height;
        var imageSize = 40 + xorSize + maskSize;
        using var stream = new MemoryStream(6 + 16 + imageSize);
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);

        // ICONDIR: cursor resource (type 2) with one image.
        writer.Write((ushort)0);
        writer.Write((ushort)2);
        writer.Write((ushort)1);
        // ICONDIRENTRY: width/height use 0 to represent 256.
        writer.Write((byte)(width >= 256 ? 0 : width));
        writer.Write((byte)(height >= 256 ? 0 : height));
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((ushort)hotspotX);
        writer.Write((ushort)hotspotY);
        writer.Write((uint)imageSize);
        writer.Write((uint)22);

        // BITMAPINFOHEADER. A cursor's XOR bitmap height is doubled for the AND mask.
        writer.Write((uint)40);
        writer.Write(width);
        writer.Write(height * 2);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write((uint)0); // BI_RGB
        writer.Write((uint)xorSize);
        writer.Write(0);
        writer.Write(0);
        writer.Write((uint)0);
        writer.Write((uint)0);

        // XOR bitmap: bottom-up premultiplied BGRA (WPF Pbgra32 matches cursor alpha).
        var stride = width * 4;
        for (var row = height - 1; row >= 0; row--)
            writer.Write(topDownBgra, row * stride, stride);

        // AND mask: bottom-up, 1 means transparent for older cursor consumers.
        for (var row = height - 1; row >= 0; row--)
        {
            var mask = new byte[maskStride];
            for (var x = 0; x < width; x++)
            {
                if (topDownBgra[row * stride + x * 4 + 3] < 128)
                    mask[x >> 3] |= (byte)(0x80 >> (x & 7));
            }
            writer.Write(mask);
        }
        writer.Flush();
        return stream.ToArray();
    }
}
