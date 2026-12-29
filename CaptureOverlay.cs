using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Chalkak;

internal enum CaptureAction { Screenshot, Copy, Edit, Save, Pin, Record, Scroll, Repeat, Delay, Text }

/// <summary>
/// The full-desktop selection screen. It shows a frozen snapshot of every monitor; the user hovers a part of a window (or its
/// title bar for the whole window), drags an area, recalls a previous area, then adjusts it before choosing what to do with it.
/// </summary>
internal sealed class CaptureOverlay : Form
{
    private readonly Rectangle desktop;
    private readonly Rectangle[] monitors;
    private readonly Bitmap snapshot;
    private readonly Rectangle[] history;
    private readonly bool recording;
    private readonly bool scrolling;
    private readonly bool repeating;
    private readonly bool reading;
    private readonly ComboBox? language;
    private readonly IReadOnlyList<OcrLanguage> languages = [];
    private readonly CheckBox? fromTop;
    private readonly ComboBox? interval;
    private readonly CheckBox? skipSame;
    private readonly ContextMenuStrip? delayMenu;
    private readonly Rectangle[] windows;
    private readonly FlowLayoutPanel toolbar;
    private readonly FlowLayoutPanel topBar;
    private readonly KeyHint guide;
    private readonly Button primary;
    private readonly ComboBox? border;
    private readonly ComboBox? frameRate;
    private readonly ComboBox? preset;
    private readonly CheckBox showCursor;
    private readonly CheckBox? showClicks;
    private readonly ScreenPointer? pointer;
    private readonly ToolTip tips = new() { InitialDelay = 350 };
    private readonly Dictionary<Control, Rectangle> chrome = [];
    private Point? dragStart;
    private Rectangle dragBounds;
    private SelectionEdge dragEdge;
    private bool movePending;
    private bool moving;
    private bool keyboardSelecting;
    private CaptureMagnifier? magnifier;
    private bool clickPending;
    private bool selectingMonitor;
    private Rectangle pointerPlacement;
    /// <summary>Where the captured pointer's hot spot was put, so that it can be fitted again when the selection changes.</summary>
    private Point pointerSpot;
    private bool pointerLocked;
    private bool systemCursorHidden;
    private Rectangle selected;
    private int historyIndex = -1;
    private readonly Rectangle hintMonitor;

    public CaptureAction Action { get; private set; }
    public Rectangle Area => new(desktop.X + selected.X, desktop.Y + selected.Y, selected.Width, selected.Height);
    public ScreenshotBorder Border => (ScreenshotBorder)(border?.SelectedIndex ?? 0);
    public int FrameRate => GifRecorder.FrameRates[frameRate!.SelectedIndex];
    public bool ShowCursor => showCursor.Checked;
    public bool ShowClicks => showClicks?.Checked == true;
    public bool ScrollFromTop => fromTop?.Checked != false;
    /// <summary>Seconds between timed shots of a repeated capture; 0 for shots on request only.</summary>
    public int RepeatInterval => interval is null ? 0 : RepeatSession.Intervals[Math.Max(0, interval.SelectedIndex)];
    public bool RepeatSkipSame => skipSame?.Checked == true;
    /// <summary>With <see cref="CaptureAction.Delay"/>, how long to wait before the screen is read again.</summary>
    public int DelaySeconds { get; private set; }
    /// <summary>The OCR language chosen on the text capture screen; null on the other screens.</summary>
    public string? TextLanguage => language is null ? null : languages[Math.Max(0, language.SelectedIndex)].Tag;
    /// <summary>The ordinary screenshot mode, as opposed to choosing an area to record, to scroll, to capture repeatedly or to read its text.</summary>
    private bool Snapping => !recording && !scrolling && !repeating && !reading;

    public CaptureOverlay(CapturePreferences settings, bool recording, Action? savePreferences = null, bool scrolling = false, bool repeating = false,
        IReadOnlyList<OcrLanguage>? textLanguages = null, string? textLanguage = null)
        : this(settings, recording, savePreferences, SystemInformation.VirtualScreen, null, null, null, scrolling, repeating, textLanguages, textLanguage)
    {
    }

