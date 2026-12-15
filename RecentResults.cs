namespace Chalkak;

internal enum RecentAction { Open, Copy, Pin, Edit, Locate, Delete }

/// <summary>
/// A saved capture file, or an unsaved capture kept in memory for this run: one copied to the clipboard,
/// or one pinned to the screen (<paramref name="Pinned"/>).
/// </summary>
internal sealed record RecentResult(string? Path, byte[]? SessionImage, DateTime SavedAt, bool Pinned = false)
{
    public bool IsGif => string.Equals(System.IO.Path.GetExtension(Path), ".gif", StringComparison.OrdinalIgnoreCase);
    public string Title => Path is null ? Pinned ? "고정한 캡처" : "클립보드 캡처" : System.IO.Path.GetFileName(Path);
    public string Kind => Path is null ? Pinned ? "고정" : "클립보드" : IsGif ? "GIF" : System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext : "PNG";

    public Bitmap LoadBitmap(Size? thumbnail = null)
    {
        using Stream stream = Path is not null ? File.OpenRead(Path) : new MemoryStream(SessionImage!, writable: false);
        using Image image = Image.FromStream(stream);
        if (thumbnail is not Size limit)
            return new Bitmap(image);
        // A tall image, such as a scrolling capture, is recognised by its top, so only that part becomes the thumbnail.
        var part = new Rectangle(0, 0, image.Width, ImageViewport.IsTall(image.Size) ? Math.Max(1, image.Width * 3 / 4) : image.Height);
        double scale = Math.Min(1, Math.Max((double)limit.Width / part.Width, (double)limit.Height / part.Height));
        var result = new Bitmap(Math.Max(1, (int)Math.Round(part.Width * scale)), Math.Max(1, (int)Math.Round(part.Height * scale)));
        try
        {
            using var painter = Graphics.FromImage(result);
            painter.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            painter.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            painter.DrawImage(image, new Rectangle(Point.Empty, result.Size), part, GraphicsUnit.Pixel);
            return result;
        }
        catch { result.Dispose(); throw; }
    }
}

internal sealed class RecentPage : UserControl
{
    private readonly FlowLayoutPanel cards;
    private readonly int limit;
    private readonly bool compact;
    private readonly Action<RecentResult, RecentAction> activate;
    private readonly List<(Button Button, RecentAction Action)> commands = [];
    private readonly ContextMenuStrip menu = Appearance.PopupMenu();
    private readonly Label? count;
    private RecentResult? selected;
    private CancellationTokenSource? cancelThumbnails;

    public RecentPage(int limit, bool compact, Action<RecentResult, RecentAction> activate, Action openFolder, Action viewClipboard)
    {
        this.limit = limit;
        this.compact = compact;
        this.activate = activate;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        BackColor = Appearance.Background;
        Font = Appearance.UiFont(9f);

        cards = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = !compact, WrapContents = !compact,
            Padding = Padding.Empty, BackColor = Appearance.Background };
        Appearance.DarkScrollBars(cards);
        if (compact)
            cards.SizeChanged += (_, _) => FitCompactCards();
        Controls.Add(cards);

