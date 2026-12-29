using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Chalkak;

/// <summary>
/// Fingerprints of a frame, one per 32-pixel block of every row. A moving scrollbar thumb, a fixed side panel or an
/// animation then spoils only the blocks it covers instead of whole rows.
/// </summary>
internal sealed class FrameSignature
{
    public const int BlockWidth = 32;
    /// <summary>Pixels at the right edge left out of matching: room for a vertical scrollbar whose thumb moves with every frame.</summary>
    public const int ScrollbarAllowance = 32;
    private readonly ulong[] hashes;
    private readonly bool[] detailed;
    private readonly int[] detailedPerRow;

    public FrameSignature(Bitmap frame)
    {
        Width = frame.Width;
        Height = frame.Height;
        Blocks = (Width + BlockWidth - 1) / BlockWidth;
        Usable = Width > ScrollbarAllowance * 3 ? (Width - ScrollbarAllowance) / BlockWidth : Blocks;
        hashes = new ulong[Height * Blocks];
        detailed = new bool[Height * Blocks];
        detailedPerRow = new int[Height];
        BitmapData data = frame.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var row = new int[Width];
            for (int y = 0; y < Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, Width);
                for (int block = 0; block < Blocks; block++)
                {
                    int start = block * BlockWidth, end = Math.Min(Width, start + BlockWidth);
                    int first = row[start] & 0xFFFFFF;
                    bool varied = false;
                    ulong hash = 14695981039346656037UL;
                    for (int x = start; x < end; x++)
                    {
                        int pixel = row[x] & 0xFFFFFF;
                        varied |= pixel != first;
                        hash = (hash ^ (uint)pixel) * 1099511628211UL;
                    }
                    hashes[y * Blocks + block] = hash;
                    detailed[y * Blocks + block] = varied;
                    if (varied && block < Usable)
                        detailedPerRow[y]++;
                }
            }
        }
        finally { frame.UnlockBits(data); }
    }

    public int Width { get; }
    public int Height { get; }
    public int Blocks { get; }
    /// <summary>Blocks used for matching, from the left edge up to the scrollbar allowance.</summary>
    public int Usable { get; }

    /// <summary>The share of blocks that are identical in both frames, from 0 to 1.</summary>
    public double Agreement(FrameSignature other)
    {
        if (other.Width != Width || other.Height != Height)
            return 0;
        int same = 0;
        for (int i = 0; i < hashes.Length; i++)
            if (hashes[i] == other.hashes[i])
                same++;
        return hashes.Length == 0 ? 1 : (double)same / hashes.Length;
    }

    /// <summary>The share of blocks with detail in either frame that differ, from 0 to 1: near 1 once the content has moved.</summary>
    public double Replaced(FrameSignature other)
    {
        if (other.Width != Width || other.Height != Height)
            return 1;
        int compared = 0, different = 0;
        for (int i = 0; i < hashes.Length; i++)
            if (detailed[i] || other.detailed[i])
            {
                compared++;
                if (hashes[i] != other.hashes[i])
                    different++;
            }
        return compared == 0 ? 0 : (double)different / compared;
    }

    private int RowDifference(int row, FrameSignature other, int otherRow)
    {
        int different = 0, a = row * Blocks, b = otherRow * Blocks;
        for (int block = 0; block < Usable; block++)
            if (hashes[a + block] != other.hashes[b + block])
                different++;
        return different;
    }

    /// <summary>
    /// Finds how far the content moved up from <paramref name="before"/> to <paramref name="after"/>. Rows that stay put
    /// at the top and bottom (browser chrome, sticky bars) are set aside first; the remaining band is compared at every
    /// shift, counting only blocks with some detail, and the best agreement wins. Returns null when nothing fits well.
    /// </summary>
    public static ScrollMatch? Match(FrameSignature before, FrameSignature after, int expectedShift = 0)
    {
        if (before.Width != after.Width || before.Height != after.Height)
            return null;
        int height = before.Height;
        // A row still counts as unchanged when only a couple of blocks differ, such as a caret or a small spinner, but never
        // when every compared block differs: in a narrow area that is the content moving.
        int tolerance = Math.Min(Math.Max(2, before.Usable / 32), before.Usable - 1);
        int same = 0, top = 0;
        while (same < height && before.RowDifference(same, after, same) <= tolerance)
        {
            // Plain rows match anywhere, so a run of them proves nothing: the fixed band ends at its last row with detail.
            if (before.detailedPerRow[same] > 0)
                top = same + 1;
            same++;
        }
        if (same == height)
        {
            if (Identical(before, after))
                return new ScrollMatch(0, 0, 0, 1);
            // Every row changed a little. That is a small animation, or narrow content (a column of short lines) that moved:
            // compare the whole frame and let staying put win if it fits.
            // Only a scored fit counts as a move here; a shift inferred from blank rows would read an animation as scrolling.
            ScrollMatch? whole = MatchBand(before, after, 0, 0, 0, expectedShift);
            return whole is { Shift: > 0, Score: > 0 }
                ? whole with { FixedBottom = Deferred(before, after, 0, 0, 0, 0, whole.Shift) }
                : new ScrollMatch(0, 0, 0, 1);
        }
        int sameBelow = 0, bottom = 0;
        while (sameBelow < height - same && before.RowDifference(height - 1 - sameBelow, after, height - 1 - sameBelow) <= tolerance)
        {
            if (before.detailedPerRow[height - 1 - sameBelow] > 0)
                bottom = sameBelow + 1;
            sameBelow++;
        }

        ScrollMatch? chosen = MatchBand(before, after, top, same, bottom, expectedShift);
        if (chosen is null)
        {
            // A bar that has just appeared at the top, such as a header that sticks once the page moves, can outweigh sparse
            // content. Set it aside and look again.
            int appeared = NewRowsAtTop(before, after);
            if (appeared > top && appeared <= height / 3)
            {
                top = appeared;
                same = Math.Max(same, appeared);
                chosen = MatchBand(before, after, top, same, bottom, expectedShift);
            }
        }
        if (chosen is null || chosen.Shift == 0)
            return chosen;
        return chosen with { FixedBottom = Deferred(before, after, top, same, bottom, sameBelow, chosen.Shift) };
    }

    /// <summary>
    /// Compares the band between the fixed rows at every shift, counting only blocks with some detail, and picks the best
    /// agreement; falls back to <see cref="BlankGap"/> when the shared rows are plain. Returns null when nothing fits well.
    /// </summary>
    private static ScrollMatch? MatchBand(FrameSignature before, FrameSignature after, int top, int same, int bottom, int expectedShift)
    {
        int height = before.Height, blocks = before.Blocks, usable = before.Usable;
        int band = height - top - bottom;
        if (band <= 0)
            return null;

        // Upper bounds on how many blocks a shift can compare, so hopeless shifts are dropped after a few rows.
        var beforeDetail = new long[band + 1];
        var afterDetail = new long[band + 1];
        for (int i = 0; i < band; i++)
        {
            beforeDetail[i + 1] = beforeDetail[i] + before.detailedPerRow[top + i];
            afterDetail[i + 1] = afterDetail[i] + after.detailedPerRow[top + i];
        }

        int minimumOverlap = Math.Max(8, band / 10);
        int minimumCompared = Math.Max(16, usable);
        var candidates = new List<ScrollMatch>();
        double best = 0;
        for (int shift = 0; shift <= band - minimumOverlap; shift++)
        {
            int overlap = band - shift;
            long possible = beforeDetail[band] - beforeDetail[shift] + afterDetail[overlap];
            if (possible < minimumCompared)
                continue;
            long compared = 0, matched = 0, missed = 0;
            // Keep searching shifts that could still come within reach of the best score so far.
            long allowed = (long)Math.Ceiling(possible * (1 - Math.Max(0, best - .05)));
            bool hopeless = false;
            for (int i = 0; i < overlap && !hopeless; i++)
            {
                if (before.detailedPerRow[top + shift + i] == 0 && after.detailedPerRow[top + i] == 0)
                    continue;
                int a = (top + shift + i) * blocks, b = (top + i) * blocks;
                for (int block = 0; block < usable; block++)
                {
                    if (!before.detailed[a + block] && !after.detailed[b + block])
                        continue;
                    compared++;
                    if (before.hashes[a + block] == after.hashes[b + block])
                        matched++;
                    else if (++missed > allowed)
                    {
                        hopeless = true;
                        break;
                    }
                }
            }
            if (hopeless || compared < minimumCompared)
                continue;
            double score = (double)matched / compared;
            candidates.Add(new ScrollMatch(shift, 0, band, score));
            best = Math.Max(best, score);
        }

        if (best < MinimumScore)
            return BlankGap(before, after, top, same, band, minimumOverlap, expectedShift);
        // Repeating content can fit at several shifts; prefer staying put, then the shift the wheel should have produced.
        var close = candidates.Where(candidate => candidate.Score >= best - .02).ToList();
        return close.FirstOrDefault(candidate => candidate.Shift == 0) ??
            (expectedShift > 0 ? close.MinBy(candidate => Math.Abs(candidate.Shift - expectedShift)) : close.MinBy(candidate => candidate.Shift));
    }

    /// <summary>
    /// How many rows at the bottom of <paramref name="before"/> to leave for later frames. Rows that stay put there (a fixed
    /// bar) wait for the last frame, and so do rows that disagree with the shift (a banner that changes, a button floating
    /// over the page), since they hide content the next frame shows. The next frame must still be able to supply every row
    /// left to it, which it cannot do under its own fixed top rows or under a bar that has just appeared at its top.
    /// </summary>
    private static int Deferred(FrameSignature before, FrameSignature after, int top, int same, int bottom, int sameBelow, int shift)
    {
        int height = before.Height;
        int overlap = height - top - shift;
        int appeared = 0;
        for (int i = 0; i < overlap; i++)
        {
            if (before.RowDifference(top + shift + i, after, top + i) > 0)
                appeared = i + 1;
            else if (after.detailedPerRow[top + i] > 0)
                break;
        }
        int covered = 0;
        for (int i = 0; i < overlap; i++)
        {
            int row = height - 1 - i;
            if (before.RowDifference(row, after, row - shift) > 0)
                covered = i + 1;
            else if (before.detailedPerRow[row] > 0)
                break;
        }
        int room = Math.Max(0, height - Math.Max(same, top + appeared) - shift);
        // A detected fixed bar is always left for the last frame, as before; anything else only as far as the room allows.
        return Math.Max(Math.Min(sameBelow, Math.Max(bottom, room)), Math.Min(covered, room));
    }

    public const double MinimumScore = .6;

    /// <summary>
    /// When the rows the two frames share are plain background, no shift can be read from them. Any shift that keeps the
    /// last detail of the first frame out of the shared rows and the first detail of the second frame in its new rows keeps
    /// all content; only the length of the blank gap can be off. The wheel's expected distance is used within that range.
    /// </summary>
    private static ScrollMatch? BlankGap(FrameSignature before, FrameSignature after, int top, int same, int band, int minimumOverlap, int expected)
    {
        // Detail on exactly the same rows of both frames is content that stayed put while something on it changed (a video,
        // an animation, a rotating banner), not a scroll across blank rows: that would have moved the detail.
        bool anyDetail = false, samePlaces = true, everyRow = true;
        for (int i = 0; i < band && samePlaces; i++)
        {
            bool a = before.detailedPerRow[top + i] > 0, b = after.detailedPerRow[top + i] > 0;
            anyDetail |= a || b;
            samePlaces = a == b;
            everyRow &= a && b;
        }
        // With detail on every row there is no blank row to tell content that stayed put from a jump past the overlap. Call
        // that lost when the change covers most of the area; a smaller part, such as a banner between still rows, stayed put.
        if (anyDetail && samePlaces)
            return everyRow && band * 3 >= before.Height * 2 ? null : new ScrollMatch(0, 0, band, 0);
        int lastBefore = -1;
        for (int i = band - 1; i >= 0; i--)
            if (before.detailedPerRow[top + i] > 0) { lastBefore = i; break; }
        int firstAfter = band;
        for (int i = 0; i < band; i++)
            if (after.detailedPerRow[top + i] > 0) { firstAfter = i; break; }
        int least = Math.Max(lastBefore + 1, band - firstAfter);
        int most = band - minimumOverlap;
        if (least <= 0 || least > most)
            return null;
        int shift = Math.Clamp(expected > 0 ? expected : least, least, most);
        int agreed = 0;
        for (int i = 0; i < band - shift; i++)
        {
            int a = top + shift + i, b = top + i;
            if (before.RowDifference(a, after, b) == 0)
                agreed++;
            // The plain lower part of a fixed header stays put over plain page rows of another colour.
            else if (b >= same || before.detailedPerRow[a] > 0 || after.detailedPerRow[b] > 0)
                return null;
        }
        // The shift rests on the shared rows agreeing, so enough of them must actually have been compared.
        return agreed >= Math.Max(4, minimumOverlap / 2) ? new ScrollMatch(shift, 0, band, 0) : null;
    }

    /// <summary>
    /// Rows at the top of <paramref name="after"/> that appear nowhere in <paramref name="before"/>: a bar that showed up
    /// with this scroll, such as a header that sticks once the page has moved. Page content at the top was in the earlier frame.
    /// </summary>
    private static int NewRowsAtTop(FrameSignature before, FrameSignature after)
    {
        var seen = new HashSet<ulong>();
        for (int row = 0; row < before.Height; row++)
            seen.Add(before.RowKey(row));
        int rows = 0;
        while (rows < after.Height && !seen.Contains(after.RowKey(rows)))
            rows++;
        return rows;
    }

    private ulong RowKey(int row)
    {
        ulong key = 14695981039346656037UL;
        for (int block = 0; block < Usable; block++)
            key = (key ^ hashes[row * Blocks + block]) * 1099511628211UL;
        return key;
    }

    private static bool Identical(FrameSignature before, FrameSignature after)
    {
        for (int row = 0; row < before.Height; row++)
            if (before.RowDifference(row, after, row) > 0)
                return false;
        return true;
    }
}