    /// <summary>Lets a test supply the desktop, monitors, window targets and snapshot instead of reading the real screen.</summary>
    internal CaptureOverlay(CapturePreferences settings, bool recording, Action? savePreferences, Rectangle desktop,
        Rectangle[]? monitorBounds, Rectangle[]? targets, Bitmap? image, bool scrolling = false, bool repeating = false,
        IReadOnlyList<OcrLanguage>? textLanguages = null, string? textLanguage = null)
    {
        this.desktop = desktop;
        this.scrolling = scrolling = scrolling && !recording;
        this.repeating = repeating = repeating && !recording && !scrolling;
        reading = textLanguages is not null && !recording && !scrolling && !repeating;
        languages = textLanguages ?? [];
        monitors = monitorBounds ?? DesktopCapture.Monitors();
        windows = recording ? [] : targets ?? WindowTargets.Visible(desktop, includePages: scrolling, includeRegions: !scrolling);
        snapshot = image ?? DesktopCapture.Grab(desktop);
        if (!recording && !scrolling && !repeating && !reading && image is null)
            pointer = ScreenPointer.Snapshot();
        history = settings.History.Select(item => item.Bounds)
            .Where(area => desktop.Contains(area) && DesktopCapture.IsVisible(area, monitors)).ToArray();
        this.recording = recording;
        hintMonitor = MonitorAt(MousePosition);

        Text = recording ? "찰칵 · GIF 영역 선택" : scrolling ? "찰칵 · 스크롤 캡처 영역 선택" : repeating ? "찰칵 · 반복 캡처 영역 선택"
            : reading ? "찰칵 · 텍스트 추출 영역 선택" : "찰칵 · 캡처 영역 선택";
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = desktop;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        Cursor = Cursors.Cross;
        KeyPreview = true;
        // Single-letter keys (R, C) must arrive as keys, not as Hangul input.
        ImeMode = ImeMode.Disable;
        BackColor = Appearance.Canvas;
        Font = Appearance.UiFont(9f);

        guide = new KeyHint { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(Px(8), 0, Px(6), 0), Cursor = Cursors.Cross };
        guide.MouseDown += (_, e) => BeginDrag(PointToClient(guide.PointToScreen(e.Location)), e.Button, clicks: e.Clicks);
        guide.MouseMove += (_, e) => UpdatePointer(PointToClient(guide.PointToScreen(e.Location)));
        topBar = ChromePanel();
        topBar.Controls.Add(guide);
        toolbar = ChromePanel();
        toolbar.Visible = false;
        toolbar.WrapContents = true;

        showCursor = Toggle("커서 표시", recording ? settings.ShowGifCursor : !scrolling && !repeating && !reading && settings.ShowScreenshotCursor,
            recording ? "녹화한 GIF에 마우스 포인터를 넣어요" : "캡처에 마우스 포인터를 넣어요. 영역 안을 클릭하면 그 자리에 고정돼요");
        showCursor.CheckedChanged += (_, _) =>
        {
            if (!ShowCursor)
                RestoreSystemCursor(Cursors.Cross);
            UpdateGuide();
            Invalidate(selected);
        };

        if (recording)
        {
            var defaults = new GifPreset[] { new("짧게 공유", 5, true, false), new("일반 녹화", 10, true, true), new("세밀하게", 15, true, true) };
            preset = AddChoice("프리셋", 112, ["직접 설정"], 0);
            int fpsIndex = Array.IndexOf(GifRecorder.FrameRates, settings.GifFrameRate);
            frameRate = AddChoice("프레임률", 84, GifRecorder.FrameRates.Select(value => $"{value} fps").ToArray(), fpsIndex < 0 ? 1 : fpsIndex);
            showClicks = Toggle("클릭 강조", settings.ShowGifClicks, "클릭한 곳에 동그라미를 그려요");
            toolbar.Controls.Add(showCursor);
            toolbar.Controls.Add(showClicks);
            List<GifPreset> available = [];
            bool applying = false;
            void ReloadPresets(string? selectedName = null)
            {
                applying = true;
                available = [.. defaults, .. settings.GifPresets];
                preset.Items.Clear();
                preset.Items.Add("직접 설정");
                preset.Items.AddRange(available.Select(item => item.Name).ToArray());
                preset.SelectedIndex = available.FindIndex(item => item.Name == selectedName) + 1;
                applying = false;
            }
            ReloadPresets();
            preset.SelectedIndexChanged += (_, _) =>
            {
                if (applying || preset.SelectedIndex <= 0)
                    return;
                applying = true;
                var option = available[preset.SelectedIndex - 1];
                frameRate.SelectedIndex = Array.IndexOf(GifRecorder.FrameRates, option.FrameRate);
                showCursor.Checked = option.Cursor;
                showClicks.Checked = option.Clicks;
                applying = false;
            };
            void ManualOptionChanged(object? sender, EventArgs e) { if (!applying) preset.SelectedIndex = 0; }
            frameRate.SelectedIndexChanged += ManualOptionChanged;
            showCursor.CheckedChanged += ManualOptionChanged;
            showClicks.CheckedChanged += ManualOptionChanged;
            var savePreset = ToolButton(Appearance.Button("프리셋 저장", ButtonTone.Ghost, EditorIcon.Plus), "지금 설정을 이름 붙여 저장해요");
            savePreset.Click += (_, _) =>
            {
                string? name = CaptureWindows.AskText(this, "찰칵 · GIF 프리셋 저장", "", multiline: false);
                if (string.IsNullOrWhiteSpace(name))
                    return;
                if (defaults.Any(option => option.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    CaptureWindows.Confirm(this, "다른 이름을 입력해 주세요", "기본 프리셋과 같은 이름은 쓸 수 없어요.", "확인");
                    return;
                }
                int existing = settings.GifPresets.FindIndex(option => option.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (existing >= 0)
                    settings.GifPresets.RemoveAt(existing);
                settings.GifPresets.Insert(0, new GifPreset(name, FrameRate, ShowCursor, ShowClicks));
                if (settings.GifPresets.Count > 12)
                    settings.GifPresets.RemoveAt(12);
                savePreferences?.Invoke();
                ReloadPresets(name);
            };
            toolbar.Controls.Add(savePreset);
            toolbar.Controls.Add(Divider());
            primary = AddAction("녹화 시작", CaptureAction.Record, ButtonTone.Danger, EditorIcon.Record, $"Enter · 영역 더블클릭  ·  최대 {GifRecorder.MaximumSeconds}초");
        }
        else if (scrolling)
        {
            fromTop = Toggle("맨 위부터", settings.ScrollFromTop, "페이지를 맨 위로 올린 뒤 시작해요. 끄면 지금 보이는 위치부터 내려가요");
            toolbar.Controls.Add(fromTop);
            toolbar.Controls.Add(Divider());
            primary = AddAction("스크롤 캡처", CaptureAction.Scroll, ButtonTone.Primary, EditorIcon.Scroll,
                $"Enter · 영역 더블클릭  ·  아래로 스크롤하며 최대 {ScrollCapture.MaximumHeight:N0}px까지 이어 붙여요");
        }
        else if (repeating)
        {
            int selectedInterval = Array.IndexOf(RepeatSession.Intervals, settings.RepeatInterval);
            interval = AddChoice("간격", 92, RepeatSession.Intervals.Select(seconds => seconds == 0 ? "키로만" : $"{RepeatSession.Describe(seconds)}마다").ToArray(),
                selectedInterval < 0 ? Array.IndexOf(RepeatSession.Intervals, 5) : selectedInterval);
            tips.SetToolTip(interval, "정한 간격마다 찍어요. 키로만 고르면 캡처 키나 찍기 버튼을 누를 때만 찍어요");
            skipSame = Toggle("같은 화면 건너뛰기", settings.RepeatSkipSame, "간격마다 찍을 때 직전 장과 똑같으면 저장하지 않아요. 키로 찍은 장은 항상 저장해요");
            toolbar.Controls.Add(skipSame);
            toolbar.Controls.Add(Divider());
            string key = CaptureShortcut.Format(settings.ScreenshotHotkey);
            primary = AddAction("반복 시작", CaptureAction.Repeat, ButtonTone.Primary, EditorIcon.Repeat,
                key.Length > 0 ? $"Enter · 영역 더블클릭  ·  반복 중에 {key}를 누르면 한 장 더 찍어요" : "Enter · 영역 더블클릭  ·  저장 폴더 안의 새 폴더에 PNG로 저장해요");
        }
        else if (reading)
        {
            primary = AddAction("텍스트 복사", CaptureAction.Text, ButtonTone.Primary, EditorIcon.Text,
                "Enter · Ctrl+Shift+C · 영역 더블클릭  ·  영역의 글자를 읽어 클립보드에 복사해요");
        }
        else
        {
            border = AddChoice("테두리", 96, ["없음", "흰색", "차콜", "하늘색"], Enum.IsDefined(settings.ScreenshotBorder) ? (int)settings.ScreenshotBorder : 0);
            border.SelectedIndexChanged += (_, _) => Invalidate(Decoration(selected));
            toolbar.Controls.Add(showCursor);
            toolbar.Controls.Add(Divider());
            primary = AddAction("복사", CaptureAction.Copy, ButtonTone.Primary, EditorIcon.Copy, "Enter · Ctrl+C · 영역 더블클릭");
            AddAction("편집", CaptureAction.Edit, ButtonTone.Secondary, EditorIcon.Pen, "주석 편집기에서 열기  ·  Ctrl+E");
            AddAction("저장", CaptureAction.Save, ButtonTone.Secondary, EditorIcon.Save, "PNG·JPEG로 저장  ·  Ctrl+S");
            AddAction("고정", CaptureAction.Pin, ButtonTone.Secondary, EditorIcon.Pin, "화면 위에 띄워 두기  ·  Ctrl+T");
            AddAction("텍스트", CaptureAction.Text, ButtonTone.Secondary, EditorIcon.Text, "글자를 읽어 텍스트로 복사  ·  Ctrl+Shift+C");
        }
        AcceptButton = primary;

        var close = ToolButton(Appearance.IconButton("닫기", EditorIcon.Close), "닫기  ·  Esc");
        close.Click += (_, _) => Close();
        toolbar.Controls.Add(close);
        Controls.Add(toolbar);

        if (Snapping)
        {
            topBar.Controls.Add(Divider());
            var fullScreen = ToolButton(Appearance.Button("전체 화면", ButtonTone.Secondary, EditorIcon.FullScreen), "모든 모니터를 그대로 캡처해요");
            fullScreen.Click += (_, _) => CaptureFullScreen();
            topBar.Controls.Add(fullScreen);
            var delay = ToolButton(Appearance.Button("지연", ButtonTone.Secondary, EditorIcon.Timer), "몇 초 뒤의 화면으로 캡처 화면을 다시 열어요. 메뉴나 툴팁을 열어 둔 채 찍을 때 써요");
            delay.AccessibleName = "지연 캡처";
            delayMenu = Appearance.PopupMenu();
            foreach (int seconds in new[] { 3, 5, 10 })
                delayMenu.Items.Add(Appearance.TrayItem($"{seconds}초 뒤 다시 열기", () =>
                {
                    DelaySeconds = seconds;
                    Choose(CaptureAction.Delay);
                }));
            delay.Click += (_, _) => delayMenu.Show(delay, new Point(0, delay.Height + Px(4)));
            topBar.Controls.Add(delay);
            if (monitors.Length > 1)
            {
                var monitor = ToolButton(Appearance.Button("모니터 선택", ButtonTone.Secondary, EditorIcon.Monitor), "클릭하면 창이나 창 안의 구획 대신 모니터 전체를 골라요");
                monitor.Click += (_, _) =>
                {
                    selectingMonitor = !selectingMonitor;
                    monitor.Text = selectingMonitor ? "구획 선택으로 전환" : "모니터 선택";
                    Appearance.StyleButton(monitor, selectingMonitor);
                    historyIndex = -1;
                    toolbar.Hide();
                    UpdateSelection(Rectangle.Empty);
                    UpdateGuide();
                };
                topBar.Controls.Add(monitor);
            }
        }
        if (reading && languages.Count > 0)
        {
            topBar.Controls.Add(Divider());
            int chosen = Math.Max(0, languages.ToList().FindIndex(item => item.Tag == textLanguage));
            language = AddChoice("언어", 150, languages.Select(item => item.Name).ToArray(), chosen, topBar);
            tips.SetToolTip(language, "글자를 읽을 언어예요. 목록은 Windows에 설치된 언어를 따르고, 고른 언어는 다음에도 써요");
            // Keep focus off the list: typed letters would otherwise switch the language by its first letter.
            language.TabStop = false;
            language.DropDownClosed += (_, _) => BeginInvoke(() => ActiveControl = null);
        }
        Controls.Add(topBar);
        Track(topBar);
        Track(toolbar);
        topBar.SizeChanged += (_, _) => PlaceTopBar();
        UpdateGuide();
        PlaceTopBar();
    }

    private int Px(int value) => LogicalToDeviceUnits(value);

    private FlowLayoutPanel ChromePanel() => new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Appearance.Overlay, Cursor = Cursors.Default,
        Padding = new Padding(Px(3)), WrapContents = false, Margin = Padding.Empty
    };

    private Control Divider() => new Panel
    {
        Width = Math.Max(1, Px(1)), Height = Px(22), BackColor = Appearance.Outline, Anchor = AnchorStyles.Left,
        Margin = new Padding(Px(5), 0, Px(5), 0)
    };

    private Button ToolButton(Button button, string tip)
    {
        button.Anchor = AnchorStyles.Left;
        button.Margin = new Padding(Px(2));
        button.MinimumSize = new Size(button.MinimumSize.Width, Px(32));
        button.TabStop = true;
        tips.SetToolTip(button, tip);
        return button;
    }

    private CheckBox Toggle(string text, bool on, string tip)
    {
        var toggle = new ToggleSwitch(text, on) { SwitchFirst = true, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(Px(6), Px(2), Px(6), Px(2)) };
        tips.SetToolTip(toggle, tip);
        return toggle;
    }

    private Button AddAction(string text, CaptureAction action, ButtonTone tone, EditorIcon icon, string tip)
    {
        var button = ToolButton(Appearance.Button(text, tone, icon), tip);
        button.Click += (_, _) => Choose(action);
        toolbar.Controls.Add(button);
        return button;
    }

    private ComboBox AddChoice(string name, int width, string[] values, int selectedIndex, Control? parent = null)
    {
        var pair = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1,
            Margin = new Padding(Px(4), Px(2), Px(4), Px(2)), Anchor = AnchorStyles.Left, BackColor = Appearance.Overlay
        };
        pair.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pair.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var label = new Label { Text = name, AutoSize = true, ForeColor = Appearance.Muted, Anchor = AnchorStyles.Left, Margin = new Padding(Px(2), 0, Px(6), 0) };
        var choice = Appearance.Choice(name, Px(width));
        choice.Items.AddRange(values);
        choice.SelectedIndex = selectedIndex;
        choice.Anchor = AnchorStyles.Left;
        choice.Margin = Padding.Empty;
        pair.Controls.Add(label, 0, 0);
        pair.Controls.Add(choice, 1, 0);
        (parent ?? toolbar).Controls.Add(pair);
        return choice;
    }

