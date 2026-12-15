using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Chalkak;

internal static class DesktopCapture
{
    private const uint CopyLayeredWindows = 0x40CC0020;

    public static Bitmap Grab(Rectangle area)
    {
        var image = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(image);
            Copy(area, graphics, Monitors());
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    public static Rectangle[] Monitors() => Screen.AllScreens.Select(screen => screen.Bounds).ToArray();

    public static bool WaitForComposition() => DwmFlush() == 0;

    public static void Copy(Rectangle area, Graphics graphics, IReadOnlyList<Rectangle> monitors)
    {
        IntPtr source = GetDC(IntPtr.Zero);
        if (source == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        try
        {
            IntPtr destination = graphics.GetHdc();
            try
            {
                foreach (Rectangle monitor in monitors)
                {
                    Rectangle visible = Rectangle.Intersect(area, monitor);
                    if (visible.Width <= 0 || visible.Height <= 0)
                        continue;

                    if (!BitBlt(destination, visible.X - area.X, visible.Y - area.Y, visible.Width, visible.Height,
                            source, visible.X, visible.Y, CopyLayeredWindows))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                }
            }
            finally { graphics.ReleaseHdc(destination); }
        }
        finally { ReleaseDC(IntPtr.Zero, source); }
    }

    public static bool IsVisible(Rectangle area, IReadOnlyList<Rectangle> monitors)
    {
        return area.Width >= 2 && area.Height >= 2 && monitors.Any(monitor => monitor.IntersectsWith(area));
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, uint rasterOperation);
}
