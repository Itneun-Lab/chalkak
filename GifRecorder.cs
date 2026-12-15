using System.Diagnostics;
using System.Drawing.Imaging;

namespace Chalkak;

internal static class GifRecorder
{
    public const int MaximumSeconds = 60;
    public static readonly int[] FrameRates = [5, 10, 15, 20];
    public static async Task RecordAsync(Rectangle area, string output, int framesPerSecond,
        bool showCursor, ClickIndicators? clicks, CancellationToken stop)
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
        var cursor = showCursor ? new ScreenPointer.Live() : null;

        var interval = TimeSpan.FromSeconds(1d / framesPerSecond);
        var limit = TimeSpan.FromSeconds(MaximumSeconds);
        var clock = Stopwatch.StartNew();
        TimeSpan previousTime = TimeSpan.Zero;
        TimeSpan? stopTime = null;
        Rectangle pendingRegion = Rectangle.Empty;
        int pendingTransparency = -1;

        do
        {
            TimeSpan capturedAt = clock.Elapsed;
            DesktopCapture.Copy(area, painter, monitors);
            clicks?.DrawFrame(painter);
            cursor?.DrawFrame(painter, area, size);
            if (optimizer.TryEncode(image, encodedFrame, out Rectangle region, out int transparent))
            {
                TimeSpan frameTime = GifTime(capturedAt);
                if (!pendingRegion.IsEmpty)
                    gif.WriteFrame(pendingFrame, pendingRegion, pendingTransparency, frameTime - previousTime);
                pendingFrame.SetLength(0);
                encodedFrame.WriteTo(pendingFrame);
                pendingRegion = region;
                pendingTransparency = transparent;
                previousTime = frameTime;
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

        TimeSpan end = stopTime ?? clock.Elapsed;
        if (end > limit)
            end = limit;
        TimeSpan lastDuration = GifTime(end) - previousTime;
        gif.WriteFrame(pendingFrame, pendingRegion, pendingTransparency, lastDuration < interval ? interval : lastDuration);
        gif.Finish();
    }

    private static TimeSpan GifTime(TimeSpan time) => TimeSpan.FromMilliseconds(Math.Round(time.TotalMilliseconds / 10) * 10);
}