    private void Choose(CaptureAction action)
    {
        Action = action;
        DialogResult = DialogResult.OK;
    }

    /// <summary>Keeps the rounded frame painted behind a floating panel in step with where the panel is.</summary>
    private void Track(Control panel)
    {
        chrome[panel] = Rectangle.Empty;
        void Refresh(object? sender, EventArgs e) => RefreshChrome(panel);
        panel.VisibleChanged += Refresh;
        panel.LocationChanged += Refresh;
        panel.SizeChanged += Refresh;
    }

    private void RefreshChrome(Control panel)
    {
        Rectangle next = panel.Visible ? Rectangle.Inflate(panel.Bounds, Px(5), Px(5)) : Rectangle.Empty;
        Rectangle previous = chrome[panel];
        if (next == previous)
            return;
        chrome[panel] = next;
        int shadow = Px(8);
        if (!previous.IsEmpty)
            Invalidate(Rectangle.Inflate(previous, shadow, shadow));
        if (!next.IsEmpty)
            Invalidate(Rectangle.Inflate(next, shadow, shadow));
    }

    /// <summary>The selected part of the snapshot without the border or the pointer, for reading its text.</summary>
    public Bitmap GetPlainImage() => snapshot.Clone(selected, PixelFormat.Format24bppRgb);

