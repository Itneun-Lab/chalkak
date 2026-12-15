using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Chalkak;

/// <summary>
/// Shots of one screen area, each saved as soon as it is taken into a folder of its own: on a timer, on request, or both.
/// The pixels come from the grab function, so a test can supply images without reading the screen.
/// </summary>
internal sealed class RepeatSession
{
    /// <summary>Seconds between timed shots; 0 takes shots only on request.</summary>
    public static readonly int[] Intervals = [0, 1, 2, 5, 10, 30, 60];

    private readonly Func<Bitmap> grab;
    private readonly Func<DateTime> now;
    private byte[]? previous;
    private TimeSpan nextDue;
    private Task tail = Task.CompletedTask;
    private int taken;
    private int saved;
    private int pending;

    public RepeatSession(string parent, int interval, bool skipSame, Func<Bitmap> grab, Func<DateTime>? now = null)
    {
        this.grab = grab;
        this.now = now ?? (() => DateTime.Now);
        Interval = interval;
        SkipSame = skipSame;
        string name = $"반복 캡처 {this.now():yyyy-MM-dd HH-mm-ss}";
        Folder = Path.Combine(parent, name);
        for (int copy = 2; Directory.Exists(Folder); copy++)
            Folder = Path.Combine(parent, $"{name} ({copy})");
    }

    /// <summary>Where the shots go. It is created with the first one, so a session without shots leaves nothing behind.</summary>
    public string Folder { get; }
    public int Interval { get; }
    public bool SkipSame { get; }
    /// <summary>Shots taken, counting any still being written.</summary>
    public int Taken => taken;
    public int Saved => Volatile.Read(ref saved);
    public int Skipped { get; private set; }
    /// <summary>Shots that could not be taken because the screen could not be read, as while it is locked.</summary>
    public int Missed { get; private set; }
    public string? LastSaved { get; private set; }
    /// <summary>The first problem writing a shot; the session should stop when it is set.</summary>
    public Exception? Failure { get; private set; }
    /// <summary>Completes when every shot taken so far has been written.</summary>
    public Task Completion => tail;

    public static string Describe(int interval) => interval == 0 ? "키로만" : interval < 60 ? $"{interval}초" : $"{interval / 60}분";

    /// <summary>
    /// Whether a timed shot is due. None is due while a shot is still being written, so that a slow disk cannot let them pile up;
    /// the next one is then taken as soon as the write finishes.
    /// </summary>
    public bool IsDue(TimeSpan elapsed) => Interval > 0 && Volatile.Read(ref pending) == 0 && elapsed >= nextDue;

    /// <summary>How long until the next timed shot; null when shots are taken only on request.</summary>
    public TimeSpan? Until(TimeSpan elapsed) => Interval > 0 ? (nextDue > elapsed ? nextDue - elapsed : TimeSpan.Zero) : null;