/// <summary>
/// How far content moved between two frames; how many rows at the bottom stayed put (left for the last frame); the height
/// of the scrolling band between fixed bars; and how well the frames agreed, 0 when the shift was inferred from blank rows.
/// </summary>
internal sealed record ScrollMatch(int Shift, int FixedBottom, int Band, double Score);

internal enum StitchStep { Added, Unchanged, Lost }

/// <summary>
/// Builds one tall image from frames of the same area taken while the content scrolls down. Each frame contributes the
/// rows below what earlier frames already supplied; a bar that stays at the bottom of every frame is added only once, at the end.
/// </summary>
internal sealed class ScrollStitcher : IDisposable
{
    private readonly List<Bitmap> slices = [];
    private Bitmap? last;
    private FrameSignature? lastSignature;
    private int lastOffset;
    private int committed;
    private long[] edgeAgreement = [];
    private long edgeRows;

    public ScrollStitcher(int maximumHeight) => MaximumHeight = maximumHeight;

    public int MaximumHeight { get; }
    public int Frames { get; private set; }
    /// <summary>The height the image would have if it were finished now.</summary>
    public int Height => last is null ? 0 : Math.Min(MaximumHeight, lastOffset + last.Height);
    public FrameSignature? LastSignature => lastSignature;
    public ScrollMatch? LastMatch { get; private set; }

