using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Chalkak;

internal sealed class AnnotationEditor : Form
{
    // The choices offered in the sidebar; stored preferences are checked against the same lists.
    internal static readonly int[] NumberSizes = [12, 16, 20, 24, 28, 36, 48, 64];
    internal static readonly int[] MosaicSizes = [7, AnnotationCanvas.DefaultMosaicCellSize, 24, 40];
    internal static readonly int[] BlurRadii = [4, AnnotationCanvas.DefaultBlurRadius, 14, 24];
    internal static readonly float[] Weights = [.6f, 1f, 1.6f, 2.4f];
    internal static readonly float[] TextScales = [.75f, 1f, 1.5f, 2f];
    private static readonly int[] ExportPercents = [100, 75, 50, 25];
    private static readonly (string Name, Color Value)[] Palette =
    [
        ("코랄", Color.FromArgb(255, 99, 117)), ("주황", Color.FromArgb(255, 160, 72)), ("노랑", Color.FromArgb(255, 211, 84)),
        ("초록", Color.FromArgb(104, 216, 160)), ("하늘색", Appearance.Accent), ("보라", Color.FromArgb(178, 141, 255)),
        ("검정", Color.FromArgb(17, 19, 23)), ("흰색", Color.FromArgb(255, 255, 255))
    ];
    private static readonly Tool[][] ToolGroups =
    [
        [
            new(AnnotationKind.Select, "선택", EditorIcon.Select, Keys.V, "선택 (V)"),
            new(AnnotationKind.Crop, "자르기", EditorIcon.Crop, Keys.C, "자르기 (C)")
        ],
        [
            new(AnnotationKind.Rectangle, "사각형", EditorIcon.Rectangle, Keys.R, "사각형 (R) · Shift: 정사각형"),
            new(AnnotationKind.Ellipse, "원", EditorIcon.Ellipse, Keys.E, "원 (E) · Shift: 정원"),
            new(AnnotationKind.Arrow, "화살표", EditorIcon.Arrow, Keys.A, "화살표 (A) · Shift: 45° 단위"),
            new(AnnotationKind.Line, "선", EditorIcon.Line, Keys.L, "선 (L) · Shift: 45° 단위"),
            new(AnnotationKind.Pen, "펜", EditorIcon.Pen, Keys.P, "펜 (P) · Shift: 직선"),
            new(AnnotationKind.Highlight, "형광펜", EditorIcon.Highlight, Keys.H, "형광펜 (H) · Shift: 직선")
        ],
        [
            new(AnnotationKind.Text, "텍스트", EditorIcon.Text, Keys.T, "텍스트 (T)"),
            new(AnnotationKind.Number, "번호", EditorIcon.Number, Keys.N, "번호 (N)"),
            new(AnnotationKind.Mosaic, "모자이크", EditorIcon.Mosaic, Keys.M, "모자이크 (M)"),
            new(AnnotationKind.Blur, "흐림", EditorIcon.Blur, Keys.B, "흐림 (B) · Shift: 정사각형"),
            new(AnnotationKind.Erase, "지우기", EditorIcon.Erase, Keys.X, "지우기 (X) · Shift: 정사각형")
        ]
    ];

    private readonly AnnotationCanvas canvas;
    private readonly Func<Bitmap, Task<bool>> copy;
    private readonly Func<Bitmap, bool> save;
    private readonly bool protectChanges;
    private readonly Appearance.StyledButton copyButton;
    private readonly Action<AnnotationKind> chooseTool;
    private readonly Action<EditorPreferences>? savePreferences;
    private int exportedRevision;
    private bool copying;
    // Each editor starts at full size; the choice is not remembered.
    private int exportPercent = 100;
    private int exportedPercent = 100;

    public AnnotationEditor(Bitmap image, Func<Bitmap, Task<bool>> copy, Func<Bitmap, bool> save, Action<Bitmap> pin,
        bool protectChanges, EditorPreferences? preferences = null, Action<EditorPreferences>? savePreferences = null)
    {
        this.copy = copy;
        this.save = save;
        this.protectChanges = protectChanges;
        this.savePreferences = savePreferences;
        SuspendLayout();
        Appearance.Style(this);
        Text = "찰칵 · 스크린샷 편집";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1060, 680);
        MinimumSize = new Size(780, 520);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        ImeMode = ImeMode.Disable;
        canvas = new AnnotationCanvas(image)
        {
            Dock = DockStyle.Fill,
            NumberDiameter = AnnotationCanvas.DefaultNumberDiameter,
            MarkColor = Palette[0].Value
        };
        if (preferences is not null)
            Apply(EditorPreferences.Normalize(preferences));

