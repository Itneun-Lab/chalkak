namespace Chalkak;

internal sealed class GifPreview : Form
{
    private static readonly int[] MaximumEdges = [0, 480, 720, 960, 1280];
    private readonly string original;
    private readonly GifTimeline timeline;
    private readonly ImageViewport picture;
    private readonly ToolTip help = new();
    private readonly RangeSlider range;
    private readonly SecondsBox start;
    private readonly SecondsBox end;
    private readonly ComboBox sizeChoice;
    private readonly int[] outputEdges;
    private readonly Label length;
    private readonly Label summary;
    private readonly Button apply;
    private readonly Button save;
    private readonly Button reset;
    private readonly Func<string, bool> saveAs;
    private readonly Func<string, Task<bool>>? autoSave;
    private bool exporting;
    private bool saving;
    private bool autoSaveTried;
    private bool allowClose;
    private bool syncing;
    private int appliedStart;
    private int appliedEnd;
    private Size appliedSize;
    private readonly HashSet<(int Start, int End, Size Size)> savedOptions = [];
    private string ResultPath { get; set; }
    private int MaximumEdge => outputEdges[sizeChoice.SelectedIndex];
    public int? SavedMaximumEdge { get; private set; }

    public GifPreview(string path, Func<string, bool> saveAs, int initialMaximumEdge = 0,
        bool newRecording = false, Func<string, Task<bool>>? autoSave = null)
    {
        this.saveAs = saveAs;
        this.autoSave = autoSave;
        SuspendLayout();
        original = ResultPath = path;
        timeline = GifTimeline.Read(path);
        appliedEnd = timeline.Duration;
        appliedSize = timeline.Size;
        if (!newRecording)
            savedOptions.Add((0, appliedEnd, appliedSize));
        Appearance.Style(this);
        Text = "찰칵 · GIF 미리보기";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(820, 600);
        MinimumSize = new Size(620, 460);
        StartPosition = FormStartPosition.CenterScreen;
        picture = new ImageViewport { Dock = DockStyle.Fill };
        picture.SetImage(Image.FromFile(path));
        help.SetToolTip(picture, "휠로 확대 · 드래그로 이동 · 두 번 클릭해서 창에 맞춤");

        // The range to keep: a slider for quick choices and exact fields beside it.
        range = new RangeSlider { Dock = DockStyle.Top, Maximum = Math.Max(1, timeline.Duration), Margin = Padding.Empty };
        range.SetRange(0, timeline.Duration);
        help.SetToolTip(range, "양쪽 손잡이를 끌어 저장할 구간을 고르세요. 화살표 키로 0.1초, Shift와 함께 1초씩 움직여요.");
        start = RangeField("시작 시간", 0);
        end = RangeField("끝 시간", timeline.Duration);
        reset = Appearance.Button("전체 구간", ButtonTone.Ghost, EditorIcon.History);
        reset.Anchor = AnchorStyles.Left;
        reset.Margin = new Padding(10, 0, 0, 0);
        help.SetToolTip(reset, "처음부터 끝까지 전체를 다시 선택");
        var fields = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            Margin = Padding.Empty, Padding = new Padding(0, 6, 0, 0), BackColor = Color.Transparent
        };
        fields.Controls.AddRange([Caption("시작"), Frame(start), Caption("초", 14), Caption("끝"), Frame(end), Caption("초"), reset]);
        var title = Ui.Overline("저장할 구간", new Padding(0));
        title.Dock = DockStyle.Left;
        length = Ui.Text("", Appearance.UiFont(8.75f, FontStyle.Bold), Appearance.Foreground);
        length.Dock = DockStyle.Right;
        var header = new Panel { Dock = DockStyle.Top, Height = 22, BackColor = Color.Transparent };
        header.Controls.AddRange([title, length]);
        var timelinePanel = new Panel { Dock = DockStyle.Bottom, Height = 140, Padding = new Padding(20, 14, 20, 10), BackColor = Appearance.Background };
        timelinePanel.Paint += (_, e) =>
        {
            using var line = new Pen(Appearance.Divider);
            e.Graphics.DrawLine(line, 0, 0, timelinePanel.Width, 0);
        };
        timelinePanel.Controls.AddRange([fields, range, header]);

