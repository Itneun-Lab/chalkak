using System.Drawing.Drawing2D;

namespace Chalkak;

internal enum ToastKind { Success, Info, Error }

internal sealed record ToastAction(string Label, EditorIcon Icon, Action Run);

/// <summary>
/// A small notification in the corner of the screen. It never takes focus, so a copy flow can hand focus back
/// to the previous app, and it is excluded from screen capture where Windows supports it.
/// </summary>
internal sealed class Toast : Form
{
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopMost = 0x00000008;
    private static Toast? current;
    // Background notices waiting for their turn; the timer runs only while some do.
    private static readonly ToastQueue<Func<Toast>> waiting = new();
    private static System.Windows.Forms.Timer? turn;

    private readonly System.Windows.Forms.Timer clock = new() { Interval = 50 };
    private bool framed;
    private readonly Bitmap? thumbnail;
    private readonly bool thumbnailFromTop;
    private readonly string title;
    private readonly string? detail;
    private readonly ToastKind kind;
    private readonly int lifetime;
    private int elapsed;
    private bool closing;

    private Toast(string title, string? detail, ToastKind kind, Bitmap? image, IReadOnlyList<ToastAction> actions)
    {
        this.title = title;
        this.detail = detail;
        this.kind = kind;
        thumbnail = image is null ? null : Thumbnail(image);
        thumbnailFromTop = image is not null && ImageViewport.IsTall(image.Size);
        lifetime = actions.Count > 0 ? 6500 : kind == ToastKind.Error ? 6000 : 2600;

        Text = "찰칵 · 알림";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        // Topmost comes from WS_EX_TOPMOST in CreateParams only. With the TopMost property set as well, an update notice that
        // appeared while a settings dropdown was open closed that dropdown (reproduced in a VM); without it the dropdown stays open.
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        BackColor = Appearance.Overlay;
        ForeColor = Appearance.Foreground;
        Font = Appearance.UiFont(9f);
        DoubleBuffered = true;
        Opacity = 0;
        Padding = new Padding(1);

        bool hasImage = thumbnail is not null;
        int width = hasImage ? 380 : 340;
        // Measure in 96-DPI units, the units this form is laid out in, so long messages wrap instead of being cut off.
        int Logical(int pixels) => (int)Math.Ceiling(pixels * 96f / DeviceDpi);
        int textWidth = width - 40 - (hasImage ? 108 : 48);
        const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding;
        int titleHeight = Logical(TextRenderer.MeasureText(title, Appearance.StrongFont, new Size(textWidth * DeviceDpi / 96, 0), wrap).Height);
        int detailHeight = detail is null ? 0 : Logical(Math.Min(TextRenderer.MeasureText(detail, Appearance.CaptionFont,
            new Size(textWidth * DeviceDpi / 96, 0), wrap).Height, Appearance.CaptionFont.Height * 3));
        int textHeight = Math.Max(44, (hasImage ? 16 : 14) + titleHeight + (detail is null ? 0 : 4 + detailHeight) + 14);
        int height = Math.Max(hasImage ? 84 : 0, textHeight) + (actions.Count > 0 ? 46 : 0);
        ClientSize = new Size(width, height);

        var close = Appearance.IconButton("알림 닫기", EditorIcon.Close);
        close.Size = new Size(26, 26);
        close.Location = new Point(width - 32, 8);
        close.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        close.TabStop = false;
        close.Click += (_, _) => Dismiss();
        Controls.Add(close);

        if (actions.Count > 0)
        {
            var bar = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, BackColor = Appearance.Overlay, Margin = Padding.Empty,
                Location = new Point(hasImage ? 108 : 48, height - 44) };
            foreach (ToastAction action in actions)
            {
                var button = Appearance.Button(action.Label, ButtonTone.Secondary, action.Icon);
                button.MinimumSize = new Size(0, 30);
                button.MaximumSize = new Size(0, 30);
                button.Padding = new Padding(7, 2, 9, 2);
                button.Margin = new Padding(0, 0, 6, 0);
                button.TabStop = false;
                button.Click += (_, _) =>
                {
                    Dismiss();
                    action.Run();
                };
                bar.Controls.Add(button);
            }
            Controls.Add(bar);
        }

