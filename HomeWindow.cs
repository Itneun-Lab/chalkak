namespace Chalkak;

internal sealed record HomeCommands(
    Action Region,
    Action Repeat,
    Action Scroll,
    Action Gif,
    Func<bool> SaveSettings,
    Func<ShortcutSet, string?> ApplyShortcuts,
    Action RequestClose,
    Action<RecentResult, RecentAction> Recent,
    Action OpenFolder,
    Action ViewClipboard,
    Func<bool> StartupEnabled,
    Func<bool, bool> SetStartup,
    Func<Task<string>> CheckUpdate,
    Action InstallUpdate);

internal sealed class HomeWindow : Form
{
    private static readonly (string Title, string Subtitle)[] Headers =
    [
        ("캡처", "영역이나 창을 캡처하고, 반복해서 찍거나 긴 웹 페이지와 GIF도 담아 보세요."),
        ("최근 결과", "저장한 PNG·GIF와 이번 실행에서 복사·고정한 캡처예요. 두 번 클릭하면 열려요."),
        ("설정", "캡처한 뒤의 동작과 저장 위치, 시작 방식을 정할 수 있어요."),
        ("단축키", "다른 앱을 사용하는 중에도 바로 캡처할 수 있는 전역 단축키예요.")
    ];

    private readonly Icon identity = Appearance.CreateIcon(new Size(64, 64));
    private readonly SettingsPage settingsPage;
    private readonly ShortcutPage shortcutPage;
    private readonly RecentPage recentPage;
    private readonly RecentPage recentPreview;
    private readonly HomeCommands commands;
    private static readonly Color ScrollTint = Color.FromArgb(184, 166, 255);
    private readonly ActionCard snapCard;
    private readonly ActionCard repeatCard;
    private readonly ActionCard scrollCard;
    private readonly ActionCard gifCard;
    private readonly Label pageTitle;
    private readonly Label pageSubtitle;
    private readonly NavButton[] navigation;
    private readonly Control[] pages;
    private Button? updateButton;
    private bool activateOnShow = true;
    private IReadOnlyList<RecentResult> displayedResults = [];

    public HomeWindow(CapturePreferences settings, HomeCommands commands)
    {
        this.commands = commands;
        SuspendLayout();
        Appearance.Style(this);
        Text = "찰칵 (chalkak)";
        Icon = identity;
        ShowIcon = true;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Appearance.UiFont(9f);
        ClientSize = new Size(900, 640);
        MinimumSize = new Size(720, 520);

        snapCard = Card("캡처", "구획을 클릭하거나 드래그해서 캡처해요. 창 전체는 제목줄, 전체 화면·지연은 위쪽 막대에서.",
            EditorIcon.Region, Appearance.Accent, commands.Region);
        // The page itself is also called 캡처, so the card that starts one needs a name of its own.
        snapCard.AccessibleName = "캡처 시작";
        repeatCard = Card("반복 캡처", "같은 영역을 정한 간격마다, 또는 키를 누를 때마다 찍어 폴더에 저장해요.",
            EditorIcon.Repeat, Appearance.Success, commands.Repeat);
        scrollCard = Card("스크롤 캡처", "긴 웹 페이지를 아래로 스크롤하며 한 장으로 이어 붙여요.", EditorIcon.Scroll, ScrollTint, commands.Scroll);
        int limit = GifRecorder.MaximumSeconds;
        gifCard = Card("GIF 녹화", $"선택한 영역을 최대 {(limit % 60 == 0 ? $"{limit / 60}분" : $"{limit}초")} 동안 움직이는 GIF로 녹화해요.",
            EditorIcon.Record, Appearance.Recording, commands.Gif);

        recentPage = new RecentPage(24, false, commands.Recent, commands.OpenFolder, commands.ViewClipboard) { Visible = false };
        recentPreview = new RecentPage(4, true, commands.Recent, commands.OpenFolder, commands.ViewClipboard);
        settingsPage = new SettingsPage(settings, commands.SaveSettings, commands.StartupEnabled, commands.SetStartup, commands.CheckUpdate) { Visible = false };
        shortcutPage = new ShortcutPage(settings, commands.ApplyShortcuts) { Visible = false };
        var capturePage = CapturePage();
        pages = [capturePage, recentPage, settingsPage, shortcutPage];

        navigation =
        [
            new NavButton("캡처", EditorIcon.Region),
            new NavButton("최근 결과", EditorIcon.History),
            new NavButton("설정", EditorIcon.Settings),
            new NavButton("단축키", EditorIcon.Keyboard)
        ];

        pageTitle = Ui.Text("", Appearance.TitleFont, Appearance.Foreground, new Padding(0, 0, 0, 4));
        pageSubtitle = Ui.Muted("", new Padding(1, 0, 0, 18));
        var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, BackColor = Appearance.Background };
        header.Controls.Add(pageTitle, 0, 0);
        header.Controls.Add(pageSubtitle, 0, 1);