        if (!compact)
        {
            var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Margin = Padding.Empty,
                Padding = new Padding(0, 0, 0, 12), BackColor = Appearance.Background };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            count = Ui.Muted("", Padding.Empty);
            count.Anchor = AnchorStyles.Left;
            var clipboard = Appearance.Button("클립보드 보기", ButtonTone.Secondary, EditorIcon.Clipboard);
            clipboard.Margin = new Padding(0, 0, 8, 0);
            clipboard.Click += (_, _) => viewClipboard();
            var folder = Appearance.Button("저장 폴더 열기", ButtonTone.Secondary, EditorIcon.Folder);
            folder.Margin = Padding.Empty;
            folder.Click += (_, _) => openFolder();
            header.Controls.Add(count, 0, 0);
            header.Controls.Add(clipboard, 1, 0);
            header.Controls.Add(folder, 2, 0);

            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true,
                Padding = new Padding(0, 12, 0, 0), BackColor = Appearance.Background };
            AddCommand("열기", RecentAction.Open, EditorIcon.Image);
            AddCommand("복사", RecentAction.Copy, EditorIcon.Copy);
            AddCommand("고정", RecentAction.Pin, EditorIcon.Pin);
            AddCommand("편집", RecentAction.Edit, EditorIcon.Pen);
            AddCommand("파일 위치 열기", RecentAction.Locate, EditorIcon.OpenExternal);
            AddCommand("삭제", RecentAction.Delete, EditorIcon.Delete);
            Controls.Add(footer);
            Controls.Add(header);
            void AddCommand(string name, RecentAction action, EditorIcon icon)
            {
                Button button = Appearance.Button(name, action == RecentAction.Open ? ButtonTone.Primary : ButtonTone.Secondary, icon);
                button.Enabled = false;
                button.Margin = new Padding(0, 0, 8, 0);
                button.Click += (_, _) => { if (selected is { } item) activate(item, action); };
                commands.Add((button, action));
                footer.Controls.Add(button);
            }
        }
        cards.Controls.Add(new EmptyState(compact));
    }

    public async void SetResults(IReadOnlyList<RecentResult> items)
    {
        cancelThumbnails?.Cancel();
        var run = new CancellationTokenSource();
        cancelThumbnails = run;
        var entries = new List<(ResultCard Card, RecentResult Result)>();
        RecentResult? previous = selected;
        cards.SuspendLayout();
        try
        {
            foreach (Control control in cards.Controls.Cast<Control>().ToArray())
                control.Dispose();
            Select(null);
            foreach (RecentResult entry in items.Take(limit))
            {
                bool copiesOnClick = entry.Path is null;
                string caption = copiesOnClick ? $"이번 실행 · {entry.SavedAt:HH:mm}" : $"{entry.SavedAt:MM/dd HH:mm}";
                string description = copiesOnClick ? "이번 실행의 캡처를 클립보드에 다시 복사" : $"{entry.Kind} · {entry.SavedAt:yyyy-MM-dd HH:mm}";
                var card = new ResultCard(entry.Kind, caption, entry.Title, description)
                {
                    Size = compact ? new Size(LogicalToDeviceUnits(150), LogicalToDeviceUnits(140)) : new Size(LogicalToDeviceUnits(176), LogicalToDeviceUnits(146)),
                    Margin = compact ? new Padding(0, 0, LogicalToDeviceUnits(10), 0) : new Padding(0, 0, LogicalToDeviceUnits(12), LogicalToDeviceUnits(12))
                };
                card.Click += (_, _) =>
                {
                    if (!compact)
                    {
                        Select(entry);
                        foreach (var candidate in entries)
                            candidate.Card.Selected = candidate.Result == selected;
                    }
                    if (copiesOnClick)
                        activate(entry, RecentAction.Copy);
                    else if (compact)
                        activate(entry, RecentAction.Open);
                };
                card.MouseUp += (_, e) =>
                {
                    if (e.Button != MouseButtons.Right)
                        return;
                    if (!compact)
                    {
                        Select(entry);
                        foreach (var candidate in entries)
                            candidate.Card.Selected = candidate.Result == selected;
                    }
                    ShowMenu(card, entry, e.Location);
                };
                if (!copiesOnClick)
                    card.DoubleClick += (_, _) => activate(entry, RecentAction.Open);
                entries.Add((card, entry));
                cards.Controls.Add(card);
                if (!compact && entry == previous)
                {
                    Select(entry);
                    card.Selected = true;
                }
            }
            if (entries.Count == 0)
                cards.Controls.Add(new EmptyState(compact));
        }
        finally { cards.ResumeLayout(); }
        if (compact)
            FitCompactCards();
        if (count is not null)
            count.Text = entries.Count == 0 ? "" : $"{entries.Count}개 항목";

        try
        {
            foreach (var entry in entries)
            {
                if (run.IsCancellationRequested)
                    break;
                try
                {
                    Bitmap thumbnail = await Task.Run(() => entry.Result.LoadBitmap(new Size(360, 240)));
                    if (run.IsCancellationRequested || entry.Card.IsDisposed) thumbnail.Dispose();
                    else entry.Card.Thumbnail = thumbnail;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
            }
        }
        finally
        {
            if (cancelThumbnails == run) cancelThumbnails = null;
            run.Dispose();
        }
    }

    private void ShowMenu(Control owner, RecentResult entry, Point location)
    {
        menu.Items.Clear();
        bool file = entry.Path is not null;
        menu.Items.Add(Appearance.TrayItem("열기", () => activate(entry, RecentAction.Open)));
        menu.Items.Add(Appearance.TrayItem(entry.IsGif ? "파일 복사" : "이미지 복사", () => activate(entry, RecentAction.Copy)));
        if (!entry.IsGif)
        {
            menu.Items.Add(Appearance.TrayItem("화면에 고정", () => activate(entry, RecentAction.Pin)));
            menu.Items.Add(Appearance.TrayItem("편집", () => activate(entry, RecentAction.Edit)));
        }
        else
            menu.Items.Add(Appearance.TrayItem("GIF 다듬기", () => activate(entry, RecentAction.Edit)));
        if (file)
        {
            menu.Items.Add(Appearance.TrayItem("파일 위치 열기", () => activate(entry, RecentAction.Locate)));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(Appearance.TrayItem("휴지통으로 이동", () => activate(entry, RecentAction.Delete)));
        }
        menu.Show(owner, location);
    }

    private void Select(RecentResult? result)
    {
        selected = result;
        foreach (var (button, action) in commands)
            button.Enabled = result is not null && (action is not (RecentAction.Locate or RecentAction.Delete) || result.Path is not null)
                && (action != RecentAction.Pin || !result.IsGif);
    }

    private void FitCompactCards()
    {
        var shown = cards.Controls.OfType<ResultCard>().ToArray();
        if (shown.Length == 0)
        {
            foreach (EmptyState empty in cards.Controls.OfType<EmptyState>())
                empty.Size = new Size(Math.Max(1, cards.ClientSize.Width - 1), Math.Max(1, cards.ClientSize.Height - 1));
            return;
        }
        int gap = LogicalToDeviceUnits(10);
        int width = Math.Clamp((cards.ClientSize.Width - gap * (limit - 1)) / limit, 1, LogicalToDeviceUnits(260));
        int height = Math.Clamp(cards.ClientSize.Height - 1, 1, LogicalToDeviceUnits(170));
        foreach (ResultCard card in shown)
            card.Size = new Size(width, height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            cancelThumbnails?.Cancel();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class EmptyState : Control
    {
        private readonly bool compact;

        public EmptyState(bool compact)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            this.compact = compact;
            Text = "아직 최근 결과가 없어요.";
            AccessibleRole = AccessibleRole.StaticText;
            AccessibleName = Text;
            Size = new Size(LogicalToDeviceUnits(compact ? 600 : 560), LogicalToDeviceUnits(compact ? 140 : 180));
            Margin = Padding.Empty;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Appearance.BackdropOf(this));
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var bounds = Rectangle.Inflate(ClientRectangle, -1, -1);
            using (var shape = Appearance.RoundedRectangle(bounds, LogicalToDeviceUnits(10)))
            using (var dashed = new Pen(Appearance.Outline, 1.2f) { DashPattern = [4f, 3f] })
                g.DrawPath(dashed, shape);
            int icon = LogicalToDeviceUnits(compact ? 22 : 28);
            string detail = "캡처를 복사·고정하거나 저장하면 여기에 모여요.";
            Size title = TextRenderer.MeasureText(g, Text, Appearance.For(this, Appearance.StrongFont), Size.Empty, TextFormatFlags.NoPadding);
            Size sub = TextRenderer.MeasureText(g, detail, Appearance.For(this, Appearance.CaptionFont), Size.Empty, TextFormatFlags.NoPadding);
            int total = icon + LogicalToDeviceUnits(10) + title.Height + LogicalToDeviceUnits(4) + sub.Height;
            int top = (Height - total) / 2;
            EditorIcons.Draw(g, new Rectangle((Width - icon) / 2, top, icon, icon), Appearance.Subtle, EditorIcon.Image);
            top += icon + LogicalToDeviceUnits(10);
            TextRenderer.DrawText(g, Text, Appearance.For(this, Appearance.StrongFont), new Point((Width - title.Width) / 2, top), Appearance.Muted, TextFormatFlags.NoPadding);
            top += title.Height + LogicalToDeviceUnits(4);
            TextRenderer.DrawText(g, detail, Appearance.For(this, Appearance.CaptionFont), new Point((Width - sub.Width) / 2, top), Appearance.Subtle, TextFormatFlags.NoPadding);
        }
    }
}