    /// <summary>
    /// Takes a shot now. A timed shot the same as the one before is skipped when <see cref="SkipSame"/> is on, and null is returned;
    /// a requested shot is always kept. When the screen cannot be read (locked, or behind a secure prompt) the shot is missed,
    /// null is returned and the session goes on. Otherwise returns the task that writes it.
    /// </summary>
    public Task? Shoot(TimeSpan elapsed, bool requested)
    {
        if (!requested && Interval > 0)
        {
            // Keep to the rhythm of the interval; after a long pause (a slow write), start counting again from now.
            nextDue += TimeSpan.FromSeconds(Interval);
            if (nextDue <= elapsed)
                nextDue = elapsed + TimeSpan.FromSeconds(Interval);
        }

        Bitmap image;
        try { image = grab(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            Debug.WriteLine(ex);
            Missed++;
            return null;
        }
        try
        {
            byte[] pixels = Pixels(image);
            if (!requested && SkipSame && previous is not null && pixels.AsSpan().SequenceEqual(previous))
            {
                Skipped++;
                image.Dispose();
                return null;
            }
            previous = pixels;
        }
        catch
        {
            image.Dispose();
            throw;
        }

        string path = Path.Combine(Folder, $"{++taken:D4}_{now():HH-mm-ss}.png");
        Interlocked.Increment(ref pending);
        return tail = WriteAfterAsync(tail, image, path);
    }

    /// <summary>Removes the folder if no shot was written into it.</summary>
    public void RemoveIfEmpty()
    {
        try
        {
            if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any())
                Directory.Delete(Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }

    /// <summary>Writes the shots one after another, in the order they were taken.</summary>
    private async Task WriteAfterAsync(Task before, Bitmap image, string path)
    {
        try
        {
            // An earlier shot reports its own failure.
            try { await before; }
            catch (Exception) { }
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Folder);
                try { image.Save(path, ImageFormat.Png); }
                catch
                {
                    try { File.Delete(path); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
                    throw;
                }
            });
            Interlocked.Increment(ref saved);
            LastSaved = path;
        }
        catch (Exception ex)
        {
            Failure ??= ex;
            throw;
        }
        finally
        {
            image.Dispose();
            Interlocked.Decrement(ref pending);
        }
    }

    /// <summary>The visible pixels row by row, without the padding a bitmap may keep at the end of each row.</summary>
    private static byte[] Pixels(Bitmap image)
    {
        var bounds = new Rectangle(Point.Empty, image.Size);
        BitmapData data = image.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int row = image.Width * 3;
            byte[] pixels = new byte[row * image.Height];
            for (int y = 0; y < image.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * row, row);
            return pixels;
        }
        finally { image.UnlockBits(data); }
    }
}

