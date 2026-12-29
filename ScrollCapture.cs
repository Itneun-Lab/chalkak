using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Chalkak;

/// <summary>Where a scrolling capture reads frames from and sends wheel input to. Tests supply a simulated page.</summary>
internal interface IScrollSurface
{
    Task<Bitmap> GrabAsync();
    /// <summary>Turns the wheel by <paramref name="delta"/> units, 120 per notch; positive values scroll down.</summary>
    void Scroll(int delta);
    /// <summary>True once the user has taken over (Esc, a modifier key, moving the mouse) or the window went away.</summary>
    bool Interrupted { get; }
}

internal enum ScrollEnd { Bottom, Limit, Stopped, Lost, Static, Timeout, Narrow, Unreadable, Low }

/// <summary>Waits in milliseconds: before the first look, between looks, how long a page may take to start moving,
/// the longest wait for one step and the whole capture.</summary>
internal sealed record ScrollTiming(int FirstWait = 70, int Poll = 45, int NoMovement = 650, int Longest = 1600, int Budget = 120_000);

/// <summary>Scrolls an area down with the mouse wheel and stitches what it shows into one tall image.</summary>
internal static class ScrollCapture
{
    public const int MaximumHeight = 20_000;
    public const int Notch = 120;
    /// <summary>Narrower areas leave too few columns to tell a scroll from a moving scrollbar thumb.</summary>
    public const int MinimumWidth = 100;
    /// <summary>
    /// Below this height one notch of the wheel can move further than the area is tall, leaving no overlap to stitch by:
    /// a notch is 100px or more in a browser, and grows with the display scale.
    /// </summary>
    public const int AdvisedHeight = 300;

    public static async Task<(Bitmap Image, ScrollEnd End)> RunAsync(IScrollSurface surface, bool fromTop, Action<int>? progress = null,
        ScrollTiming? timing = null, int maximumHeight = MaximumHeight)
    {
        timing ??= new ScrollTiming();
        var clock = Stopwatch.StartNew();
        Bitmap first = await GrabAsync(surface, timing);
        if (first.Width < MinimumWidth)
            return (first, ScrollEnd.Narrow);
        using var stitcher = new ScrollStitcher(maximumHeight);
        bool unreadable = false;
        try
        {
            var firstSignature = new FrameSignature(first);
            if (fromTop && !surface.Interrupted)
                (first, firstSignature, unreadable) = await ScrollToTopAsync(surface, first, firstSignature, timing, clock);
            stitcher.Add(first, firstSignature);
        }
        catch
        {
            // ScrollToTopAsync has already disposed whatever it held; disposing an image twice is harmless.
            first.Dispose();
            throw;
        }
        progress?.Invoke(stitcher.Height);
        if (unreadable)
            return (stitcher.Compose(), ScrollEnd.Unreadable);

        ScrollEnd end;
        int delta = Notch;
        int pending = 0;
        double pixelsPerUnit = 0;
        int quiet = 0;
        bool lostOnce = false;
        bool scrollNext = true;
        bool nudged = false;
        bool replaced = false;
        while (true)
        {
            if (surface.Interrupted) { end = ScrollEnd.Stopped; break; }
            if (stitcher.Height >= maximumHeight) { end = ScrollEnd.Limit; break; }
            if (clock.ElapsedMilliseconds > timing.Budget) { end = ScrollEnd.Timeout; break; }
            if (scrollNext)
            {
                // A retry after a quiet look sends one notch: the first input may only have been late, and both together
                // must not jump past the overlap.
                int amount = nudged ? Math.Min(delta, Notch) : delta;
                surface.Scroll(amount);
                pending += amount;
            }
            Bitmap frame;
            FrameSignature signature;
            try { (frame, signature) = await SettleAsync(surface, stitcher.LastSignature!, timing); }
            catch (Exception ex) when (ex is ExternalException or ArgumentException)
            {
                // Keep what has been stitched so far.
                end = ScrollEnd.Unreadable;
                break;
            }
            if (surface.Interrupted)
            {
                frame.Dispose();
                end = ScrollEnd.Stopped;
                break;
            }

            int expected = pixelsPerUnit > 0 ? (int)Math.Round(pixelsPerUnit * pending) : 0;
            StitchStep step;
            try { step = stitcher.Add(frame, signature, expected); }
            catch
            {
                frame.Dispose();
                throw;
            }
            if (step == StitchStep.Added)
            {
                ScrollMatch match = stitcher.LastMatch!;
                // A shift inferred across blank rows, a short last step at the end of the page, or a step that needed a retry
                // (an input may have been lost) says nothing reliable about how far one notch goes.
                if (pending > 0 && match.Score > 0 && !nudged)
                {
                    double measured = (double)match.Shift / pending;
                    if (pixelsPerUnit == 0 || measured >= pixelsPerUnit * .8)
                        pixelsPerUnit = measured;
                }
                delta = NextDelta(pixelsPerUnit, match.Band);
                pending = 0;
                quiet = 0;
                lostOnce = false;
                scrollNext = true;
                nudged = false;
                progress?.Invoke(stitcher.Height);
                continue;
            }

            frame.Dispose();
            replaced |= signature.Replaced(stitcher.LastSignature!) > .5;
            if (step == StitchStep.Unchanged)
            {
                // Look once more without scrolling (the page may start late), then nudge it again, then call it the end.
                if (++quiet >= 3) { end = ScrollEnd.Bottom; break; }
                scrollNext = quiet == 2;
                nudged |= scrollNext;
            }
            else
            {
                // The frame may have been caught mid-animation; give it one more look before giving up.
                if (lostOnce) { end = ScrollEnd.Lost; break; }
                lostOnce = true;
                scrollNext = false;
            }
        }

        if (end == ScrollEnd.Bottom && stitcher.Frames == 1)
            end = ScrollEnd.Static;
        // Nothing could be stitched to the first frame although the content changed: in a low area the wheel jumped past it.
        // Text lines can land on the same rows after such a jump, which reads as a page that did not move.
        if (end is ScrollEnd.Lost or ScrollEnd.Static && replaced && stitcher.Frames == 1 &&
            stitcher.LastSignature!.Height < AdvisedHeight)
            end = ScrollEnd.Low;
        return (stitcher.Compose(), end);
    }