        clock.Tick += (_, _) => Tick();
        foreach (Control control in Controls)
            control.MouseEnter += (_, _) => elapsed = Math.Min(elapsed, lifetime - 1500);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= WsExNoActivate | WsExToolWindow | WsExTopMost;
            return parameters;
        }
    }

    public static void ShowMessage(string message, ToastKind kind = ToastKind.Info, string? detail = null, IReadOnlyList<ToastAction>? actions = null) =>
        Present(new Toast(message, detail, kind, null, actions ?? []));

    public static void ShowCapture(string message, Bitmap image, string detail, IReadOnlyList<ToastAction> actions) =>
        Present(new Toast(message, detail, ToastKind.Success, image, actions));

    /// <summary>Whether background notices have to wait even with nothing on screen, such as while a capture is being made.</summary>
    public static Func<bool>? HoldBackground { get; set; }

    /// <summary>
    /// For news the person did not ask for. It never replaces the notification on screen: it waits until that has gone and
    /// Chalkak is free. The other methods show at once, over whatever is there, and leave the waiting ones alone.
    /// </summary>
    public static void ShowBackground(string message, ToastKind kind = ToastKind.Info, string? detail = null, IReadOnlyList<ToastAction>? actions = null)
    {
        waiting.Add(message, () => new Toast(message, detail, kind, null, actions ?? []));
        ShowWaiting();
    }

    /// <summary>
    /// Shows the next waiting notice when nothing is in the way. It is polled rather than run from FormClosed: a closing
    /// toast is often being replaced, or its button is about to start a capture that would close the next one unseen.
    /// </summary>
    private static void ShowWaiting()
    {
        if (waiting.Take(IsShowing || HoldBackground?.Invoke() == true) is { } next)
            Present(next());
        if (waiting.IsEmpty)
        {
            turn?.Stop();
            return;
        }
        if (turn is null)
        {
            turn = new System.Windows.Forms.Timer { Interval = 400 };
            turn.Tick += (_, _) => ShowWaiting();
        }
        turn.Start();
    }

    /// <summary>Whether a notification is on screen; its buttons may still be about to act on a capture.</summary>
    public static bool IsShowing => current is { IsDisposed: false, Visible: true };

    /// <summary>Closes the visible notification at once, for example before the desktop is captured.</summary>
    public static void CloseAll()
    {
        if (current is { IsDisposed: false } toast)
        {
            toast.closing = true;
            toast.Close();
        }
        current = null;
    }

    private static void Present(Toast toast)
    {
        CloseAll();
        current = toast;
        toast.FormClosed += (_, _) =>
        {
            if (current == toast)
                current = null;
            toast.Dispose();
        };
        Rectangle work = Screen.FromPoint(Cursor.Position).WorkingArea;
        // Created (still transparent) well inside the target monitor, so that it takes that monitor's scale.
        toast.Location = ToastPlacement.BeforeShow(work);
        toast.Show();
        // The window is scaled for the monitor's DPI while it is shown, so it is placed afterwards.
        int margin = toast.LogicalToDeviceUnits(16);
        // An update's progress panel keeps the corner; the notice goes just above it.
        int bottom = UpdateProgress.TopEdgeOn(work) is int panelTop ? panelTop - margin / 2 : work.Bottom - margin;
        toast.Location = new Point(work.Right - toast.Width - margin, bottom - toast.Height);
        toast.clock.Start();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Appearance.UseDarkFrame(Handle);
        Appearance.RoundCorners(Handle);
        framed = Appearance.SetBorderColor(Handle, Appearance.Outline);
        RecordingOutline.TryExcludeFromCapture(Handle);
    }

    private void Tick()
    {
        bool hovered = Bounds.Contains(Cursor.Position);
        if (closing)
        {
            Opacity = Math.Max(0, Opacity - .16);
            if (Opacity <= 0)
            {
                clock.Stop();
                Close();
            }
            return;
        }
        if (Opacity < 1)
            Opacity = Math.Min(1, Opacity + .25);
        if (!hovered)
            elapsed += clock.Interval;
        if (elapsed >= lifetime)
            closing = true;
        Invalidate(new Rectangle(0, Height - LogicalToDeviceUnits(4), Width, LogicalToDeviceUnits(4)));
    }

    private void Dismiss()
    {
        closing = true;
        clock.Stop();
        Close();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left)
            Dismiss();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int Px(int value) => LogicalToDeviceUnits(value);
        g.Clear(Appearance.Overlay);
        if (!framed)
        {
            using var edge = new Pen(Appearance.Outline);
            g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color tone = kind switch { ToastKind.Error => Appearance.Danger, ToastKind.Success => Appearance.Success, _ => Appearance.Accent };

        int left = Px(14);
        int top = Px(14);
        if (thumbnail is not null)
        {
            var frame = new Rectangle(Px(12), Px(12), Px(84), Px(60));
            using var clip = Appearance.RoundedRectangle(frame, Px(6));
            using (var well = new SolidBrush(Appearance.Canvas))
                g.FillPath(well, clip);
            GraphicsState state = g.Save();
            g.SetClip(clip);
            double scale = Math.Max((double)frame.Width / thumbnail.Width, (double)frame.Height / thumbnail.Height);
            var size = new SizeF((float)(thumbnail.Width * scale), (float)(thumbnail.Height * scale));
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            // A tall capture shows its top rather than a slice from the middle.
            float y = thumbnailFromTop ? frame.Top : frame.Top + (frame.Height - size.Height) / 2;
            g.DrawImage(thumbnail, new RectangleF(frame.Left + (frame.Width - size.Width) / 2, y, size.Width, size.Height));
            g.Restore(state);
            using var outline = new Pen(Appearance.Outline);
            g.DrawPath(outline, clip);
            left = frame.Right + Px(12);
            top = Px(16);
        }
        else
        {
            int badge = Px(22);
            var circle = new Rectangle(left, Px(11) + (detail is null ? Px(0) : Px(4)), badge, badge);
            using (var fill = new SolidBrush(Appearance.Blend(Appearance.Overlay, tone, .2f)))
                g.FillEllipse(fill, circle);
            EditorIcons.Draw(g, Rectangle.Inflate(circle, -Px(4), -Px(4)), tone,
                kind switch { ToastKind.Error => EditorIcon.Close, ToastKind.Success => EditorIcon.Check, _ => EditorIcon.Info });
            left = circle.Right + Px(12);
        }

        int right = Width - Px(40);
        Size titleSize = TextRenderer.MeasureText(g, title, Appearance.For(this, Appearance.StrongFont), new Size(right - left, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, title, Appearance.For(this, Appearance.StrongFont), new Rectangle(left, top, right - left, titleSize.Height), Appearance.Foreground,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        if (detail is not null)
        {
            int detailTop = top + titleSize.Height + Px(4);
            int bottom = Controls.OfType<FlowLayoutPanel>().FirstOrDefault()?.Top - Px(4) ?? Height - Px(8);
            TextRenderer.DrawText(g, detail, Appearance.For(this, Appearance.CaptionFont), new Rectangle(left, detailTop, right - left, Math.Max(Px(16), bottom - detailTop)),
                Appearance.Muted, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.WordBreak);
        }

        if (!closing)
        {
            float progress = 1f - Math.Clamp((float)elapsed / lifetime, 0, 1);
            using var bar = new SolidBrush(Color.FromArgb(150, tone));
            g.FillRectangle(bar, 1, Height - Px(2) - 1, (Width - 2) * progress, Px(2));
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        clock.Stop();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            clock.Dispose();
            thumbnail?.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Bitmap Thumbnail(Bitmap image)
    {
        // Only the top of a tall image is shown, so only that much is kept.
        var part = new Rectangle(0, 0, image.Width, ImageViewport.IsTall(image.Size) ? image.Width : image.Height);
        double scale = Math.Min(1, Math.Max(200d / part.Width, 140d / part.Height));
        var result = new Bitmap(Math.Max(1, (int)(part.Width * scale)), Math.Max(1, (int)(part.Height * scale)));
        using var painter = Graphics.FromImage(result);
        painter.InterpolationMode = InterpolationMode.HighQualityBicubic;
        painter.PixelOffsetMode = PixelOffsetMode.Half;
        painter.DrawImage(image, new Rectangle(Point.Empty, result.Size), part, GraphicsUnit.Pixel);
        return result;
    }
}

/// <summary>A centred countdown for delayed capture. It is excluded from capture and does not take focus.</summary>
internal sealed class Countdown : Form
{
    private readonly System.Windows.Forms.Timer clock = new() { Interval = 100 };
    private readonly TaskCompletionSource<bool> result = new();
    private readonly DateTime finish;
    private int shown = -1;

    private Countdown(int seconds)
    {
        finish = DateTime.UtcNow.AddSeconds(seconds);
        Text = "찰칵 · 지연 캡처";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        BackColor = Appearance.Overlay;
        DoubleBuffered = true;
        ClientSize = new Size(220, 196);
        Font = Appearance.UiFont(9f);

        var cancel = Appearance.Button("취소", ButtonTone.Secondary, EditorIcon.Close);
        cancel.Location = new Point((ClientSize.Width - 90) / 2, ClientSize.Height - 48);
        cancel.AutoSize = false;
        cancel.Size = new Size(90, 32);
        cancel.Click += (_, _) => Finish(false);
        Controls.Add(cancel);
        clock.Tick += (_, _) =>
        {
            int remaining = (int)Math.Ceiling((finish - DateTime.UtcNow).TotalSeconds);
            if (remaining <= 0)
            {
                Finish(true);
                return;
            }
            shown = remaining;
            Invalidate();
        };
    }

    public static async Task<bool> RunAsync(int seconds)
    {
        using var countdown = new Countdown(seconds);
        Rectangle work = Screen.FromPoint(Cursor.Position).WorkingArea;
        countdown.Opacity = 0;
        countdown.Location = new Point(work.Left + work.Width / 2, work.Top + work.Height / 2);
        countdown.Show();
        countdown.Location = new Point(work.Left + (work.Width - countdown.Width) / 2, work.Top + (work.Height - countdown.Height) / 2);
        countdown.Opacity = .97;
        countdown.clock.Start();
        bool done = await countdown.result.Task;
        countdown.Hide();
        return done;
    }

    private void Finish(bool completed)
    {
        clock.Stop();
        result.TrySetResult(completed);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008;
            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Appearance.RoundCorners(Handle);
        RecordingOutline.TryExcludeFromCapture(Handle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int Px(int value) => LogicalToDeviceUnits(value);
        g.Clear(Appearance.Overlay);
        using (var edge = new Pen(Appearance.Outline))
            g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int ring = Px(92);
        var circle = new Rectangle((Width - ring) / 2, Px(18), ring, ring);
        double total = Math.Max(.001, (finish - DateTime.UtcNow).TotalSeconds);
        using (var track = new Pen(Appearance.Surface, Px(5)))
            g.DrawEllipse(track, circle);
        float sweep = 360f * (float)((total % 1 == 0 ? 1 : total % 1));
        using (var arc = new Pen(Appearance.Accent, Px(5)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(arc, circle, -90, sweep);
        string number = Math.Max(1, shown).ToString();
        Font big = Appearance.For(this, Appearance.UiFont(26f, FontStyle.Bold));
        TextRenderer.DrawText(g, number, big, circle, Appearance.Foreground, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, "초 뒤 캡처", Appearance.For(this, Appearance.UiFont(8.75f)), new Rectangle(0, circle.Bottom + Px(6), Width, Px(18)), Appearance.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            clock.Dispose();
        base.Dispose(disposing);
    }
}
