using System.Drawing.Imaging;

namespace DnfAutoUp;

/// <summary>屏幕截图：按虚拟桌面物理像素取图，多屏时支持负坐标。</summary>
internal static class ScreenCapture
{
    public static Rectangle Bounds =>
        TestHooks.Enabled && TestHooks.BoundsOverride is Rectangle bounds
            ? bounds
            : NativeInput.VirtualScreen();

    /// <summary>region 为虚拟桌面坐标；null 时截取整个虚拟桌面。</summary>
    public static Bitmap Capture(Rectangle? region = null)
    {
        if (TestHooks.Enabled && TestHooks.Capture != null)
            return TestHooks.Capture(region);

        var r = region ?? Bounds;
        var bmp = new Bitmap(Math.Max(1, r.Width), Math.Max(1, r.Height), PixelFormat.Format32bppArgb);
        try
        {
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(r.X, r.Y, 0, 0, bmp.Size, CopyPixelOperation.SourceCopy);
            return bmp;
        }
        catch
        {
            bmp.Dispose();
            throw;
        }
    }
}