    /// <summary>Reads the area, trying once more when the screen cannot be read.</summary>
    private static async Task<Bitmap> GrabAsync(IScrollSurface surface, ScrollTiming timing)
    {
        try { return await surface.GrabAsync(); }
        catch (Exception ex) when (ex is ExternalException or ArgumentException)
        {
            await Task.Delay(timing.Poll);
            return await surface.GrabAsync();
        }
    }

    /// <summary>The wheel distance that should move about 60% of the scrolling band, so consecutive frames overlap well.</summary>
    internal static int NextDelta(double pixelsPerUnit, int band)
    {
        if (pixelsPerUnit <= 0 || band <= 0)
            return Notch;
        double units = band * .6 / pixelsPerUnit;
        if (units >= Notch)
            return (int)Math.Min(Notch * 20, Math.Floor(units / Notch) * Notch);
        return Math.Max(20, (int)units);
    }

    /// <summary>Waits until the area has moved and stopped (smooth scrolling animates), or until it is clear nothing will move.</summary>
    private static async Task<(Bitmap Frame, FrameSignature Signature)> SettleAsync(IScrollSurface surface, FrameSignature before, ScrollTiming timing)
    {
        var clock = Stopwatch.StartNew();
        await Task.Delay(timing.FirstWait);
        Bitmap? previous = null;
        FrameSignature? previousSignature = null;
        bool moved = false;
        try
        {
            while (true)
            {
                Bitmap frame = await GrabAsync(surface, timing);
                FrameSignature signature;
                try { signature = new FrameSignature(frame); }
                catch
                {
                    frame.Dispose();
                    throw;
                }
                moved |= signature.Agreement(before) < .99;
                bool steady = previousSignature is not null && signature.Agreement(previousSignature) >= .99;
                long elapsed = clock.ElapsedMilliseconds;
                previous?.Dispose();
                previous = null;
                if ((moved && steady) || (!moved && elapsed >= timing.NoMovement) || elapsed >= timing.Longest || surface.Interrupted)
                    return (frame, signature);
                previous = frame;
                previousSignature = signature;
                await Task.Delay(timing.Poll);
            }
        }
        catch
        {
            previous?.Dispose();
            throw;
        }
    }

