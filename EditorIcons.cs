using System.Drawing.Drawing2D;

namespace Chalkak;

internal enum EditorIcon
{
    Rectangle, Ellipse, Arrow, Text, Pen, Mosaic, Select, Crop, Number, EditText, Delete, Undo, Redo, Save, Pin,
    Line, Highlight, Copy, Close, Check, Plus, Minus, Fit, Region, FullScreen, Record, Stop, Timer, Clipboard,
    Folder, History, Settings, Keyboard, Image, OpenExternal, More, Cursor, Monitor, ChevronDown, Info, Opacity, Window, Scroll, Repeat,
    Erase, Sample, Blur
}

/// <summary>Line icons drawn on a 20 × 20 grid so they stay sharp at any DPI.</summary>
internal static class EditorIcons
{
    public static void Draw(Graphics graphics, Size client, int size, Color color, EditorIcon icon) =>
        Draw(graphics, new Rectangle((client.Width - size) / 2, (client.Height - size) / 2, size, size), color, icon);

    public static void Draw(Graphics graphics, Rectangle bounds, Color color, EditorIcon icon)
    {
        GraphicsState state = graphics.Save();
        int size = Math.Min(bounds.Width, bounds.Height);
        graphics.TranslateTransform(bounds.X + (bounds.Width - size) / 2f, bounds.Y + (bounds.Height - size) / 2f);
        graphics.ScaleTransform(size / 20f, size / 20f);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var pen = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);
        void Line(params PointF[] points) => graphics.DrawLines(pen, points);
        void Rounded(float x, float y, float w, float h, float r)
        {
            using var path = Appearance.RoundedRectangle(new RectangleF(x, y, w, h), r);
            graphics.DrawPath(pen, path);
        }

