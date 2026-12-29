using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Chalkak;

/// <summary>How a mark's border and fill are painted, kept apart from the UI so the rules can be tested.</summary>
internal static class MarkStyle
{
    public const int DefaultFillOpacity = 50;

    // The panel shows transparency (100 − opacity); marks store opacity. Each label sits at the index of its value.
    public static readonly int[] BorderOpacities = [100, 75, 50, 25, 0];
    public static readonly string[] BorderLabels = ["0%", "25%", "50%", "75%", "테두리 없음"];
    public static readonly int[] FillOpacities = [100, 75, 50, 25];
    public static readonly string[] FillLabels = ["0%", "25%", "50%", "75%"];

    public static int Alpha(int percent) => (percent * 255 + 50) / 100;

    /// <summary>The style after choosing a border opacity. Removing the border of an unfilled shape fills it with the line colour.</summary>
    public static (int Border, Color? Fill) BorderChanged(int border, Color? fill, Color stroke) =>
        (border, border == 0 && fill is null ? Color.FromArgb(255, stroke) : fill);

    /// <summary>The style after choosing a fill. Removing the fill of a shape without a border brings the border back.</summary>
    public static (int Border, Color? Fill) FillChanged(int border, Color? fill) =>
        (border == 0 && fill is null ? 100 : border, fill);

    /// <summary>The area to fill. Under a translucent border it stops at the line's inner edge, so the two do not stack into a band.</summary>
    public static RectangleF FillBounds(RectangleF bounds, int border, float width)
    {
        if (border is <= 0 or >= 100)
            return bounds;
        RectangleF inner = RectangleF.Inflate(bounds, -width / 2, -width / 2);
        return inner.Width > 0 && inner.Height > 0 ? inner : bounds;
    }

    /// <summary>The commonest colour among the pixels, so strays such as text edges do not tint it. White when there are none.</summary>
    public static Color Dominant(ReadOnlySpan<int> argb)
    {
        // Colours that agree in the top five bits of every channel count as one.
        static int Group(int pixel) => pixel & 0xF8F8F8;

        var counts = new Dictionary<int, int>();
        foreach (int pixel in argb)
            counts[Group(pixel)] = counts.GetValueOrDefault(Group(pixel)) + 1;
        if (counts.Count == 0)
            return Color.White;

        int most = counts.Values.Max();
        // Walking the pixels rather than the counts gives a tie to the group that appeared first.
        int winner = 0;
        foreach (int pixel in argb)
        {
            if (counts[Group(pixel)] == most)
            {
                winner = Group(pixel);
                break;
            }
        }
        int red = 0, green = 0, blue = 0;
        foreach (int pixel in argb)
        {
            if (Group(pixel) != winner)
                continue;
            red += (pixel >> 16) & 255;
            green += (pixel >> 8) & 255;
            blue += pixel & 255;
        }
        return Color.FromArgb((red + most / 2) / most, (green + most / 2) / most, (blue + most / 2) / most);
    }

    /// <summary>The colour around an area: the commonest one in the 1px ring just outside it, corners included.</summary>
    /// <param name="limit">The part of the picture still kept, such as a crop; pixels outside it never count.</param>
    public static Color Surrounding(Bitmap source, Rectangle area, Rectangle? limit = null)
    {
        var image = new Rectangle(Point.Empty, source.Size);
        if (limit is Rectangle kept)
            image.Intersect(kept);
        area.Intersect(image);
        var pixels = new List<int>();
        if (area.Width <= 0 || area.Height <= 0)
            return Dominant(CollectionsMarshal.AsSpan(pixels));
        void Read(int x, int y, int width, int height)
        {
            Rectangle strip = Rectangle.Intersect(image, new Rectangle(x, y, width, height));
            if (strip.Width <= 0 || strip.Height <= 0)
                return;
            BitmapData data = source.LockBits(strip, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new int[strip.Width];
                for (int line = 0; line < strip.Height; line++)
                {
                    Marshal.Copy(data.Scan0 + line * data.Stride, row, 0, row.Length);
                    pixels.AddRange(row);
                }
            }
            finally
            {
                source.UnlockBits(data);
            }
        }

        // The top and bottom rows take the corners, so the columns run only between them.
        Read(area.Left - 1, area.Top - 1, area.Width + 2, 1);
        Read(area.Left - 1, area.Bottom, area.Width + 2, 1);
        Read(area.Left - 1, area.Top, 1, area.Height);
        Read(area.Right, area.Top, 1, area.Height);
        if (pixels.Count == 0)
        {
            // Nothing lies outside an area that is the whole picture, so its own outermost pixels stand in.
            Read(area.Left, area.Top, area.Width, 1);
            Read(area.Left, area.Bottom - 1, area.Width, 1);
            Read(area.Left, area.Top + 1, 1, area.Height - 2);
            Read(area.Right - 1, area.Top + 1, 1, area.Height - 2);
        }
        return Dominant(CollectionsMarshal.AsSpan(pixels));
    }

    /// <summary>Blurs a 24 bpp picture in place with three box passes, which comes close to a Gaussian blur.
    /// Samples past an edge repeat the edge pixel.</summary>
    public static void Blur(Bitmap picture, int radius)
    {
        int width = picture.Width, height = picture.Height, stride = width * 3;
        BitmapData data = picture.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
        try
        {
            var pixels = new byte[stride * height];
            for (int y = 0; y < height; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * stride, stride);
            var across = new byte[pixels.Length];
            // Columns are taken in bands, so that each step down reads neighbouring bytes.
            const int band = 192;
            for (int pass = 0; pass < 3; pass++)
            {
                Parallel.For(0, height, y =>
                {
                    for (int channel = 0; channel < 3; channel++)
                        Average(pixels, across, y * stride + channel, 3, width, radius);
                });
                Parallel.For(0, (stride + band - 1) / band, index =>
                {
                    for (int x = index * band; x < Math.Min(stride, (index + 1) * band); x++)
                        Average(across, pixels, x, stride, height, radius);
                });
            }
            for (int y = 0; y < height; y++)
                Marshal.Copy(pixels, y * stride, data.Scan0 + y * data.Stride, stride);
        }
        finally
        {
            picture.UnlockBits(data);
        }
    }

    /// <summary>Replaces each sample of one line with the mean of those within the radius, kept as a running sum.</summary>
    private static void Average(byte[] from, byte[] to, int first, int step, int count, int radius)
    {
        int window = 2 * radius + 1;
        int sum = 0;
        for (int i = -radius; i <= radius; i++)
            sum += from[first + Math.Clamp(i, 0, count - 1) * step];
        for (int i = 0; i < count; i++)
        {
            to[first + i * step] = (byte)((sum + radius) / window);
            sum += from[first + Math.Min(i + radius + 1, count - 1) * step] - from[first + Math.Max(i - radius, 0) * step];
        }
    }
}
