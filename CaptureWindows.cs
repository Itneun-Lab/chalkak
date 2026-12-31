using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace Chalkak;

internal static class CaptureWindows
{
    public static DialogResult ConfirmUnsaved(Form owner, string message)
    {
        using var form = CreateDialog("찰칵 · 저장 확인");
        var save = Appearance.Button("저장", ButtonTone.Primary, EditorIcon.Save);
        save.DialogResult = DialogResult.Yes;
        var discard = Appearance.Button("버리기");
        discard.DialogResult = DialogResult.No;
        var cancel = Appearance.Button("계속 작업");
        cancel.DialogResult = DialogResult.Cancel;
        Compose(form, "저장하지 않은 작업이 있어요", message, null, save, discard, cancel);
        form.AcceptButton = save;
        form.CancelButton = cancel;
        return form.ShowDialog(owner);
    }

    /// <summary>
    /// Asks for a yes or no. The question may come long after the click that led to it (an update asks once its download is
    /// done), so it must be seen even when Chalkak's own window is hidden or another program is in use.
    /// </summary>
    public static bool Confirm(Form? owner, string title, string message, string confirm, bool danger = false)
    {
        using var form = CreateDialog("찰칵 · 확인");
        var ok = Appearance.Button(confirm, danger ? ButtonTone.Danger : ButtonTone.Primary);
        ok.DialogResult = DialogResult.OK;
        var cancel = Appearance.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        Compose(form, title, message, null, ok, cancel);
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        // Only in front, never forced into focus: Enter typed in another program must not answer the question.
        if (Form.ActiveForm is null)
            form.TopMost = true;
        if (owner is not { Visible: true } || owner.WindowState == FormWindowState.Minimized)
        {
            owner = null;
            StandAlone(form, Screen.FromPoint(Cursor.Position).WorkingArea);
        }
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    /// <summary>Shows a dialog without a window to belong to: centred in <paramref name="work"/>, in front, with a taskbar button.</summary>
    private static void StandAlone(Form form, Rectangle work)
    {
        form.TopMost = true;
        form.ShowInTaskbar = true;
        form.StartPosition = FormStartPosition.Manual;
        // Created inside the monitor so it takes that monitor's scale, then centred once its final size is known.
        form.Location = new Point(work.Left + work.Width / 3, work.Top + work.Height / 3);
        form.Load += (_, _) => form.Location = new Point(work.Left + (work.Width - form.Width) / 2, work.Top + (work.Height - form.Height) / 2);
    }

    /// <summary>A notice with a single button, for problems the person needs to read before going on.</summary>
    public static void Inform(Form? owner, string title, string message)
    {
        using var form = CreateDialog("찰칵 · 알림");
        var ok = Appearance.Button("확인", ButtonTone.Primary);
        ok.DialogResult = DialogResult.OK;
        Compose(form, title, message, null, ok);
        form.AcceptButton = ok;
        form.CancelButton = ok;
        form.ShowDialog(owner);
    }

    public static string? AskText(Form? owner, string title, string initial, bool multiline)
    {
        using var form = CreateDialog(title);
        form.TopMost = owner?.TopMost == true;
        var input = new TextBox
        {
            Multiline = multiline, MaxLength = multiline ? 200 : 24, BorderStyle = BorderStyle.None,
            ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None, Text = initial, Dock = DockStyle.Fill,
            AccessibleName = multiline ? "추가할 텍스트" : "프리셋 이름", BackColor = Appearance.Surface, ForeColor = Appearance.Foreground,
            Font = Appearance.UiFont(10f)
        };
        var field = new FieldFrame { Width = 360, Height = multiline ? 96 : 36, Padding = new Padding(10, multiline ? 8 : 9, 8, 6), Margin = new Padding(0, 0, 0, 4) };
        field.Controls.Add(input);
        input.GotFocus += (_, _) => field.Active = true;
        input.LostFocus += (_, _) => field.Active = false;
        var add = Appearance.Button(initial.Length > 0 ? "적용" : multiline ? "추가" : "저장", ButtonTone.Primary, EditorIcon.Check);
        add.DialogResult = DialogResult.OK;
        var cancel = Appearance.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        string? hint = multiline ? "Enter로 추가 · Ctrl+Enter로 줄바꿈" : null;
        Compose(form, multiline ? (initial.Length > 0 ? "텍스트 수정" : "텍스트 추가") : "프리셋 이름", hint, field, add, cancel);
        form.ActiveControl = input;
        form.AcceptButton = add;
        form.CancelButton = cancel;
        input.TextChanged += (_, _) => add.Enabled = input.Text.Trim().Length > 0;
        add.Enabled = input.Text.Trim().Length > 0;
        return form.ShowDialog(owner) == DialogResult.OK ? input.Text.Trim() : null;
    }

    public static (CloseBehavior Action, bool Remember) ChooseCloseBehavior(Form owner)
    {
        using var form = CreateDialog("찰칵 · 창 닫기");
        var remember = new ToggleSwitch("다음부터 이 동작 사용", true) { SwitchFirst = true, Height = 30, Width = 240, Margin = new Padding(0, 4, 0, 0) };
        var tray = Appearance.Button("트레이로 보내기", ButtonTone.Primary);
        tray.DialogResult = DialogResult.Yes;
        var exit = Appearance.Button("종료");
        exit.DialogResult = DialogResult.No;
        var cancel = Appearance.Button("취소");
        cancel.DialogResult = DialogResult.Cancel;
        Compose(form, "창을 닫을까요?", "트레이로 보내면 단축키와 알림 영역 아이콘으로 계속 캡처할 수 있어요.", remember, tray, exit, cancel);
        form.AcceptButton = tray;
        form.CancelButton = cancel;

        var action = form.ShowDialog(owner) switch
        {
            DialogResult.Yes => CloseBehavior.Tray,
            DialogResult.No => CloseBehavior.Exit,
            _ => CloseBehavior.Ask
        };
        return (action, remember.Checked);
    }

    public static void PreviewImage(Image image, Form? owner = null, string title = "찰칵 · 이미지 미리보기")
    {
        using var form = CreateDialog(title);
        form.FormBorderStyle = FormBorderStyle.Sizable;
        form.MaximizeBox = true;
        form.AutoSize = false;
        form.ClientSize = new Size(760, 520);
        form.MinimumSize = new Size(360, 240);
        form.ShowInTaskbar = true;
        form.StartPosition = owner is not null ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen;
        var picture = new ImageViewport { Dock = DockStyle.Fill, AccessibleName = "미리보기 이미지", ScrollsTall = true };
        picture.SetImage(new Bitmap(image));
        var footer = Footer();
        var close = Appearance.Button("닫기");
        close.Click += (_, _) => form.Close();
        footer.Controls.Add(close, 2, 0);
        string hint = ImageViewport.IsTall(image.Size) ? "휠이나 드래그로 스크롤" : "휠로 확대, 드래그로 이동";
        footer.Controls.Add(Ui.Muted($"{image.Width} × {image.Height} px  ·  {hint}"), 0, 0);
        form.CancelButton = close;
        form.Controls.Add(picture);
        form.Controls.Add(footer);
        form.ShowDialog(owner);
    }

    public static void PreviewClipboard(Form owner)
    {
        const string title = "찰칵 · 클립보드";
        using Image? image = Clipboard.GetImage();
        if (image is not null)
        {
            PreviewImage(image, owner, title);
            return;
        }

        string text = Clipboard.GetText();
        if (text.Length == 0)
        {
            Confirm(owner, "클립보드가 비어 있어요", "표시할 이미지나 텍스트가 없어요. 무언가를 복사한 뒤 다시 열어 주세요.", "확인");
            return;
        }

        using var form = CreateDialog(title);
        form.FormBorderStyle = FormBorderStyle.Sizable;
        form.AutoSize = false;
        form.ClientSize = new Size(600, 380);
        form.MinimumSize = new Size(320, 220);
        var content = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
            Text = text, AccessibleName = "클립보드 텍스트", BackColor = Appearance.Card, ForeColor = Appearance.Foreground, Font = Appearance.UiFont(10f)
        };
        Appearance.DarkScrollBars(content);
        var frame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 14, 10, 10), BackColor = Appearance.Card };
        frame.Controls.Add(content);
        var footer = Footer();
        var close = Appearance.Button("닫기");
        close.Click += (_, _) => form.Close();
        footer.Controls.Add(Ui.Muted($"텍스트 {text.Length:N0}자"), 0, 0);
        footer.Controls.Add(close, 2, 0);
        form.Controls.AddRange([frame, footer]);
        form.CancelButton = close;
        form.ShowDialog(owner);
    }

    public static Form? RecordingControls(Rectangle area, Stopwatch clock, string shortcut, Action stop)
    {
        Form? form = CreateRecordingControls(area, clock, shortcut, stop);
        form?.Show();
        return form;
    }

    /// <summary>Builds and places the recording controls without showing them.</summary>
    internal static Form? CreateRecordingControls(Rectangle area, Stopwatch clock, string shortcut, Action stop)
    {
        var form = CreateDialog("찰칵 · GIF 녹화");
        form.AutoSize = false;
        form.StartPosition = FormStartPosition.Manual;
        form.TopMost = true;
        form.FormBorderStyle = FormBorderStyle.None;
        form.BackColor = Appearance.Overlay;
        form.FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                stop();
            }
        };
        // Sizes are in 96-DPI units; the form scales them for the monitor its handle is created on.
        var status = new RecordingStatus(clock, shortcut) { Location = new Point(14, 8), Size = new Size(178, 42) };
        var stopButton = Appearance.Button("녹화 정지", ButtonTone.Danger, EditorIcon.Stop);
        stopButton.AccessibleName = "정지";
        stopButton.AutoSize = false;
        stopButton.Size = new Size(112, 36);
        stopButton.Location = new Point(status.Right + 8, 11);
        form.Controls.AddRange([status, stopButton]);
        form.ClientSize = new Size(stopButton.Right + 12, 58);
        bool framed = false;
        form.Paint += (_, e) =>
        {
            if (framed)
                return;
            using var edge = new Pen(Color.FromArgb(150, Appearance.Recording));
            e.Graphics.DrawRectangle(edge, 0, 0, form.ClientSize.Width - 1, form.ClientSize.Height - 1);
        };
        var anchor = Screen.FromRectangle(area);
        // Create the handle on the monitor the controls will use, so the size used for placement is already scaled for it.
        form.Location = anchor.WorkingArea.Location;
        Appearance.RoundCorners(form.Handle);
        framed = Appearance.SetBorderColor(form.Handle, Appearance.Blend(Appearance.Overlay, Appearance.Recording, .6f));

        Point? location = FindPanelLocation(area, form.Size, anchor);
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
        var timer = new System.Windows.Forms.Timer { Interval = 200 };
        timer.Tick += (_, _) => status.Invalidate();
        form.Disposed += (_, _) => timer.Dispose();
        stopButton.Click += (_, _) =>
        {
            timer.Stop();
            stopButton.Enabled = false;
            status.Finishing = true;
            stop();
        };
        form.Shown += (_, _) => timer.Start();
        return form;
    }

    /// <summary>A spot for a small panel beside <paramref name="area"/> that does not cover it, preferring the same monitor.</summary>
    internal static Point? FindPanelLocation(Rectangle area, Size size, Screen anchor)
    {
        const int gap = 12;
        foreach (Screen screen in Screen.AllScreens.OrderByDescending(screen => screen.Equals(anchor)))
        {
            Rectangle work = screen.WorkingArea;
            if (work.Width < size.Width || work.Height < size.Height)
                continue;
            int x = Math.Clamp(area.Left + (area.Width - size.Width) / 2, work.Left, work.Right - size.Width);
            int y = Math.Clamp(area.Top, work.Top, work.Bottom - size.Height);
            Point[] candidates =
            [
                new(x, area.Top - size.Height - gap), new(x, area.Bottom + gap),
                new(area.Right + gap, y), new(area.Left - size.Width - gap, y),
                new(x, work.Top + gap), new(x, work.Bottom - size.Height - gap),
                new(work.Left + gap, y), new(work.Right - size.Width - gap, y)
            ];
            foreach (Point point in candidates)
            {
                var bounds = new Rectangle(point, size);
                if (work.Contains(bounds) && !area.IntersectsWith(bounds))
                    return point;
            }
        }
        return null;
    }

    private static Form CreateDialog(string title)
    {
        var form = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, AutoScaleMode = AutoScaleMode.Dpi,
            AutoScaleDimensions = new SizeF(96, 96), MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Font = Appearance.UiFont(9f)
        };
        Appearance.Style(form);
        form.StartPosition = FormStartPosition.CenterParent;
        return form;
    }

    /// <summary>Lays out a heading, an optional message and body, and right-aligned buttons.</summary>
    private static void Compose(Form form, string heading, string? message, Control? body, params Button[] buttons)
    {
        var layout = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(24, 20, 24, 18),
            Dock = DockStyle.Fill, BackColor = Appearance.Background
        };
        layout.Controls.Add(Ui.Text(heading, Appearance.HeadingFont, Appearance.Foreground, new Padding(0, 0, 0, message is null ? 12 : 6)));
        if (message is not null)
        {
            var text = Ui.Text(message, Appearance.UiFont(9f), Appearance.Muted, new Padding(0, 0, 0, 14));
            text.MaximumSize = new Size(420, 0);
            layout.Controls.Add(text);
        }
        if (body is not null)
            layout.Controls.Add(body);
        var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Anchor = AnchorStyles.Right, Margin = new Padding(0, 14, 0, 0), BackColor = Appearance.Background };
        foreach (Button button in buttons)
        {
            button.MinimumSize = new Size(80, 34);
            button.Margin = new Padding(8, 0, 0, 0);
            actions.Controls.Add(button);
        }
        layout.Controls.Add(actions);
        form.Controls.Add(layout);
    }

    private static TableLayoutPanel Footer()
    {
        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3, Padding = new Padding(14, 10, 14, 10), BackColor = Appearance.Background };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return footer;
    }

    /// <summary>A rounded frame around a borderless text box.</summary>
    private sealed class FieldFrame : Panel
    {
        private bool active;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Active { get => active; set { active = value; Invalidate(); } }

        public FieldFrame()
        {
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            BackColor = Appearance.Surface;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Appearance.BackdropOf(this));
            Appearance.PaintFrame(e.Graphics, ClientRectangle, LogicalToDeviceUnits(7), Appearance.Surface, active ? Appearance.Accent : Appearance.Outline, active ? 1.5f : 1f);
        }
    }

    /// <summary>The elapsed time, limit and progress shown while a GIF records.</summary>
    private sealed class RecordingStatus : Control
    {
        private readonly Stopwatch clock;
        private readonly string shortcut;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Finishing { get; set; }

        public RecordingStatus(Stopwatch clock, string shortcut)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            this.clock = clock;
            this.shortcut = shortcut;
            AccessibleRole = AccessibleRole.StaticText;
            AccessibleName = "GIF 녹화 중";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            int Px(int value) => LogicalToDeviceUnits(value);
            g.Clear(Appearance.Overlay);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            TimeSpan elapsed = clock.Elapsed;
            bool pulse = elapsed.Milliseconds < 600;
            int dot = Px(10);
            using (var brush = new SolidBrush(Finishing ? Appearance.Muted : pulse ? Appearance.Recording : Color.FromArgb(110, Appearance.Recording)))
                g.FillEllipse(brush, 0, Px(5), dot, dot);
            string time = Finishing ? "GIF 정리 중" : $"{elapsed:mm\\:ss}";
            Font strong = Appearance.For(this, Appearance.UiFont(10.5f, FontStyle.Bold));
            Size timeSize = TextRenderer.MeasureText(g, time, strong, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, time, strong, new Point(dot + Px(8), 0), Appearance.Foreground, TextFormatFlags.NoPadding);
            if (!Finishing)
                TextRenderer.DrawText(g, $"/ {TimeSpan.FromSeconds(GifRecorder.MaximumSeconds):mm\\:ss}", Appearance.For(this, Appearance.CaptionFont),
                    new Point(dot + Px(14) + timeSize.Width, Px(3)), Appearance.Subtle, TextFormatFlags.NoPadding);
            string detail = shortcut.Length > 0 ? $"{shortcut}로 정지" : "알림 영역 메뉴로도 정지";
            TextRenderer.DrawText(g, detail, Appearance.For(this, Appearance.CaptionFont), new Point(dot + Px(8), timeSize.Height + Px(2)), Appearance.Muted, TextFormatFlags.NoPadding);
            float progress = Math.Clamp((float)(elapsed.TotalSeconds / GifRecorder.MaximumSeconds), 0, 1);
            var track = new RectangleF(0, Height - Px(3), Width - Px(4), Px(3));
            Appearance.FillRounded(g, track, Px(2), Appearance.Surface);
            if (progress > 0)
                Appearance.FillRounded(g, new RectangleF(track.X, track.Y, Math.Max(Px(3), track.Width * progress), track.Height), Px(2), Appearance.Recording);
        }
    }
}