/// <summary>
/// The small panel beside an area being captured again and again: how many shots so far and when the next one comes,
/// with buttons to take one now or to stop. It never takes the focus, so the window being captured keeps looking active.
/// </summary>
internal sealed class RepeatControls : Form
{
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 200 };
    private readonly bool framed;

    private RepeatControls(Rectangle area, RepeatSession session, Stopwatch clock, string shortcut, Action shoot, Action stop)
    {
        Text = "찰칵 · 반복 캡처";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Appearance.Overlay;
        ForeColor = Appearance.Foreground;
        Font = Appearance.UiFont(9f);

        // Sizes are in 96-DPI units; the form scales them for the monitor its handle is created on.
        var status = new RepeatStatus(session, clock, shortcut) { Location = new Point(14, 8), Size = new Size(244, 42) };
        var take = Appearance.Button("찍기", ButtonTone.Secondary, EditorIcon.Region);
        take.AccessibleName = "한 장 찍기";
        take.AutoSize = false;
        take.Size = new Size(76, 36);
        take.Location = new Point(status.Right + 8, 11);
        take.Click += (_, _) => shoot();
        var stopButton = Appearance.Button("정지", ButtonTone.Danger, EditorIcon.Stop);
        stopButton.AutoSize = false;
        stopButton.Size = new Size(80, 36);
        stopButton.Location = new Point(take.Right + 6, 11);
        stopButton.Click += (_, _) =>
        {
            stopButton.Enabled = take.Enabled = false;
            stop();
        };
        Controls.AddRange([status, take, stopButton]);
        ClientSize = new Size(stopButton.Right + 12, 58);
        Paint += (_, e) =>
        {
            if (framed)
                return;
            using var edge = new Pen(Color.FromArgb(150, Appearance.Accent));
            e.Graphics.DrawRectangle(edge, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        };

        var anchor = Screen.FromRectangle(area);
        // Create the handle on the monitor the panel will use, so the size used for placement is already scaled for it.
        Location = anchor.WorkingArea.Location;
        Appearance.RoundCorners(Handle);
        framed = Appearance.SetBorderColor(Handle, Appearance.Blend(Appearance.Overlay, Appearance.Accent, .6f));
        refresh.Tick += (_, _) => status.Invalidate();
        Shown += (_, _) => refresh.Start();
    }

    /// <summary>
    /// Builds and places the panel without showing it: beside the area, or inside it but left out of the shots where
    /// Windows allows that. Returns null when neither is possible.
    /// </summary>
    public static RepeatControls? Create(Rectangle area, RepeatSession session, Stopwatch clock, string shortcut, Action shoot, Action stop)
    {
        var form = new RepeatControls(area, session, clock, shortcut, shoot, stop);
        var anchor = Screen.FromRectangle(area);
        Point? location = CaptureWindows.FindPanelLocation(area, form.Size, anchor);
        if (location is null)
        {
            var work = anchor.WorkingArea;
            if (form.Width > work.Width || form.Height > work.Height || !RecordingOutline.TryExcludeFromCapture(form.Handle))
            {
                form.Dispose();
                return null;
            }
            location = new Point(work.Left + (work.Width - form.Width) / 2, work.Top + Math.Min(12, work.Height - form.Height));
        }
        form.Location = location.Value;
        return form;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return parameters;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            refresh.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>The shot count, elapsed time and the wait for the next timed shot.</summary>
    private sealed class RepeatStatus : Control
    {
        private readonly RepeatSession session;
        private readonly Stopwatch clock;
        private readonly string shortcut;

        public RepeatStatus(RepeatSession session, Stopwatch clock, string shortcut)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            this.session = session;
            this.clock = clock;
            this.shortcut = shortcut;
            AccessibleRole = AccessibleRole.StaticText;
            AccessibleName = "반복 캡처 중";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            int Px(int value) => LogicalToDeviceUnits(value);
            g.Clear(Appearance.Overlay);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            TimeSpan elapsed = clock.Elapsed;
            int dot = Px(10);
            using (var brush = new SolidBrush(Appearance.Accent))
                g.FillEllipse(brush, 0, Px(5), dot, dot);

            Font strong = Appearance.For(this, Appearance.UiFont(10.5f, FontStyle.Bold));
            Font caption = Appearance.For(this, Appearance.CaptionFont);
            const TextFormatFlags line = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            string count = $"{session.Taken:N0}장";
            Size countSize = TextRenderer.MeasureText(g, count, strong, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, count, strong, new Point(dot + Px(8), 0), Appearance.Foreground, TextFormatFlags.NoPadding);
            string time = elapsed.TotalHours >= 1 ? $"{(int)elapsed.TotalHours}:{elapsed:mm\\:ss}" : $"{elapsed:mm\\:ss}";
            string after = session.Skipped > 0 ? $"{time}  ·  같은 화면 {session.Skipped:N0}장 건너뜀" : time;
            int afterLeft = dot + Px(14) + countSize.Width;
            TextRenderer.DrawText(g, after, caption, new Rectangle(afterLeft, Px(3), Math.Max(0, Width - afterLeft), caption.Height + Px(2)), Appearance.Subtle, line);

            TimeSpan? until = session.Until(elapsed);
            string key = shortcut.Length > 0 ? $"{shortcut}로 한 장" : "찍기 버튼으로 한 장";
            string detail = until is TimeSpan wait ? $"{Math.Ceiling(wait.TotalSeconds):0}초 뒤 촬영  ·  {key}" : $"{key}씩 찍어요";
            TextRenderer.DrawText(g, detail, caption, new Rectangle(dot + Px(8), countSize.Height + Px(2), Width - dot - Px(8), caption.Height + Px(2)),
                Appearance.Muted, line);

            if (until is TimeSpan remaining && session.Interval > 0)
            {
                float progress = Math.Clamp(1f - (float)(remaining.TotalSeconds / session.Interval), 0, 1);
                var track = new RectangleF(0, Height - Px(3), Width - Px(4), Px(3));
                Appearance.FillRounded(g, track, Px(2), Appearance.Surface);
                if (progress > 0)
                    Appearance.FillRounded(g, new RectangleF(track.X, track.Y, Math.Max(Px(3), track.Width * progress), track.Height), Px(2), Appearance.Accent);
            }
        }
    }
}
