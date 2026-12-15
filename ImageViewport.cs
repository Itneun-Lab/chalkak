using System.Drawing.Drawing2D;

namespace Chalkak;

internal sealed class ImageViewport : Control
{
    private readonly EventHandler frameChanged;
    private Image? image;
    private float? zoom;
    private PointF pan;
    private Point? dragStart;
    private PointF panStart;
    private bool movingWindow;
    private bool atTop;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action<Point>? MoveWindow { get; init; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Point, bool>? PassThroughEdge { get; init; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action<int>? ControlWheel { get; init; }
    /// <summary>
    /// Shows an image much taller than the view, such as a scrolling capture, at the width of the view from its top,
    /// and scrolls it with the wheel instead of zooming.
    /// </summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool ScrollsTall { get; init; }

    /// <summary>True when the image is shown at the width of the view and scrolls up and down.</summary>
    public bool Scrolling => ScrollsTall && image is not null && IsTall(image.Size) && WidthScale >= FitScale * 1.6f;

    /// <summary>True for an image more than twice as tall as it is wide.</summary>
    public static bool IsTall(Size size) => size.Height > size.Width * 2;

    public ImageViewport()
    {
        SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick | ControlStyles.Selectable, true);
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Appearance.Canvas;
        AccessibleName = "이미지 보기";
        AccessibleDescription = "휠로 확대, 드래그로 이동, 두 번 클릭해서 창에 맞춤";
        frameChanged = (_, _) =>
        {
            if (IsHandleCreated && !IsDisposed)
            {
                try { BeginInvoke((Action)Invalidate); }
                catch (InvalidOperationException) when (!IsHandleCreated || IsDisposed) { }
            }
        };
    }

    public void SetImage(Image? replacement)
    {
        if (image is not null)
        {
            ImageAnimator.StopAnimate(image, frameChanged);
            image.Dispose();
        }
        image = replacement;
        if (replacement is not null)
            ImageAnimator.Animate(replacement, frameChanged);
        Fit();
    }

    private float FitScale => image is null ? 1f : Math.Min((float)Math.Max(1, Width) / image.Width, (float)Math.Max(1, Height) / image.Height);
    private float WidthScale => image is null ? 1f : Math.Min((float)Math.Max(1, Width) / image.Width, Math.Max(1f, FitScale));
    private float ScaleToDraw => Scrolling ? WidthScale : Math.Clamp(zoom ?? FitScale, FitScale, FitScale * 8f);
    private bool CanPan => ScaleToDraw > FitScale + .001f;
    private PointF ViewCenter => new(Width / 2f, Height / 2f);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (image is null)
            return;
        ImageAnimator.UpdateFrames(image);
        float scale = ScaleToDraw;
        float width = image.Width * scale;
        float height = image.Height * scale;
        PointF center = ViewCenter;
        e.Graphics.InterpolationMode = scale < 1f ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        e.Graphics.DrawImage(image, new RectangleF(center.X + pan.X - width / 2, center.Y + pan.Y - height / 2, width, height),
            new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel);
    }

    protected override void WndProc(ref Message message)
    {
        const int hitMessage = 0x0084;
        if (message.Msg == hitMessage && PassThroughEdge is { } passThrough)
        {
            var point = PointToClient(new Point(unchecked((short)(long)message.LParam), unchecked((short)((long)message.LParam >> 16))));
            if (passThrough(point))
            {
                message.Result = new IntPtr(-1); // HTTRANSPARENT: let the window frame resize
                return;
            }
        }
        base.WndProc(ref message);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (ControlWheel is not null && (ModifierKeys & Keys.Control) != 0)
        {
            ControlWheel(e.Delta);
            return;
        }
        if (e.Delta == 0 || dragStart is not null || image is null)
            return;
        if (Scrolling)
        {
            atTop = false;
            pan = new PointF(pan.X, pan.Y + e.Delta * Math.Max(40, Height / 6) / 120f);
            UpdateView();
            return;
        }
        float previous = ScaleToDraw;
        float next = Math.Clamp(previous * MathF.Pow(1.2f, e.Delta / 120f), FitScale, FitScale * 8f);
        PointF center = ViewCenter;
        pan = new PointF(e.X - center.X - (e.X - center.X - pan.X) * next / previous,
            e.Y - center.Y - (e.Y - center.Y - pan.Y) * next / previous);
        zoom = next > FitScale ? next : null;
        UpdateView();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button is not (MouseButtons.Left or MouseButtons.Middle) || e.Clicks > 1)
            return;
        Focus();
        movingWindow = MoveWindow is not null && (e.Button == MouseButtons.Middle || !CanPan);
        dragStart = MousePosition;
        panStart = pan;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragStart is not Point start)
            return;
        Point current = MousePosition;
        int x = current.X - start.X;
        int y = current.Y - start.Y;
        if (movingWindow)
        {
            MoveWindow?.Invoke(new Point(x, y));
            dragStart = current;
        }
        else
        {
            atTop = false;
            pan = new PointF(panStart.X + x, panStart.Y + y);
            UpdateView();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button is MouseButtons.Left or MouseButtons.Middle)
        {
            dragStart = null;
            Capture = false;
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture)
            dragStart = null;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left)
            Fit();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateView();
    }

    /// <summary>Shows the whole image, or the top of a tall one at the width of the view.</summary>
    public void Fit()
    {
        zoom = null;
        pan = PointF.Empty;
        atTop = true;
        UpdateView();
    }

    private void UpdateView()
    {
        // At zero size (a minimised window) there is nothing to fit; keep the position for when it comes back.
        if (image is null || Width <= 0 || Height <= 0)
            return;
        float x = Math.Max(0, (image.Width * ScaleToDraw - Width) / 2);
        float y = Math.Max(0, (image.Height * ScaleToDraw - Height) / 2);
        if (atTop && Scrolling)
            pan = new PointF(0, y);
        pan = new PointF(Math.Clamp(pan.X, -x, x), Math.Clamp(pan.Y, -y, y));
        Cursor = CanPan ? Cursors.Hand : MoveWindow is not null ? Cursors.SizeAll : Cursors.Default;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            SetImage(null);
        base.Dispose(disposing);
    }
}
