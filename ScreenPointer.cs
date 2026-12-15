using System.Runtime.InteropServices;

namespace Chalkak;

internal sealed class ScreenPointer : IDisposable
{
    private IntPtr handle;
    private readonly Glyph glyph;
    public Point Position { get; }

    private ScreenPointer(IntPtr handle, Glyph glyph, Point position)
    {
        this.handle = handle;
        this.glyph = glyph;
        Position = position;
    }

    public static ScreenPointer? Snapshot()
    {
        bool showing = TryRead(out CursorInfo info);
        IntPtr handle = CopyIcon(showing ? info.Handle : Cursors.Default.Handle);
        if (handle == IntPtr.Zero)
            return null;
        if (TryGetGlyph(handle, out Glyph glyph))
            return new ScreenPointer(handle, glyph, showing ? info.Position : Cursor.Position);

        DestroyIcon(handle);
        return null;
    }

    public Rectangle FitAt(Point position, Rectangle bounds)
    {
        double scale = Math.Min(1, Math.Min((double)bounds.Width / glyph.Size.Width, (double)bounds.Height / glyph.Size.Height));
        var size = new Size(Math.Max(1, (int)Math.Floor(glyph.Size.Width * scale)), Math.Max(1, (int)Math.Floor(glyph.Size.Height * scale)));
        var location = new Point(
            Math.Clamp(position.X - (int)Math.Round(glyph.Hotspot.X * scale), bounds.Left, bounds.Right - size.Width),
            Math.Clamp(position.Y - (int)Math.Round(glyph.Hotspot.Y * scale), bounds.Top, bounds.Bottom - size.Height));
        return new Rectangle(location, size);
    }

    public void DrawWithin(Graphics target, Rectangle sprite, Rectangle clip) => Draw(target, handle, sprite, clip);
    public void Dispose()
    {
        IntPtr owned = Interlocked.Exchange(ref handle, IntPtr.Zero);
        if (owned != IntPtr.Zero)
            DestroyIcon(owned);
    }

    internal sealed class Live
    {
        private IntPtr previous;
        private Glyph glyph;

        public void DrawFrame(Graphics target, Rectangle area, Size size)
        {
            if (!TryRead(out CursorInfo info) || !area.Contains(info.Position))
                return;
            if (info.Handle != previous)
            {
                if (!TryGetGlyph(info.Handle, out glyph))
                    return;
                previous = info.Handle;
            }

            var local = new Point(info.Position.X - area.Left, info.Position.Y - area.Top);
            var sprite = glyph.BoundsAt(local);
            if (size != area.Size)
            {
                double horizontal = (double)size.Width / area.Width;
                double vertical = (double)size.Height / area.Height;
                sprite = new Rectangle((int)Math.Round(sprite.X * horizontal), (int)Math.Round(sprite.Y * vertical),
                    Math.Max(1, (int)Math.Round(sprite.Width * horizontal)), Math.Max(1, (int)Math.Round(sprite.Height * vertical)));
            }
            Draw(target, info.Handle, sprite, new Rectangle(Point.Empty, size));
        }
    }

    private readonly record struct Glyph(Point Hotspot, Size Size)
    {
        public Rectangle BoundsAt(Point position) => new(new Point(position.X - Hotspot.X, position.Y - Hotspot.Y), Size);
    }

    private static bool TryRead(out CursorInfo info)
    {
        info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        return GetCursorInfo(ref info) && (info.Flags & 3) == 1 && info.Handle != IntPtr.Zero;
    }

    private static bool TryGetGlyph(IntPtr handle, out Glyph glyph)
    {
        glyph = default;
        if (!GetIconInfo(handle, out IconInfo info))
            return false;

        try
        {
            bool monochrome = info.Color == IntPtr.Zero;
            IntPtr bitmap = monochrome ? info.Mask : info.Color;
            if (GetObject(bitmap, Marshal.SizeOf<BitmapInfo>(), out BitmapInfo data) == 0)
                return false;
            var size = new Size(data.Width, monochrome ? data.Height / 2 : data.Height);
            if (size.Width <= 0 || size.Height <= 0)
                return false;
            glyph = new Glyph(new Point(info.XHotspot, info.YHotspot), size);
            return true;
        }
        finally
        {
            if (info.Color != IntPtr.Zero) DeleteObject(info.Color);
            if (info.Mask != IntPtr.Zero) DeleteObject(info.Mask);
        }
    }

    private static void Draw(Graphics target, IntPtr handle, Rectangle sprite, Rectangle clip)
    {
        if (!sprite.IntersectsWith(clip))
            return;

        IntPtr dc = target.GetHdc();
        try
        {
            int saved = SaveDC(dc);
            if (saved == 0)
                return;
            try
            {
                IntersectClipRect(dc, clip.Left, clip.Top, clip.Right, clip.Bottom);
                DrawIconEx(dc, sprite.X, sprite.Y, handle, sprite.Width, sprite.Height, 0, IntPtr.Zero, 3);
            }
            finally { RestoreDC(dc, saved); }
        }
        finally { target.ReleaseHdc(dc); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo { public int Size, Flags; public IntPtr Handle; public Point Position; }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo { public int IsIcon, XHotspot, YHotspot; public IntPtr Mask, Color; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo { public int Type, Width, Height, WidthBytes; public ushort Planes, BitsPixel; public IntPtr Bits; }

    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("user32.dll")] private static extern IntPtr CopyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, uint step, IntPtr brush, uint flags);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetObject(IntPtr bitmap, int size, out BitmapInfo data);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32.dll")] private static extern int SaveDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool RestoreDC(IntPtr dc, int saved);
    [DllImport("gdi32.dll")] private static extern int IntersectClipRect(IntPtr dc, int left, int top, int right, int bottom);
}