        var host = new Panel { Dock = DockStyle.Fill, BackColor = Appearance.Background };
        foreach (Control page in pages)
            host.Controls.Add(page);
        var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(28, 22, 28, 20), BackColor = Appearance.Background };
        content.Controls.Add(host);
        content.Controls.Add(header);

        Controls.Add(content);
        Controls.Add(Sidebar());
        for (int i = 0; i < navigation.Length; i++)
        {
            int index = i;
            navigation[i].Click += (_, _) => SwitchPage(index);
        }
        SwitchPage(0);
        ResumeLayout(performLayout: true);
    }

    public bool IsChoosingFolder => settingsPage.IsChoosingFolder;

    public void ShowRecent(IReadOnlyList<RecentResult> items)
    {
        if (displayedResults.SequenceEqual(items))
            return;
        displayedResults = items;
        recentPage.SetResults(items);
        recentPreview.SetResults(items);
    }

    public void SyncCloseBehavior() => settingsPage.SyncCloseBehavior();

    /// <summary>
    /// Shows or hides the sidebar button for a newer release; a build that cannot update itself opens the release page instead.
    /// While the installer downloads, the button shows the percentage and cannot be pressed.
    /// </summary>
    public void ShowUpdate(string? version, bool installed, int? downloading = null)
    {
        if (updateButton is null)
            return;
        updateButton.Visible = version is not null;
        updateButton.Text = version is null ? "" : downloading is int percent ? $"받는 중 {percent}%" :
            installed ? $"{version} 업데이트" : $"새 버전 {version} 보기";
        if (updateButton is Appearance.StyledButton styled)
            styled.Glyph = downloading is not null ? EditorIcon.Timer : EditorIcon.Check;
        // Last: enabling the button repaints it at once, and the app may exit right after a finished download, so that
        // frame must already carry the new text (a VM run showed "받는 중 99%" drawn as pressable).
        updateButton.Enabled = downloading is null;
        settingsPage.ShowUpdate(version);
    }

    public void UpdateShortcuts(string screenshot, string repeat, string scroll, string gif)
    {
        snapCard.Shortcut = screenshot;
        repeatCard.Shortcut = repeat;
        scrollCard.Shortcut = scroll;
        gifCard.Shortcut = gif;
    }

    private static ActionCard Card(string title, string description, EditorIcon icon, Color tint, Action start)
    {
        var card = new ActionCard(title, description, icon, tint) { Dock = DockStyle.Fill, Margin = Padding.Empty };
        card.Click += (_, _) => start();
        return card;
    }

    /// <summary>Lets the shortcut recorder receive a combination that is currently registered as a global hotkey.</summary>
    public bool TryRecordShortcut(Keys key) => Visible && ContainsFocus && shortcutPage.Visible && shortcutPage.TryRecord(key);

    public void ShowPage(int index)
    {
        if (index >= 0 && index < pages.Length)
            SwitchPage(index);
    }

    private void SwitchPage(int index)
    {
        SuspendLayout();
        for (int i = 0; i < pages.Length; i++)
        {
            pages[i].Visible = i == index;
            navigation[i].Selected = i == index;
        }
        (pageTitle.Text, pageSubtitle.Text) = Headers[index];
        ResumeLayout(performLayout: true);
    }

    private Control Sidebar()
    {
        var sidebar = new Panel { Dock = DockStyle.Left, Width = 214, BackColor = Appearance.Sidebar, Padding = new Padding(14, 16, 14, 14) };
        var brand = new BrandHeader(identity) { Dock = DockStyle.Top, Height = 62 };
        var nav = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = Appearance.Sidebar, Margin = Padding.Empty, Padding = new Padding(0, 10, 0, 0) };
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (NavButton button in navigation)
        {
            button.Dock = DockStyle.Fill;
            nav.Controls.Add(button);
        }

        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 1, BackColor = Appearance.Sidebar, Margin = Padding.Empty };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var folder = Appearance.Button("저장 폴더 열기", ButtonTone.Ghost, EditorIcon.Folder);
        folder.AutoSize = false;
        folder.Dock = DockStyle.Fill;
        folder.Height = 36;
        folder.Margin = new Padding(0, 0, 0, 6);
        folder.Click += (_, _) => commands.OpenFolder();
        ((Appearance.StyledButton)folder).InkOverride = Appearance.Muted;
        footer.Controls.Add(folder);
        updateButton = Appearance.Button("업데이트", ButtonTone.Primary, EditorIcon.Check);
        updateButton.AutoSize = false;
        updateButton.Dock = DockStyle.Fill;
        updateButton.Height = 36;
        updateButton.Margin = new Padding(0, 0, 0, 6);
        updateButton.Visible = false;
        updateButton.Click += (_, _) => commands.InstallUpdate();
        footer.Controls.Add(updateButton);
        string version = Application.ProductVersion.Split('+')[0];
        footer.Controls.Add(Ui.Text($"찰칵 {version}", Appearance.CaptionFont, Appearance.Subtle, new Padding(10, 2, 0, 0)));

        sidebar.Controls.Add(footer);
        sidebar.Controls.Add(nav);
        sidebar.Controls.Add(brand);
        return sidebar;
    }

    private Control CapturePage()
    {
        var scroller = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, AutoScroll = true, BackColor = Appearance.Background };
        Appearance.DarkScrollBars(scroller);
        var page = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty, ColumnCount = 1, BackColor = Appearance.Background
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        // Four cards in a row on a wide window; two rows of two, or one column, when that would leave them too narrow.
        var cards = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Appearance.Background };
        Control[] tiles = [snapCard, repeatCard, scrollCard, gifCard];
        cards.Controls.AddRange(tiles);
        void Arrange()
        {
            int Px(int value) => cards.LogicalToDeviceUnits(value);
            int columns = cards.Width >= Px(4 * 240) ? 4 : cards.Width >= Px(2 * 290) ? 2 : 1;
            if (cards.ColumnCount == columns && cards.RowStyles.Count > 0)
                return;
            int rows = tiles.Length / columns;
            int height = columns == 4 ? Px(166) : Px(104);
            int gap = Px(10);
            cards.SuspendLayout();
            cards.ColumnStyles.Clear();
            cards.RowStyles.Clear();
            cards.ColumnCount = columns;
            cards.RowCount = rows;
            for (int i = 0; i < columns; i++)
                cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            for (int i = 0; i < rows; i++)
                cards.RowStyles.Add(new RowStyle(SizeType.Absolute, height + (i == 0 ? 0 : gap / 2) + (i == rows - 1 ? 0 : gap - gap / 2)));
            for (int i = 0; i < tiles.Length; i++)
            {
                int column = i % columns, row = i / columns;
                cards.SetCellPosition(tiles[i], new TableLayoutPanelCellPosition(column, row));
                tiles[i].Margin = new Padding(column == 0 ? 0 : gap / 2, row == 0 ? 0 : gap / 2,
                    column == columns - 1 ? 0 : gap - gap / 2, row == rows - 1 ? 0 : gap - gap / 2);
            }
            cards.Height = rows * height + (rows - 1) * gap;
            cards.Margin = new Padding(0, 0, 0, Px(14));
            cards.ResumeLayout();
        }
        cards.Resize += (_, _) => Arrange();
        Arrange();

        var tip = new TipStrip("캡처 화면에서  R  이전 영역  ·  Space  정밀 선택  ·  우클릭  다시 선택  ·  더블클릭  바로 복사")
            { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 14) };

        var recentHeader = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 0, 0, 8), BackColor = Appearance.Background };
        recentHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        recentHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        recentHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var recentTitle = Ui.Heading("최근 결과", Padding.Empty);
        recentTitle.Anchor = AnchorStyles.Left;
        var showAll = Appearance.Button("전체 보기", ButtonTone.Ghost);
        showAll.Anchor = AnchorStyles.Right;
        showAll.Margin = Padding.Empty;
        ((Appearance.StyledButton)showAll).InkOverride = Appearance.Accent;
        showAll.Click += (_, _) => SwitchPage(1);
        var clipboard = Appearance.Button("클립보드 보기", ButtonTone.Ghost, EditorIcon.Clipboard);
        clipboard.Anchor = AnchorStyles.Right;
        clipboard.Margin = new Padding(0, 0, 4, 0);
        ((Appearance.StyledButton)clipboard).InkOverride = Appearance.Muted;
        clipboard.Click += (_, _) => commands.ViewClipboard();
        recentHeader.Controls.Add(recentTitle, 0, 0);
        recentHeader.Controls.Add(clipboard, 1, 0);
        recentHeader.Controls.Add(showAll, 2, 0);

        recentPreview.Dock = DockStyle.Fill;
        recentPreview.Height = 150;
        recentPreview.Margin = Padding.Empty;

        page.Controls.Add(cards);
        page.Controls.Add(tip);
        page.Controls.Add(recentHeader);
        page.Controls.Add(recentPreview);
        scroller.Controls.Add(page);
        return scroller;
    }

    public void Reveal(bool activate)
    {
        activateOnShow = activate;
        if (WindowState == FormWindowState.Minimized && activate)
            WindowState = FormWindowState.Normal;
        if (!Visible)
            Show();
        if (activate)
        {
            BringToFront();
            Activate();
        }
    }

    protected override bool ShowWithoutActivation => !activateOnShow;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        var work = Screen.FromHandle(Handle).WorkingArea;
        MinimumSize = new Size(Math.Min(MinimumSize.Width, work.Width), Math.Min(MinimumSize.Height, work.Height));
        int width = Math.Min(Width, work.Width);
        int height = Math.Min(Height, work.Height);
        Bounds = new Rectangle(Math.Clamp(Left, work.Left, work.Right - width),
            Math.Clamp(Top, work.Top, work.Bottom - height), width, height);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.CloseReason != CloseReason.UserClosing)
            return;
        e.Cancel = true;
        commands.RequestClose();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            identity.Dispose();
        }
    }

    private sealed class BrandHeader : Control
    {
        private readonly Bitmap logo;

        public BrandHeader(Icon icon)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            logo = icon.ToBitmap();
            AccessibleRole = AccessibleRole.StaticText;
            AccessibleName = "찰칵";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Appearance.Sidebar);
            int size = LogicalToDeviceUnits(36);
            int top = (Height - size) / 2 - LogicalToDeviceUnits(4);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(logo, new Rectangle(LogicalToDeviceUnits(4), top, size, size));
            int left = LogicalToDeviceUnits(4) + size + LogicalToDeviceUnits(11);
            Font title = Appearance.For(this, Appearance.UiFont(14f, FontStyle.Bold));
            Size titleSize = TextRenderer.MeasureText(g, "찰칵", title, Size.Empty, TextFormatFlags.NoPadding);
            Size subSize = TextRenderer.MeasureText(g, "chalkak", Appearance.For(this, Appearance.CaptionFont), Size.Empty, TextFormatFlags.NoPadding);
            int textTop = top + (size - titleSize.Height - subSize.Height) / 2;
            TextRenderer.DrawText(g, "찰칵", title, new Point(left, textTop), Appearance.Foreground, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, "chalkak", Appearance.For(this, Appearance.CaptionFont), new Point(left + 1, textTop + titleSize.Height), Appearance.Subtle, TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                logo.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>A one-line hint with the keys drawn as chips.</summary>
    /// <summary>
    /// A hint line in which short words such as R or 우클릭 are drawn as key caps. Each tip, a key with what it does, stays whole:
    /// when the line is too narrow for the next one, that tip moves to a new line and the strip grows taller.
    /// </summary>
    private sealed class TipStrip : Control
    {
        private readonly string[][] tips;

        public TipStrip(string text)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            // Tips are separated by a spaced dot, and the parts of a tip by two spaces.
            tips = text.Split("  ·  ").Select(tip => tip.Split("  ").Select(part => part.Trim()).Where(part => part.Length > 0).ToArray()).ToArray();
            AccessibleRole = AccessibleRole.StaticText;
            AccessibleName = text.Replace("  ", " ");
            AutoSize = true;
        }

        private Font Body => Appearance.For(this, Appearance.UiFont(8.75f));
        private Font Chip => Appearance.For(this, Appearance.UiFont(8f, FontStyle.Bold));
        private int ChipHeight => Chip.Height + LogicalToDeviceUnits(4);
        private int LineHeight => Math.Max(Body.Height, ChipHeight) + LogicalToDeviceUnits(6);
        private int TextLeft => LogicalToDeviceUnits(14) + LogicalToDeviceUnits(16) + LogicalToDeviceUnits(10);
        private int TextRight(int width) => width - LogicalToDeviceUnits(10);
        private int HeightFor(int lines) => Math.Max(LogicalToDeviceUnits(38), lines * LineHeight + LogicalToDeviceUnits(12));

        private static bool IsKey(string part) => part.Length <= 5 && (part.All(char.IsAsciiLetterOrDigit) || part is "우클릭" or "더블클릭");

        public override Size GetPreferredSize(Size proposedSize)
        {
            int width = proposedSize.Width is > 0 and < short.MaxValue ? proposedSize.Width : Width;
            return new Size(width, HeightFor(Arrange(null, width)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Appearance.BackdropOf(this));
            Appearance.PaintFrame(g, ClientRectangle, LogicalToDeviceUnits(9), Appearance.Blend(Appearance.Background, Appearance.Card, .7f), Appearance.Divider);
            int icon = LogicalToDeviceUnits(16);
            EditorIcons.Draw(g, new Rectangle(LogicalToDeviceUnits(14), (Height - icon) / 2, icon, icon), Appearance.Accent, EditorIcon.Info);
            Arrange(g, Width);
        }

        /// <summary>Places the tips line by line within <paramref name="width"/>, drawing them when given a canvas; returns the number of lines.</summary>
        private int Arrange(Graphics? g, int width)
        {
            Font body = Body, chip = Chip;
            int gap = LogicalToDeviceUnits(5), space = LogicalToDeviceUnits(6);
            int left = TextLeft, right = Math.Max(left + 1, TextRight(width));
            Size dot = TextRenderer.MeasureText("·", body, Size.Empty, TextFormatFlags.NoPadding);

            int PartWidth(string part) => IsKey(part)
                ? Appearance.MeasureKeyChip(part, chip).Width + gap
                : TextRenderer.MeasureText(part, body, Size.Empty, TextFormatFlags.NoPadding).Width + space;
            int[] widths = tips.Select(tip => tip.Sum(PartWidth)).ToArray();

            // First decide the lines, so that the block can be centred vertically before anything is drawn.
            var lines = new List<List<int>> { new() };
            int x = left;
            for (int i = 0; i < tips.Length; i++)
            {
                int separator = lines[^1].Count == 0 ? 0 : dot.Width + space;
                if (lines[^1].Count > 0 && x + separator + widths[i] - space > right)
                {
                    lines.Add([]);
                    x = left;
                    separator = 0;
                }
                lines[^1].Add(i);
                x += separator + widths[i];
            }
            if (g is null)
                return lines.Count;

            int top = (Height - lines.Count * LineHeight) / 2;
            for (int line = 0; line < lines.Count; line++)
            {
                int middle = top + line * LineHeight + LineHeight / 2;
                x = left;
                foreach (int i in lines[line])
                {
                    if (x != left)
                    {
                        TextRenderer.DrawText(g, "·", body, new Point(x, middle - dot.Height / 2), Appearance.Subtle, TextFormatFlags.NoPadding);
                        x += dot.Width + space;
                    }
                    foreach (string part in tips[i])
                    {
                        if (IsKey(part))
                        {
                            Appearance.DrawKeyChip(g, part, chip, new Point(x, middle - ChipHeight / 2), Appearance.Surface, Appearance.Foreground, out Size size);
                            x += size.Width + gap;
                        }
                        else
                        {
                            Size size = TextRenderer.MeasureText(g, part, body, Size.Empty, TextFormatFlags.NoPadding);
                            TextRenderer.DrawText(g, part, body, new Point(x, middle - size.Height / 2), Appearance.Muted, TextFormatFlags.NoPadding);
                            x += size.Width + space;
                        }
                    }
                }
            }
            return lines.Count;
        }
    }
}
