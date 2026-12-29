using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Chalkak;

internal enum AnnotationKind { Rectangle, Ellipse, Arrow, Text, Pen, Mosaic, Select, Crop, Number, Line, Highlight, Erase, Blur }

internal sealed class AnnotationCanvas : Control
{
    public const int DefaultNumberDiameter = 20;
    public const int DefaultMosaicCellSize = 15;
    public const int DefaultBlurRadius = 8;
    private const float MinimumZoom = .1f;
    private const float MaximumZoom = 8f;
    private static readonly float[] ZoomSteps = [.1f, .25f, .33f, .5f, .67f, .75f, 1f, 1.25f, 1.5f, 2f, 3f, 4f, 6f, 8f];

    private readonly Bitmap source;
    private readonly List<Annotation> marks = [];
    private readonly Stack<Edit> undo = new();
    private readonly Stack<Edit> redo = new();
    private readonly float strokeWidth;
    private readonly FontFamily textFamily = new("Malgun Gothic");
    private readonly List<PointF> stroke = [];
    private readonly Dictionary<(Rectangle Area, Rectangle Crop), Color> surroundings = [];
    // Blurring is slow enough to keep: one finished picture per blurred area, dropped as soon as it stops being drawn.
    private readonly Dictionary<BlurKey, Bitmap> blurs = [];
    private readonly HashSet<BlurKey> blursDrawn = [];
    private AnnotationKind kind;
    private Annotation? draft;
    private Rectangle crop;
    private int selection = -1;
    private int hover = -1;
    private Grip grip;
    private PointF? transformStart;
    private Annotation? transformPreview;
    private float zoom;
    private Point pan;
    /// <summary>Keeps a tall image, shown at the width of the view, at its top while the view changes size.</summary>
    private bool topPinned = true;
    private Size viewSize;
    private Point? panStart;
    private Point panOrigin;
    private bool panMode;
    private int nudgeRevision = -1;
    private int nextRevision;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal AnnotationKind Kind
    {
        get => kind;
        set
        {
            kind = value;
            hover = -1;
            if (IsHandleCreated)
                UpdateCursor(PointToClient(MousePosition));
            Invalidate();
        }
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Color MarkColor { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int NumberDiameter { get; set; } = DefaultNumberDiameter;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int MosaicCellSize { get; set; } = DefaultMosaicCellSize;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int BlurRadius { get; set; } = DefaultBlurRadius;
    /// <summary>Line thickness for new marks, relative to the width chosen for this image.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal float MarkWeight { get; set; } = 1f;
    /// <summary>Text size for new text, relative to the size chosen for this image.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal float TextScale { get; set; } = 1f;
    /// <summary>Border opacity in percent for new rectangles and ellipses; 0 draws no border.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int MarkBorder { get; set; } = 100;
    /// <summary>Fill colour for new rectangles and ellipses; null leaves them unfilled.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Color? MarkFill { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int MarkFillOpacity { get; set; } = MarkStyle.DefaultFillOpacity;
    /// <summary>The colour the next erased area is filled with; null takes it from around the area.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Color? EraseFill { get; set; }
    /// <summary>While true, dragging with the left button moves the view instead of drawing.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool PanMode
    {
        get => panMode;
        set
        {
            if (panMode == value)
                return;
            panMode = value;
            if (IsHandleCreated)
                UpdateCursor(PointToClient(MousePosition));
        }
    }

    public AnnotationKind? SelectedKind => CanDelete ? marks[selection].Kind : null;
    public Color? SelectedColor => CanDelete && UsesColor(marks[selection].Kind) ? marks[selection].Color : null;
    public int? SelectedNumberDiameter => CanDelete && marks[selection].Kind == AnnotationKind.Number ? marks[selection].Diameter : null;
    public int? SelectedMosaicCellSize => CanDelete && marks[selection].Kind == AnnotationKind.Mosaic ? marks[selection].CellSize : null;
    public int? SelectedBlurRadius => CanDelete && marks[selection].Kind == AnnotationKind.Blur ? marks[selection].BlurRadius : null;
    public float? SelectedWeight => CanDelete && UsesWeight(marks[selection].Kind) ? marks[selection].Weight : null;
    public float? SelectedTextScale => CanDelete && marks[selection].Kind == AnnotationKind.Text ? marks[selection].TextScale : null;
    public int? SelectedBorder => CanDelete && UsesBorder(marks[selection].Kind) ? marks[selection].Border : null;
    /// <summary>True when the selected mark can be filled. Only then does <see cref="SelectedFill"/> mean anything: null is "no fill".</summary>
    public bool HasSelectedFill => CanDelete && UsesFill(marks[selection].Kind);
    public Color? SelectedFill => HasSelectedFill ? marks[selection].Fill : null;
    public int? SelectedFillOpacity => CanDelete && UsesBorder(marks[selection].Kind) ? marks[selection].FillOpacity : null;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public int Revision => undo.TryPeek(out Edit latest) ? latest.Revision : 0;
    public bool CanDelete => Kind == AnnotationKind.Select && selection >= 0;
    public bool CanEditText => CanDelete && marks[selection].Kind == AnnotationKind.Text;
    public Size ResultSize => crop.Size;
    /// <summary>The scale the image is shown at.</summary>
    public float ViewScale => zoom > 0 ? zoom : FitScale;
    public bool Fitting => zoom <= 0;
    /// <summary>True when the image is larger than the view, so it can be moved around.</summary>
    public bool CanPan => PanLimit() != Size.Empty;
    public event EventHandler? MarksChanged;
    public event EventHandler? ViewChanged;

    public static bool UsesWeight(AnnotationKind kind) => kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse
        or AnnotationKind.Arrow or AnnotationKind.Line or AnnotationKind.Pen or AnnotationKind.Highlight;

    public static bool UsesColor(AnnotationKind kind) => kind is not (AnnotationKind.Select or AnnotationKind.Crop
        or AnnotationKind.Mosaic or AnnotationKind.Erase or AnnotationKind.Blur);

    /// <summary>Shapes with a border of their own, whose border and fill opacity can be chosen.</summary>
    public static bool UsesBorder(AnnotationKind kind) => kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse;

    public static bool UsesFill(AnnotationKind kind) => kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse
        or AnnotationKind.Erase;

    public AnnotationCanvas(Bitmap source)
    {
        this.source = source;
        crop = new Rectangle(Point.Empty, source.Size);
        // A scrolling capture is read a screenful at a time, so its length past 1.5 widths does not thicken the defaults.
        strokeWidth = Math.Clamp(Math.Max(source.Width, Math.Min(source.Height, source.Width * 1.5f)) / 230f, 3f, 12f);
        AccessibleName = "편집 캔버스";
        // Tool keys (V, R, T…) must arrive as keys, not as Hangul input.
        ImeMode = ImeMode.Disable;
        BackColor = Appearance.Canvas;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Cursor = Cursors.Cross;
    }

    public void Undo()
    {
        if (transformStart is not null || draft is not null || !undo.TryPop(out Edit change))
            return;
        redo.Push(change);
        ApplyEdit(change, forward: false);
    }

    public void Redo()
    {
        if (transformStart is not null || draft is not null || !redo.TryPop(out Edit change))
            return;
        undo.Push(change);
        ApplyEdit(change, forward: true);
    }

    public void SetColor(Color color)
    {
        if (SelectedColor is Color current)
        {
            if (current.ToArgb() != color.ToArgb())
                ChangeSelected(marks[selection] with { Color = color });
        }
        else if (Kind != AnnotationKind.Select)
            MarkColor = color;
    }

    public void SetWeight(float weight)
    {
        if (SelectedWeight is float current)
        {
            if (current != weight)
                ChangeSelected(marks[selection] with { Weight = weight });
        }
        else
            MarkWeight = weight;
    }

    public void SetTextScale(float scale)
    {
        if (SelectedTextScale is float current)
        {
            if (current != scale)
            {
                Annotation mark = marks[selection];
                ChangeSelected(mark with { TextScale = scale, Start = FitText(mark.Text, mark.Start, scale) });
            }
        }
        else
            TextScale = scale;
    }

    public void SetBorder(int border)
    {
        if (SelectedBorder is int current)
        {
            if (current != border)
            {
                Annotation mark = marks[selection];
                var style = MarkStyle.BorderChanged(border, mark.Fill, mark.Color);
                ChangeSelected(mark with { Border = style.Border, Fill = style.Fill });
            }
        }
        else if (Kind != AnnotationKind.Select)
            (MarkBorder, MarkFill) = MarkStyle.BorderChanged(border, MarkFill, MarkColor);
    }

    public void SetFill(Color? fill)
    {
        if (HasSelectedFill)
        {
            Annotation mark = marks[selection];
            if (mark.Fill?.ToArgb() != fill?.ToArgb())
            {
                var style = MarkStyle.FillChanged(mark.Border, fill);
                ChangeSelected(mark with { Border = style.Border, Fill = style.Fill });
            }
        }
        else if (Kind == AnnotationKind.Erase)
            EraseFill = fill;
        else if (Kind != AnnotationKind.Select)
            (MarkBorder, MarkFill) = MarkStyle.FillChanged(MarkBorder, fill);
    }

    public void SetFillOpacity(int opacity)
    {
        if (SelectedFillOpacity is int current)
        {
            if (current != opacity)
                ChangeSelected(marks[selection] with { FillOpacity = opacity });
        }
        else if (Kind != AnnotationKind.Select)
            MarkFillOpacity = opacity;
    }

    public void ResizeSelectedNumber(int diameter)
    {
        if (SelectedNumberDiameter is int current && current != diameter)
            ChangeSelected(marks[selection] with { Diameter = diameter });
    }

    public void SetSelectedMosaicCellSize(int cellSize)
    {
        if (SelectedMosaicCellSize is int current && current != cellSize)
            ChangeSelected(marks[selection] with { CellSize = cellSize });
    }

    public void SetSelectedBlurRadius(int radius)
    {
        if (SelectedBlurRadius is int current && current != radius)
            ChangeSelected(marks[selection] with { BlurRadius = radius });
    }

    public bool DeleteSelected()
    {
        if (!CanDelete || transformStart is not null)
            return false;
        Commit(new Edit(selection, marks[selection], null, crop, crop));
        return true;
    }

    public void EditText()
    {
        if (!CanEditText)
            return;
        var mark = marks[selection];
        string? text = CaptureWindows.AskText(FindForm(), "찰칵 · 텍스트 수정", mark.Text, multiline: true);
        if (!string.IsNullOrWhiteSpace(text) && text.Trim() != mark.Text)
            ChangeSelected(mark with { Text = text.Trim(), Start = FitText(text.Trim(), mark.Start, mark.TextScale) });
    }

    /// <summary>Moves the selected mark by whole image pixels. Repeated presses become one undo step.</summary>
    public bool Nudge(int dx, int dy)
    {
        if (!CanDelete || transformStart is not null)
            return false;
        Annotation moved = Offset(marks[selection], new SizeF(dx, dy));
        if (undo.TryPeek(out Edit last) && last.Revision == nudgeRevision && last.Index == selection && last.After is not null)
        {
            undo.Pop();
            Commit(last with { After = moved });
        }
        else
            Commit(new Edit(selection, marks[selection], moved, crop, crop));
        nudgeRevision = Revision;
        return true;
    }

    /// <summary>Stops the drag in progress, or clears the selection. Returns false when there was nothing to cancel.</summary>
    public bool CancelOrDeselect()
    {
        if (draft is not null || transformStart is not null || panStart is not null)
        {
            Capture = false;
            draft = null;
            transformStart = null;
            transformPreview = null;
            panStart = null;
            stroke.Clear();
            Invalidate();
            return true;
        }
        if (!CanDelete)
            return false;
        selection = -1;
        UpdateMarks();
        return true;
    }

    public void ZoomIn(Point? anchor = null) =>
        ZoomTo(ZoomSteps.FirstOrDefault(step => step > ViewScale + .001f, MaximumZoom), anchor);

    public void ZoomOut(Point? anchor = null)
    {
        float next = ZoomSteps.LastOrDefault(step => step < ViewScale - .001f, MinimumZoom);
        // A very long picture fits below the smallest step, where going to that step would enlarge it.
        if (next < ViewScale)
            ZoomTo(next, anchor);
    }

    public void ZoomToActual() => ZoomTo(1f);

    /// <summary>Shows the whole image, or a tall one at the width of the view from its top.</summary>
    public void ZoomToFit()
    {
        zoom = 0;
        topPinned = true;
        pan = RestingPan();
        OnViewChanged();
    }

    public Bitmap Render()
    {
        var result = source.Clone(crop, PixelFormat.Format24bppRgb);
        try
        {
            if (marks.Count != 0)
            {
                using var target = Graphics.FromImage(result);
                target.TranslateTransform(-crop.X, -crop.Y);
                DrawMarks(target, onScreen: false);
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        Rectangle bounds = ImageBounds();
        Appearance.PaintShadow(g, bounds, 0, Px(10));
        using (var edge = new Pen(Color.FromArgb(36, 255, 255, 255)))
            g.DrawRectangle(edge, bounds.X - 1, bounds.Y - 1, bounds.Width + 1, bounds.Height + 1);

        GraphicsState state = g.Save();
        g.InterpolationMode = ViewScale >= 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(source, bounds, crop, GraphicsUnit.Pixel);
        g.Restore(state);

        state = g.Save();
        try
        {
            g.SetClip(bounds);
            g.TranslateTransform(bounds.X, bounds.Y);
            g.ScaleTransform((float)bounds.Width / crop.Width, (float)bounds.Height / crop.Height);
            g.TranslateTransform(-crop.X, -crop.Y);
            DrawMarks(g, onScreen: true);
        }
        finally { g.Restore(state); }
        DrawChrome(g, bounds);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Focused)
            Focus();
        if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && panMode))
        {
            panStart = e.Location;
            panOrigin = pan;
            Capture = true;
            UpdateCursor(e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left)
            return;

        Rectangle view = ImageBounds();
        if (Kind == AnnotationKind.Select)
        {
            if (!Rectangle.Inflate(view, Px(8), Px(8)).Contains(e.Location))
            {
                if (selection >= 0)
                {
                    selection = -1;
                    UpdateMarks();
                }
                return;
            }
            Grip held = GripAt(e.Location);
            if (held == Grip.None)
            {
                selection = MarkAt(e.Location);
                held = selection >= 0 ? Grip.Move : Grip.None;
            }
            if (e.Clicks == 2 && held == Grip.Move && CanEditText)
            {
                UpdateMarks();
                EditText();
                return;
            }
            if (held != Grip.None)
            {
                grip = held;
                transformStart = ToImage(e.Location, marks[selection].Kind);
                Capture = true;
            }
            UpdateMarks();
            return;
        }
        if (!view.Contains(e.Location))
            return;

        PointF at = ToImage(e.Location, Kind);
        if (Kind == AnnotationKind.Number)
        {
            int number = 1 + marks.Where(mark => mark.Kind == AnnotationKind.Number).Select(mark => int.Parse(mark.Text)).DefaultIfEmpty().Max();
            AddMark(new Annotation(Kind, at, at, MarkColor, number.ToString(), Diameter: NumberDiameter));
            return;
        }
        if (Kind == AnnotationKind.Text)
        {
            int existing = marks.FindLastIndex(mark => mark.Kind == AnnotationKind.Text && RectangleF.Inflate(MarkBounds(mark), 3, 3).Contains(at));
            if (existing >= 0)
            {
                Annotation mark = marks[existing];
                string? edited = CaptureWindows.AskText(FindForm(), "찰칵 · 텍스트 수정", mark.Text, multiline: true);
                if (!string.IsNullOrWhiteSpace(edited) && edited.Trim() != mark.Text)
                    Commit(new Edit(existing, mark, mark with { Text = edited.Trim(), Start = FitText(edited.Trim(), mark.Start, mark.TextScale) }, crop, crop));
                return;
            }
            string? value = CaptureWindows.AskText(FindForm(), "찰칵 · 텍스트 추가", "", multiline: true);
            if (!string.IsNullOrWhiteSpace(value))
                AddMark(new Annotation(Kind, FitText(value.Trim(), at, TextScale), at, MarkColor, value.Trim(), TextScale: TextScale));
            return;
        }

        draft = new Annotation(Kind, at, at, MarkColor, "", CellSize: MosaicCellSize, Weight: MarkWeight, BlurRadius: BlurRadius);
        if (UsesBorder(Kind))
            draft = draft.Value with { Border = MarkBorder, Fill = MarkFill, FillOpacity = MarkFillOpacity };
        else if (Kind == AnnotationKind.Erase)
            draft = draft.Value with { Fill = EraseFill };
        if (Kind is AnnotationKind.Pen or AnnotationKind.Highlight)
        {
            stroke.Clear();
            stroke.Add(at);
        }
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (panStart is Point origin)
        {
            pan = ClampPan(new Point(panOrigin.X + e.X - origin.X, panOrigin.Y + e.Y - origin.Y));
            topPinned = false;
            Invalidate();
            return;
        }
        if (transformStart is PointF start && selection >= 0)
        {
            transformPreview = Transform(marks[selection], start, ToImage(e.Location, marks[selection].Kind), Constrained);
            Invalidate();
            return;
        }
        if (draft is Annotation mark)
        {
            PointF end = ToImage(e.Location, mark.Kind);
            bool constrain = Constrained;
            if (constrain)
                end = Constrain(mark.Kind, mark.Start, end);
            if (end == mark.End)
                return;
            if (mark.Kind is AnnotationKind.Pen or AnnotationKind.Highlight)
            {
                if (constrain)
                {
                    stroke.Clear();
                    stroke.Add(mark.Start);
                }
                stroke.Add(end);
            }
            draft = mark with { End = end };
            Invalidate();
            return;
        }
        UpdateCursor(e.Location);
        if (Kind == AnnotationKind.Select)
        {
            int over = ImageBounds().Contains(e.Location) ? MarkAt(e.Location) : -1;
            if (over != hover)
            {
                hover = over;
                Invalidate();
            }
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (hover >= 0)
        {
            hover = -1;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (panStart is not null && (e.Button == MouseButtons.Middle || e.Button == MouseButtons.Left))
        {
            panStart = null;
            Capture = false;
            UpdateCursor(e.Location);
            return;
        }
        if (e.Button == MouseButtons.Left && transformStart is PointF start && selection >= 0)
        {
            Annotation updated = Transform(marks[selection], start, ToImage(e.Location, marks[selection].Kind), Constrained);
            transformStart = null;
            transformPreview = null;
            Capture = false;
            if (updated != marks[selection] && IsDrawable(updated))
                ChangeSelected(updated);
            else
                Invalidate();
            return;
        }
        if (e.Button != MouseButtons.Left || draft is not Annotation mark)
            return;

        draft = null;
        Capture = false;
        PointF end = ToImage(e.Location, mark.Kind);
        bool constrain = Constrained;
        mark = mark with { End = constrain ? Constrain(mark.Kind, mark.Start, end) : end };
        if (mark.Kind == AnnotationKind.Crop)
        {
            Rectangle bounds = Rectangle.Intersect(crop, Rectangle.Truncate(BoundsBetween(mark)));
            if (bounds.Width >= 2 && bounds.Height >= 2 && bounds != crop)
                Commit(new Edit(-1, null, null, crop, bounds));
            else
                Invalidate();
            return;
        }
        if (mark.Kind is AnnotationKind.Pen or AnnotationKind.Highlight)
        {
            if (constrain)
            {
                stroke.Clear();
                stroke.Add(mark.Start);
            }
            if (stroke.Count == 0 || stroke[^1] != mark.End)
                stroke.Add(mark.End);
            mark = mark with { Stroke = stroke.ToArray() };
            stroke.Clear();
        }
        if (IsDrawable(mark))
        {
            if (mark.Kind is AnnotationKind.Mosaic or AnnotationKind.Erase or AnnotationKind.Blur)
                kind = AnnotationKind.Select;
            AddMark(mark);
            UpdateCursor(e.Location);
        }
        else
            Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((ModifierKeys & Keys.Control) != 0)
        {
            if (e.Delta > 0) ZoomIn(e.Location);
            else if (e.Delta < 0) ZoomOut(e.Location);
            return;
        }
        int step = (int)Math.Round(e.Delta / 120f * (Tall ? Math.Max(Px(56), Height / 6) : Px(56)));
        Point moved = (ModifierKeys & Keys.Shift) != 0 ? new Point(pan.X + step, pan.Y) : new Point(pan.X, pan.Y + step);
        moved = ClampPan(moved);
        if (moved != pan)
        {
            pan = moved;
            topPinned = false;
            Invalidate();
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && (panStart is not null || transformStart is not null))
        {
            panStart = null;
            transformStart = null;
            transformPreview = null;
            Invalidate();
        }
        if (!Capture && draft is not null)
        {
            draft = null;
            stroke.Clear();
            Invalidate();
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        // A minimised window lays its controls out at zero size; keep the view as it was for when it comes back.
        if (Width <= 0 || Height <= 0)
            return;
        if (topPinned && Fitting)
            pan = RestingPan();
        else if (Fitting && Tall && viewSize.Width > 0)
        {
            // The scale follows the width, so keep the part of the page that was at the top of the view there.
            float before = Math.Min(1f, (float)Math.Max(1, viewSize.Width - ViewMargin * 2) / crop.Width);
            float top = -((viewSize.Height - (int)Math.Round(crop.Height * before)) / 2 + pan.Y) / before;
            int height = (int)Math.Round(crop.Height * FitScale);
            pan = ClampPan(new Point(pan.X, (int)Math.Round(-top * FitScale) - (Height - height) / 2));
        }
        else
            pan = ClampPan(pan);
        viewSize = Size;
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool Constrained => (ModifierKeys & Keys.Shift) != 0;

    private int Px(int logical) => LogicalToDeviceUnits(logical);

    private int ViewMargin => Px(16);

    /// <summary>True for an image more than twice as tall as it is wide: fitting shows it at the width of the view.</summary>
    private bool Tall => ImageViewport.IsTall(crop.Size);

    private float FitScale => Math.Min(1f, Tall ? (float)Math.Max(1, Width - ViewMargin * 2) / crop.Width
        : Math.Min((float)Math.Max(1, Width - ViewMargin * 2) / crop.Width, (float)Math.Max(1, Height - ViewMargin * 2) / crop.Height));

    /// <summary>Where fitting leaves the image: centred, or a tall one at its top.</summary>
    private Point RestingPan() => Fitting && Tall ? new Point(0, PanLimit().Height) : Point.Empty;

    private Rectangle ImageBounds()
    {
        float scale = ViewScale;
        int width = Math.Max(1, (int)Math.Round(crop.Width * scale));
        int height = Math.Max(1, (int)Math.Round(crop.Height * scale));
        return new Rectangle((Width - width) / 2 + pan.X, (Height - height) / 2 + pan.Y, width, height);
    }

    private Size PanLimit()
    {
        float scale = ViewScale;
        int width = (int)Math.Round(crop.Width * scale);
        int height = (int)Math.Round(crop.Height * scale);
        return new Size(Math.Max(0, (width - Width) / 2 + ViewMargin), Math.Max(0, (height - Height) / 2 + ViewMargin));
    }

    private Point ClampPan(Point value)
    {
        Size limit = PanLimit();
        return new Point(Math.Clamp(value.X, -limit.Width, limit.Width), Math.Clamp(value.Y, -limit.Height, limit.Height));
    }

    private void ZoomTo(float value, Point? anchor = null)
    {
        value = Math.Clamp(value, MinimumZoom, MaximumZoom);
        Point focus = anchor ?? new Point(Width / 2, Height / 2);
        Rectangle before = ImageBounds();
        float scale = ViewScale;
        float imageX = (focus.X - before.X) / scale;
        float imageY = (focus.Y - before.Y) / scale;
        zoom = value;
        int width = Math.Max(1, (int)Math.Round(crop.Width * value));
        int height = Math.Max(1, (int)Math.Round(crop.Height * value));
        pan = ClampPan(new Point(focus.X - (int)Math.Round(imageX * value) - (Width - width) / 2,
            focus.Y - (int)Math.Round(imageY * value) - (Height - height) / 2));
        OnViewChanged();
    }

    private void OnViewChanged()
    {
        Invalidate();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// True for marks drawn with GDI+'s default pixel offset, where a whole number is the middle of an image pixel.
    /// Areas and the crop count whole pixels from their edges instead.
    /// </summary>
    private static bool OnPixelCentres(AnnotationKind kind) => kind is not (AnnotationKind.Mosaic or AnnotationKind.Erase
        or AnnotationKind.Blur or AnnotationKind.Crop);

    /// <summary>The image position that a mark of this kind takes from a screen pixel.</summary>
    private PointF ToImage(Point point, AnnotationKind kind, bool clamp = true)
    {
        Rectangle bounds = ImageBounds();
        // A shape goes under the middle of the screen pixel pointed at, so it is saved where it was drawn at any zoom.
        float half = OnPixelCentres(kind) ? .5f : 0;
        float x = (float)(point.X - bounds.Left) * crop.Width / bounds.Width + half * ((float)crop.Width / bounds.Width - 1);
        float y = (float)(point.Y - bounds.Top) * crop.Height / bounds.Height + half * ((float)crop.Height / bounds.Height - 1);
        if (kind == AnnotationKind.Crop)
        {
            // A crop keeps whole pixels: each end snaps to the nearest pixel edge, the far edges included.
            return new PointF(crop.X + Math.Clamp(MathF.Round(x, MidpointRounding.AwayFromZero), 0, crop.Width),
                crop.Y + Math.Clamp(MathF.Round(y, MidpointRounding.AwayFromZero), 0, crop.Height));
        }
        return clamp ? new PointF(crop.X + Math.Clamp(x, 0, crop.Width - 1), crop.Y + Math.Clamp(y, 0, crop.Height - 1))
            : new PointF(crop.X + x, crop.Y + y);
    }

    /// <summary>Where a position of a mark of this kind shows on screen; the reverse of <see cref="ToImage"/>.</summary>
    private PointF ToView(PointF point, AnnotationKind kind)
    {
        Rectangle bounds = ImageBounds();
        float half = OnPixelCentres(kind) ? .5f : 0;
        return new PointF(
            bounds.X + (point.X - crop.X) * bounds.Width / crop.Width + half * ((float)bounds.Width / crop.Width - 1),
            bounds.Y + (point.Y - crop.Y) * bounds.Height / crop.Height + half * ((float)bounds.Height / crop.Height - 1));
    }

    private RectangleF ToView(RectangleF area, AnnotationKind kind)
    {
        PointF a = ToView(area.Location, kind);
        PointF b = ToView(new PointF(area.Right, area.Bottom), kind);
        return RectangleF.FromLTRB(a.X, a.Y, b.X, b.Y);
    }

    private void UpdateCursor(Point location)
    {
        if (!IsHandleCreated)
            return;
        if (panMode || panStart is not null)
        {
            Cursor = Cursors.SizeAll;
            return;
        }
        if (Kind != AnnotationKind.Select)
        {
            Cursor = Kind == AnnotationKind.Text ? Cursors.IBeam : Cursors.Cross;
            return;
        }
        Grip over = transformStart is not null ? grip : GripAt(location);
        if (over == Grip.None && MarkAt(location) >= 0)
            over = Grip.Move;
        Cursor = over switch
        {
            Grip.TopLeft or Grip.BottomRight => Cursors.SizeNWSE,
            Grip.TopRight or Grip.BottomLeft => Cursors.SizeNESW,
            Grip.Start or Grip.End => Cursors.Hand,
            Grip.Move => Cursors.SizeAll,
            _ => Cursors.Default
        };
    }

    private void AddMark(Annotation mark) => Commit(new Edit(marks.Count, null, mark, crop, crop));

    private void ChangeSelected(Annotation mark) => Commit(new Edit(selection, marks[selection], mark, crop, crop));

    private void Commit(Edit change)
    {
        change = change with { Revision = ++nextRevision };
        undo.Push(change);
        redo.Clear();
        ApplyEdit(change, forward: true);
    }

    private void ApplyEdit(Edit change, bool forward)
    {
        hover = -1;
        if (change.Index < 0)
        {
            crop = forward ? change.AfterCrop : change.BeforeCrop;
            topPinned = true;
            pan = RestingPan();
            selection = -1;
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            Annotation? old = forward ? change.Before : change.After;
            Annotation? next = forward ? change.After : change.Before;
            if (next is not Annotation mark)
                marks.RemoveAt(change.Index);
            else if (old is null)
                marks.Insert(change.Index, mark);
            else
                marks[change.Index] = mark;
            selection = next is null ? -1 : change.Index;
        }
        UpdateMarks();
    }

    private void UpdateMarks()
    {
        Invalidate();
        MarksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <param name="onScreen">True for the editor view, which also shows the drag in progress; false for the saved picture.</param>
    private void DrawMarks(Graphics target, bool onScreen)
    {
        target.SmoothingMode = SmoothingMode.AntiAlias;
        Annotation Shown(int i) =>
            onScreen && i == selection && transformPreview is Annotation previewMark ? previewMark : marks[i];
        // A mosaic or blur reads the original picture, so it needs every erased area, wherever that sits in the list.
        blursDrawn.Clear();
        List<Annotation> erased = Enumerable.Range(0, marks.Count).Select(Shown)
            .Where(mark => mark.Kind == AnnotationKind.Erase).ToList();
        if (onScreen && draft is { Kind: AnnotationKind.Erase } pending && IsDrawable(pending))
            erased.Add(pending);
        // The view shows the picture with pixel edges on whole numbers. Shapes are saved with pixel centres there,
        // so over the view they move by half an image pixel to sit where the saved picture will have them.
        void Placed(AnnotationKind kind, Action draw)
        {
            if (!onScreen || !OnPixelCentres(kind))
            {
                draw();
                return;
            }
            GraphicsState state = target.Save();
            target.PixelOffsetMode = PixelOffsetMode.Half;
            target.TranslateTransform(.5f, .5f);
            draw();
            target.Restore(state);
        }
        for (int i = 0; i < marks.Count; i++)
        {
            Annotation mark = Shown(i);
            Placed(mark.Kind, () => DrawMark(target, mark, erased));
        }
        if (onScreen && draft is Annotation preview)
        {
            if (preview.Kind is AnnotationKind.Pen or AnnotationKind.Highlight)
                Placed(preview.Kind, () => DrawStroke(target, preview with { Stroke = stroke.ToArray() }));
            else if (preview.Kind != AnnotationKind.Crop && IsDrawable(preview))
                Placed(preview.Kind, () => DrawMark(target, preview, erased));
        }
        foreach (BlurKey stale in blurs.Keys.Where(key => !blursDrawn.Contains(key)).ToArray())
        {
            blurs[stale].Dispose();
            blurs.Remove(stale);
        }
    }

    /// <summary>Selection handles, hover outlines and the crop preview, drawn in screen pixels so they stay crisp at any zoom.</summary>
    private void DrawChrome(Graphics g, Rectangle bounds)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (draft is Annotation { Kind: AnnotationKind.Crop } cropDraft && IsDrawable(cropDraft))
        {
            RectangleF area = ToView(RectangleF.Intersect(BoundsBetween(cropDraft), crop), AnnotationKind.Crop);
            using (var outside = new Region(bounds))
            {
                outside.Exclude(area);
                using var shade = new SolidBrush(Color.FromArgb(150, 0, 0, 0));
                g.FillRegion(shade, outside);
            }
            using (var outline = new Pen(Appearance.Accent, Px(2)))
                g.DrawRectangle(outline, area.X, area.Y, area.Width, area.Height);
            using (var third = new Pen(Color.FromArgb(90, 255, 255, 255)))
            {
                for (int i = 1; i < 3; i++)
                {
                    g.DrawLine(third, area.X + area.Width * i / 3, area.Y, area.X + area.Width * i / 3, area.Bottom);
                    g.DrawLine(third, area.X, area.Y + area.Height * i / 3, area.Right, area.Y + area.Height * i / 3);
                }
            }
            Rectangle measured = Rectangle.Intersect(crop, Rectangle.Truncate(BoundsBetween(cropDraft)));
            DrawLabel(g, $"{measured.Width} × {measured.Height}", new PointF(area.X, area.Y), bounds);
        }

        if (Kind != AnnotationKind.Select)
            return;
        if (hover >= 0 && hover != selection && hover < marks.Count && transformStart is null)
        {
            RectangleF area = RectangleF.Inflate(ToView(MarkBounds(marks[hover]), marks[hover].Kind), Px(3), Px(3));
            using var outline = new Pen(Color.FromArgb(150, Appearance.Accent), 1f);
            g.DrawRectangle(outline, area.X, area.Y, area.Width, area.Height);
        }
        if (selection < 0 || selection >= marks.Count)
            return;
        Annotation selected = transformPreview ?? marks[selection];
        if (selected.Kind is not (AnnotationKind.Arrow or AnnotationKind.Line))
        {
            RectangleF area = RectangleF.Inflate(ToView(MarkBounds(selected), selected.Kind), Px(4), Px(4));
            using var outline = new Pen(Appearance.Accent, Px(1)) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(outline, area.X, area.Y, area.Width, area.Height);
        }
        int size = Px(9);
        using var ring = new Pen(Appearance.Accent, Px(2));
        foreach ((_, PointF point) in Handles(selected))
        {
            PointF at = ToView(point, selected.Kind);
            var handle = new RectangleF(at.X - size / 2f, at.Y - size / 2f, size, size);
            g.FillEllipse(Brushes.White, handle);
            g.DrawEllipse(ring, handle);
        }
    }

    private void DrawLabel(Graphics g, string text, PointF corner, Rectangle bounds)
    {
        Font font = Appearance.For(this, Appearance.UiFont(8.25f, FontStyle.Bold));
        Size measured = TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        var pill = new Rectangle(0, 0, measured.Width + Px(14), measured.Height + Px(8));
        pill.X = (int)Math.Clamp(corner.X, bounds.Left, Math.Max(bounds.Left, bounds.Right - pill.Width));
        pill.Y = (int)(corner.Y - pill.Height - Px(6) >= bounds.Top ? corner.Y - pill.Height - Px(6) : corner.Y + Px(6));
        Appearance.PaintFrame(g, pill, Px(6), Appearance.Overlay, Appearance.Outline);
        TextRenderer.DrawText(g, text, font, new Point(pill.X + Px(7), pill.Y + Px(4)), Appearance.Foreground,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    private float WidthOf(Annotation mark) => mark.Kind == AnnotationKind.Highlight ? strokeWidth * 4 * mark.Weight : strokeWidth * mark.Weight;

    /// <summary>The thin outline drawn around a mark so it stays visible on any background.</summary>
    private static Color Halo(Color color) => color.GetBrightness() < .25f ? Color.FromArgb(236, 242, 249) : Appearance.Charcoal;

    private void DrawMark(Graphics target, Annotation mark, List<Annotation> erased)
    {
        switch (mark.Kind)
        {
            case AnnotationKind.Number:
            {
                RectangleF badge = MarkBounds(mark);
                Color ink = mark.Color.GetBrightness() < .45f ? Color.White : Appearance.Charcoal;
                using var fill = new SolidBrush(mark.Color);
                using var edge = new Pen(Appearance.Charcoal, Math.Clamp(badge.Height / 16, 1, 2));
                using var text = new SolidBrush(ink);
                float size = badge.Height * (mark.Text.Length <= 2 ? .62f : 1.25f / mark.Text.Length);
                using var font = new Font(textFamily, size, FontStyle.Bold, GraphicsUnit.Pixel);
                using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                target.FillEllipse(fill, badge);
                target.DrawEllipse(edge, badge);
                target.DrawString(mark.Text, font, text, badge, format);
                return;
            }
            case AnnotationKind.Pen or AnnotationKind.Highlight:
                DrawStroke(target, mark);
                return;
            case AnnotationKind.Mosaic:
                DrawMosaic(target, mark, erased);
                return;
            case AnnotationKind.Erase:
                DrawErase(target, mark);
                return;
            case AnnotationKind.Blur:
                DrawBlur(target, mark, erased);
                return;
            case AnnotationKind.Text:
            {
                using var path = new GraphicsPath();
                AddTextPath(path, mark.Text, mark.Start, mark.TextScale);
                using var edge = new Pen(Halo(mark.Color), Math.Max(2, strokeWidth * .75f * mark.TextScale)) { LineJoin = LineJoin.Round };
                using var fill = new SolidBrush(mark.Color);
                target.DrawPath(edge, path);
                target.FillPath(fill, path);
                return;
            }
        }

        float width = WidthOf(mark);
        int border = 100;
        using var shape = new GraphicsPath();
        if (mark.Kind is AnnotationKind.Arrow or AnnotationKind.Line)
        {
            shape.AddLine(mark.Start, mark.End);
            float dx = mark.End.X - mark.Start.X;
            float dy = mark.End.Y - mark.Start.Y;
            float length = MathF.Sqrt(dx * dx + dy * dy);
            if (mark.Kind == AnnotationKind.Arrow && length > 0)
            {
                float head = Math.Min(length * .4f, width * 5);
                var basePoint = new PointF(mark.End.X - dx / length * head, mark.End.Y - dy / length * head);
                var wing = new PointF(-dy / length * head * .55f, dx / length * head * .55f);
                shape.StartFigure();
                shape.AddLines([new PointF(basePoint.X + wing.X, basePoint.Y + wing.Y), mark.End,
                    new PointF(basePoint.X - wing.X, basePoint.Y - wing.Y)]);
            }
        }
        else
        {
            var bounds = BoundsBetween(mark);
            border = mark.Border;
            if (mark.Fill is Color fill)
            {
                RectangleF area = MarkStyle.FillBounds(bounds, border, width);
                using var brush = new SolidBrush(Color.FromArgb(MarkStyle.Alpha(mark.FillOpacity), fill));
                if (mark.Kind == AnnotationKind.Rectangle)
                    target.FillRectangle(brush, area);
                else
                    target.FillEllipse(brush, area);
            }
            if (mark.Kind == AnnotationKind.Rectangle)
                shape.AddRectangle(bounds);
            else
                shape.AddEllipse(bounds);
        }

        if (border <= 0)
            return;
        if (border < 100)
        {
            // No halo here: an opaque one would show through the translucent line.
            using var faded = CreatePen(Color.FromArgb(MarkStyle.Alpha(border), mark.Color), width);
            target.DrawPath(faded, shape);
            return;
        }
        using var shadow = CreatePen(Halo(mark.Color), width + 2);
        using var outline = CreatePen(mark.Color, width);
        target.DrawPath(shadow, shape);
        target.DrawPath(outline, shape);
    }

    /// <summary>The whole image pixels an area mark touches; it has no size when the mark lies outside the image.</summary>
    private Rectangle PixelBounds(Annotation mark)
    {
        RectangleF measured = BoundsBetween(mark);
        return Rectangle.Intersect(new Rectangle(Point.Empty, source.Size),
            Rectangle.FromLTRB((int)MathF.Floor(measured.Left), (int)MathF.Floor(measured.Top),
                (int)MathF.Floor(measured.Right) + 1, (int)MathF.Floor(measured.Bottom) + 1));
    }

    private void DrawErase(Graphics target, Annotation mark)
    {
        Rectangle bounds = PixelBounds(mark);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        using var brush = new SolidBrush(Color.FromArgb(255, mark.Fill ?? SurroundingColor(bounds)));
        GraphicsState state = target.Save();
        target.SmoothingMode = SmoothingMode.None;
        target.PixelOffsetMode = PixelOffsetMode.Half;
        target.FillRectangle(brush, bounds);
        target.Restore(state);
    }

    private Color SurroundingColor(Rectangle area)
    {
        // Cropped-away pixels are no longer in the picture, so the colour comes from inside the crop only.
        if (!surroundings.TryGetValue((area, crop), out Color color))
        {
            // Dragging an area asks for a new rectangle at every step, so the cache is kept small.
            if (surroundings.Count >= 256)
                surroundings.Clear();
            surroundings[(area, crop)] = color = MarkStyle.Surrounding(source, area, crop);
        }
        return color;
    }

    private void DrawMosaic(Graphics target, Annotation mark, List<Annotation> erased)
    {
        Rectangle bounds = PixelBounds(mark);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        int block = mark.CellSize;
        // Where erased areas reach the mosaic, sample a copy with them filled, so nothing erased shows through.
        // Shrinking the original reads up to a block past the area, so an erased neighbour that near reaches it too.
        Rectangle reach = Rectangle.Inflate(bounds, block, block);
        List<Annotation> covering = erased.FindAll(erase => Rectangle.Intersect(PixelBounds(erase), reach) is { Width: > 0, Height: > 0 });
        using Bitmap? patched = covering.Count == 0 ? null : source.Clone(bounds, PixelFormat.Format24bppRgb);
        if (patched is not null)
        {
            using var copy = Graphics.FromImage(patched);
            copy.TranslateTransform(-bounds.X, -bounds.Y);
            foreach (Annotation erase in covering)
                DrawErase(copy, erase);
        }
        Rectangle sample = patched is null ? bounds : new Rectangle(Point.Empty, bounds.Size);

        using var tiles = new Bitmap((bounds.Width + block - 1) / block, (bounds.Height + block - 1) / block,
            PixelFormat.Format24bppRgb);
        var tileBounds = new Rectangle(Point.Empty, tiles.Size);
        using (var sampler = Graphics.FromImage(tiles))
        {
            sampler.InterpolationMode = InterpolationMode.HighQualityBilinear;
            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            sampler.DrawImage(patched ?? source, tileBounds, sample.X, sample.Y, sample.Width, sample.Height,
                GraphicsUnit.Pixel, attributes);
        }
        GraphicsState state = target.Save();
        target.InterpolationMode = InterpolationMode.NearestNeighbor;
        target.PixelOffsetMode = PixelOffsetMode.Half;
        target.DrawImage(tiles, bounds, tileBounds, GraphicsUnit.Pixel);
        target.Restore(state);
    }

    private void DrawBlur(Graphics target, Annotation mark, List<Annotation> erased)
    {
        Rectangle area = Rectangle.Intersect(PixelBounds(mark), crop);
        if (area.Width <= 0 || area.Height <= 0)
            return;

        // Three passes read three radii past the area. Cropped-away pixels are no longer in the picture.
        int reach = 3 * mark.BlurRadius;
        Rectangle read = Rectangle.Intersect(Rectangle.Inflate(area, reach, reach), crop);
        // Erased areas are filled into the copy that gets blurred, so nothing erased spreads back out.
        List<Annotation> covering = erased.FindAll(erase => PixelBounds(erase).IntersectsWith(read));
        var key = new BlurKey(area, read, mark.BlurRadius, string.Concat(covering.Select(erase =>
            $"{PixelBounds(erase)}{(erase.Fill ?? SurroundingColor(PixelBounds(erase))).ToArgb()};")));
        if (!blurs.TryGetValue(key, out Bitmap? blurred))
        {
            using Bitmap picture = source.Clone(read, PixelFormat.Format24bppRgb);
            using (var copy = Graphics.FromImage(picture))
            {
                copy.TranslateTransform(-read.X, -read.Y);
                foreach (Annotation erase in covering)
                    DrawErase(copy, erase);
            }
            MarkStyle.Blur(picture, mark.BlurRadius);
            blurs[key] = blurred = picture.Clone(new Rectangle(area.X - read.X, area.Y - read.Y, area.Width, area.Height),
                PixelFormat.Format24bppRgb);
        }
        blursDrawn.Add(key);
        GraphicsState state = target.Save();
        target.InterpolationMode = InterpolationMode.NearestNeighbor;
        target.PixelOffsetMode = PixelOffsetMode.Half;
        target.DrawImage(blurred, area, new Rectangle(Point.Empty, area.Size), GraphicsUnit.Pixel);
        target.Restore(state);
    }

    private void DrawStroke(Graphics target, Annotation mark)
    {
        ReadOnlySpan<PointF> points = mark.Stroke;
        if (points.Length == 0)
            return;
        float width = WidthOf(mark);
        if (mark.Kind == AnnotationKind.Highlight)
        {
            Color wash = Color.FromArgb(128, mark.Color);
            if (points.Length == 1)
            {
                using var dab = new SolidBrush(wash);
                target.FillRectangle(dab, points[0].X - width / 2, points[0].Y - width / 2, width, width);
                return;
            }
            using var marker = new Pen(wash, width) { LineJoin = LineJoin.Round, StartCap = LineCap.Square, EndCap = LineCap.Square };
            target.DrawLines(marker, points);
            return;
        }
        if (points.Length == 1)
        {
            PointF at = points[0];
            using var halo = new SolidBrush(Halo(mark.Color));
            using var ink = new SolidBrush(mark.Color);
            target.FillEllipse(halo, at.X - (width + 2) / 2, at.Y - (width + 2) / 2, width + 2, width + 2);
            target.FillEllipse(ink, at.X - width / 2, at.Y - width / 2, width, width);
            return;
        }
        using var shadow = CreatePen(Halo(mark.Color), width + 2);
        using var outline = CreatePen(mark.Color, width);
        target.DrawLines(shadow, points);
        target.DrawLines(outline, points);
    }

    private static Pen CreatePen(Color color, float width) => new(color, width)
    {
        LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round
    };

    private static bool IsDrawable(Annotation mark)
    {
        if (mark.Kind is AnnotationKind.Pen or AnnotationKind.Highlight)
            return mark.Stroke is { Length: > 0 };
        if (mark.Kind is AnnotationKind.Text or AnnotationKind.Number)
            return true;
        float width = Math.Abs(mark.End.X - mark.Start.X);
        float height = Math.Abs(mark.End.Y - mark.Start.Y);
        return mark.Kind is AnnotationKind.Arrow or AnnotationKind.Line ? Math.Max(width, height) >= 2 : width >= 2 && height >= 2;
    }

    private float TextSize(float scale) => Math.Clamp(strokeWidth * 6, 16, 66) * scale;

    private void AddTextPath(GraphicsPath path, string text, PointF origin, float scale)
    {
        using var format = StringFormat.GenericTypographic;
        path.AddString(text, textFamily, (int)FontStyle.Bold, TextSize(scale), origin, format);
    }

    /// <summary>Moves new or edited text left and up just enough to keep it inside the visible (cropped) image.</summary>
    private PointF FitText(string text, PointF origin, float scale)
    {
        using var path = new GraphicsPath();
        AddTextPath(path, text, origin, scale);
        RectangleF bounds = path.GetBounds();
        float dx = bounds.Right > crop.Right - 2 ? -Math.Min(bounds.Right - (crop.Right - 2), Math.Max(0, bounds.Left - crop.Left)) : 0;
        float dy = bounds.Bottom > crop.Bottom - 2 ? -Math.Min(bounds.Bottom - (crop.Bottom - 2), Math.Max(0, bounds.Top - crop.Top)) : 0;
        return new PointF(origin.X + dx, origin.Y + dy);
    }

    private RectangleF MarkBounds(Annotation mark)
    {
        switch (mark.Kind)
        {
            case AnnotationKind.Number:
                float radius = mark.Diameter / 2f;
                return new RectangleF(mark.Start.X - radius, mark.Start.Y - radius, mark.Diameter, mark.Diameter);
            case AnnotationKind.Text:
                using (var path = new GraphicsPath())
                {
                    AddTextPath(path, mark.Text, mark.Start, mark.TextScale);
                    return path.GetBounds();
                }
            case AnnotationKind.Pen or AnnotationKind.Highlight when mark.Stroke is { Length: > 0 } points:
                float half = WidthOf(mark) / 2;
                return RectangleF.FromLTRB(points.Min(point => point.X) - half, points.Min(point => point.Y) - half,
                    points.Max(point => point.X) + half, points.Max(point => point.Y) + half);
            default:
                return BoundsBetween(mark);
        }
    }

    private static RectangleF BoundsBetween(Annotation mark) => RectangleF.FromLTRB(Math.Min(mark.Start.X, mark.End.X),
        Math.Min(mark.Start.Y, mark.End.Y), Math.Max(mark.Start.X, mark.End.X), Math.Max(mark.Start.Y, mark.End.Y));

    private int MarkAt(Point location)
    {
        float tolerance = Px(5) / ViewScale;
        return marks.FindLastIndex(mark => HitTest(mark, ToImage(location, mark.Kind, clamp: false), tolerance));
    }

    private bool HitTest(Annotation mark, PointF at, float tolerance)
    {
        switch (mark.Kind)
        {
            case AnnotationKind.Arrow or AnnotationKind.Line:
                return Distance(at, mark.Start, mark.End) <= tolerance + WidthOf(mark);
            case AnnotationKind.Pen or AnnotationKind.Highlight when mark.Stroke is { Length: > 0 } points:
                float reach = tolerance + WidthOf(mark) / 2;
                if (points.Length == 1)
                    return Distance(at, points[0], points[0]) <= reach;
                for (int i = 1; i < points.Length; i++)
                {
                    if (Distance(at, points[i - 1], points[i]) <= reach)
                        return true;
                }
                return false;
            default:
                return RectangleF.Inflate(MarkBounds(mark), tolerance, tolerance).Contains(at);
        }
    }

    private static float Distance(PointF point, PointF start, PointF end)
    {
        float dx = end.X - start.X, dy = end.Y - start.Y;
        float length = dx * dx + dy * dy;
        float t = length == 0 ? 0 : Math.Clamp(((point.X - start.X) * dx + (point.Y - start.Y) * dy) / length, 0, 1);
        float x = start.X + t * dx - point.X, y = start.Y + t * dy - point.Y;
        return MathF.Sqrt(x * x + y * y);
    }

    private static IEnumerable<(Grip Grip, PointF Point)> Handles(Annotation mark)
    {
        if (mark.Kind is AnnotationKind.Arrow or AnnotationKind.Line)
        {
            yield return (Grip.Start, mark.Start);
            yield return (Grip.End, mark.End);
        }
        else if (mark.Kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse or AnnotationKind.Mosaic or AnnotationKind.Erase
            or AnnotationKind.Blur)
        {
            RectangleF bounds = BoundsBetween(mark);
            yield return (Grip.TopLeft, bounds.Location);
            yield return (Grip.TopRight, new PointF(bounds.Right, bounds.Top));
            yield return (Grip.BottomLeft, new PointF(bounds.Left, bounds.Bottom));
            yield return (Grip.BottomRight, new PointF(bounds.Right, bounds.Bottom));
        }
    }

    private Grip GripAt(Point location)
    {
        if (!CanDelete)
            return Grip.None;
        float tolerance = Px(7) / ViewScale;
        PointF at = ToImage(location, marks[selection].Kind, clamp: false);
        foreach ((Grip handle, PointF point) in Handles(marks[selection]))
        {
            if (Math.Abs(point.X - at.X) <= tolerance && Math.Abs(point.Y - at.Y) <= tolerance)
                return handle;
        }
        return Grip.None;
    }

    private static PointF Constrain(AnnotationKind kind, PointF anchor, PointF point)
    {
        float dx = point.X - anchor.X, dy = point.Y - anchor.Y;
        if (kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse or AnnotationKind.Mosaic or AnnotationKind.Erase
            or AnnotationKind.Blur or AnnotationKind.Crop)
        {
            float size = Math.Max(Math.Abs(dx), Math.Abs(dy));
            return new PointF(anchor.X + (dx < 0 ? -size : size), anchor.Y + (dy < 0 ? -size : size));
        }
        double angle = Math.Round(Math.Atan2(dy, dx) / (Math.PI / 4)) * (Math.PI / 4);
        float length = MathF.Sqrt(dx * dx + dy * dy);
        return new PointF(anchor.X + (float)Math.Cos(angle) * length, anchor.Y + (float)Math.Sin(angle) * length);
    }

    private static Annotation Offset(Annotation mark, SizeF delta) => mark with
    {
        Start = mark.Start + delta, End = mark.End + delta, Stroke = mark.Stroke?.Select(point => point + delta).ToArray()
    };

    private Annotation Transform(Annotation mark, PointF start, PointF end, bool constrain)
    {
        var delta = new SizeF(end.X - start.X, end.Y - start.Y);
        if (delta.IsEmpty)
            return mark;
        switch (grip)
        {
            case Grip.Start or Grip.End:
            {
                PointF fixedEnd = grip == Grip.Start ? mark.End : mark.Start;
                PointF moved = (grip == Grip.Start ? mark.Start : mark.End) + delta;
                if (constrain)
                    moved = Constrain(mark.Kind, fixedEnd, moved);
                return grip == Grip.Start ? mark with { Start = moved } : mark with { End = moved };
            }
            case Grip.TopLeft or Grip.TopRight or Grip.BottomLeft or Grip.BottomRight:
            {
                RectangleF bounds = BoundsBetween(mark);
                bool left = grip is Grip.TopLeft or Grip.BottomLeft;
                bool top = grip is Grip.TopLeft or Grip.TopRight;
                var anchor = new PointF(left ? bounds.Right : bounds.Left, top ? bounds.Bottom : bounds.Top);
                var moved = new PointF((left ? bounds.Left : bounds.Right) + delta.Width, (top ? bounds.Top : bounds.Bottom) + delta.Height);
                if (constrain)
                    moved = Constrain(mark.Kind, anchor, moved);
                return mark with { Start = anchor, End = moved };
            }
            default:
                return Offset(mark, delta);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            textFamily.Dispose();
            foreach (Bitmap blurred in blurs.Values)
                blurred.Dispose();
            blurs.Clear();
        }
        base.Dispose(disposing);
    }

    private enum Grip { None, Move, Start, End, TopLeft, TopRight, BottomLeft, BottomRight }

    private readonly record struct BlurKey(Rectangle Area, Rectangle Read, int Radius, string Erased);

    private readonly record struct Annotation(AnnotationKind Kind, PointF Start, PointF End, Color Color, string Text,
        PointF[]? Stroke = null, int Diameter = DefaultNumberDiameter, int CellSize = DefaultMosaicCellSize,
        float Weight = 1f, float TextScale = 1f, int Border = 100, Color? Fill = null, int FillOpacity = MarkStyle.DefaultFillOpacity,
        int BlurRadius = DefaultBlurRadius);
    private readonly record struct Edit(int Index, Annotation? Before, Annotation? After, Rectangle BeforeCrop, Rectangle AfterCrop, int Revision = 0);
}