    public Bitmap GetScreenshot()
    {
        var image = snapshot.Clone(selected, PixelFormat.Format24bppRgb);
        if (Border == ScreenshotBorder.None && (!ShowCursor || pointerPlacement.IsEmpty))
            return image;

        try
        {
            using var painter = Graphics.FromImage(image);
            var bounds = new Rectangle(Point.Empty, image.Size);
            if (Border != ScreenshotBorder.None)
                DrawBorder(painter, bounds, Border);
            if (ShowCursor && !pointerPlacement.IsEmpty)
            {
                Rectangle sprite = pointerPlacement;
                sprite.Offset(-selected.X, -selected.Y);
                pointer?.DrawWithin(painter, sprite, bounds);
            }
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        RefreshChrome(topBar);
        RefreshChrome(toolbar);
        UpdatePointer(PointToClient(MousePosition));
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Rectangle clip = e.ClipRectangle;
        g.DrawImage(snapshot, clip, clip, GraphicsUnit.Pixel);
        using var shade = new SolidBrush(Color.FromArgb(150, Appearance.Canvas));
        using (var outside = new Region(clip))
        {
            if (!selected.IsEmpty)
                outside.Exclude(selected);
            g.FillRegion(shade, outside);
        }
        DrawSelection(g, clip);
        foreach (Rectangle frame in chrome.Values)
        {
            if (frame.IsEmpty || !Rectangle.Inflate(frame, Px(8), Px(8)).IntersectsWith(clip))
                continue;
            Appearance.PaintShadow(g, frame, Px(12), Px(6));
            Appearance.PaintFrame(g, frame, Px(12), Appearance.Overlay, Appearance.Outline);
        }
        if (magnifier is { } lens && lens.Dirty.IntersectsWith(clip))
            lens.Draw(g, snapshot, desktop.Location);
    }

    private bool ShowsHandles => dragStart is null && toolbar.Visible && selected.Width >= 12 && selected.Height >= 12;

    private void DrawSelection(Graphics graphics, Rectangle clip)
    {
        if (selected.IsEmpty)
            return;

        if (Border == ScreenshotBorder.None)
        {
            using var outline = new Pen(Appearance.Accent, Math.Max(2, Px(2))) { Alignment = PenAlignment.Inset };
            graphics.DrawRectangle(outline, selected.X, selected.Y, selected.Width - 1, selected.Height - 1);
        }
        else
            DrawBorder(graphics, selected, Border);

        if (!recording && ShowCursor && !pointerPlacement.IsEmpty)
            pointer?.DrawWithin(graphics, pointerPlacement, Rectangle.Intersect(selected, clip));

        Rectangle label = SizeLabel(selected, out string dimensions);
        if (label.IntersectsWith(clip))
        {
            Appearance.FillRounded(graphics, label, label.Height / 2f, Color.FromArgb(235, Appearance.Overlay));
            TextRenderer.DrawText(graphics, dimensions, Appearance.UiFont(8.75f, FontStyle.Bold), label, Appearance.Foreground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        if (!ShowsHandles)
            return;
        var smoothing = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int radius = Px(4);
        using var fill = new SolidBrush(Color.White);
        using var ring = new Pen(Appearance.Accent, Math.Max(1.5f, Px(2) * .75f));
        foreach (Point handle in Handles(selected))
        {
            var dot = new Rectangle(handle.X - radius, handle.Y - radius, radius * 2, radius * 2);
            graphics.FillEllipse(fill, dot);
            graphics.DrawEllipse(ring, dot);
        }
        graphics.SmoothingMode = smoothing;
    }

    private static IEnumerable<Point> Handles(Rectangle area)
    {
        int left = area.Left, top = area.Top, right = area.Right - 1, bottom = area.Bottom - 1;
        int middleX = left + area.Width / 2, middleY = top + area.Height / 2;
        yield return new(left, top);
        yield return new(middleX, top);
        yield return new(right, top);
        yield return new(right, middleY);
        yield return new(right, bottom);
        yield return new(middleX, bottom);
        yield return new(left, bottom);
        yield return new(left, middleY);
    }

    /// <summary>Where the size of the selection is shown: above its top-left corner, or just inside it when there is no room.</summary>
    private Rectangle SizeLabel(Rectangle area, out string text)
    {
        text = $"{area.Width} × {area.Height}";
        Size measured = TextRenderer.MeasureText(text, Appearance.UiFont(8.75f, FontStyle.Bold), Size.Empty, TextFormatFlags.NoPadding);
        int width = Math.Min(ClientSize.Width, measured.Width + Px(16));
        int height = measured.Height + Px(8);
        var label = new Rectangle(Math.Clamp(area.Left, 0, Math.Max(0, ClientSize.Width - width)), area.Top - height - Px(6), width, height);
        if (label.Top < 0 || label.IntersectsWith(chrome.GetValueOrDefault(topBar)))
            label.Location = new Point(Math.Clamp(area.Left + Px(6), 0, Math.Max(0, ClientSize.Width - width)),
                Math.Clamp(area.Top + Px(6), 0, Math.Max(0, ClientSize.Height - height)));
        return label;
    }

    /// <summary>Everything drawn for a selection: its frame, handles and size label.</summary>
    private Rectangle Decoration(Rectangle area)
    {
        if (area.IsEmpty)
            return Rectangle.Empty;
        int margin = Px(8);
        return Rectangle.Union(Rectangle.Inflate(area, margin, margin), Rectangle.Inflate(SizeLabel(area, out _), 2, 2));
    }

    protected override void WndProc(ref Message message)
    {
        const int setCursorMessage = 0x0020;
        const int clientHit = 1;
        if (message.Msg == setCursorMessage && message.WParam == Handle && (message.LParam.ToInt64() & 0xffff) == clientHit)
        {
            Point point = PointToClient(MousePosition);
            SelectionEdge edge = dragStart is not null ? dragEdge : toolbar?.Visible == true ? HitEdge(point) : SelectionEdge.None;
            Cursor? cursor = edge != SelectionEdge.None ? CursorFor(edge)
                : moving ? Cursors.SizeAll
                : dragStart is null && toolbar?.Visible == true && selected.Contains(point) && !PreviewFollowsPointer ? Cursors.SizeAll
                : (Cursor?)null;
            if (cursor is not null)
            {
                SetCursor(cursor.Handle);
                systemCursorHidden = false;
                message.Result = new IntPtr(1);
                return;
            }
            if (dragStart is null && PreviewFollowsPointer && selected.Contains(point))
            {
                SetCursor(IntPtr.Zero);
                systemCursorHidden = true;
                message.Result = new IntPtr(1);
                return;
            }
            systemCursorHidden = false;
        }
        base.WndProc(ref message);
    }

    /// <summary>True while the captured pointer drawn in the selection follows the mouse instead of the system cursor.</summary>
    private bool PreviewFollowsPointer => !recording && showCursor?.Checked == true && !pointerPlacement.IsEmpty && !pointerLocked;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        RestoreSystemCursor(Cursors.Default);
        base.OnFormClosed(e);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        Keys code = keyData & Keys.KeyCode;
        if (!IsChoosingOption && code is Keys.Left or Keys.Right or Keys.Up or Keys.Down)
        {
            Keys modifiers = keyData & Keys.Modifiers;
            int step = (modifiers & Keys.Shift) == 0 ? 1 : 10;
            var offset = code switch
            {
                Keys.Left => new Point(-step, 0),
                Keys.Right => new Point(step, 0),
                Keys.Up => new Point(0, -step),
                _ => new Point(0, step)
            };
            if ((modifiers & ~Keys.Shift) == Keys.None)
            {
                Nudge(offset);
                return true;
            }
            if ((modifiers & ~Keys.Shift) == Keys.Control && toolbar.Visible && dragStart is null)
            {
                Grow(offset);
                return true;
            }
        }

        switch (keyData)
        {
            case Keys.Escape:
                if (IsChoosingOption)
                    return base.ProcessCmdKey(ref message, keyData);
                Close();
                return true;
            case Keys.R when dragStart is null && !IsChoosingOption && history.Length != 0:
                historyIndex = (historyIndex + 1) % history.Length;
                Rectangle recalled = history[historyIndex];
                recalled.Offset(-desktop.X, -desktop.Y);
                UpdateSelection(recalled);
                ShowToolbar();
                return true;
            case Keys.Space when !toolbar.Visible && !IsChoosingOption && (dragStart is null || keyboardSelecting):
                Point location = PointToClient(MousePosition);
                if (keyboardSelecting)
                    FinishDrag(location);
                else
                    BeginDrag(location, MouseButtons.Left, fromKeyboard: true);
                return true;
            case Keys.C when magnifier is { } lens && !IsChoosingOption:
                CopyColor(lens.Point);
                return true;
            case Keys.Control | Keys.Shift | Keys.C when toolbar.Visible && (Snapping || reading) && !IsChoosingOption:
                Choose(CaptureAction.Text);
                return true;
            case Keys.Control | Keys.C when toolbar.Visible && Snapping && !IsChoosingOption:
                Choose(CaptureAction.Copy);
                return true;
            case Keys.Control | Keys.S when toolbar.Visible && Snapping:
                Choose(CaptureAction.Save);
                return true;
            case Keys.Control | Keys.E when toolbar.Visible && Snapping:
                Choose(CaptureAction.Edit);
                return true;
            case Keys.Control | Keys.T when toolbar.Visible && Snapping:
                Choose(CaptureAction.Pin);
                return true;
        }

        return base.ProcessCmdKey(ref message, keyData);
    }

    private void CopyColor(Point point)
    {
        if (CaptureMagnifier.ColorAt(snapshot, point) is not Color color)
            return;
        string hex = CaptureMagnifier.Hex(color);
        try
        {
            Clipboard.SetText(hex);
            Toast.ShowMessage($"색상 {hex}를 복사했어요", ToastKind.Success, $"RGB {color.R}, {color.G}, {color.B}");
        }
        catch (ExternalException)
        {
            Toast.ShowMessage("색상을 복사하지 못했어요", ToastKind.Error, "다른 앱이 클립보드를 쓰고 있어요.");
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        BeginDrag(e.Location, e.Button, clicks: e.Clicks);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        UpdatePointer(e.Location);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (dragStart is null)
            UpdateMagnifier(null);
    }

    private void UpdatePointer(Point location)
    {
        if (dragStart is not Point start)
        {
            if (!recording && !toolbar.Visible)
                SelectTarget(location);
            // The captured pointer follows the mouse anywhere inside the selection, including the band used to resize it.
            if (!recording && toolbar.Visible && !pointerLocked && selected.Contains(location))
                MovePointerPreview(location);
        }
        else if (movePending || moving)
        {
            if (!moving)
            {
                if (WithinClick(start, location))
                    return;
                moving = true;
                toolbar.Hide();
                UpdateGuide();
            }
            int dx = Math.Clamp(location.X - start.X, -dragBounds.Left, ClientSize.Width - dragBounds.Right);
            int dy = Math.Clamp(location.Y - start.Y, -dragBounds.Top, ClientSize.Height - dragBounds.Bottom);
            var next = dragBounds;
            next.Offset(dx, dy);
            if (!pointerPlacement.IsEmpty)
            {
                pointerPlacement.Offset(next.X - selected.X, next.Y - selected.Y);
                pointerSpot.Offset(next.X - selected.X, next.Y - selected.Y);
            }
            UpdateSelection(next);
            return;
        }
        else
        {
            if (clickPending)
            {
                if (WithinClick(start, location))
                {
                    UpdateMagnifier(location);
                    return;
                }
                clickPending = false;
                UpdateGuide();
            }
            int x = Math.Clamp(location.X, 0, ClientSize.Width - 1);
            int y = Math.Clamp(location.Y, 0, ClientSize.Height - 1);
            if (dragEdge == SelectionEdge.None)
                UpdateSelection(Rectangle.FromLTRB(Math.Min(start.X, x), Math.Min(start.Y, y),
                    Math.Max(start.X, x) + 1, Math.Max(start.Y, y) + 1));
            else
                ResizeSelection(x - start.X, y - start.Y);
        }
        UpdateMagnifier(location);
    }

    private static bool WithinClick(Point start, Point location)
    {
        Size threshold = SystemInformation.DragSize;
        return Math.Abs(location.X - start.X) < Math.Max(2, threshold.Width / 2) && Math.Abs(location.Y - start.Y) < Math.Max(2, threshold.Height / 2);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && dragStart is not null && !keyboardSelecting)
            FinishDrag(e.Location);
    }

    private void FinishDrag(Point location)
    {
        if (movePending || moving)
        {
            bool clicked = !moving;
            dragStart = null;
            movePending = moving = false;
            Capture = false;
            if (!clicked && !DesktopCapture.IsVisible(Area, monitors))
                UpdateSelection(dragBounds);
            if (clicked && !recording && ShowCursor && pointer is not null)
            {
                // A click inside the selection pins the captured pointer there, so it stays put while the mouse goes to the toolbar.
                pointerLocked = true;
                MovePointerPreview(location);
            }
            ShowToolbar(resetPointer: false);
            return;
        }

        UpdatePointer(location);
        bool resized = dragEdge != SelectionEdge.None;
        dragStart = null;
        dragEdge = SelectionEdge.None;
        clickPending = false;
        keyboardSelecting = false;
        Capture = false;
        // A plain click while choosing a GIF area would otherwise leave a 1 × 1 px selection.
        // On the text capture screen a sliver thinner than a line of text would be read at once and close the screen.
        bool accidental = reading && !resized ? selected.Width < 6 || selected.Height < 6 : selected.Width < 3 && selected.Height < 3;
        if (!accidental && DesktopCapture.IsVisible(Area, monitors))
        {
            if (reading && !resized)
            {
                // The text capture screen copies as soon as an area is picked; a recalled (R) or resized area keeps the toolbar.
                Choose(CaptureAction.Text);
                return;
            }
            ShowToolbar();
        }
        else
            UpdateSelection(Rectangle.Empty);
        UpdateGuide();
        UpdateMagnifier(location);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture || dragStart is null || keyboardSelecting)
            return;

        bool keep = dragEdge != SelectionEdge.None || movePending || moving;
        Rectangle previous = keep ? dragBounds : Rectangle.Empty;
        dragStart = null;
        dragEdge = SelectionEdge.None;
        clickPending = movePending = moving = false;
        UpdateSelection(previous);
        if (!previous.IsEmpty)
            ShowToolbar(resetPointer: false);
        UpdateGuide();
        UpdateMagnifier(PointToClient(MousePosition));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            tips.Dispose();
            delayMenu?.Dispose();
            snapshot.Dispose();
            pointer?.Dispose();
        }
        base.Dispose(disposing);
    }

