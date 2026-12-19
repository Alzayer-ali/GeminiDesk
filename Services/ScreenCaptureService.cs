using System.IO;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace GeminiDesk.Services;

public static class ScreenCaptureService
{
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