        switch (icon)
        {
            case EditorIcon.Rectangle:
                Rounded(3, 4, 14, 12, 1.5f);
                break;
            case EditorIcon.Ellipse:
                graphics.DrawEllipse(pen, 3, 3, 14, 14);
                break;
            case EditorIcon.Arrow:
                Line(new(4, 16), new(16, 4));
                Line(new(9, 4), new(16, 4), new(16, 11));
                break;
            case EditorIcon.Line:
                Line(new(4, 16), new(16, 4));
                break;
            case EditorIcon.Text:
            case EditorIcon.EditText:
                Line(new(4, 5), new(16, 5));
                Line(new(10, 5), new(10, 16));
                Line(new(7, 16), new(13, 16));
                if (icon == EditorIcon.EditText)
                    Line(new(15, 16), new(18, 13));
                break;
            case EditorIcon.Pen:
                Line(new(3, 17), new(4, 12), new(13, 3), new(17, 7), new(8, 16), new(3, 17));
                Line(new(11, 5), new(15, 9));
                break;
            case EditorIcon.Highlight:
                Line(new(12, 3), new(17, 8), new(10, 15), new(5, 15), new(5, 10), new(12, 3));
                Line(new(5, 15), new(3, 17));
                using (var marker = new Pen(Color.FromArgb(150, color), 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    graphics.DrawLine(marker, 8, 18.2f, 17, 18.2f);
                break;
            case EditorIcon.Mosaic:
                Rounded(2.5f, 2.5f, 15, 15, 2);
                graphics.FillRectangles(brush, [new RectangleF(3.5f, 3.5f, 4.5f, 4.5f), new RectangleF(8, 8, 4.5f, 4.5f),
                    new RectangleF(12.5f, 3.5f, 4, 4.5f), new RectangleF(3.5f, 12.5f, 4.5f, 4), new RectangleF(12.5f, 12.5f, 4, 4)]);
                break;
            case EditorIcon.Select:
            case EditorIcon.Cursor:
                Line(new(5, 2.5f), new(15.5f, 11), new(11, 11.5f), new(13.5f, 16.5f), new(11, 17.6f), new(8.6f, 12.6f), new(5, 15.6f), new(5, 2.5f));
                break;
            case EditorIcon.Crop:
                Line(new(5, 2), new(5, 15), new(18, 15));
                Line(new(2, 5), new(15, 5), new(15, 18));
                break;
            case EditorIcon.Number:
                graphics.DrawEllipse(pen, 2.5f, 2.5f, 15, 15);
                Line(new(8.3f, 7.4f), new(10.6f, 5.8f), new(10.6f, 14.2f));
                Line(new(8.2f, 14.2f), new(12.8f, 14.2f));
                break;
            case EditorIcon.Delete:
                Line(new(3, 5), new(17, 5));
                Line(new(7, 5), new(7, 3), new(13, 3), new(13, 5));
                Line(new(5, 5), new(6, 17), new(14, 17), new(15, 5));
                Line(new(8.3f, 8), new(8.3f, 14));
                Line(new(11.7f, 8), new(11.7f, 14));
                break;
            case EditorIcon.Redo:
                graphics.TranslateTransform(20, 0);
                graphics.ScaleTransform(-1, 1);
                goto case EditorIcon.Undo;
            case EditorIcon.Undo:
                Line(new(7, 4), new(3, 8), new(7, 12));
                graphics.DrawBezier(pen, 3, 8, 11, 6, 19, 8, 16, 16);
                break;
            case EditorIcon.Save:
                Line(new(10, 3), new(10, 12));
                Line(new(6, 9), new(10, 13), new(14, 9));
                Line(new(3, 13), new(3, 17), new(17, 17), new(17, 13));
                break;
            case EditorIcon.Pin:
                Line(new(8, 3), new(15, 3), new(13, 8), new(16, 11), new(16, 13), new(6, 13), new(6, 11),
                    new(9, 8), new(8, 3));
                Line(new(11, 13), new(11, 18));
                break;
            case EditorIcon.Copy:
                Rounded(7, 7, 10.5f, 10.5f, 2);
                Line(new(4, 13), new(3, 13), new(3, 3), new(13, 3), new(13, 4));
                break;
            case EditorIcon.Close:
                Line(new(5, 5), new(15, 15));
                Line(new(15, 5), new(5, 15));
                break;
            case EditorIcon.Check:
                Line(new(4, 10.5f), new(8, 14.5f), new(16, 5.5f));
                break;
            case EditorIcon.Plus:
                Line(new(10, 4), new(10, 16));
                Line(new(4, 10), new(16, 10));
                break;
            case EditorIcon.Minus:
                Line(new(4, 10), new(16, 10));
                break;
            case EditorIcon.Fit:
                Line(new(3, 7), new(3, 3), new(7, 3));
                Line(new(13, 3), new(17, 3), new(17, 7));
                Line(new(17, 13), new(17, 17), new(13, 17));
                Line(new(7, 17), new(3, 17), new(3, 13));
                break;
            case EditorIcon.Region:
                Line(new(3, 7.5f), new(3, 3), new(7.5f, 3));
                Line(new(12.5f, 3), new(17, 3), new(17, 7.5f));
                Line(new(17, 12.5f), new(17, 17), new(12.5f, 17));
                Line(new(7.5f, 17), new(3, 17), new(3, 12.5f));
                graphics.FillEllipse(brush, 7.6f, 7.6f, 4.8f, 4.8f);
                break;
            case EditorIcon.FullScreen:
            case EditorIcon.Monitor:
                Rounded(2, 3, 16, 11, 1.8f);
                Line(new(7, 17.2f), new(13, 17.2f));
                Line(new(10, 14), new(10, 17));
                if (icon == EditorIcon.FullScreen)
                {
                    Line(new(5.5f, 7.5f), new(5.5f, 6), new(7, 6));
                    Line(new(13, 6), new(14.5f, 6), new(14.5f, 7.5f));
                    Line(new(14.5f, 9.5f), new(14.5f, 11), new(13, 11));
                    Line(new(7, 11), new(5.5f, 11), new(5.5f, 9.5f));
                }
                break;
            case EditorIcon.Record:
                graphics.DrawEllipse(pen, 2.5f, 2.5f, 15, 15);
                graphics.FillEllipse(brush, 6.3f, 6.3f, 7.4f, 7.4f);
                break;
            case EditorIcon.Stop:
                Appearance.FillRounded(graphics, new RectangleF(5, 5, 10, 10), 2, color);
                break;
            case EditorIcon.Timer:
                graphics.DrawEllipse(pen, 3.5f, 4.5f, 13, 13);
                Line(new(10, 11), new(10, 7.6f));
                Line(new(10, 11), new(12.4f, 12.6f));
                Line(new(8, 2), new(12, 2));
                Line(new(15.6f, 4.4f), new(16.8f, 5.6f));
                break;
            case EditorIcon.Repeat:
                // Two arcs chasing each other round a circle.
                graphics.DrawArc(pen, 4, 4, 12, 12, 190, 140);
                graphics.DrawArc(pen, 4, 4, 12, 12, 10, 140);
                foreach (float degrees in new[] { 330f, 150f })
                {
                    double angle = degrees * Math.PI / 180;
                    float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
                    var tip = new PointF(10 + 6 * cos, 10 + 6 * sin);
                    // Back along the clockwise tangent (-sin, cos), spread out and in along the radius.
                    Line(new(tip.X + 2.8f * sin + 2.2f * cos, tip.Y - 2.8f * cos + 2.2f * sin), tip,
                        new(tip.X + 2.8f * sin - 2.2f * cos, tip.Y - 2.8f * cos - 2.2f * sin));
                }
                break;
            case EditorIcon.Clipboard:
                Rounded(4, 4, 12, 14, 2);
                Rounded(7, 2.4f, 6, 3.6f, 1.2f);
                Line(new(7.5f, 10), new(12.5f, 10));
                Line(new(7.5f, 13.4f), new(11, 13.4f));
                break;
            case EditorIcon.Folder:
                Line(new(2.5f, 15.5f), new(2.5f, 4.5f), new(8, 4.5f), new(10, 6.5f), new(17.5f, 6.5f), new(17.5f, 15.5f), new(2.5f, 15.5f));
                Line(new(2.5f, 9), new(17.5f, 9));
                break;
            case EditorIcon.History:
                graphics.DrawEllipse(pen, 3, 3, 14, 14);
                Line(new(10, 6.2f), new(10, 10), new(12.8f, 11.8f));
                break;
            case EditorIcon.Settings:
                for (int i = 0; i < 8; i++)
                {
                    double angle = i * Math.PI / 4;
                    graphics.DrawLine(pen, 10 + 5.6f * (float)Math.Cos(angle), 10 + 5.6f * (float)Math.Sin(angle),
                        10 + 8f * (float)Math.Cos(angle), 10 + 8f * (float)Math.Sin(angle));
                }
                graphics.DrawEllipse(pen, 4.4f, 4.4f, 11.2f, 11.2f);
                graphics.DrawEllipse(pen, 7.6f, 7.6f, 4.8f, 4.8f);
                break;
            case EditorIcon.Keyboard:
                Rounded(2, 5, 16, 11, 2);
                foreach (float x in new[] { 5.2f, 8.4f, 11.6f, 14.8f })
                    graphics.FillEllipse(brush, x - .9f, 7.9f, 1.8f, 1.8f);
                Line(new(6.5f, 12.6f), new(13.5f, 12.6f));
                break;
            case EditorIcon.Image:
                Rounded(2.5f, 3.5f, 15, 13, 2);
                graphics.DrawEllipse(pen, 5.5f, 6.5f, 3, 3);
                Line(new(3, 15), new(8, 10.5f), new(11.5f, 13.5f), new(13.5f, 11.5f), new(17, 14.5f));
                break;
            case EditorIcon.OpenExternal:
                Line(new(11, 3), new(17, 3), new(17, 9));
                Line(new(17, 3), new(9.5f, 10.5f));
                Line(new(14, 12), new(14, 17), new(3, 17), new(3, 6), new(8, 6));
                break;
            case EditorIcon.More:
                foreach (float x in new[] { 4.5f, 10f, 15.5f })
                    graphics.FillEllipse(brush, x - 1.4f, 8.6f, 2.8f, 2.8f);
                break;
            case EditorIcon.ChevronDown:
                Line(new(5.5f, 8), new(10, 12.5f), new(14.5f, 8));
                break;
            case EditorIcon.Info:
                graphics.DrawEllipse(pen, 2.5f, 2.5f, 15, 15);
                Line(new(10, 9), new(10, 14));
                graphics.FillEllipse(brush, 9, 5.4f, 2, 2);
                break;
            case EditorIcon.Opacity:
                graphics.DrawEllipse(pen, 3, 3, 14, 14);
                using (var half = new GraphicsPath())
                {
                    half.AddArc(3, 3, 14, 14, 90, 180);
                    half.CloseFigure();
                    graphics.FillPath(brush, half);
                }
                break;
            case EditorIcon.Window:
                Rounded(2, 3, 16, 14, 2);
                Line(new(2, 7), new(18, 7));
                break;
            case EditorIcon.Scroll:
                Rounded(2.5f, 2.5f, 9, 15, 1.8f);
                Line(new(5, 6.5f), new(9, 6.5f));
                Line(new(5, 10), new(9, 10));
                Line(new(5, 13.5f), new(7.5f, 13.5f));
                Line(new(15.5f, 3.5f), new(15.5f, 16));
                Line(new(12.8f, 13.3f), new(15.5f, 16), new(18.2f, 13.3f));
                break;
            case EditorIcon.Erase:
                // A dashed selection with a solid patch over its middle.
                Line(new(2.5f, 5.5f), new(2.5f, 3.5f), new(4.5f, 3.5f));
                Line(new(8.5f, 3.5f), new(11.5f, 3.5f));
                Line(new(15.5f, 3.5f), new(17.5f, 3.5f), new(17.5f, 5.5f));
                Line(new(17.5f, 9), new(17.5f, 11));
                Line(new(17.5f, 14.5f), new(17.5f, 16.5f), new(15.5f, 16.5f));
                Line(new(11.5f, 16.5f), new(8.5f, 16.5f));
                Line(new(4.5f, 16.5f), new(2.5f, 16.5f), new(2.5f, 14.5f));
                Line(new(2.5f, 11), new(2.5f, 9));
                Appearance.FillRounded(graphics, new RectangleF(5.5f, 6.8f, 9, 6.4f), 1.2f, color);
                break;
            case EditorIcon.Sample:
                // Eyedropper: bulb at the top right, collar across the neck, glass tube down to the tip.
                graphics.FillEllipse(brush, 11.8f, 2.2f, 6, 6);
                Line(new(10, 6), new(14, 10));
                Line(new(11, 7), new(4.5f, 13.5f), new(3.5f, 16.5f), new(6.5f, 15.5f), new(13, 9));
                break;
            case EditorIcon.Blur:
                // A water drop with a soft lower part.
                using (var drop = new GraphicsPath())
                using (var soft = new SolidBrush(Color.FromArgb(110, color)))
                {
                    drop.AddArc(4.5f, 6.5f, 11, 11, -35, 250);
                    drop.AddLine(5.5f, 8.85f, 10, 2.5f);
                    drop.CloseFigure();
                    graphics.FillPie(soft, 4.5f, 6.5f, 11, 11, 0, 180);
                    graphics.DrawPath(pen, drop);
                }
                break;
        }
        graphics.Restore(state);
    }
}