    private bool IsChoosingOption => border?.DroppedDown == true || frameRate?.DroppedDown == true || preset?.DroppedDown == true ||
        interval?.DroppedDown == true || language?.DroppedDown == true;

    private void Nudge(Point offset)
    {
        Point current = PointToClient(MousePosition);
        if (dragStart is not null || !toolbar.Visible)
        {
            current.Offset(offset);
            current.X = Math.Clamp(current.X, 0, ClientSize.Width - 1);
            current.Y = Math.Clamp(current.Y, 0, ClientSize.Height - 1);
            Cursor.Position = PointToScreen(current);
            UpdatePointer(PointToClient(MousePosition));
            return;
        }

        var next = selected;
        next.Offset(Math.Clamp(offset.X, -selected.Left, ClientSize.Width - selected.Right),
            Math.Clamp(offset.Y, -selected.Top, ClientSize.Height - selected.Bottom));
        MoveTo(next);
        UpdateMagnifier(current);
    }

    /// <summary>Ctrl+arrow keys grow or shrink the selection from its bottom-right corner.</summary>
    private void Grow(Point offset)
    {
        var next = Rectangle.FromLTRB(selected.Left, selected.Top,
            Math.Clamp(selected.Right + offset.X, selected.Left + 2, ClientSize.Width),
            Math.Clamp(selected.Bottom + offset.Y, selected.Top + 2, ClientSize.Height));
        MoveTo(next);
    }