        var tips = new ToolTip();
        Disposed += (_, _) => tips.Dispose();
        Button Icon(string label, EditorIcon icon, string? tip = null)
        {
            Button button = Appearance.IconButton(label, icon);
            button.Margin = new Padding(2, 3, 2, 3);
            tips.SetToolTip(button, tip ?? label);
            return button;
        }

        // Top bar: tools grouped by purpose, history on the right.
        var tools = new List<(AnnotationKind Kind, Button Button)>();
        var toolRow = Row(DockStyle.Fill);
        toolRow.AutoSize = false;
        foreach (Tool[] group in ToolGroups)
        {
            if (toolRow.Controls.Count > 0)
                toolRow.Controls.Add(Divider());
            foreach (Tool tool in group)
            {
                Button button = Icon(tool.Name, tool.Icon, tool.Tip);
                tools.Add((tool.Kind, button));
                toolRow.Controls.Add(button);
            }
        }
        var undo = Icon("실행 취소", EditorIcon.Undo, "실행 취소 (Ctrl+Z)");
        var redo = Icon("다시 실행", EditorIcon.Redo, "다시 실행 (Ctrl+Y 또는 Ctrl+Shift+Z)");
        var historyRow = Row(DockStyle.Right);
        historyRow.Controls.AddRange([undo, redo]);
        var topBar = Bar(DockStyle.Top, bottomEdge: true);
        topBar.Controls.Add(toolRow);
        topBar.Controls.Add(historyRow);

        // Properties for the current tool or the selected mark.
        var overline = Ui.Overline("도구", new Padding(0, 0, 0, 2));
        var title = Ui.Text("", Appearance.HeadingFont, Appearance.Foreground, new Padding(0, 0, 0, 6));
        var hint = Ui.Muted("", new Padding(0, 0, 0, 16));
        hint.MaximumSize = new Size(196, 0);

        var colors = new SwatchRow(tips, "", null, () => canvas.SelectedColor ?? canvas.MarkColor);
        // Stands for a null fill: no fill on a shape, the surrounding colour on an erased area.
        var autoFill = new SwatchButton("채우기 없음", Appearance.Surface) { Look = SwatchLook.None };
        var fills = new SwatchRow(tips, "채우기 ", autoFill, () => CurrentFill() ?? canvas.MarkColor);

        var weight = Appearance.Choice("두께", 196);
        weight.Items.AddRange(["얇게", "보통", "굵게", "아주 굵게"]);
        var textSize = Appearance.Choice("글자 크기", 196);
        textSize.Items.AddRange(["작게", "보통", "크게", "아주 크게"]);
        var badgeSize = Appearance.Choice("번호 크기", 196);
        badgeSize.Items.AddRange(NumberSizes.Select(size => $"{size} px").ToArray());
        tips.SetToolTip(badgeSize, "번호 크기 (이미지 픽셀)");
        // Mosaic and blur share this list; its name and tooltip follow the kind in SyncOptions.
        const string mosaicStrength = "모자이크 강도", mosaicTip = "강할수록 픽셀 블록이 커져요";
        var strength = Appearance.Choice(mosaicStrength, 196);
        strength.Items.AddRange(["약함", "보통", "강함", "매우 강함"]);
        tips.SetToolTip(strength, mosaicTip);
        var borderOpacity = Appearance.Choice("테두리 투명도", 196);
        borderOpacity.Items.AddRange(MarkStyle.BorderLabels);
        var fillOpacity = Appearance.Choice("채우기 투명도", 196);
        fillOpacity.Items.AddRange(MarkStyle.FillLabels);

        var colorField = NewField("색상", colors.Panel);
        var weightField = NewField("두께", weight);
        var borderField = NewField("테두리 투명도", borderOpacity);
        var fillField = NewField("채우기", fills.Panel);
        var fillOpacityField = NewField("채우기 투명도", fillOpacity);
        var textField = NewField("글자 크기", textSize);
        var numberField = NewField("번호 크기", badgeSize);
        var strengthField = NewField(mosaicStrength, strength);

        var editText = Appearance.Button("텍스트 수정", ButtonTone.Secondary, EditorIcon.EditText);
        editText.Margin = new Padding(0, 0, 6, 0);
        var delete = Appearance.Button("삭제", ButtonTone.Secondary, EditorIcon.Delete);
        delete.AccessibleName = "선택한 주석 삭제";
        delete.Margin = Padding.Empty;
        tips.SetToolTip(delete, "선택한 주석 삭제 (Delete)");
        var objectActions = Ui.Row(editText, delete);
        objectActions.Margin = new Padding(0, 2, 0, 16);

