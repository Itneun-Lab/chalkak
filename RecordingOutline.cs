using System.Runtime.InteropServices;

namespace Chalkak;

internal sealed class RecordingOutline : Form
{
    private const int ExcludeFromCapture = 0x11;
    private const int Thickness = 3;
    private readonly Rectangle area;
    private readonly Color color;
    private readonly System.Windows.Forms.Timer flash = new() { Interval = 180 };

    public RecordingOutline(Rectangle area, Color? color = null)
    {
        this.area = area;
        this.color = color ?? Color.FromArgb(255, 104, 121);
        flash.Tick += (_, _) =>
        {
            flash.Stop();
            BackColor = this.color;
        };
        Rectangle outer = Rectangle.Inflate(area, Thickness, Thickness);
        Text = "찰칵 · 녹화 영역";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = this.color;
        Opacity = 0.99;
        Bounds = outer;

        bool exclude = TryExcludeFromCapture(Handle);
        int inset = exclude ? Thickness + 1 : Thickness;
        var outline = new Region(new Rectangle(Point.Empty, outer.Size));
        var hole = Rectangle.Inflate(new Rectangle(Point.Empty, outer.Size), -inset, -inset);
        if (hole.Width > 0 && hole.Height > 0)
            outline.Exclude(hole);
        Region = outline;
    }

    protected override bool ShowWithoutActivation => true;

    /// <summary>Lights the outline up for a moment, to show that a shot was just taken.</summary>
    public void Flash()
    {
        BackColor = Color.White;
        flash.Stop();
        flash.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            flash.Dispose();
        base.Dispose(disposing);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x080000a0; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
            return parameters;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Bounds = Rectangle.Inflate(area, Thickness, Thickness);
    }

    internal static bool TryExcludeFromCapture(IntPtr window) => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) &&
        SetWindowDisplayAffinity(window, ExcludeFromCapture);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
}