    private static async Task<(Bitmap, FrameSignature, bool Unreadable)> ScrollToTopAsync(IScrollSurface surface, Bitmap frame, FrameSignature signature,
        ScrollTiming timing, Stopwatch clock)
    {
        int still = 0;
        for (int step = 0; step < 80 && !surface.Interrupted && clock.ElapsedMilliseconds < timing.Budget / 3; step++)
        {
            // After one look that showed no movement, look again without scrolling: the page may only have started late.
            if (still == 0)
                surface.Scroll(-Notch * 10);
            Bitmap next;
            FrameSignature nextSignature;
            try { (next, nextSignature) = await SettleAsync(surface, signature, timing); }
            catch (Exception ex) when (ex is ExternalException or ArgumentException)
            {
                // Keep the frame in hand; the capture ends with it.
                return (frame, signature, true);
            }
            catch
            {
                frame.Dispose();
                throw;
            }
            if (surface.Interrupted)
            {
                // The new frame may already show another window; keep the last one taken while the page was in front.
                next.Dispose();
                break;
            }
            // Scrolling up moves the content down, so compare the frames the other way round.
            ScrollMatch? match = FrameSignature.Match(nextSignature, signature);
            frame.Dispose();
            frame = next;
            signature = nextSignature;
            if (match is { Shift: 0 })
            {
                if (++still >= 2)
                    break;
            }
            else
                still = 0;
        }
        return (frame, signature, false);
    }

    public static string? Describe(ScrollEnd end) => end switch
    {
        ScrollEnd.Limit => $"최대 길이({MaximumHeight:N0}px)에 닿아 멈췄어요",
        ScrollEnd.Stopped => "중간에 멈춰서 거기까지 담았어요",
        ScrollEnd.Lost => "화면이 크게 바뀌어 거기까지 담았어요",
        ScrollEnd.Static => "스크롤되지 않아 보이는 부분만 담았어요",
        ScrollEnd.Timeout => $"시간 제한({new ScrollTiming().Budget / 60_000}분)에 닿아 거기까지 담았어요",
        ScrollEnd.Narrow => $"영역이 좁아 보이는 부분만 담았어요. 너비 {MinimumWidth}px 이상을 골라 주세요",
        ScrollEnd.Unreadable => "화면을 읽지 못해 여기까지 캡처했어요",
        ScrollEnd.Low => "영역이 낮아 이어 붙이지 못했어요. 영역을 더 높게 잡아 주세요",
        _ => null
    };
}

/// <summary>Drives the real screen: the cursor rests inside the area and wheel input goes to the window under it.</summary>
internal sealed class ScreenScrollSurface : IScrollSurface, IDisposable
{
    private const int Escape = 0x1B;
    private static readonly int[] Modifiers = [0x10, 0x11, 0x12, 0x5B, 0x5C];
    private static readonly int[] Buttons = [0x01, 0x02, 0x04];
    private readonly Rectangle area;
    private readonly Point anchor;
    private readonly Point home;
    private readonly IntPtr target;
    private bool interrupted;
    private bool mouseMoved;

    public ScreenScrollSurface(Rectangle area)
    {
        this.area = area;
        anchor = ChooseAnchor(area);
        GetCursorPos(out home);
        SetCursorPos(anchor.X, anchor.Y);
        // Windows keeps the cursor on a monitor; where it really is decides both the window and what counts as moving it.
        if (GetCursorPos(out Point placed))
            anchor = placed;
        _ = GetAsyncKeyState(Escape);
        IntPtr window = RootAt(anchor);
        GetWindowThreadProcessId(window, out uint process);
        // Never send wheel input to Chalkak's own windows, such as a pinned capture.
        if (window != IntPtr.Zero && process != Environment.ProcessId)
        {
            target = window;
            SetForegroundWindow(window);
        }
    }

    public static bool ModifiersDown => Modifiers.Any(key => (GetAsyncKeyState(key) & 0x8000) != 0);
    private static bool ButtonsDown => Buttons.Any(key => (GetAsyncKeyState(key) & 0x8000) != 0);

    /// <summary>
    /// Waits briefly for keys and mouse buttons still held from starting the capture: Ctrl with the wheel would zoom the
    /// page, and a button still down from the double-click would drag whatever the cursor is moved onto.
    /// </summary>
    public static async Task<bool> WaitForReleaseAsync()
    {
        for (int i = 0; i < 40 && (ModifiersDown || ButtonsDown); i++)
            await Task.Delay(50);
        return !ModifiersDown && !ButtonsDown;
    }

    public bool Interrupted
    {
        get
        {
            if (interrupted)
                return true;
            GetCursorPos(out Point now);
            mouseMoved = Math.Abs(now.X - anchor.X) > 8 || Math.Abs(now.Y - anchor.Y) > 8;
            interrupted = (GetAsyncKeyState(Escape) & 0x8001) != 0 || ModifiersDown || mouseMoved ||
                (target != IntPtr.Zero && RootAt(anchor) != target);
            return interrupted;
        }
    }

    public Task<Bitmap> GrabAsync() => Task.FromResult(DesktopCapture.Grab(area));