        var keys = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Margin = new Padding(0, 6, 0, 0), BackColor = Color.Transparent
        };
        keys.Controls.Add(Ui.Overline("단축키", new Padding(0, 0, 0, 8)));
        foreach (string line in new[] { "[Shift] 비율·각도 고정", "[Space] 누른 채 끌어 이동", "[Ctrl] + [휠] 확대·축소", "[Del] 선택한 주석 삭제", "[Esc] 선택 해제" })
            keys.Controls.Add(new KeyHint { Text = line, AutoSize = true, BackColor = Appearance.Sidebar, Margin = new Padding(0, 0, 0, 6) });

        var properties = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
            Padding = new Padding(20, 20, 12, 16), BackColor = Appearance.Sidebar
        };
        var sidebarOrder = new List<Control> { overline, title, hint };
        foreach (Field field in new[] { colorField, weightField, borderField, fillField, fillOpacityField, textField, numberField, strengthField })
            sidebarOrder.AddRange([field.Caption, field.Input]);
        sidebarOrder.AddRange([objectActions, keys]);
        properties.Controls.AddRange(sidebarOrder.ToArray());
        Appearance.DarkScrollBars(properties);
        var sidebar = new Panel { Dock = DockStyle.Right, Width = 240, BackColor = Appearance.Divider, Padding = new Padding(1, 0, 0, 0) };
        sidebar.Controls.Add(properties);

        bool syncing = false;
        // A selected mark without a fill is not the same as having no selected mark, so ask which applies first.
        Color? CurrentFill() => canvas.HasSelectedFill ? canvas.SelectedFill
            : canvas.Kind == AnnotationKind.Erase ? canvas.EraseFill : canvas.MarkFill;
        void SyncOptions()
        {
            AnnotationKind? selected = canvas.SelectedKind;
            AnnotationKind kind = selected ?? canvas.Kind;
            overline.Text = selected is null ? "도구" : "선택한 주석";
            title.Text = ToolName(kind);
            string advice = Hint(canvas.Kind, selected);
            hint.AccessibleName = advice;
            hint.Text = Ui.BreakAtSpaces(advice, hint.Font, hint.LogicalToDeviceUnits(192));
            bool bordered = AnnotationCanvas.UsesBorder(kind);
            int border = canvas.SelectedBorder ?? canvas.MarkBorder;
            // Without a border its colour and thickness change nothing, so they are hidden.
            bool noBorder = bordered && border == 0;
            Color? fill = CurrentFill();
            colorField.Caption.Text = bordered ? "테두리 색" : "색상";
            colorField.Visible = AnnotationCanvas.UsesColor(kind) && !noBorder;
            weightField.Visible = AnnotationCanvas.UsesWeight(kind) && !noBorder;
            borderField.Visible = bordered;
            fillField.Visible = AnnotationCanvas.UsesFill(kind);
            bool erasing = kind == AnnotationKind.Erase;
            fillField.Caption.Text = erasing ? "채울 색" : "채우기";
            string autoName = erasing ? "주변 색" : "채우기 없음";
            if (autoFill.AccessibleName != autoName)
            {
                autoFill.AccessibleName = autoName;
                autoFill.Look = erasing ? SwatchLook.Sample : SwatchLook.None;
                tips.SetToolTip(autoFill, autoName);
            }
            fillOpacityField.Visible = bordered && fill is not null;
            textField.Visible = kind == AnnotationKind.Text;
            numberField.Visible = kind == AnnotationKind.Number;
            bool blurring = kind == AnnotationKind.Blur;
            strengthField.Visible = blurring || kind == AnnotationKind.Mosaic;
            string strengthName = blurring ? "흐림 강도" : mosaicStrength;
            if (strength.AccessibleName != strengthName)
            {
                strength.AccessibleName = strengthName;
                strengthField.Caption.Text = strengthName;
                tips.SetToolTip(strength, blurring ? "강할수록 더 흐려져요" : mosaicTip);
            }
            objectActions.Visible = selected is not null;
            editText.Visible = canvas.CanEditText;
            colors.Show(canvas.SelectedColor ?? canvas.MarkColor);
            fills.Show(fill);
            syncing = true;
            borderOpacity.SelectedIndex = Array.IndexOf(MarkStyle.BorderOpacities, border);
            fillOpacity.SelectedIndex = Array.IndexOf(MarkStyle.FillOpacities, canvas.SelectedFillOpacity ?? canvas.MarkFillOpacity);
            weight.SelectedIndex = Array.IndexOf(Weights, canvas.SelectedWeight ?? canvas.MarkWeight);
            textSize.SelectedIndex = Array.IndexOf(TextScales, canvas.SelectedTextScale ?? canvas.TextScale);
            badgeSize.SelectedIndex = Array.IndexOf(NumberSizes, canvas.SelectedNumberDiameter ?? canvas.NumberDiameter);
            strength.SelectedIndex = blurring ? Array.IndexOf(BlurRadii, canvas.SelectedBlurRadius ?? canvas.BlurRadius)
                : Array.IndexOf(MosaicSizes, canvas.SelectedMosaicCellSize ?? canvas.MosaicCellSize);
            syncing = false;
        }
        void UpdateToolbar()
        {
            undo.Enabled = canvas.CanUndo;
            redo.Enabled = canvas.CanRedo;
            foreach (var (kind, button) in tools)
                Appearance.StyleButton(button, kind == canvas.Kind);
            properties.SuspendLayout();
            SyncOptions();
            // WinForms re-reads the child order from the window z-order when hidden children get their handles,
            // which can lift a combo box above its caption. Put the sidebar back in reading order.
            for (int i = 0; i < sidebarOrder.Count; i++)
            {
                if (properties.Controls.GetChildIndex(sidebarOrder[i]) != i)
                    properties.Controls.SetChildIndex(sidebarOrder[i], i);
            }
            if (objectActions.Controls.GetChildIndex(editText) != 0)
                objectActions.Controls.SetChildIndex(editText, 0);
            properties.ResumeLayout(performLayout: true);
        }
        void PickColor(Color color)
        {
            canvas.SetColor(color);
            colors.Show(canvas.SelectedColor ?? canvas.MarkColor);
        }
        void PickFill(Color? color)
        {
            canvas.SetFill(color);
            // Without a selection the canvas raises no event, and the choice can show or hide other fields.
            UpdateToolbar();
        }
        chooseTool = kind =>
        {
            canvas.Kind = kind;
            UpdateToolbar();
        };

        colors.Picked += PickColor;
        fills.Picked += color => PickFill(color);
        autoFill.Click += (_, _) => PickFill(null);
        borderOpacity.SelectedIndexChanged += (_, _) =>
        {
            if (syncing || borderOpacity.SelectedIndex < 0)
                return;
            canvas.SetBorder(MarkStyle.BorderOpacities[borderOpacity.SelectedIndex]);
            UpdateToolbar();
        };
        fillOpacity.SelectedIndexChanged += (_, _) =>
        {
            if (syncing || fillOpacity.SelectedIndex < 0)
                return;
            canvas.SetFillOpacity(MarkStyle.FillOpacities[fillOpacity.SelectedIndex]);
            UpdateToolbar();
        };
        weight.SelectedIndexChanged += (_, _) =>
        {
            if (!syncing && weight.SelectedIndex >= 0)
                canvas.SetWeight(Weights[weight.SelectedIndex]);
        };
        textSize.SelectedIndexChanged += (_, _) =>
        {
            if (!syncing && textSize.SelectedIndex >= 0)
                canvas.SetTextScale(TextScales[textSize.SelectedIndex]);
        };
        badgeSize.SelectedIndexChanged += (_, _) =>
        {
            if (syncing || badgeSize.SelectedIndex < 0)
                return;
            int diameter = NumberSizes[badgeSize.SelectedIndex];
            if (canvas.SelectedNumberDiameter is not null)
                canvas.ResizeSelectedNumber(diameter);
            else if (canvas.Kind == AnnotationKind.Number)
                canvas.NumberDiameter = diameter;
        };
        strength.SelectedIndexChanged += (_, _) =>
        {
            if (syncing || strength.SelectedIndex < 0)
                return;
            int index = strength.SelectedIndex;
            if (canvas.SelectedBlurRadius is not null)
                canvas.SetSelectedBlurRadius(BlurRadii[index]);
            else if (canvas.SelectedMosaicCellSize is not null)
                canvas.SetSelectedMosaicCellSize(MosaicSizes[index]);
            else if (canvas.Kind == AnnotationKind.Blur)
                canvas.BlurRadius = BlurRadii[index];
            else if (canvas.Kind == AnnotationKind.Mosaic)
                canvas.MosaicCellSize = MosaicSizes[index];
        };
        editText.Click += (_, _) => canvas.EditText();
        delete.Click += (_, _) => canvas.DeleteSelected();
        undo.Click += (_, _) => canvas.Undo();
        redo.Click += (_, _) => canvas.Redo();
        foreach (var (kind, button) in tools)
            button.Click += (_, _) => chooseTool(kind);
        canvas.MarksChanged += (_, _) => UpdateToolbar();

        // Bottom bar: export size and zoom on the left, results on the right.
        var zoomOut = Icon("축소", EditorIcon.Minus, "축소 (Ctrl+-)");
        var zoomLevel = (Appearance.StyledButton)Appearance.Button("100%", ButtonTone.Ghost);
        zoomLevel.AccessibleName = "확대 비율";
        zoomLevel.MinimumSize = new Size(64, 32);
        zoomLevel.Margin = new Padding(0, 3, 0, 3);
        tips.SetToolTip(zoomLevel, "100%와 화면 맞춤 전환 (Ctrl+1 / Ctrl+0)");
        var zoomIn = Icon("확대", EditorIcon.Plus, "확대 (Ctrl++) · Ctrl+휠로도 확대해요");
        var fit = Icon("화면에 맞춤", EditorIcon.Fit, "화면에 맞춤 (Ctrl+0)");
        zoomOut.Click += (_, _) => canvas.ZoomOut();
        zoomIn.Click += (_, _) => canvas.ZoomIn();
        fit.Click += (_, _) => canvas.ZoomToFit();
        zoomLevel.Click += (_, _) =>
        {
            if (canvas.Fitting && Math.Abs(canvas.ViewScale - 1f) > .001f) canvas.ZoomToActual();
            else canvas.ZoomToFit();
        };
        void UpdateZoom()
        {
            zoomLevel.Text = $"{Math.Round(canvas.ViewScale * 100)}%";
            Appearance.StyleButton(fit, canvas.Fitting);
        }
        canvas.ViewChanged += (_, _) => UpdateZoom();
        // This list also shows the size of the result, so the bar needs no separate size label and fits the smallest window.
        var exportSize = Appearance.Choice("내보낼 크기", 164);
        exportSize.Anchor = AnchorStyles.Left;
        exportSize.Margin = new Padding(4, 0, 0, 0);
        tips.SetToolTip(exportSize, "결과 이미지 크기 (픽셀) · 복사·저장·고정에 적용해요");
        Size offered = default;
        void ShowExportSizes()
        {
            if (offered == canvas.ResultSize)
                return;
            offered = canvas.ResultSize;
            syncing = true;
            exportSize.Items.Clear();
            foreach (int percent in ExportPercents)
            {
                Size scaled = ExportSize(offered, percent);
                exportSize.Items.Add($"{percent}% · {scaled.Width} × {scaled.Height}");
            }
            exportSize.SelectedIndex = Array.IndexOf(ExportPercents, exportPercent);
            syncing = false;
        }
        exportSize.SelectedIndexChanged += (_, _) =>
        {
            if (syncing || exportSize.SelectedIndex < 0)
                return;
            exportPercent = ExportPercents[exportSize.SelectedIndex];
            ShowCopied(false);
        };
        ShowExportSizes();
        canvas.MarksChanged += (_, _) => ShowExportSizes();
        var viewRow = Row(DockStyle.Fill);
        viewRow.AutoSize = false;
        viewRow.Controls.AddRange([exportSize, Divider(), zoomOut, zoomLevel, zoomIn, fit]);

        var pinButton = Appearance.Button("고정", ButtonTone.Secondary, EditorIcon.Pin);
        tips.SetToolTip(pinButton, "화면 위에 고정");
        pinButton.Click += (_, _) =>
        {
            using var result = Render();
            pin(result);
        };
        var saveButton = Appearance.Button("저장", ButtonTone.Secondary, EditorIcon.Save);
        saveButton.AccessibleName = "PNG 저장";
        tips.SetToolTip(saveButton, "PNG 또는 JPEG로 저장 (Ctrl+S)");
        saveButton.Click += (_, _) => SaveImage();
        copyButton = (Appearance.StyledButton)Appearance.Button("복사", ButtonTone.Secondary, EditorIcon.Copy);
        tips.SetToolTip(copyButton, "클립보드에 복사 (Ctrl+C)");
        copyButton.Click += (_, _) => CopyImage();
        canvas.MarksChanged += (_, _) => ShowCopied(false);
        var done = Appearance.Button("완료", primary: true);
        done.MinimumSize = new Size(76, 32);
        done.Click += (_, _) => Close();
        CancelButton = done;
        foreach (Button button in new[] { pinButton, saveButton, copyButton, done })
            button.Margin = new Padding(6, 3, 0, 3);
        var resultRow = Row(DockStyle.Right);
        resultRow.Controls.AddRange([pinButton, saveButton, copyButton, done]);
        var bottomBar = Bar(DockStyle.Bottom, bottomEdge: false);
        bottomBar.Controls.Add(viewRow);
        bottomBar.Controls.Add(resultRow);

        Controls.AddRange([canvas, sidebar, bottomBar, topBar]);
        ActiveControl = canvas;
        UpdateToolbar();
        UpdateZoom();
        ResumeLayout(performLayout: true);
    }

    private void Apply(EditorPreferences chosen)
    {
        canvas.MarkColor = chosen.MarkColor is int color ? Color.FromArgb(color) : Palette[0].Value;
        canvas.MarkFill = chosen.FillColor is int fill ? Color.FromArgb(fill) : null;
        canvas.MarkFillOpacity = chosen.FillOpacity;
        canvas.MarkBorder = chosen.BorderOpacity;
        canvas.MarkWeight = chosen.Weight;
        canvas.TextScale = chosen.TextScale;
        canvas.NumberDiameter = chosen.NumberDiameter;
        canvas.MosaicCellSize = chosen.MosaicCellSize;
        canvas.BlurRadius = chosen.BlurRadius;
    }

    /// <summary>The choices for new marks. What was changed on single marks is not part of them, and neither is the tool.</summary>
    private EditorPreferences CurrentPreferences() => new()
    {
        MarkColor = canvas.MarkColor.ToArgb(),
        FillColor = canvas.MarkFill?.ToArgb(),
        FillOpacity = canvas.MarkFillOpacity,
        BorderOpacity = canvas.MarkBorder,
        Weight = canvas.MarkWeight,
        TextScale = canvas.TextScale,
        NumberDiameter = canvas.NumberDiameter,
        MosaicCellSize = canvas.MosaicCellSize,
        BlurRadius = canvas.BlurRadius
    };

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        savePreferences?.Invoke(CurrentPreferences());
    }

    /// <summary>The edited picture at the chosen export size.</summary>
    public Bitmap Render()
    {
        Bitmap full = canvas.Render();
        if (exportPercent == 100)
            return full;
        using (full)
            return Resized(full, ExportSize(full.Size, exportPercent));
    }

    /// <summary>The size a picture is handed out at for an export percentage; no side goes below 1 px.</summary>
    internal static Size ExportSize(Size size, int percent)
    {
        int Scaled(int side) => Math.Max(1, (int)Math.Round(side * percent / 100.0, MidpointRounding.AwayFromZero));
        return new Size(Scaled(size.Width), Scaled(size.Height));
    }

    /// <summary>True when the picture as it would be handed out now has not been copied or saved.</summary>
    internal bool HasUnsavedChanges => canvas.Revision != exportedRevision || exportPercent != exportedPercent;

    private static Bitmap Resized(Bitmap picture, Size size)
    {
        var resized = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        try
        {
            resized.SetResolution(picture.HorizontalResolution, picture.VerticalResolution);
            using var target = Graphics.FromImage(resized);
            target.InterpolationMode = InterpolationMode.HighQualityBicubic;
            target.PixelOffsetMode = PixelOffsetMode.HighQuality;
            // Samples past an edge mirror the picture, so the outermost pixels keep their colour.
            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            target.DrawImage(picture, new Rectangle(Point.Empty, size), 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel, attributes);
            return resized;
        }
        catch
        {
            resized.Dispose();
            throw;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Rectangle area = Screen.FromPoint(Owner is { } owner ? owner.Bounds.Location + new Size(owner.Width / 2, owner.Height / 2) : MousePosition).WorkingArea;
        if (Width > area.Width || Height > area.Height)
        {
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            CenterToScreen();
        }
    }

    private void ShowCopied(bool copied)
    {
        if (copyButton.IsDisposed)
            return;
        copyButton.Glyph = copied ? EditorIcon.Check : EditorIcon.Copy;
        copyButton.Text = copied ? "복사 완료" : "복사";
        copyButton.Invalidate();
    }

    private async void CopyImage()
    {
        if (copying)
            return;
        copying = true;
        copyButton.Enabled = false;
        int revision = canvas.Revision, percent = exportPercent;
        try
        {
            using var result = Render();
            if (await copy(result))
            {
                (exportedRevision, exportedPercent) = (revision, percent);
                if (canvas.Revision == revision && exportPercent == percent)
                    ShowCopied(true);
            }
        }
        finally
        {
            copying = false;
            if (!copyButton.IsDisposed)
                copyButton.Enabled = true;
        }
    }

    private bool SaveImage()
    {
        using var result = Render();
        if (!save(result))
            return false;
        (exportedRevision, exportedPercent) = (canvas.Revision, exportPercent);
        return true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || e.CloseReason != CloseReason.UserClosing)
            return;
        if (copying)
        {
            e.Cancel = true;
            return;
        }
        if (!protectChanges || !HasUnsavedChanges)
            return;
        e.Cancel = CaptureWindows.ConfirmUnsaved(this, "아직 복사하거나 저장하지 않은 편집 내용이 있어요.") switch
        {
            DialogResult.Yes => !SaveImage(),
            DialogResult.No => false,
            _ => true
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Holding Space over the canvas turns the pointer into a hand that moves a zoomed image.
        if (e.KeyCode == Keys.Space && e.Modifiers == Keys.None && ActiveControl is not ComboBox
            && (canvas.PanMode || (canvas.CanPan && canvas.ClientRectangle.Contains(canvas.PointToClient(MousePosition)))))
        {
            canvas.PanMode = true;
            e.Handled = e.SuppressKeyPress = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space && canvas.PanMode)
        {
            canvas.PanMode = false;
            e.Handled = true;
            return;
        }
        base.OnKeyUp(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        canvas.PanMode = false;
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        bool choosing = ActiveControl is ComboBox;
        bool menuOpen = ActiveControl is ComboBox { DroppedDown: true };
        switch (keyData)
        {
            case Keys.Control | Keys.Z:
                canvas.Undo();
                return true;
            case Keys.Control | Keys.Y or Keys.Control | Keys.Shift | Keys.Z:
                canvas.Redo();
                return true;
            case Keys.Control | Keys.C:
                CopyImage();
                return true;
            case Keys.Control | Keys.S:
                SaveImage();
                return true;
            case Keys.Control | Keys.D0 or Keys.Control | Keys.NumPad0:
                canvas.ZoomToFit();
                return true;
            case Keys.Control | Keys.D1 or Keys.Control | Keys.NumPad1:
                canvas.ZoomToActual();
                return true;
            case Keys.Control | Keys.Oemplus or Keys.Control | Keys.Add or Keys.Control | Keys.Shift | Keys.Oemplus:
                canvas.ZoomIn();
                return true;
            case Keys.Control | Keys.OemMinus or Keys.Control | Keys.Subtract:
                canvas.ZoomOut();
                return true;
            case Keys.Escape when !menuOpen && canvas.CancelOrDeselect():
                return true;
            case Keys.Delete or Keys.Back when !choosing && canvas.DeleteSelected():
                return true;
        }
        if (!choosing)
        {
            int step = (keyData & Keys.Shift) != 0 ? 10 : 1;
            Keys key = keyData & ~Keys.Shift;
            (int dx, int dy) = key switch
            {
                Keys.Left => (-step, 0), Keys.Right => (step, 0), Keys.Up => (0, -step), Keys.Down => (0, step), _ => (0, 0)
            };
            if ((dx != 0 || dy != 0) && canvas.Nudge(dx, dy))
                return true;
            foreach (Tool[] group in ToolGroups)
            {
                foreach (Tool tool in group)
                {
                    if (keyData == tool.Key)
                    {
                        chooseTool(tool.Kind);
                        return true;
                    }
                }
            }
        }
        return base.ProcessCmdKey(ref message, keyData);
    }

    private static Panel Bar(DockStyle location, bool bottomEdge)
    {
        var bar = new Panel { Dock = location, Height = location == DockStyle.Top ? 54 : 56, BackColor = Appearance.Background };
        bar.Paint += (_, e) =>
        {
            using var line = new Pen(Appearance.Divider);
            int y = bottomEdge ? bar.Height - 1 : 0;
            e.Graphics.DrawLine(line, 0, y, bar.Width, y);
        };
        return bar;
    }

    private static FlowLayoutPanel Row(DockStyle dock) => new()
    {
        Dock = dock, AutoSize = dock != DockStyle.Fill, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
        Padding = new Padding(12, 8, 12, 0), BackColor = Color.Transparent
    };

    private static Panel Divider() => new()
    {
        Width = 1, Height = 22, BackColor = Appearance.Outline, Anchor = AnchorStyles.Left, Margin = new Padding(8, 0, 8, 0)
    };

    private static Field NewField(string title, Control input)
    {
        input.Margin = new Padding(0, 0, 0, 16);
        return new Field(Ui.Overline(title, new Padding(0, 0, 0, 8)), input);
    }

    /// <summary>A row of swatches: an optional first choice without a fixed colour, the palette, then a custom colour.</summary>
    private sealed class SwatchRow
    {
        private readonly SwatchButton? special;
        private readonly List<SwatchButton> swatches = [];
        private readonly SwatchButton custom;

        /// <summary>A palette or custom colour was chosen. The special swatch does not raise it.</summary>
        public event Action<Color>? Picked;

        public FlowLayoutPanel Panel { get; } = new()
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Padding.Empty,
            MaximumSize = new Size(200, 0), BackColor = Color.Transparent
        };

        /// <param name="prefix">Put before the accessible names, so that two rows of the same colours can be told apart.</param>
        /// <param name="special">Shown first and selected when the colour is null. The caller handles its click.</param>
        /// <param name="start">The colour the dialog opens with before a custom colour has been picked.</param>
        public SwatchRow(ToolTip tips, string prefix, SwatchButton? special, Func<Color> start)
        {
            this.special = special;
            if (special is not null)
            {
                tips.SetToolTip(special, special.AccessibleName);
                Panel.Controls.Add(special);
            }
            foreach (var (name, value) in Palette)
            {
                var swatch = new SwatchButton(prefix + name, value);
                tips.SetToolTip(swatch, name);
                swatch.Click += (_, _) => Picked?.Invoke(value);
                swatches.Add(swatch);
                Panel.Controls.Add(swatch);
            }
            custom = new SwatchButton(prefix + "사용자 지정 색상", Appearance.Surface) { Empty = true };
            tips.SetToolTip(custom, "다른 색 고르기");
            custom.Click += (_, _) =>
            {
                using var dialog = new ColorDialog { Color = custom.Empty ? start() : custom.Swatch, FullOpen = true, AnyColor = true };
                if (dialog.ShowDialog(custom.FindForm()) != DialogResult.OK)
                    return;
                Color chosen = Color.FromArgb(255, dialog.Color.R, dialog.Color.G, dialog.Color.B);
                custom.Swatch = chosen;
                custom.Empty = false;
                Picked?.Invoke(chosen);
            };
            Panel.Controls.Add(custom);
        }

        /// <summary>Marks the swatch for a colour, keeping one outside the palette in the custom swatch.</summary>
        public void Show(Color? color)
        {
            if (special is not null)
                special.Selected = color is null;
            bool matched = color is null;
            foreach (SwatchButton swatch in swatches)
            {
                swatch.Selected = swatch.Swatch.ToArgb() == color?.ToArgb();
                matched |= swatch.Selected;
            }
            if (!matched && color is Color other)
            {
                custom.Swatch = other;
                custom.Empty = false;
            }
            custom.Selected = !matched;
        }
    }

    /// <summary>A caption and its input, placed directly in the sidebar so a combo box that grows after a DPI change is never clipped.</summary>
    private sealed record Field(Label Caption, Control Input)
    {
        public bool Visible
        {
            set
            {
                Caption.Visible = value;
                Input.Visible = value;
            }
        }
    }

    private static string ToolName(AnnotationKind kind) => kind switch
    {
        AnnotationKind.Rectangle => "사각형",
        AnnotationKind.Ellipse => "원",
        AnnotationKind.Arrow => "화살표",
        AnnotationKind.Line => "선",
        AnnotationKind.Pen => "펜",
        AnnotationKind.Highlight => "형광펜",
        AnnotationKind.Text => "텍스트",
        AnnotationKind.Number => "번호",
        AnnotationKind.Mosaic => "모자이크",
        AnnotationKind.Blur => "흐림",
        AnnotationKind.Erase => "지우기",
        AnnotationKind.Crop => "자르기",
        _ => "선택"
    };

    private static string Hint(AnnotationKind tool, AnnotationKind? selected) => selected switch
    {
        AnnotationKind.Text => "끌어서 옮기고, 더블클릭하면 내용을 고칠 수 있어요.",
        AnnotationKind.Arrow or AnnotationKind.Line => "끝점을 끌어 방향과 길이를 바꿔요. 화살표 키로 1px씩 옮겨요.",
        AnnotationKind.Rectangle or AnnotationKind.Ellipse or AnnotationKind.Mosaic or AnnotationKind.Erase or AnnotationKind.Blur =>
            "모서리를 끌어 크기를 바꾸고, 안쪽을 끌어 옮겨요.",
        not null => "끌어서 옮기거나 화살표 키로 1px씩 옮겨요.",
        null => tool switch
        {
            AnnotationKind.Select => "주석을 클릭해 선택하면 옮기거나 크기와 색을 바꿀 수 있어요.",
            AnnotationKind.Crop => "남길 영역을 드래그하세요. 실행 취소로 되돌릴 수 있어요.",
            AnnotationKind.Rectangle or AnnotationKind.Ellipse => "드래그해서 그려요. Shift를 누르면 가로세로 비율이 같아져요.",
            AnnotationKind.Arrow or AnnotationKind.Line => "드래그해서 그려요. Shift를 누르면 45° 단위로 맞춰요.",
            AnnotationKind.Pen => "자유롭게 그려요. Shift를 누르면 곧은 선이 돼요.",
            AnnotationKind.Highlight => "강조할 곳을 덧칠해요. Shift를 누르면 곧은 선이 돼요.",
            AnnotationKind.Text => "글자를 넣을 곳을 클릭하세요. 기존 텍스트를 클릭하면 고칠 수 있어요.",
            AnnotationKind.Number => "클릭할 때마다 1, 2, 3… 순서대로 번호를 붙여요.",
            AnnotationKind.Mosaic => "가릴 영역을 드래그하세요. 그린 뒤 강도를 바꿀 수 있어요.",
            AnnotationKind.Blur => "흐리게 할 영역을 드래그하세요. 그린 뒤 강도를 바꿀 수 있어요.",
            AnnotationKind.Erase => "지울 영역을 드래그하세요. 기본은 주변 색으로 채워요.",
            _ => ""
        }
    };

    private sealed record Tool(AnnotationKind Kind, string Name, EditorIcon Icon, Keys Key, string Tip);
}
