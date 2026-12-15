using System.Buffers.Binary;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Chalkak;

internal sealed class GifTimeline
{
    private readonly byte[] header;
    private readonly List<Frame> frames;
    public int Duration => frames[^1].End;
    public Size Size { get; }

    private GifTimeline(byte[] header, Size size, List<Frame> frames)
    {
        this.header = header;
        this.frames = frames;
        Size = size;
    }

    public static GifTimeline Read(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        var screen = reader.ReadBytes(13);
        if (screen.Length != 13 || !screen.AsSpan(0, 3).SequenceEqual("GIF"u8))
            throw new InvalidDataException("GIF 파일을 읽을 수 없습니다.");
        var size = new Size(BinaryPrimitives.ReadUInt16LittleEndian(screen.AsSpan(6)), BinaryPrimitives.ReadUInt16LittleEndian(screen.AsSpan(8)));
        int colors = (screen[10] & 0x80) == 0 ? 0 : 3 * (2 << (screen[10] & 7));
        byte[] header = [.. screen, .. reader.ReadBytes(colors)];
        var frames = new List<Frame>();
        int time = 0;
        (byte flags, byte transparent, int delay) = (0, 0, 10);
        var file = reader.BaseStream;
        while (file.Position < file.Length)
        {
            long offset = file.Position;
            switch (reader.ReadByte())
            {
                case 0x3b:
                    if (frames.Count == 0 || size.Width == 0 || size.Height == 0)
                        throw new InvalidDataException("재생할 GIF 프레임이 없습니다.");
                    return new GifTimeline(header, size, frames);
                case 0x21:
                    if (reader.ReadByte() == 0xf9)
                    {
                        if (reader.ReadByte() != 4)
                            throw new InvalidDataException("GIF 프레임 정보를 읽을 수 없습니다.");
                        flags = reader.ReadByte();
                        delay = Math.Max(1, (int)reader.ReadUInt16());
                        transparent = reader.ReadByte();
                        reader.ReadByte();
                    }
                    else
                        SkipBlocks(reader);
                    break;
                case 0x2c:
                    var bounds = new Rectangle(reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16());
                    byte imageFlags = reader.ReadByte();
                    if ((imageFlags & 0x80) != 0)
                        file.Position += 3 * (2 << (imageFlags & 7));
                    reader.ReadByte();
                    SkipBlocks(reader);
                    frames.Add(new Frame(offset, checked((int)(file.Position - offset)), time, checked(time + delay), flags, transparent, bounds));
                    time += delay;
                    (flags, transparent, delay) = (0, 0, 10);
                    break;
                default:
                    throw new InvalidDataException("GIF 이미지 블록을 읽을 수 없습니다.");
            }
        }
        throw new InvalidDataException("GIF 파일이 완전하지 않습니다.");
    }

    public Size GetOutputSize(int maximumEdge)
    {
        if (maximumEdge <= 0 || maximumEdge >= Math.Max(Size.Width, Size.Height))
            return Size;
        double scale = (double)maximumEdge / Math.Max(Size.Width, Size.Height);
        return new Size(Math.Max(1, (int)Math.Round(Size.Width * scale)), Math.Max(1, (int)Math.Round(Size.Height * scale)));
    }

    public void ExportRange(string input, string output, int start, int end, Size outputSize)
    {
        if (start < 0 || end > Duration || start >= end)
            throw new ArgumentOutOfRangeException(nameof(start));
        using var source = File.OpenRead(input);
        using var destination = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
        bool resized = outputSize != Size;
        using var writer = resized ? new GifStream(destination, outputSize, GifFrameOptimizer.PaletteBytes)
            : new GifStream(destination, header, header[13..]);
        var buffer = new byte[64 * 1024];
        int first = frames.FindIndex(frame => frame.End > start);
        bool canCopy = !resized && frames.All(frame => (frame.Flags & 0x1c) <= 4);
        using var decoded = first != 0 || !canCopy ? Image.FromFile(input) : null;
        // The source GIF is already dithered. Reapplying a spatial pattern after scaling creates visible interference.
        using var optimizer = decoded is null ? null : new GifFrameOptimizer(outputSize, dither: !resized);
        using var image = decoded is null ? null : new Bitmap(outputSize.Width, outputSize.Height, PixelFormat.Format24bppRgb);
        using var canvas = image is null ? null : Graphics.FromImage(image);
        using var attributes = resized ? new ImageAttributes() : null;
        Rectangle target = new(Point.Empty, outputSize);
        if (resized)
        {
            canvas!.InterpolationMode = InterpolationMode.HighQualityBicubic;
            canvas.PixelOffsetMode = PixelOffsetMode.Half;
            attributes!.SetWrapMode(WrapMode.TileFlipXY);
        }
        using var block = new MemoryStream();
        using var pending = new MemoryStream();
        Rectangle patch = Rectangle.Empty;
        int mask = -1;
        int pendingDelay = 0;

        for (int i = first; i < frames.Count && frames[i].Start < end; i++)
        {
            Frame frame = frames[i];
            int delay = Math.Min(end, frame.End) - Math.Max(start, frame.Start);
            if (canCopy && (i != first || i == 0 || (frame.Bounds == new Rectangle(Point.Empty, Size) && (frame.Flags & 1) == 0)))
            {
                writer.WriteOriginalFrame(source, frame, delay, buffer);
                continue;
            }

            // A trimmed first image must stand on its own, even when its source is a transparent update.
            decoded!.SelectActiveFrame(FrameDimension.Time, i);
            canvas!.Clear(Color.Black);
            if (resized)
                canvas.DrawImage(decoded, target, 0, 0, Size.Width, Size.Height, GraphicsUnit.Pixel, attributes);
            else
                canvas.DrawImageUnscaled(decoded, 0, 0);
            if (!optimizer!.TryEncode(image!, block, out Rectangle changes, out int transparent))
            {
                pendingDelay += delay;
                continue;
            }
            if (canCopy)
            {
                writer.WriteFrame(block, changes, transparent, TimeSpan.FromMilliseconds(delay * 10d));
                continue;
            }
            if (!patch.IsEmpty)
                writer.WriteFrame(pending, patch, mask, TimeSpan.FromMilliseconds(pendingDelay * 10d));
            pending.SetLength(0);
            block.WriteTo(pending);
            (patch, mask, pendingDelay) = (changes, transparent, delay);
        }
        if (!patch.IsEmpty)
            writer.WriteFrame(pending, patch, mask, TimeSpan.FromMilliseconds(pendingDelay * 10d));
        writer.Finish();
    }

    private static void SkipBlocks(BinaryReader reader)
    {
        for (int count = reader.ReadByte(); count != 0; count = reader.ReadByte())
            reader.BaseStream.Position += count;
    }

    internal readonly record struct Frame(long Offset, int Length, int Start, int End, byte Flags, byte TransparentIndex, Rectangle Bounds);
}
