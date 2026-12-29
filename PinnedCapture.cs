namespace Chalkak;

internal sealed record PinCommands(Func<Bitmap, Task<bool>> Copy, Func<Bitmap, bool> Save, Action<Bitmap> Edit, Action CloseAll);

/// <summary>A borderless always-on-top copy of a capture. Drag to move, drag an edge to resize, right-click for commands.</summary>
internal sealed class PinnedCapture : Form
{
    private const int HitMessage = 0x0084;
    private readonly Bitmap image;
    private readonly ImageViewport viewport;
    private readonly ContextMenuStrip menu = Appearance.PopupMenu();
    private readonly ToolTip help = new();
    private readonly PinCommands commands;
    private readonly ToolStripMenuItem[] opacityItems;

    public PinnedCapture(Bitmap source, Rectangle area, PinCommands commands)
    {
        this.commands = commands;
        image = source;
        Appearance.Style(this);
        Text = "찰칵 · 고정";
        TopMost = true;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(48, 36);
        KeyPreview = true;
        Padding = new Padding(1);
        BackColor = Appearance.Outline;

        var work = Screen.FromRectangle(area).WorkingArea;
        bool tall = ImageViewport.IsTall(source.Size);
        // A tall image, such as a scrolling capture, opens at its width and shows its top; the rest scrolls.
        double scale = tall ? Math.Min(1, (work.Width - 32d) / source.Width)
            : Math.Min(1, Math.Min((work.Width - 32d) / source.Width, (work.Height - 32d) / source.Height));
        int height = (int)(source.Height * scale);
        if (tall)
            height = Math.Min(height, (work.Height - 32) * 2 / 3);
        ClientSize = new Size(Math.Max(48, (int)(source.Width * scale)) + 2, Math.Max(36, height) + 2);
        Location = new Point(Math.Clamp(area.Left - 1, work.Left, Math.Max(work.Left, work.Right - Width)),
            Math.Clamp(area.Top - 1, work.Top, Math.Max(work.Top, work.Bottom - Height)));

        viewport = new ImageViewport
        {
            Dock = DockStyle.Fill,
            MoveWindow = delta => Location = new Point(Left + delta.X, Top + delta.Y),
            PassThroughEdge = point => EdgeAt(PointToClient(viewport!.PointToScreen(point))) != 0,
            ControlWheel = delta => SetOpacity(Opacity + (delta > 0 ? .1 : -.1)),
            ContextMenuStrip = menu,
            ScrollsTall = true
        };
        viewport.SetImage((Bitmap)source.Clone());
        Controls.Add(viewport);
        ActiveControl = viewport;
        help.SetToolTip(viewport, tall
            ? "휠이나 드래그로 스크롤 · 가운데 버튼 드래그로 창 이동 · 가장자리로 크기 조절 · Ctrl+휠로 투명도 · 두 번 클릭해서 맨 위로 · 우클릭 메뉴"
            : "드래그로 이동 · 가장자리로 크기 조절 · 휠로 확대 · Ctrl+휠로 투명도 · 두 번 클릭해서 맞춤 · 우클릭 메뉴");

        menu.Items.Add(Command("복사", "Ctrl+C", async () => await CopyAsync()));
        menu.Items.Add(Command("저장", "Ctrl+S", () => commands.Save(image)));
        menu.Items.Add(Command("편집", "Ctrl+E", () => commands.Edit((Bitmap)image.Clone())));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Command("원래 크기로", "Ctrl+0", ActualSize));
        var transparency = new ToolStripMenuItem("투명도") { Padding = new Padding(12, 7, 12, 7) };
        opacityItems = new[] { 100, 85, 70, 50, 30 }.Select(percent =>
        {
            var item = new ToolStripMenuItem($"{percent}%", null, (_, _) => SetOpacity(percent / 100d)) { Padding = new Padding(10, 6, 12, 6), Tag = percent };
            return item;
        }).ToArray();
        transparency.DropDownItems.AddRange(opacityItems);
        Appearance.StyleDropDown(transparency, showChecks: true);
        menu.Items.Add(transparency);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Command("닫기", "Esc", Close));
        menu.Items.Add(Command("모든 고정 닫기", "", commands.CloseAll));
        menu.Opening += (_, _) =>
        {
            foreach (var item in opacityItems)
                item.Checked = Math.Abs((int)item.Tag! / 100d - Opacity) < .01;
        };
    }

    private static ToolStripMenuItem Command(string label, string keys, Action action) =>
        new(label, null, (_, _) => action()) { ShortcutKeyDisplayString = keys, Padding = new Padding(12, 7, 12, 7) };

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return parameters;
        }
    }

    protected override void OnActivated(EventArgs e) { base.OnActivated(e); BackColor = Appearance.Accent; }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); BackColor = Appearance.Outline; }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == HitMessage)
        {
            var point = PointToClient(new Point(unchecked((short)(long)message.LParam), unchecked((short)((long)message.LParam >> 16))));
            int edge = EdgeAt(point);
            if (edge != 0)
            {
                message.Result = edge;
                return;
            }
        }
        base.WndProc(ref message);
    }

    private int EdgeAt(Point point)
    {
        int grip = Math.Max(5, DeviceDpi * 6 / 96);
        if (!ClientRectangle.Contains(point))
            return 0;
        bool left = point.X < grip, right = point.X >= Width - grip, top = point.Y < grip, bottom = point.Y >= Height - grip;
        return (top, bottom, left, right) switch
        {
            (true, _, true, _) => 13,
            (true, _, _, true) => 14,
            (_, true, true, _) => 16,
            (_, true, _, true) => 17,
            (true, _, _, _) => 12,
            (_, true, _, _) => 15,
            (_, _, true, _) => 10,
            (_, _, _, true) => 11,
            _ => 0
        };
    }

    /// <summary>Copies a clone: copying retries while the clipboard is busy, and the pin may be closed meanwhile.</summary>
    private async Task CopyAsync()
    {
        using var copy = (Bitmap)image.Clone();
        await commands.Copy(copy);
    }

    private void SetOpacity(double value) => Opacity = Math.Clamp(value, .2, 1);

    private void ActualSize()
    {
        var work = Screen.FromControl(this).WorkingArea;
        ClientSize = new Size(Math.Min(image.Width + 2, work.Width), Math.Min(image.Height + 2, work.Height));
        Location = new Point(Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width)), Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - Height)));
        viewport.Fit();
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape:
                Close();
                return true;
            case Keys.Control | Keys.C:
                _ = CopyAsync();
                return true;
            case Keys.Control | Keys.S:
                commands.Save(image);
                return true;
            case Keys.Control | Keys.E:
                commands.Edit((Bitmap)image.Clone());
                return true;
            case Keys.Control | Keys.D0:
            case Keys.Control | Keys.NumPad0:
                ActualSize();
                return true;
        }
        return base.ProcessCmdKey(ref message, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            help.Dispose();
            menu.Dispose();
            image.Dispose();
        }
        base.Dispose(disposing);
    }
}
