using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Chalkak;

internal sealed class GifFrameOptimizer : IDisposable
{
    private const byte Transparent = 255;
    private const int NearestPhase = 16 << 8;
    private static readonly Color TransparentMarker = Color.FromArgb(1, 254, 1);
    private static readonly Color[] Colors = BuildPalette();
    private static readonly byte[] CubeLevels = BuildLevels(5);
    private static readonly byte[] GrayLevels = BuildLevels(40);
    public static readonly byte[] PaletteBytes = Colors.SelectMany(color => new[] { color.R, color.G, color.B }).ToArray();

    private readonly Size size;
    private readonly Rectangle full;
    private readonly bool dither;
    private readonly byte[] sourceRow;
    private readonly byte[] patchRow;
    private byte[] previous;
    private byte[] current;
    private Bitmap? patch;
    private bool hasPrevious;

    public GifFrameOptimizer(Size size, bool dither = true)
    {
        this.size = size;
        this.dither = dither;
        full = new Rectangle(Point.Empty, size);
        sourceRow = new byte[size.Width * 3];
        patchRow = new byte[size.Width];
        previous = new byte[size.Width * size.Height];
        current = new byte[previous.Length];
    }

    public bool TryEncode(Bitmap image, MemoryStream output, out Rectangle region, out int transparentIndex)
    {
        Quantize(image);
        region = hasPrevious ? FindChanges() : full;
        transparentIndex = -1;
        if (region.IsEmpty)
            return false;

        if (patch?.Size != region.Size)
        {
            patch?.Dispose();
            patch = new Bitmap(region.Width, region.Height, PixelFormat.Format8bppIndexed);
            var palette = patch.Palette;
            Colors.CopyTo(palette.Entries, 0);
            patch.Palette = palette;
        }

        EncodePatch(output, region, hasPrevious);
        if (hasPrevious)
        {
            transparentIndex = GifStream.FindPaletteIndex(output, TransparentMarker);
            if (transparentIndex < 0)
                EncodePatch(output, region, maskUnchanged: false);
        }

        (previous, current) = (current, previous);
        hasPrevious = true;
        return true;
    }

    private void Quantize(Bitmap image)
    {
        BitmapData data = image.LockBits(full, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            for (int y = 0; y < size.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), sourceRow, 0, sourceRow.Length);
                int index = y * size.Width;
                int phaseRow = (y & 3) * 4;
                for (int x = 0, i = 0; x < size.Width; x++, i += 3)
                {
                    int phase = dither ? (phaseRow + (x & 3)) << 8 : NearestPhase;
                    int blue = sourceRow[i];
                    int green = sourceRow[i + 1];
                    int red = sourceRow[i + 2];
                    // Dithering is anchored to the output pixels so still areas compare equal across frames.
                    if ((uint)(red - green + 4) <= 8 && (uint)(blue - green + 4) <= 8)
                    {
                        int shade = GrayLevels[phase + (red + green + blue) / 3];
                        current[index++] = (byte)(shade == 0 ? 0 : shade == 40 ? 215 : 215 + shade);
                    }
                    else
                        current[index++] = (byte)(CubeLevels[phase + red] * 36 + CubeLevels[phase + green] * 6 + CubeLevels[phase + blue]);
                }
            }
        }
        finally { image.UnlockBits(data); }
    }

    private Rectangle FindChanges()
    {
        int top = size.Height;
        int bottom = -1;
        int left = size.Width;
        int right = -1;
        for (int y = 0; y < size.Height; y++)
        {
            int offset = y * size.Width;
            var before = previous.AsSpan(offset, size.Width);
            var after = current.AsSpan(offset, size.Width);
            if (before.SequenceEqual(after))
                continue;

            top = Math.Min(y, top);
            bottom = y;
            for (int x = 0; x < left; x++)
                if (before[x] != after[x]) { left = x; break; }
            for (int x = size.Width - 1; x > right; x--)
                if (before[x] != after[x]) { right = x; break; }
        }

        return bottom < 0 ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
    }

    private void EncodePatch(MemoryStream output, Rectangle region, bool maskUnchanged)
    {
        var image = patch!;
        BitmapData data = image.LockBits(new Rectangle(Point.Empty, region.Size), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
        try
        {
            for (int y = 0; y < region.Height; y++)
            {
                int offset = (region.Top + y) * size.Width + region.Left;
                IntPtr row = IntPtr.Add(data.Scan0, y * data.Stride);
                if (!maskUnchanged)
                {
                    Marshal.Copy(current, offset, row, region.Width);
                    continue;
                }

                for (int x = 0; x < region.Width; x++)
                {
                    byte color = current[offset + x];
                    patchRow[x] = previous[offset + x] == color ? Transparent : color;
                }
                Marshal.Copy(patchRow, 0, row, region.Width);
            }
        }
        finally { image.UnlockBits(data); }
        output.SetLength(0);
        image.Save(output, ImageFormat.Gif);
    }

    private static Color[] BuildPalette()
    {
        var colors = new Color[256];
        int index = 0;
        for (int red = 0; red < 256; red += 51)
            for (int green = 0; green < 256; green += 51)
                for (int blue = 0; blue < 256; blue += 51)
                    colors[index++] = Color.FromArgb(red, green, blue);
        for (int i = 1; i <= 39; i++)
        {
            int shade = (i * 255 + 20) / 40;
            colors[index++] = Color.FromArgb(shade, shade, shade);
        }
        colors[Transparent] = TransparentMarker;
        return colors;
    }

    private static byte[] BuildLevels(int levels)
    {
        ReadOnlySpan<int> bayer = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];
        var map = new byte[(bayer.Length + 1) * 256];
        for (int phase = 0; phase <= bayer.Length; phase++)
        {
            int threshold = phase == bayer.Length ? 16 * 255 : (2 * bayer[phase] + 1) * 255;
            for (int value = 0; value < 256; value++)
            {
                int position = value * levels;
                map[phase * 256 + value] = (byte)(position / 255 + (position % 255 * 32 > threshold ? 1 : 0));
            }
        }
        return map;
    }

    public void Dispose() => patch?.Dispose();
}
