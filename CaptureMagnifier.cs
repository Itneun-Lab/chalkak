using System.Drawing.Drawing2D;

namespace Chalkak;

/// <summary>A zoomed view of the pixels around the pointer, with its position and colour, shown while choosing an area.</summary>
internal readonly record struct CaptureMagnifier(Point Point, Rectangle Monitor, Rectangle Bounds, float Scale)
{
    private const int Radius = 8;
    private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;

    private static int Cell(float scale) => Math.Max(6, (int)Math.Round(8 * scale));
    private static int Inset(float scale) => (int)Math.Round(6 * scale);
    private static int Caption(float scale) => (int)Math.Round(44 * scale);
    private int Px(int value) => (int)Math.Round(value * Scale);

    public static CaptureMagnifier At(Point point, Rectangle monitor, float scale)
    {
        int preview = (Radius * 2 + 1) * Cell(scale);
        int width = preview + Inset(scale) * 2;
        int height = preview + Inset(scale) + Caption(scale);
        int gap = (int)Math.Round(24 * scale);
        int x = point.X + gap + width <= monitor.Right ? point.X + gap : point.X - gap - width;
        int y = point.Y + gap + height <= monitor.Bottom ? point.Y + gap : point.Y - gap - height;
        return new(point, monitor, new Rectangle(
            Math.Clamp(x, monitor.Left, Math.Max(monitor.Left, monitor.Right - width)),
            Math.Clamp(y, monitor.Top, Math.Max(monitor.Top, monitor.Bottom - height)), width, height), scale);
    }

    /// <summary>The area to repaint, including the shadow.</summary>
    public Rectangle Dirty => Rectangle.Inflate(Bounds, Px(8), Px(8));

    public static Color? ColorAt(Bitmap snapshot, Point point) =>
        point.X >= 0 && point.Y >= 0 && point.X < snapshot.Width && point.Y < snapshot.Height ? snapshot.GetPixel(point.X, point.Y) : null;

    public static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public void Draw(Graphics graphics, Bitmap snapshot, Point desktopOrigin)
    {
        int cell = Cell(Scale), inset = Inset(Scale), size = (Radius * 2 + 1) * cell;
        Appearance.PaintShadow(graphics, Bounds, Px(10), Px(6));
        Appearance.PaintFrame(graphics, Bounds, Px(10), Appearance.Overlay, Appearance.Outline);

        var view = new Rectangle(Bounds.Left + inset, Bounds.Top + inset, size, size);
        var sample = new Rectangle(Point.X - Radius, Point.Y - Radius, Radius * 2 + 1, Radius * 2 + 1);
        var pixels = Rectangle.Intersect(sample, Rectangle.Intersect(Monitor, new Rectangle(Point.Empty, snapshot.Size)));
        GraphicsState state = graphics.Save();
        using (var clip = Appearance.RoundedRectangle(view, Px(6)))
            graphics.SetClip(clip);
        using (var well = new SolidBrush(Appearance.Canvas))
            graphics.FillRectangle(well, view);
        if (!pixels.IsEmpty)
        {
            var destination = new Rectangle(view.X + (pixels.X - sample.X) * cell, view.Y + (pixels.Y - sample.Y) * cell,
                pixels.Width * cell, pixels.Height * cell);
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(snapshot, destination, pixels, GraphicsUnit.Pixel);
        }
        graphics.PixelOffsetMode = PixelOffsetMode.Default;
        graphics.SmoothingMode = SmoothingMode.None;
        using (var grid = new Pen(Color.FromArgb(26, 0, 0, 0)))
        {
            for (int i = 1; i <= Radius * 2; i++)
            {
                graphics.DrawLine(grid, view.X + i * cell, view.Top, view.X + i * cell, view.Bottom);
                graphics.DrawLine(grid, view.Left, view.Y + i * cell, view.Right, view.Y + i * cell);
            }
        }
        using (var band = new SolidBrush(Color.FromArgb(44, Appearance.Accent)))
        {
            graphics.FillRectangle(band, view.X + Radius * cell, view.Top, cell, Radius * cell);
            graphics.FillRectangle(band, view.X + Radius * cell, view.Y + (Radius + 1) * cell, cell, Radius * cell);
            graphics.FillRectangle(band, view.Left, view.Y + Radius * cell, Radius * cell, cell);
            graphics.FillRectangle(band, view.X + (Radius + 1) * cell, view.Y + Radius * cell, Radius * cell, cell);
        }
        var center = new Rectangle(view.X + Radius * cell, view.Y + Radius * cell, cell, cell);
        graphics.DrawRectangle(Pens.Black, center.X - 1, center.Y - 1, center.Width + 1, center.Height + 1);
        graphics.DrawRectangle(Pens.White, center.X, center.Y, center.Width - 1, center.Height - 1);
        graphics.Restore(state);

        Font body = Appearance.UiFont(8.25f);
        Font strong = Appearance.UiFont(8.5f, FontStyle.Bold);
        int top = view.Bottom + Px(7);
        TextRenderer.DrawText(graphics, $"X {Point.X + desktopOrigin.X}   Y {Point.Y + desktopOrigin.Y}", body, new Point(view.Left + Px(2), top), Appearance.Muted, Flags);
        if (ColorAt(snapshot, Point) is not Color color)
            return;
        int second = top + body.Height + Px(4);
        int swatch = Px(12);
        var chip = new Rectangle(view.Left + Px(2), second + (strong.Height - swatch) / 2, swatch, swatch);
        Appearance.PaintFrame(graphics, chip, Px(3), color, Appearance.Blend(color, Color.White, .35f));
        TextRenderer.DrawText(graphics, Hex(color), strong, new Point(chip.Right + Px(6), second), Appearance.Foreground, Flags);
        Font key = Appearance.UiFont(7.5f, FontStyle.Bold);
        Size label = TextRenderer.MeasureText(graphics, "복사", body, Size.Empty, Flags);
        int right = view.Right - Px(2);
        TextRenderer.DrawText(graphics, "복사", body, new Point(right - label.Width, second), Appearance.Subtle, Flags);
        Size cap = TextRenderer.MeasureText(graphics, "C", key, Size.Empty, Flags);
        Appearance.DrawKeyChip(graphics, "C", key, new Point(right - label.Width - Px(5) - cap.Width - Math.Max(5, key.Height / 3) * 2,
            second + (strong.Height - key.Height) / 2 - Px(2)), Appearance.Surface, Appearance.Foreground, out _);
    }
}