    public void Scroll(int delta)
    {
        if (target == IntPtr.Zero || delta == 0 || Interrupted)
            return;
        int remaining = Math.Abs(delta);
        var inputs = new List<Input>();
        while (remaining > 0)
        {
            int part = Math.Min(ScrollCapture.Notch, remaining);
            remaining -= part;
            // Positive wheel data scrolls up, away from the user.
            inputs.Add(new Input { Type = 0, Mouse = new MouseInput { Data = unchecked((uint)(delta > 0 ? -part : part)), Flags = 0x0800 } });
        }
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Input>());
    }

    public void Dispose()
    {
        if (!mouseMoved)
            SetCursorPos(home.X, home.Y);
    }

    /// <summary>
    /// Where the cursor rests. The wheel scrolls whatever is under it, so in the middle of a page it can catch a box that
    /// scrolls on its own (a code block, a map, an embedded frame). Over the page's own scrollbar it always moves the
    /// page, so the cursor goes to the right edge when that is still the same window as the middle, as it is for a
    /// browser's page area; otherwise, such as a whole browser window with a side panel, it stays in the middle.
    /// </summary>
    private static Point ChooseAnchor(Rectangle area)
    {
        var middle = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
        if (area.Width < 64)
            return middle;
        var edge = new Point(area.Right - 6, middle.Y);
        IntPtr window = WindowFromPoint(middle);
        return window != IntPtr.Zero && WindowFromPoint(edge) == window ? edge : middle;
    }

    private static IntPtr RootAt(Point point)
    {
        IntPtr window = WindowFromPoint(point);
        return window == IntPtr.Zero ? IntPtr.Zero : GetAncestor(window, 2);
    }

    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public MouseInput Mouse; }
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}

/// <summary>A small progress panel shown while scrolling. It takes no clicks or focus and is left out of the capture.</summary>
internal sealed class ScrollStatus : Form
{
    private int height;

    private ScrollStatus()
    {
        Text = "찰칵 · 스크롤 캡처";
        AccessibleName = "스크롤 캡처 중";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Appearance.Overlay;
        Opacity = .97;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Appearance.UiFont(9f);
        ClientSize = new Size(304, 54);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    /// <summary>Builds the panel beside <paramref name="area"/>, or above the page when there is no room and it can be hidden from capture.</summary>
    public static ScrollStatus? Create(Rectangle area)
    {
        var form = new ScrollStatus();
        var anchor = Screen.FromRectangle(area);
        // Create the handle on the monitor the panel will use, so its size is already scaled for that monitor.
        form.Location = anchor.WorkingArea.Location;
        Appearance.RoundCorners(form.Handle);
        Appearance.SetBorderColor(form.Handle, Appearance.Outline);
        bool hidden = RecordingOutline.TryExcludeFromCapture(form.Handle);
        Point? location = CaptureWindows.FindPanelLocation(area, form.Size, anchor);
        if (location is null)
        {
            var work = anchor.WorkingArea;
            if (!hidden || form.Width > work.Width || form.Height > work.Height)
            {
                form.Dispose();
                return null;
            }
            location = new Point(work.Left + (work.Width - form.Width) / 2, work.Top + Math.Min(12, work.Height - form.Height));
        }
        form.Location = location.Value;
        return form;
    }

    public void Report(int pixels)
    {
        height = pixels;
        Invalidate();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x080000a0; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
            return parameters;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int Px(int value) => LogicalToDeviceUnits(value);
        g.Clear(Appearance.Overlay);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var icon = new Rectangle(Px(14), (ClientSize.Height - Px(20)) / 2, Px(20), Px(20));
        EditorIcons.Draw(g, icon, Appearance.Accent, EditorIcon.Scroll);
        int left = icon.Right + Px(12);
        Font strong = Appearance.For(this, Appearance.StrongFont);
        Font caption = Appearance.For(this, Appearance.CaptionFont);
        string title = height > 0 ? $"스크롤 캡처 중 · {height:N0}px" : "스크롤 캡처 준비 중";
        Size titleSize = TextRenderer.MeasureText(g, title, strong, Size.Empty, TextFormatFlags.NoPadding);
        Size captionSize = TextRenderer.MeasureText(g, "Esc", caption, Size.Empty, TextFormatFlags.NoPadding);
        int top = (ClientSize.Height - titleSize.Height - Px(4) - captionSize.Height) / 2;
        TextRenderer.DrawText(g, title, strong, new Point(left, top), Appearance.Foreground, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, "Esc를 누르거나 마우스를 움직이면 멈춰요", caption, new Point(left, top + titleSize.Height + Px(4)),
            Appearance.Muted, TextFormatFlags.NoPadding);
    }
}