        // Result: what will be saved, the size to save at, and the actions.
        outputEdges = MaximumEdges.Where(edge => edge == 0 || timeline.GetOutputSize(edge) != timeline.Size).ToArray();
        sizeChoice = Appearance.Choice("GIF 해상도", 176);
        sizeChoice.Items.AddRange(outputEdges.Select(edge =>
        {
            Size size = timeline.GetOutputSize(edge);
            return $"{size.Width} × {size.Height} px{(edge == 0 ? " (원본)" : "")}";
        }).ToArray());
        sizeChoice.SelectedIndex = Math.Max(0, Array.IndexOf(outputEdges, initialMaximumEdge));
        sizeChoice.Anchor = AnchorStyles.Left;
        sizeChoice.Margin = new Padding(0, 0, 10, 0);
        help.SetToolTip(sizeChoice, "저장할 GIF의 가로 × 세로 픽셀 수. 작을수록 파일이 가벼워요.");
        apply = Appearance.Button("미리보기 적용");
        help.SetToolTip(apply, "고른 구간과 해상도로 미리 만들어 보고 용량을 확인해요");
        save = Appearance.Button("GIF 저장", ButtonTone.Primary, EditorIcon.Save);
        var close = Appearance.Button("닫기");
        close.Click += (_, _) => Close();
        foreach (Button button in new[] { apply, close, save })
            button.Margin = new Padding(6, 3, 0, 3);
        summary = new Label
        {
            Dock = DockStyle.Fill, AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
            Padding = new Padding(18, 0, 8, 0), Font = Appearance.UiFont(8.75f), ForeColor = Appearance.Muted, BackColor = Color.Transparent
        };
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            Padding = new Padding(8, 9, 16, 0), BackColor = Color.Transparent
        };
        actions.Controls.AddRange([Caption("해상도", 8), sizeChoice, apply, close, save]);
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Appearance.Background };
        footer.Paint += (_, e) =>
        {
            using var line = new Pen(Appearance.Divider);
            e.Graphics.DrawLine(line, 0, 0, footer.Width, 0);
        };
        footer.Controls.AddRange([summary, actions]);

        Controls.AddRange([picture, timelinePanel, footer]);
        ActiveControl = picture;
        CancelButton = close;

        range.RangeChanged += (_, _) =>
        {
            syncing = true;
            start.Value = range.Start / 100m;
            end.Value = range.End / 100m;
            syncing = false;
            RefreshOptions();
        };
        start.ValueChanged += (_, _) => FieldChanged();
        end.ValueChanged += (_, _) => FieldChanged();
        sizeChoice.SelectedIndexChanged += (_, _) => RefreshOptions();
        apply.Click += async (_, _) => await ApplyOptionsAsync();
        reset.Click += async (_, _) =>
        {
            start.Value = 0;
            end.Value = timeline.Duration / 100m;
            await ApplyOptionsAsync();
        };
        save.Click += async (_, _) => await SaveResultAsync(automatic: false);
        RefreshOptions();
        ResumeLayout(performLayout: true);
    }

    private void FieldChanged()
    {
        if (syncing)
            return;
        // A reversed pair cannot be shown on the slider, so it keeps the last valid range until the fields are fixed.
        if (start.Value < end.Value)
            range.SetRange((int)(start.Value * 100), (int)(end.Value * 100));
        RefreshOptions();
    }

    private async Task<bool> SaveResultAsync(bool automatic)
    {
        if (saving || exporting || start.Value >= end.Value)
            return false;
        saving = true;
        RefreshOptions();
        try
        {
            if (!await ApplyOptionsAsync())
                return false;
            bool saved = automatic ? await autoSave!(ResultPath) : saveAs(ResultPath);
            if (saved)
            {
                savedOptions.Add((appliedStart, appliedEnd, appliedSize));
                SavedMaximumEdge = MaximumEdge;
            }
            return saved;
        }
        finally
        {
            saving = false;
            RefreshOptions();
        }
    }

    private async Task<bool> ApplyOptionsAsync()
    {
        if (exporting || start.Value >= end.Value)
            return false;
        int from = (int)(start.Value * 100);
        int to = (int)(end.Value * 100);
        Size size = timeline.GetOutputSize(MaximumEdge);
        if (from == appliedStart && to == appliedEnd && size == appliedSize)
            return true;

        exporting = true;
        RefreshOptions();
        string candidate = from == 0 && to == timeline.Duration && size == timeline.Size ? original :
            Path.Combine(Path.GetTempPath(), $"chalkak-export-{Guid.NewGuid():N}.gif");
        try
        {
            if (candidate != original)
                await Task.Run(() => timeline.ExportRange(original, candidate, from, to, size));
            picture.SetImage(Image.FromFile(candidate));
            DeleteExport(ResultPath);
            ResultPath = candidate;
            (appliedStart, appliedEnd, appliedSize) = (from, to, size);
        }
        catch (Exception ex)
        {
            DeleteExport(candidate);
            CaptureWindows.Inform(this, "GIF를 다시 만들지 못했어요", $"고른 구간과 해상도를 적용할 수 없어요. {ex.Message}");
            return false;
        }
        finally
        {
            exporting = false;
            RefreshOptions();
        }
        return true;
    }

    private void RefreshOptions()
    {
        bool valid = start.Value < end.Value;
        Size desiredSize = timeline.GetOutputSize(MaximumEdge);
        bool changed = start.Value * 100 != appliedStart || end.Value * 100 != appliedEnd || desiredSize != appliedSize;
        start.Enabled = end.Enabled = range.Enabled = reset.Enabled = sizeChoice.Enabled = !exporting && !saving;
        apply.Enabled = !exporting && !saving && valid && changed;
        save.Enabled = !exporting && !saving && valid;
        reset.Visible = start.Value != 0 || end.Value * 100 != timeline.Duration;
        length.Text = valid ? $"{end.Value - start.Value:0.00}초 / 전체 {timeline.Duration / 100m:0.00}초" : "구간을 다시 고르세요";
        length.ForeColor = valid ? Appearance.Foreground : Appearance.Danger;
        long bytes = new FileInfo(ResultPath).Length;
        string size = bytes >= 1024 * 1024 ? $"{bytes / 1048576d:0.00} MiB" : $"{bytes / 1024d:0.0} KiB";
        summary.ForeColor = valid ? Appearance.Muted : Appearance.Danger;
        summary.Text = exporting ? "고른 구간과 해상도로 GIF를 만드는 중…" : !valid ? "끝 시간을 시작 시간보다 뒤로 정해 주세요." : changed
            ? $"{desiredSize.Width} × {desiredSize.Height} · 미리보기를 적용하면 용량을 알려 드려요"
            : $"{appliedSize.Width} × {appliedSize.Height} · {(appliedEnd - appliedStart) / 100m:0.00}초 · {size}";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || allowClose || e.CloseReason != CloseReason.UserClosing)
            return;
        if (exporting || saving)
        {
            e.Cancel = true;
            return;
        }
        var current = ((int)(start.Value * 100), (int)(end.Value * 100), timeline.GetOutputSize(MaximumEdge));
        if (savedOptions.Contains(current))
            return;

        // Only once: after a failed attempt closing asks, so that the preview can still be closed.
        bool automatic = autoSave is not null && !autoSaveTried && savedOptions.Count == 0 && start.Value < end.Value;
        autoSaveTried |= automatic;
        DialogResult choice = automatic ? DialogResult.Yes :
            CaptureWindows.ConfirmUnsaved(this, "현재 GIF 저장 옵션으로 저장되지 않은 작업이 있어요.");
        if (choice == DialogResult.No)
            return;
        e.Cancel = true;
        if (choice == DialogResult.Yes)
        {
            BeginInvoke(async () =>
            {
                if (await SaveResultAsync(automatic))
                {
                    allowClose = true;
                    Close();
                }
            });
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && picture is not null)
        {
            help.Dispose();
            picture.SetImage(null);
            DeleteExport(ResultPath);
        }
        base.Dispose(disposing);
    }

    private void DeleteExport(string path)
    {
        if (path == original)
            return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private SecondsBox RangeField(string name, int value) => new(timeline.Duration / 100m)
    {
        AccessibleName = name, Value = value / 100m
    };

    /// <summary>A rounded field outline around a borderless seconds box.</summary>
    private static Card Frame(SecondsBox field)
    {
        var frame = new Card { Fill = Appearance.Surface, Border = Appearance.Outline, Radius = 7, Size = new Size(78, 32), Padding = Padding.Empty, Anchor = AnchorStyles.Left, Margin = new Padding(6, 0, 4, 0), Cursor = Cursors.IBeam };
        frame.Controls.Add(field);
        frame.Layout += (_, _) =>
        {
            int inset = frame.LogicalToDeviceUnits(9);
            field.Width = Math.Max(10, frame.ClientSize.Width - inset * 2);
            field.Location = new Point(inset, (frame.ClientSize.Height - field.Height) / 2);
        };
        frame.Click += (_, _) => field.Focus();
        field.Enter += (_, _) => { frame.Border = Appearance.Accent; frame.Invalidate(); };
        field.Leave += (_, _) => { frame.Border = Appearance.Outline; frame.Invalidate(); };
        field.EnabledChanged += (_, _) => frame.Fill = field.BackColor = field.Enabled ? Appearance.Surface : Appearance.Card;
        return frame;
    }

    /// <summary>
    /// A time in seconds with two decimals. Typing is checked when the box loses focus or Enter is pressed;
    /// the arrow keys and the wheel step by 0.1 second, or by 1 second with Shift.
    /// </summary>
    private sealed class SecondsBox : TextBox
    {
        private readonly decimal maximum;
        private decimal value;
        public event EventHandler? ValueChanged;

        public SecondsBox(decimal maximum)
        {
            this.maximum = maximum;
            BorderStyle = BorderStyle.None;
            BackColor = Appearance.Surface;
            ForeColor = Appearance.Foreground;
            TextAlign = HorizontalAlignment.Right;
            Font = Appearance.UiFont(9f);
            Text = "0.00";
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public decimal Value
        {
            get => value;
            set
            {
                value = Math.Round(Math.Clamp(value, 0, maximum), 2);
                Text = value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                if (this.value == value)
                    return;
                this.value = value;
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private void Commit()
        {
            string typed = Text.Trim().Replace(',', '.').TrimEnd('초', 's', 'S').Trim();
            Value = decimal.TryParse(typed, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out decimal parsed)
                ? parsed : value;
        }

        protected override void OnLeave(EventArgs e)
        {
            Commit();
            base.OnLeave(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            decimal step = e.Shift ? 1m : .1m;
            if (e.KeyCode is Keys.Up or Keys.Down)
            {
                Commit();
                Value = value + (e.KeyCode == Keys.Up ? step : -step);
                SelectAll();
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Enter)
            {
                Commit();
                SelectAll();
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!Focused)
                return;
            Commit();
            Value = value + Math.Sign(e.Delta) * ((ModifierKeys & Keys.Shift) != 0 ? 1m : .1m);
        }
    }

    private static Label Caption(string text, int right = 0)
    {
        Label label = Ui.Text(text, Appearance.UiFont(9f), Appearance.Muted, new Padding(0, 0, right, 0));
        label.Anchor = AnchorStyles.Left;
        return label;
    }
}