    private void MoveTo(Rectangle next)
    {
        var area = next;
        area.Offset(desktop.Location);
        if (next == selected || !DesktopCapture.IsVisible(area, monitors))
            return;
        if (!pointerPlacement.IsEmpty && pointer is not null)
        {
            pointerSpot.Offset(next.X - selected.X, next.Y - selected.Y);
            // Fitted again rather than cut to the selection, so the cursor keeps its shape; painting clips it.
            pointerPlacement = pointer.FitAt(pointerSpot, next);
        }
        UpdateSelection(next);
        PlaceToolbar();
    }

    private void ResizeSelection(int x, int y)
    {
        int left = dragEdge.HasFlag(SelectionEdge.Left) ? Math.Clamp(dragBounds.Left + x, 0, dragBounds.Right - 2) : dragBounds.Left;
        int top = dragEdge.HasFlag(SelectionEdge.Top) ? Math.Clamp(dragBounds.Top + y, 0, dragBounds.Bottom - 2) : dragBounds.Top;
        int right = dragEdge.HasFlag(SelectionEdge.Right) ? Math.Clamp(dragBounds.Right + x, dragBounds.Left + 2, ClientSize.Width) : dragBounds.Right;
        int bottom = dragEdge.HasFlag(SelectionEdge.Bottom) ? Math.Clamp(dragBounds.Bottom + y, dragBounds.Top + 2, ClientSize.Height) : dragBounds.Bottom;
        UpdateSelection(Rectangle.FromLTRB(left, top, right, bottom));
    }

