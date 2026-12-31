namespace Chalkak;

/// <summary>
/// A see-through panel in the corner while an update the person asked for downloads: percentage, elapsed time and a bar.
/// After Chalkak closes, the update helper shows a panel of the same size in the same place while it installs
/// (<see cref="UpdateInstaller.WindowSource"/>), so the two read as one (<see cref="UpdatePanel"/>). It never takes focus and is excluded from capture.
/// </summary>
internal sealed class UpdateProgress : Form
{
    private const int WsExNoActivate = 0x08000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopMost = 0x00000008;
    private static UpdateProgress? current;

    private readonly System.Windows.Forms.Timer clock = new() { Interval = 1000 };
    private readonly DateTime started = DateTime.Now;
    private readonly string version;
    private int percent;
    /// <summary>What happens after the download; null while it still runs.</summary>
    private string? stage;
    private bool framed;

    private UpdateProgress(string version)
    {
        this.version = version;
        Text = "찰칵 · 업데이트";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        // Topmost comes from WS_EX_TOPMOST only; the TopMost property would take activation (see Toast).
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        BackColor = UpdatePanel.Background;
        ForeColor = UpdatePanel.Title;
        Font = Appearance.UiFont(9f);
        DoubleBuffered = true;
        // Invisible until placed: shown first, the window is scaled for the monitor it lands on.
        Opacity = 0;
        ClientSize = new Size(UpdatePanel.Width, UpdatePanel.Height);
        clock.Tick += (_, _) => Invalidate();
    }

    /// <summary>The text under the heading.</summary>
    internal string Line => $"{version} {stage ?? $"받는 중 {percent}% · {UpdatePanel.Elapsed(DateTime.Now - started)}"}";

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

    /// <summary>Shows the panel for a download of <paramref name="version"/>; a panel already up stays as it is.</summary>
    public static void Begin(string version)
    {
        if (current is { IsDisposed: false })
            return;
        var panel = current = new UpdateProgress(version);
        panel.FormClosed += (_, _) =>
        {
            if (current == panel)
            {
                current = null;
                UpdatePanel.Anchor = null;
            }
            panel.Dispose();
        };
        Rectangle work = Screen.FromPoint(Cursor.Position).WorkingArea;
        UpdatePanel.Anchor = UpdatePanel.AnchorFor(work);
        // Inside this monitor's working area, so the window takes this monitor's scale and not a neighbour's.
        panel.Location = new Point(Math.Max(work.Left, work.Right - UpdatePanel.Width * 2), Math.Max(work.Top, work.Bottom - UpdatePanel.Height * 2));
        panel.Show();
        int margin = panel.LogicalToDeviceUnits(UpdatePanel.Margin);
        panel.Location = new Point(work.Right - panel.Width - margin, work.Bottom - panel.Height - margin);
        panel.Opacity = UpdatePanel.Opacity;
        panel.clock.Start();
    }

    public static void Report(int percent)
    {
        if (current is not { IsDisposed: false } panel)
            return;
        panel.percent = percent;
        panel.Invalidate();
    }

    /// <summary>
    /// The installer is being handed over; shown until Chalkak closes. Also opens the panel when the update had already been
    /// downloaded (automatic mode, or an earlier attempt), so there is something on screen from the start.
    /// </summary>
    public static void Preparing(string version)
    {
        Begin(version);
        Finish("설치를 준비해요");
    }

    /// <summary>
    /// The download is done and a dialog asks whether to go on. Without this the panel would stay at its last percentage and
    /// look stuck. Opens no panel: with nothing downloaded just now, the dialog answers the click by itself.
    /// </summary>
    public static void Waiting() => Finish("확인을 기다리고 있어요");

    private static void Finish(string stage)
    {
        if (current is not { IsDisposed: false } panel)
            return;
        panel.stage = stage;
        panel.percent = 100;
        panel.Invalidate();
    }

    public static void End()
    {
        if (current is { IsDisposed: false } panel)
            panel.Close();
        current = null;
        UpdatePanel.Anchor = null;
    }

    /// <summary>The panel's top edge while it is up on the monitor with <paramref name="work"/>, so a notification there can sit above it.</summary>
    public static int? TopEdgeOn(Rectangle work) =>
        current is { IsDisposed: false, Visible: true } panel && work.IntersectsWith(panel.Bounds) ? panel.Location.Y : null;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Appearance.UseDarkFrame(Handle);
        Appearance.RoundCorners(Handle);
        framed = Appearance.SetBorderColor(Handle, UpdatePanel.Edge);
        RecordingOutline.TryExcludeFromCapture(Handle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int Px(int value) => LogicalToDeviceUnits(value);
        g.Clear(UpdatePanel.Background);
        if (!framed)
        {
            using var edge = new Pen(UpdatePanel.Edge);
            g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
        }
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, "찰칵 업데이트", Appearance.For(this, Appearance.StrongFont), new Rectangle(Px(16), Px(14), Width - Px(32), Px(20)),
            UpdatePanel.Title, flags);
        TextRenderer.DrawText(g, Line, Appearance.For(this, Appearance.CaptionFont),
            new Rectangle(Px(16), Px(36), Width - Px(32), Px(18)), UpdatePanel.Detail, flags);
        var track = new Rectangle(Px(16), Height - Px(18), Width - Px(32), Px(4));
        using (var rail = new SolidBrush(UpdatePanel.Edge))
            g.FillRectangle(rail, track);
        using var fill = new SolidBrush(UpdatePanel.Bar);
        g.FillRectangle(fill, track.Left, track.Top, track.Width * Math.Clamp(percent, 0, 100) / 100, track.Height);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        clock.Stop();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            clock.Dispose();
        base.Dispose(disposing);
    }
}
