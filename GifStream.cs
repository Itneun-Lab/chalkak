using System.Text;

namespace Chalkak;

// GDI+ supplies indexed image blocks. This stream adds positions, delays, and transparency for each update.
internal sealed class GifStream : IDisposable
{
    private readonly BinaryWriter writer;
    private readonly byte[] globalPalette;

    public GifStream(Stream output, Size size, byte[] globalPalette)
    {
        writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        this.globalPalette = globalPalette;
        writer.Write("GIF89a"u8);
        writer.Write((ushort)size.Width);
        writer.Write((ushort)size.Height);
        writer.Write(new byte[] { 0xf7, 0, 0 });
        writer.Write(globalPalette);
        WriteLoop();
    }

    public GifStream(Stream output, byte[] originalHeader, byte[] globalPalette)
    {
        writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        this.globalPalette = globalPalette;
        writer.Write("GIF89a"u8);
        writer.Write(originalHeader.AsSpan(6));
        WriteLoop();
    }

    private void WriteLoop()
    {
        writer.Write(new byte[] { 0x21, 0xff, 0x0b });
        writer.Write("NETSCAPE2.0"u8);
        writer.Write(new byte[] { 3, 1, 0, 0, 0 });
    }

    public static int FindPaletteIndex(MemoryStream frame, Color color)
    {
        ReadOnlySpan<byte> bytes = RecordedBytes(frame);
        var block = ReadImageBlock(bytes);
        ReadOnlySpan<byte> palette = bytes.Slice(block.PaletteOffset, block.PaletteLength);
        for (int i = 0; i < palette.Length; i += 3)
            if (palette[i] == color.R && palette[i + 1] == color.G && palette[i + 2] == color.B)
                return i / 3;
        return -1;
    }

    public void WriteFrame(MemoryStream frame, Rectangle region, int transparentIndex, TimeSpan duration)
    {
        ReadOnlySpan<byte> bytes = RecordedBytes(frame);
        var block = ReadImageBlock(bytes);
        ReadOnlySpan<byte> palette = bytes.Slice(block.PaletteOffset, block.PaletteLength);
        bool localPalette = !palette.SequenceEqual(globalPalette);

        WriteControl((byte)(4 | (transparentIndex >= 0 ? 1 : 0)), (byte)Math.Max(0, transparentIndex),
            Math.Clamp((int)Math.Round(duration.TotalMilliseconds / 10), 1, ushort.MaxValue));
        writer.Write((byte)0x2c);
        writer.Write((ushort)region.X);
        writer.Write((ushort)region.Y);
        writer.Write((ushort)region.Width);
        writer.Write((ushort)region.Height);
        writer.Write((byte)((block.ImageFlags & 0x40) | (localPalette ? 0x80 | block.PaletteFlags : 0)));
        if (localPalette)
            writer.Write(palette);
        writer.Write(bytes[block.DataOffset..^1]);
    }

    public void WriteOriginalFrame(Stream source, GifTimeline.Frame frame, int duration, Span<byte> buffer)
    {
        WriteControl(frame.Flags, frame.TransparentIndex, duration);
        source.Position = frame.Offset;
        int remaining = frame.Length;
        while (remaining > 0)
        {
            int count = Math.Min(remaining, buffer.Length);
            source.ReadExactly(buffer[..count]);
            writer.Write(buffer[..count]);
            remaining -= count;
        }
    }

    private void WriteControl(byte flags, byte transparentIndex, int duration)
    {
        writer.Write(new byte[] { 0x21, 0xf9, 4 });
        writer.Write(flags);
        writer.Write((ushort)duration);
        writer.Write(transparentIndex);
        writer.Write((byte)0);
    }

    public void Finish() => writer.Write((byte)0x3b);
    public void Dispose() => writer.Dispose();

    private static ReadOnlySpan<byte> RecordedBytes(MemoryStream frame) => frame.GetBuffer().AsSpan(0, (int)frame.Length);

    private static ImageBlock ReadImageBlock(ReadOnlySpan<byte> bytes)
    {
        int paletteFlags = bytes[10] & 7;
        int paletteLength = (bytes[10] & 0x80) == 0 ? 0 : 3 * (2 << paletteFlags);
        int paletteOffset = 13;
        int cursor = paletteOffset + paletteLength;
        while (bytes[cursor] != 0x2c)
        {
            if (bytes[cursor] != 0x21)
                throw new InvalidDataException("GIF 이미지 프레임을 읽을 수 없습니다.");
            cursor += 2;
            while (bytes[cursor] != 0)
                cursor += bytes[cursor] + 1;
            cursor++;
        }

        byte imageFlags = bytes[cursor + 9];
        cursor += 10;
        if ((imageFlags & 0x80) != 0)
        {
            paletteFlags = imageFlags & 7;
            paletteLength = 3 * (2 << paletteFlags);
            paletteOffset = cursor;
            cursor += paletteLength;
        }

        if (paletteLength == 0)
            throw new InvalidDataException("GIF 프레임의 색상표를 읽을 수 없습니다.");
        return new ImageBlock(paletteOffset, paletteLength, imageFlags, paletteFlags, cursor);
    }

    private readonly record struct ImageBlock(int PaletteOffset, int PaletteLength, byte ImageFlags, int PaletteFlags, int DataOffset);
}