    private void UpdateMagnifier(Point? location)
    {
        CaptureMagnifier? next = null;
        if (location is { } point && !moving && !movePending &&
            (dragStart is not null || !toolbar.Visible || HitEdge(point) != SelectionEdge.None))
        {
            var screenPoint = new Point(point.X + desktop.X, point.Y + desktop.Y);
            Rectangle monitor = monitors.FirstOrDefault(bounds => bounds.Contains(screenPoint));
            if (!monitor.IsEmpty)
            {
                monitor.Offset(-desktop.X, -desktop.Y);
                next = CaptureMagnifier.At(point, monitor, DeviceDpi / 96f);
            }
        }
        if (magnifier == next)
            return;
        if (magnifier is { } previous)
            Invalidate(previous.Dirty);
        if (next is { } current)
            Invalidate(current.Dirty);
        magnifier = next;
    }

    private SelectionEdge HitEdge(Point point)
    {
        int hit = Math.Max(5, Px(5));
        if (selected.Width < 12 || selected.Height < 12 || !Rectangle.Inflate(selected, hit, hit).Contains(point))
            return SelectionEdge.None;
        var edge = Math.Abs(point.X - selected.Left) <= hit ? SelectionEdge.Left : Math.Abs(point.X - (selected.Right - 1)) <= hit ? SelectionEdge.Right : SelectionEdge.None;
        if (Math.Abs(point.Y - selected.Top) <= hit) edge |= SelectionEdge.Top;
        else if (Math.Abs(point.Y - (selected.Bottom - 1)) <= hit) edge |= SelectionEdge.Bottom;
        return edge;
    }

    private static Cursor CursorFor(SelectionEdge edge) => edge switch
    {
        SelectionEdge.Top or SelectionEdge.Bottom => Cursors.SizeNS,
        SelectionEdge.Left or SelectionEdge.Right => Cursors.SizeWE,
        (SelectionEdge.Top | SelectionEdge.Left) or (SelectionEdge.Bottom | SelectionEdge.Right) => Cursors.SizeNWSE,
        _ => Cursors.SizeNESW
    };

    private void SelectTarget(Point location)
    {
        var point = new Point(location.X + desktop.X, location.Y + desktop.Y);
        Rectangle selectedTarget = (selectingMonitor ? monitors : windows).FirstOrDefault(candidate => candidate.Contains(point));
        if (!selectedTarget.IsEmpty)
            selectedTarget.Offset(-desktop.X, -desktop.Y);
        UpdateSelection(selectedTarget);
    }

    private void CaptureFullScreen()
    {
        selected = new Rectangle(Point.Empty, snapshot.Size);
        pointerLocked = false;
        if (pointer is not null)
            MovePointerPreview(new Point(pointer.Position.X - desktop.X, pointer.Position.Y - desktop.Y));
        Choose(CaptureAction.Screenshot);
    }

    private void MovePointerPreview(Point location)
    {
        if (pointer is null)
            return;

        pointerSpot = location;
        Rectangle next = pointer.FitAt(location, selected);
        if (next == pointerPlacement)
            return;

        Rectangle dirty = pointerPlacement.IsEmpty ? next : Rectangle.Union(next, pointerPlacement);
        pointerPlacement = next;
        if (ShowCursor)
            Invalidate(Rectangle.Intersect(selected, dirty));
    }

    private void RestoreSystemCursor(Cursor cursor)
    {
        if (!systemCursorHidden)
            return;
        SetCursor(cursor.Handle);
        systemCursorHidden = false;
    }

    internal static void DrawBorder(Graphics graphics, Rectangle bounds, ScreenshotBorder border)
    {
        Color color = border switch
        {
            ScreenshotBorder.Light => Color.White,
            ScreenshotBorder.Dark => Appearance.Charcoal,
            _ => Appearance.Accent
        };
        using var brush = new SolidBrush(color);
        int thickness = Math.Clamp(Math.Min(bounds.Width, bounds.Height) / 4, 1, 3);
        graphics.FillRectangle(brush, bounds.Left, bounds.Top, bounds.Width, thickness);
        graphics.FillRectangle(brush, bounds.Left, bounds.Bottom - thickness, bounds.Width, thickness);
        graphics.FillRectangle(brush, bounds.Left, bounds.Top, thickness, bounds.Height);
        graphics.FillRectangle(brush, bounds.Right - thickness, bounds.Top, thickness, bounds.Height);
    }

    private void BeginDrag(Point location, MouseButtons button, bool fromKeyboard = false, int clicks = 1)
    {
        if (button == MouseButtons.Right && !fromKeyboard)
        {
            ResetSelection(location);
            return;
        }
        if (button != MouseButtons.Left)
            return;
        if (keyboardSelecting)
        {
            FinishDrag(location);
            return;
        }

        if (!fromKeyboard && toolbar.Visible && dragStart is null && HitEdge(location) == SelectionEdge.None && selected.Contains(location))
        {
            // Inside the selection: a double-click runs the main action, a drag moves the area and a click pins the pointer.
            if (clicks >= 2)
            {
                Choose(recording ? CaptureAction.Record : scrolling ? CaptureAction.Scroll : repeating ? CaptureAction.Repeat
                    : reading ? CaptureAction.Text : CaptureAction.Copy);
                return;
            }
            dragStart = location;
            dragBounds = selected;
            movePending = true;
            Capture = true;
            UpdateMagnifier(null);
            return;
        }

        dragEdge = toolbar.Visible ? HitEdge(location) : SelectionEdge.None;
        dragStart = location;
        dragBounds = selected;
        keyboardSelecting = fromKeyboard;
        clickPending = !recording && !fromKeyboard && dragEdge == SelectionEdge.None;
        pointerPlacement = Rectangle.Empty;
        pointerLocked = false;
        RestoreSystemCursor(Cursors.Cross);
        if (!fromKeyboard)
            Capture = true;
        if (dragEdge == SelectionEdge.None)
        {
            historyIndex = -1;
            if (clickPending)
                SelectTarget(location);
            else
                UpdateSelection(Rectangle.Empty);
        }
        toolbar.Hide();
        UpdateGuide();
        UpdatePointer(location);
    }