    /// <summary>
    /// Adds the next frame. When it is <see cref="StitchStep.Added"/> the stitcher owns <paramref name="frame"/>;
    /// otherwise the caller still owns it.
    /// </summary>
    public StitchStep Add(Bitmap frame, FrameSignature signature, int expectedShift = 0)
    {
        if (last is null || lastSignature is null)
        {
            last = frame;
            lastSignature = signature;
            Frames = 1;
            return StitchStep.Added;
        }

        ScrollMatch? match = FrameSignature.Match(lastSignature, signature, expectedShift);
        if (match is null)
            return StitchStep.Lost;
        if (match.Shift == 0)
            return StitchStep.Unchanged;

        MeasureEdge(last, frame, match.Shift);
        Commit(last, lastOffset, last.Height - match.FixedBottom);
        last.Dispose();
        last = frame;
        lastSignature = signature;
        lastOffset += match.Shift;
        LastMatch = match;
        Frames++;
        return StitchStep.Added;
    }

    /// <summary>
    /// The width of a vertical scrollbar along the right edge, or 0. Its thumb shows as a narrow run of columns near the
    /// edge that disagree with the content shift on the same rows; the plain track around it looks like the edge column.
    /// </summary>
    public int ScrollbarWidth()
    {
        if (edgeRows == 0 || last is null)
            return 0;
        int strip = edgeAgreement.Length;
        double Share(int column) => edgeAgreement[column] / (double)edgeRows;
        int end = strip;
        while (end > 0 && Share(end - 1) >= .99)
            end--;
        int start = end;
        while (start > 0 && Share(start - 1) < .97)
            start--;
        if (end - start < 3 || strip - end > 6 || start == 0)
            return 0;
        double low = Enumerable.Range(start, end - start).Min(Share), high = Enumerable.Range(start, end - start).Max(Share);
        if (high - low > .05)
            return 0;

        int left = start;
        BitmapData data = last.LockBits(new Rectangle(last.Width - strip, 0, strip, last.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[strip * 3];
            var alike = new int[strip];
            for (int y = 0; y < last.Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                int edge = (strip - 1) * 3;
                for (int column = 0; column < start; column++)
                    if (row[column * 3] == row[edge] && row[column * 3 + 1] == row[edge + 1] && row[column * 3 + 2] == row[edge + 2])
                        alike[column]++;
            }
            while (left > 0 && start - left < 6 && alike[left - 1] >= last.Height * .9)
                left--;
        }
        finally { last.UnlockBits(data); }
        return strip - left;
    }

    /// <summary>Finishes the image with everything the last frame shows, without a scrollbar along the right edge.</summary>
    public Bitmap Compose()
    {
        if (last is null)
            throw new InvalidOperationException("No frames were captured.");
        Commit(last, lastOffset, last.Height);
        int width = last.Width - ScrollbarWidth();
        var result = new Bitmap(width, committed, PixelFormat.Format24bppRgb);
        try
        {
            BitmapData target = result.LockBits(new Rectangle(Point.Empty, result.Size), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int y = 0;
                int bytes = width * 3;
                var buffer = new byte[bytes];
                foreach (Bitmap slice in slices)
                {
                    BitmapData source = slice.LockBits(new Rectangle(Point.Empty, slice.Size), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                    try
                    {
                        for (int row = 0; row < slice.Height; row++, y++)
                        {
                            Marshal.Copy(source.Scan0 + row * source.Stride, buffer, 0, bytes);
                            Marshal.Copy(buffer, 0, target.Scan0 + y * target.Stride, bytes);
                        }
                    }
                    finally { slice.UnlockBits(source); }
                }
            }
            finally { result.UnlockBits(target); }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>
    /// For each column of the right-edge strip, counts rows that agree once the content shift is applied, in the middle
    /// of the shared rows where fixed bars are unlikely. Page content agrees; a scrollbar thumb does not.
    /// </summary>
    private void MeasureEdge(Bitmap before, Bitmap after, int shift)
    {
        int strip = Math.Min(FrameSignature.ScrollbarAllowance, before.Width / 4);
        int overlap = before.Height - shift;
        if (strip <= 0 || overlap < 8)
            return;
        if (edgeAgreement.Length != strip)
        {
            edgeAgreement = new long[strip];
            edgeRows = 0;
        }
        int left = before.Width - strip;
        var area = new Rectangle(left, 0, strip, before.Height);
        BitmapData a = before.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            BitmapData b = after.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                var rowA = new byte[strip * 3];
                var rowB = new byte[strip * 3];
                for (int y = overlap / 4; y < overlap * 3 / 4; y++)
                {
                    Marshal.Copy(a.Scan0 + (y + shift) * a.Stride, rowA, 0, rowA.Length);
                    Marshal.Copy(b.Scan0 + y * b.Stride, rowB, 0, rowB.Length);
                    for (int x = 0; x < strip; x++)
                        if (rowA[x * 3] == rowB[x * 3] && rowA[x * 3 + 1] == rowB[x * 3 + 1] && rowA[x * 3 + 2] == rowB[x * 3 + 2])
                            edgeAgreement[x]++;
                    edgeRows++;
                }
            }
            finally { after.UnlockBits(b); }
        }
        finally { before.UnlockBits(a); }
    }

    private void Commit(Bitmap frame, int offset, int end)
    {
        Debug.Assert(offset <= committed || committed == 0, "A frame must overlap what is already stitched.");
        int from = Math.Max(0, committed - offset);
        end = Math.Min(end, MaximumHeight - offset);
        if (end <= from)
            return;
        slices.Add(CopyRows(frame, from, end - from));
        committed = offset + end;
    }

    /// <summary>A plain copy of some rows. Bitmap.Clone can share data with its source, which then must outlive it.</summary>
    private static Bitmap CopyRows(Bitmap frame, int from, int count)
    {
        var slice = new Bitmap(frame.Width, count, PixelFormat.Format24bppRgb);
        BitmapData source = frame.LockBits(new Rectangle(0, from, frame.Width, count), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            BitmapData target = slice.LockBits(new Rectangle(0, 0, frame.Width, count), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                var buffer = new byte[frame.Width * 3];
                for (int row = 0; row < count; row++)
                {
                    Marshal.Copy(source.Scan0 + row * source.Stride, buffer, 0, buffer.Length);
                    Marshal.Copy(buffer, 0, target.Scan0 + row * target.Stride, buffer.Length);
                }
            }
            finally { slice.UnlockBits(target); }
        }
        catch
        {
            frame.UnlockBits(source);
            slice.Dispose();
            throw;
        }
        frame.UnlockBits(source);
        return slice;
    }

    public void Dispose()
    {
        foreach (Bitmap slice in slices)
            slice.Dispose();
        slices.Clear();
        last?.Dispose();
        last = null;
    }
}
