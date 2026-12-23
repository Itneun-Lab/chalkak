namespace Chalkak;

internal sealed class ShortcutPage : Panel
{
    private readonly ShortcutBox[] boxes;

    public ShortcutPage(CapturePreferences settings, Func<ShortcutSet, string?> apply)
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        BackColor = Appearance.Background;
        Font = Appearance.UiFont(9f);

        var screenshot = new ShortcutBox("캡처 키", settings.ScreenshotHotkey);
        var fullScreen = new ShortcutBox("전체 화면 키", settings.FullScreenHotkey);
        var repeat = new ShortcutBox("반복 캡처 키", settings.RepeatHotkey);
        var scroll = new ShortcutBox("스크롤 캡처 키", settings.ScrollHotkey);
        var text = new ShortcutBox("텍스트 추출 키", settings.TextHotkey);
        var gif = new ShortcutBox("GIF 녹화 키", settings.GifHotkey);
        boxes = [screenshot, fullScreen, repeat, scroll, text, gif];

        var card = new CardTable { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(18, 4, 14, 4) };
        card.Controls.Add(Row("캡처", "구획 또는 드래그로 영역 지정", EditorIcon.Region, screenshot));
        card.Controls.Add(Divider());
        card.Controls.Add(Row("전체 화면 캡처", "모든 모니터를 곧바로 캡처", EditorIcon.FullScreen, fullScreen));
        card.Controls.Add(Divider());
        card.Controls.Add(Row("반복 캡처", "반복 중에는 캡처 키로 한 장, 이 키로 정지", EditorIcon.Repeat, repeat));
        card.Controls.Add(Divider());
        card.Controls.Add(Row("스크롤 캡처", "긴 웹 페이지를 끝까지 이어서 캡처", EditorIcon.Scroll, scroll));
        card.Controls.Add(Divider());
        card.Controls.Add(Row("텍스트 추출", "고른 영역의 글자를 읽어 클립보드에 복사", EditorIcon.Text, text));
        card.Controls.Add(Divider());
        card.Controls.Add(Row("GIF 녹화", "녹화 중에 다시 누르면 정지해요", EditorIcon.Record, gif));

        var help = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = new Padding(0, 12, 0, 0), BackColor = Appearance.Background };
        help.Controls.Add(Ui.Muted("입력란을 클릭한 뒤 원하는 키 조합을 누르세요. Backspace로 지우고 Esc로 취소해요."));
        help.Controls.Add(Ui.Muted("Ctrl·Alt·Shift 중 두 개 이상과 문자·숫자·F1~F11을 조합하거나, Print Screen만 단독으로 쓸 수 있어요.", new Padding(0, 4, 0, 0)));

        var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = Appearance.Background, Margin = Padding.Empty };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        stack.Controls.Add(Ui.Overline("전역 단축키"));
        stack.Controls.Add(card);
        stack.Controls.Add(help);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(0, 14, 0, 0), BackColor = Appearance.Background };
        var save = Appearance.Button("단축키 적용", ButtonTone.Primary, EditorIcon.Check);
        save.MinimumSize = new Size(0, 34);
        save.Margin = new Padding(0, 0, 8, 0);
        var reset = Appearance.Button("기본값으로");
        reset.MinimumSize = new Size(0, 34);
        reset.Margin = Padding.Empty;
        var status = Ui.Text("", Appearance.UiFont(9f), Appearance.Muted, new Padding(12, 8, 0, 0));
        status.MaximumSize = new Size(470, 0);
        actions.Controls.AddRange([save, reset, status]);

        // Six rows no longer fit above the buttons on a short window, so the list scrolls and the buttons stay at the bottom.
        var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty, BackColor = Appearance.Background };
        Appearance.DarkScrollBars(body);
        body.Controls.Add(stack);
        Controls.Add(body);
        Controls.Add(actions);

        foreach (ShortcutBox box in boxes)
            box.ValueChanged += (_, _) => status.Text = "";

        save.Click += (_, _) =>
        {
            string? error = apply(new ShortcutSet(screenshot.Value, gif.Value, fullScreen.Value, scroll.Value, repeat.Value, text.Value));
            status.ForeColor = error is null ? Appearance.Success : Appearance.Danger;
            status.Text = error ?? "단축키를 저장했어요";
        };
        reset.Click += (_, _) =>
        {
            screenshot.Value = CaptureShortcut.DefaultScreenshot;
            gif.Value = CaptureShortcut.DefaultGif;
            fullScreen.Value = CaptureShortcut.DefaultFullScreen;
            scroll.Value = CaptureShortcut.DefaultScroll;
            repeat.Value = CaptureShortcut.DefaultRepeat;
            text.Value = CaptureShortcut.DefaultText;
            status.Text = "";
        };
    }

    public bool TryRecord(Keys key) => boxes.FirstOrDefault(box => box.IsRecording) is { } box && box.Accept(key);

    private static Control Row(string title, string detail, EditorIcon icon, ShortcutBox box)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 9, 0, 9), BackColor = Appearance.Card };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var glyph = new IconTile(icon) { Size = new Size(34, 34), Margin = new Padding(0, 0, 12, 0), Anchor = AnchorStyles.Left };
        var text = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Margin = Padding.Empty, BackColor = Appearance.Card, Anchor = AnchorStyles.Left };
        text.Controls.Add(Ui.Text(title, Appearance.StrongFont));
        text.Controls.Add(Ui.Text(detail, Appearance.CaptionFont, Appearance.Muted, new Padding(0, 3, 0, 0)));
        box.Anchor = AnchorStyles.Right;
        box.Margin = Padding.Empty;
        row.Controls.Add(glyph, 0, 0);
        row.Controls.Add(text, 1, 0);
        row.Controls.Add(box, 2, 0);
        return row;
    }

    private static Control Divider() => new Panel { Height = 1, Anchor = AnchorStyles.Left | AnchorStyles.Right, BackColor = Appearance.Divider, Margin = Padding.Empty };

    private sealed class IconTile(EditorIcon icon) : Control
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Appearance.BackdropOf(this));
            Appearance.FillRounded(e.Graphics, ClientRectangle, LogicalToDeviceUnits(8), Appearance.AccentTint);
            EditorIcons.Draw(e.Graphics, Rectangle.Inflate(ClientRectangle, -LogicalToDeviceUnits(8), -LogicalToDeviceUnits(8)), Appearance.Accent, icon);
        }
    }
}