    /// <summary>Right-click: drop the current selection and pick again, or close when nothing is selected yet.</summary>
    private void ResetSelection(Point location)
    {
        if (!toolbar.Visible && dragStart is null)
        {
            Close();
            return;
        }
        dragStart = null;
        dragEdge = SelectionEdge.None;
        clickPending = movePending = moving = keyboardSelecting = false;
        Capture = false;
        historyIndex = -1;
        pointerLocked = false;
        if (!pointerPlacement.IsEmpty)
            Invalidate(pointerPlacement);
        pointerPlacement = Rectangle.Empty;
        toolbar.Hide();
        UpdateSelection(Rectangle.Empty);
        if (!recording)
            SelectTarget(location);
        UpdateGuide();
        UpdateMagnifier(location);
    }

    private void UpdateSelection(Rectangle next)
    {
        if (selected == next)
            return;

        Rectangle before = Decoration(selected);
        selected = next;
        Rectangle after = Decoration(selected);
        if (!before.IsEmpty)
            Invalidate(before);
        if (!after.IsEmpty)
            Invalidate(after);
    }

    private void UpdateGuide()
    {
        string text;
        string recall = history.Length == 0 ? "" : historyIndex < 0 ? "[R] 이전 영역" : "[R] 다음 기록";
        if (moving)
            text = "드래그해서 영역 이동";
        else if (dragStart is not null)
            text = dragEdge != SelectionEdge.None ? "[방향키] 1px씩 조절   [Shift] 10px씩"
                : keyboardSelecting ? "[방향키] 끝점 이동   [Space] 확정   [Esc] 닫기"
                : "[방향키] 끝점 이동   [Shift] 10px씩";
        else if (toolbar.Visible)
        {
            // Numbered in the order the areas were captured, so the most recent one, recalled first, reads n/n.
            string prefix = historyIndex >= 0 ? $"이전 영역 {history.Length - historyIndex}/{history.Length}   {recall}   " : "";
            string pointerHint = !recording && ShowCursor && pointer is not null
                ? pointerLocked ? "[클릭] 커서 위치 다시 고정   " : "[클릭] 커서 위치 고정   " : "";
            text = $"{prefix}{pointerHint}[드래그] 이동   [가장자리] 크기   [Enter] {(recording ? "녹화" : scrolling ? "스크롤 캡처" : repeating ? "반복 시작" : reading ? "텍스트 복사" : "복사")}   [우클릭] 다시 선택   [Esc] 닫기";
        }
        else if (scrolling)
            text = $"[클릭] 창·웹 페이지 선택   [드래그] 영역 지정   [더블클릭] 바로 시작   [Space] 정밀 선택   {recall}   [Esc] 닫기";
        else if (repeating)
            text = $"[클릭] 구획 선택(제목줄은 창 전체)   [드래그] 영역 지정   [더블클릭] 바로 시작   [Space] 정밀 선택   {recall}   [Esc] 닫기";
        else if (reading)
            text = $"[클릭] 구획 선택(제목줄은 창 전체)   [드래그] 영역 지정   고르면 바로 글자를 복사해요   [Space] 정밀 선택   {recall}   [Esc] 닫기";
        else if (recording)
            text = $"[드래그] 녹화 영역 지정   최대 {GifRecorder.MaximumSeconds}초   [Space] 정밀 선택   {recall}   [Esc] 닫기";
        else
            text = $"[클릭] {(selectingMonitor ? "모니터 선택" : "구획 선택(제목줄은 창 전체)")}   [드래그] 영역 지정   [더블클릭] 바로 복사   [Space] 정밀 선택   {recall}   [C] 색상 복사   [Esc] 닫기";
        guide.Text = text;
    }

    private void ShowToolbar(bool resetPointer = true)
    {
        PlaceToolbar();
        toolbar.Show();
        toolbar.BringToFront();
        primary.Focus();
        Invalidate(Decoration(selected));
        if (resetPointer)
        {
            pointerLocked = false;
            if (pointer is not null)
            {
                var initial = new Point(pointer.Position.X - desktop.X, pointer.Position.Y - desktop.Y);
                MovePointerPreview(selected.Contains(initial) ? initial : new Point(selected.Left + selected.Width / 2, selected.Top + selected.Height / 2));
            }
        }
        UpdateGuide();
        UpdateMagnifier(PointToClient(MousePosition));
    }

    /// <summary>The working area of a monitor in client coordinates.</summary>
    private Rectangle WorkArea(Rectangle screenBounds)
    {
        Rectangle work = Rectangle.Intersect(screenBounds, Screen.FromRectangle(screenBounds).WorkingArea);
        if (work.IsEmpty)
            work = screenBounds;
        work.Offset(-desktop.X, -desktop.Y);
        return work;
    }

    private Rectangle MonitorAt(Point screenPoint) =>
        monitors.FirstOrDefault(bounds => bounds.Contains(screenPoint)) is { IsEmpty: false } found ? found
            : monitors.FirstOrDefault(bounds => bounds.IntersectsWith(desktop)) is { IsEmpty: false } any ? any : desktop;

    private void PlaceTopBar()
    {
        Rectangle work = WorkArea(hintMonitor);
        guide.MaximumSize = new Size(Math.Max(Px(120), work.Width - Px(80) - (topBar.Width - guide.Width)), 0);
        topBar.Location = new Point(work.Left + Math.Max(0, (work.Width - topBar.Width) / 2), work.Top + Px(16));
    }

    private void PlaceToolbar()
    {
        int margin = Px(14);
        Rectangle work = WorkArea(MonitorAt(new Point(Area.Right - 1, Area.Bottom - 1)));
        int availableWidth = Math.Max(1, work.Width - margin * 2);
        toolbar.MaximumSize = new Size(availableWidth, 0);
        Size size = toolbar.GetPreferredSize(new Size(availableWidth, 0));
        int x = Math.Clamp(selected.Right - size.Width, work.Left + margin, Math.Max(work.Left + margin, work.Right - margin - size.Width));
        int y = selected.Bottom + margin;
        if (y + size.Height + margin > work.Bottom)
        {
            y = selected.Top - margin - size.Height;
            if (y < work.Top + margin)
                y = Math.Max(work.Top + margin, selected.Bottom - margin - size.Height);
        }

        toolbar.Location = new Point(x, Math.Max(work.Top + margin, y));
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr cursor);

    [Flags]
    private enum SelectionEdge { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }
}
