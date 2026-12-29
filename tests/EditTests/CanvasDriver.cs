using System.Drawing.Imaging;
using System.Reflection;

namespace Chalkak;

/// <summary>Drives an <see cref="AnnotationCanvas"/> without a window: mouse and paint handlers are called directly.</summary>
internal sealed class CanvasDriver : IDisposable
{
    public static readonly Color Coral = Color.FromArgb(255, 99, 117);

    public AnnotationCanvas Canvas { get; }

    private readonly bool owned;

    public CanvasDriver(Bitmap image, int width = 600, int height = 400)
    {
        Canvas = new AnnotationCanvas(image) { Size = new Size(width, height), MarkColor = Coral };
        owned = true;
        _ = Canvas.Handle;
    }

    /// <summary>Drives a canvas that someone else owns, such as the one inside an editor.</summary>
    public CanvasDriver(AnnotationCanvas canvas)
    {
        Canvas = canvas;
        _ = canvas.Handle;
    }

    /// <summary>Where the image is shown inside the canvas.</summary>
    public Rectangle View => (Rectangle)Call("ImageBounds")!;

    /// <summary>The screen pixel under an image position, measured in image pixels from the top-left corner.</summary>
    public Point At(float x, float y)
    {
        Rectangle view = View;
        return new Point(view.Left + (int)MathF.Floor(x * Canvas.ViewScale), view.Top + (int)MathF.Floor(y * Canvas.ViewScale));
    }

    public void Zoom(float scale) => Call("ZoomTo", scale, (Point?)null);

    public void Down(Point at) => Call("OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0));

    public void Move(Point at) => Call("OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, at.X, at.Y, 0));

    public void Up(Point at) => Call("OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0));

    /// <summary>Presses at the first point, moves through the others and releases at the last one.</summary>
    public void Drag(AnnotationKind kind, Point from, params Point[] through)
    {
        Canvas.Kind = kind;
        Down(from);
        foreach (Point at in through)
            Move(at);
        Up(through.Length == 0 ? from : through[^1]);
    }

    /// <summary>What the canvas would show on screen.</summary>
    public Bitmap Paint()
    {
        var shown = new Bitmap(Canvas.Width, Canvas.Height, PixelFormat.Format24bppRgb);
        using var target = Graphics.FromImage(shown);
        target.Clear(Canvas.BackColor);
        Call("OnPaint", new PaintEventArgs(target, Canvas.ClientRectangle));
        return shown;
    }

    private object? Call(string name, params object?[] arguments)
    {
        MethodInfo method = typeof(AnnotationCanvas).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingMethodException(nameof(AnnotationCanvas), name);
        return method.Invoke(Canvas, arguments);
    }

    public void Dispose()
    {
        if (owned)
            Canvas.Dispose();
    }
}

internal static class Pictures
{
    public static Bitmap Solid(int width, int height, Color color) => Make(width, height, (_, _) => color);

    public static Bitmap Make(int width, int height, Func<int, int, Color> pixel)
    {
        var image = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
                image.SetPixel(x, y, pixel(x, y));
        }
        return image;
    }

    public static bool Same(Bitmap a, Bitmap b)
    {
        if (a.Size != b.Size)
            return false;
        for (int y = 0; y < a.Height; y++)
        {
            for (int x = 0; x < a.Width; x++)
            {
                if (a.GetPixel(x, y).ToArgb() != b.GetPixel(x, y).ToArgb())
                    return false;
            }
        }
        return true;
    }

    /// <summary>The centre of the ink on a white background, in pixel-edge coordinates of the picture.</summary>
    public static PointF InkCentre(Bitmap picture, Rectangle area)
    {
        double total = 0, sumX = 0, sumY = 0;
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                Color pixel = picture.GetPixel(x, y);
                double ink = 255 - Math.Min(pixel.R, Math.Min(pixel.G, pixel.B));
                total += ink;
                sumX += ink * (x + .5);
                sumY += ink * (y + .5);
            }
        }
        return new PointF((float)(sumX / total), (float)(sumY / total));
    }
}
