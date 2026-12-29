using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Chalkak;

internal static class GifRecorder
{
    public const int MaximumSeconds = 60;
    public static readonly int[] FrameRates = [5, 10, 15, 20];
    public static async Task RecordAsync(Rectangle area, string output, int framesPerSecond,
        bool showCursor, ClickIndicators? clicks, CancellationToken stop, Action<Graphics>? grab = null)
    {
        Size size = area.Size;
        using var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
        using var gif = new GifStream(file, size, GifFrameOptimizer.PaletteBytes);
        using var optimizer = new GifFrameOptimizer(size);
        using var encodedFrame = new MemoryStream();
        using var pendingFrame = new MemoryStream();
        var monitors = DesktopCapture.Monitors();
        using var image = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using var painter = Graphics.FromImage(image);
        grab ??= target => DesktopCapture.Copy(area, target, monitors);
        var cursor = showCursor ? new ScreenPointer.Live() : null;

        var interval = TimeSpan.FromSeconds(1d / framesPerSecond);
        var limit = TimeSpan.FromSeconds(MaximumSeconds);
        var clock = Stopwatch.StartNew();
        TimeSpan previousTime = TimeSpan.Zero;
        TimeSpan? stopTime = null;
        Rectangle pendingRegion = Rectangle.Empty;
        int pendingTransparency = -1;
        ExceptionDispatchInfo? unreadable = null;

        do
        {
            TimeSpan capturedAt = clock.Elapsed;
            bool read = true;
            try { grab(painter); }
            catch (ExternalException ex)
            {
                // The screen cannot be read for a moment (locked, or behind a secure prompt). No frame is written,
                // so the one before stays on screen until the next that can be read.
                unreadable = ExceptionDispatchInfo.Capture(ex);
                read = false;
            }
            if (read)
            {
                clicks?.DrawFrame(painter);
                cursor?.DrawFrame(painter, area, size);
                if (optimizer.TryEncode(image, encodedFrame, out Rectangle region, out int transparent))
                {
                    // The first frame covers the recording from its start, even when earlier reads failed.
                    TimeSpan frameTime = pendingRegion.IsEmpty ? TimeSpan.Zero : GifTime(capturedAt);
                    if (!pendingRegion.IsEmpty)
                        gif.WriteFrame(pendingFrame, pendingRegion, pendingTransparency, frameTime - previousTime);
                    pendingFrame.SetLength(0);
                    encodedFrame.WriteTo(pendingFrame);
                    pendingRegion = region;
                    pendingTransparency = transparent;
                    previousTime = frameTime;
                }
            }

            TimeSpan nextFrame = capturedAt + interval;
            TimeSpan wait = (nextFrame < limit ? nextFrame : limit) - clock.Elapsed;
            if (wait > TimeSpan.Zero && !stop.IsCancellationRequested)
            {
                try { await Task.Delay(wait, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    stopTime = clock.Elapsed;
                }
            }
        } while (!stop.IsCancellationRequested && clock.Elapsed < limit);

        if (pendingRegion.IsEmpty)
            unreadable?.Throw();
        TimeSpan end = stopTime ?? clock.Elapsed;
        if (end > limit)
            end = limit;
        TimeSpan lastDuration = GifTime(end) - previousTime;
        gif.WriteFrame(pendingFrame, pendingRegion, pendingTransparency, lastDuration < interval ? interval : lastDuration);
        gif.Finish();
    }

    private static TimeSpan GifTime(TimeSpan time) => TimeSpan.FromMilliseconds(Math.Round(time.TotalMilliseconds / 10) * 10);
}
