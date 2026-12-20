using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace GeminiDesk.Services;

public static class ScreenCaptureService
{
    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    /// <summary>
    /// Fast ~3ms physical-pixel region capture directly to a frozen WPF BitmapSource
    /// (zero PNG encode/decode) for silky 60/120fps DWM cross-fade transitions.
    /// </summary>
    public static BitmapSource? CaptureRegionBitmapSource(int physLeft, int physTop, int physWidth, int physHeight)
    {
        if (physWidth <= 0 || physHeight <= 0)
            return null;

        try
        {
            using var bitmap = new Drawing.Bitmap(physWidth, physHeight, DrawingImaging.PixelFormat.Format32bppArgb);
            using (var graphics = Drawing.Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(
                    physLeft,
                    physTop,
                    0,
                    0,
                    new Drawing.Size(physWidth, physHeight),
                    Drawing.CopyPixelOperation.SourceCopy);
            }

            IntPtr hBitmap = bitmap.GetHbitmap();
            try
            {
                var source = Imaging.CreateBitmapSourceFromHBitmap(
                    hBitmap,
                    IntPtr.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"CaptureRegionBitmapSource warning: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Captures the full physical screen of the monitor currently containing the mouse cursor
    /// (DPI-aware under PerMonitorV2) and encodes it as PNG bytes.
    /// </summary>
    public static byte[] CaptureActiveMonitorPng()
    {
        var bounds = NativeMethods.GetCursorMonitorPhysicalBounds();
        int width = Math.Max(1, bounds.Width);
        int height = Math.Max(1, bounds.Height);

        using var bitmap = new Drawing.Bitmap(width, height, DrawingImaging.PixelFormat.Format32bppArgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(
                bounds.Left,
                bounds.Top,
                0,
                0,
                new Drawing.Size(width, height),
                Drawing.CopyPixelOperation.SourceCopy);
        }

        using var ms = new MemoryStream();
        bitmap.Save(ms, DrawingImaging.ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>
    /// Captures the active monitor as a ready-to-attach PNG AttachmentItem.
    /// </summary>
    public static AttachmentItem CaptureActiveMonitorAttachment()
    {
        var png = CaptureActiveMonitorPng();
        return AttachmentItem.FromPngBytes(png, $"screenshot-{DateTime.Now:HHmmss}.png");
    }
}
