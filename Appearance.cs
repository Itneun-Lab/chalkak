using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Chalkak;

internal enum ButtonTone { Secondary, Primary, Ghost, Danger }

internal static class Appearance
{
    // Brand colour. The app icon, tray selection and the annotation palette share this exact value.
    public static readonly Color Accent = Color.FromArgb(127, 212, 255);
    public static readonly Color AccentHover = Color.FromArgb(166, 227, 255);
    public static readonly Color AccentPressed = Color.FromArgb(104, 192, 240);
    public static readonly Color AccentTint = Color.FromArgb(31, 53, 69);

    // Layered surfaces, darkest first.
    public static readonly Color Canvas = Color.FromArgb(11, 13, 17);
    public static readonly Color Background = Color.FromArgb(16, 19, 24);
    public static readonly Color Sidebar = Color.FromArgb(21, 25, 31);
    public static readonly Color Card = Color.FromArgb(25, 30, 37);
    public static readonly Color CardHover = Color.FromArgb(32, 38, 47);
    public static readonly Color Surface = Color.FromArgb(36, 42, 52);
    public static readonly Color HoverSurface = Color.FromArgb(47, 55, 67);
    public static readonly Color PressedSurface = Color.FromArgb(56, 65, 79);
    public static readonly Color Overlay = Color.FromArgb(24, 28, 35);

    public static readonly Color Outline = Color.FromArgb(58, 68, 82);
    public static readonly Color Divider = Color.FromArgb(36, 43, 53);

    public static readonly Color Foreground = Color.FromArgb(236, 242, 249);
    public static readonly Color Muted = Color.FromArgb(160, 174, 191);
    public static readonly Color Subtle = Color.FromArgb(114, 127, 144);

    public static readonly Color Danger = Color.FromArgb(255, 120, 136);
    public static readonly Color Recording = Color.FromArgb(255, 126, 143);
    public static readonly Color Success = Color.FromArgb(104, 216, 160);

    // The colour annotations, number badges and the "charcoal" border have always used. Saved images stay identical.
    public static readonly Color Charcoal = Color.FromArgb(19, 23, 29);

    public const string FontName = "Malgun Gothic";
    public const TextFormatFlags ChoiceTextFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
    public const TextFormatFlags LabelFlags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak |
        TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

    private static readonly Dictionary<(float, FontStyle), Font> fonts = [];

    /// <summary>Shared fonts. They live for the whole process, so callers must not dispose them.</summary>
    public static Font UiFont(float size, FontStyle style = FontStyle.Regular)
    {
        if (!fonts.TryGetValue((size, style), out Font? font))
            fonts[(size, style)] = font = new Font(FontName, size, style);
        return font;
    }

    private static readonly int systemDpi = ReadSystemDpi();
    private static readonly Dictionary<(float Size, FontStyle Style, int Dpi), Font> dpiFonts = [];

    private static int ReadSystemDpi()
    {
        using var screen = Graphics.FromHwnd(IntPtr.Zero);
        return (int)Math.Round(screen.DpiY);
    }

    /// <summary>
    /// GDI sizes a font in points for the system DPI. Controls scale their own Font when they move to a monitor with another DPI,
    /// but the shared fonts used for custom painting do not, so this returns the shared font scaled for the control's monitor.
    /// </summary>
    public static Font For(Control control, Font font)
    {
        int dpi = control.DeviceDpi;
        if (dpi == systemDpi)
            return font;
        if (!dpiFonts.TryGetValue((font.Size, font.Style, dpi), out Font? scaled))
            dpiFonts[(font.Size, font.Style, dpi)] = scaled = new Font(font.FontFamily, font.Size * dpi / systemDpi, font.Style);
        return scaled;
    }

    public static Font TitleFont => UiFont(15f, FontStyle.Bold);
    public static Font HeadingFont => UiFont(10.5f, FontStyle.Bold);
    public static Font StrongFont => UiFont(9f, FontStyle.Bold);
    public static Font CaptionFont => UiFont(8.25f);

    public static void Style(Form form)
    {
        form.BackColor = Background;
        form.ForeColor = Foreground;
        form.StartPosition = FormStartPosition.CenterScreen;
        form.ShowIcon = false;
        form.HandleCreated += (_, _) => UseDarkFrame(form.Handle);
    }

    public static void UseDarkFrame(IntPtr window)
    {
        int enabled = 1;
        DwmSetWindowAttribute(window, 20, ref enabled, sizeof(int));
        // Windows 11 draws the caption in the app's surface colour; older builds ignore the attribute.
        int caption = ColorTranslator.ToWin32(Background);
        DwmSetWindowAttribute(window, 35, ref caption, sizeof(int));
    }

    /// <summary>Asks Windows 11 to draw the window's 1px frame in <paramref name="color"/>; false where that is not supported.</summary>
    public static bool SetBorderColor(IntPtr window, Color color)
    {
        int value = ColorTranslator.ToWin32(color);
        try { return DwmSetWindowAttribute(window, 34, ref value, sizeof(int)) == 0; }
        catch (DllNotFoundException) { return false; }
    }

    public static void RoundCorners(IntPtr window, bool small = false)
    {
        int preference = small ? 3 : 2;
        DwmSetWindowAttribute(window, 33, ref preference, sizeof(int));
    }

    public static bool SetWindowTransitionsDisabled(Form form, bool disabled)
    {
        const int transitionsForcedDisabled = 3;
        int value = disabled ? 1 : 0;
        return DwmSetWindowAttribute(form.Handle, transitionsForcedDisabled, ref value, sizeof(int)) == 0;
    }

    public static Button Button(string text, bool primary = false, EditorIcon? icon = null) =>
        Button(text, primary ? ButtonTone.Primary : ButtonTone.Secondary, icon);

    public static Button Button(string text, ButtonTone tone, EditorIcon? icon = null)
    {
        var button = new StyledButton
        {
            Text = text,
            Glyph = icon,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.Flat,
            Padding = new Padding(icon is null ? 10 : 8, 4, 10, 4),
            MinimumSize = new Size(0, 32),
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderSize = 0;
        button.Tone = tone;
        return button;
    }

    public static Button IconButton(string name, EditorIcon icon, bool primary = false)
    {
        var button = new StyledButton
        {
            AccessibleName = name, Glyph = icon, Size = new Size(34, 32),
            FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderSize = 0;
        button.Tone = primary ? ButtonTone.Primary : ButtonTone.Ghost;
        return button;
    }

    /// <summary>Marks a toolbar or navigation button as the current choice.</summary>
    public static void StyleButton(Button button, bool primary)
    {
        if (button is StyledButton styled)
        {
            if (styled.Tone is ButtonTone.Ghost || styled.Selectable)
            {
                styled.Selectable = true;
                styled.Selected = primary;
            }
            else
                styled.Tone = primary ? ButtonTone.Primary : ButtonTone.Secondary;
            return;
        }
        button.BackColor = primary ? Accent : Surface;
        button.ForeColor = primary ? Background : Foreground;
    }

    public static ComboBox Choice(string name, int width) => new StyledChoice(name, width);

    /// <summary>The colour visible behind a control, so custom-painted controls blend into cards and bars.</summary>
    public static Color BackdropOf(Control control)
    {
        for (Control? parent = control.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is ISurface surface)
                return surface.SurfaceColor;
            if (parent.BackColor.A == 255)
                return parent.BackColor;
        }
        return Background;
    }

    public static void PaintFrame(Graphics canvas, Rectangle bounds, int radius, Color color, Color border, float borderWidth = 1f)
    {
        if (bounds.Width <= 2 || bounds.Height <= 2)
            return;
        var smoothing = canvas.SmoothingMode;
        canvas.SmoothingMode = SmoothingMode.AntiAlias;
        var shape = RectangleF.Inflate(bounds, -.5f - (borderWidth - 1) / 2, -.5f - (borderWidth - 1) / 2);
        using var frame = RoundedRectangle(shape, radius);
        using var fill = new SolidBrush(color);
        canvas.FillPath(fill, frame);
        if (border != color && border.A > 0)
        {
            using var edge = new Pen(border, borderWidth);
            canvas.DrawPath(edge, frame);
        }
        canvas.SmoothingMode = smoothing;
    }

    public static void FillRounded(Graphics canvas, RectangleF bounds, float radius, Color color)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        var smoothing = canvas.SmoothingMode;
        canvas.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = RoundedRectangle(bounds, radius);
        using var fill = new SolidBrush(color);
        canvas.FillPath(fill, shape);
        canvas.SmoothingMode = smoothing;
    }

    /// <summary>A soft drop shadow for floating panels that are painted directly onto a screenshot.</summary>
    public static void PaintShadow(Graphics canvas, Rectangle bounds, int radius, int spread)
    {
        var smoothing = canvas.SmoothingMode;
        canvas.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = spread; i > 0; i--)
        {
            using var shape = RoundedRectangle(RectangleF.Inflate(bounds, i, i), radius + i);
            using var brush = new SolidBrush(Color.FromArgb(Math.Max(2, 26 - i * 22 / spread), 0, 0, 0));
            canvas.FillPath(brush, shape);
        }
        canvas.SmoothingMode = smoothing;
    }

    /// <summary>The size <see cref="DrawKeyChip"/> gives a key cap, for laying one out before drawing.</summary>
    public static Size MeasureKeyChip(string text, Font font)
    {
        Size measured = TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding);
        return new Size(measured.Width + Math.Max(5, font.Height / 3) * 2, measured.Height + Math.Max(2, font.Height / 7) * 2);
    }

    public static void DrawKeyChip(Graphics canvas, string text, Font font, Point location, Color fill, Color ink, out Size size)
    {
        Size measured = TextRenderer.MeasureText(canvas, text, font, Size.Empty, TextFormatFlags.NoPadding);
        int padX = Math.Max(5, font.Height / 3);
        int padY = Math.Max(2, font.Height / 7);
        size = new Size(measured.Width + padX * 2, measured.Height + padY * 2);
        var bounds = new Rectangle(location, size);
        FillRounded(canvas, bounds, Math.Max(3, font.Height / 4), fill);
        TextRenderer.DrawText(canvas, text, font, bounds, ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    public static ContextMenuStrip PopupMenu(bool showImages = false) => new KeyboardMenu
    {
        BackColor = Overlay, ForeColor = Foreground, ShowImageMargin = showImages,
        ShowCheckMargin = false, Padding = new Padding(6), Renderer = new MenuRenderer()
    };

    /// <summary>Gives a menu item's submenu the same dark, rounded look as the menu it opens from.</summary>
    public static void StyleDropDown(ToolStripMenuItem item, bool showChecks = false)
    {
        if (item.DropDown is not ToolStripDropDownMenu dropDown)
            return;
        dropDown.Renderer = new MenuRenderer();
        dropDown.BackColor = Overlay;
        dropDown.ForeColor = Foreground;
        dropDown.ShowImageMargin = false;
        dropDown.ShowCheckMargin = showChecks;
        dropDown.Padding = new Padding(6);
        dropDown.Opened += (_, _) => RoundCorners(dropDown.Handle, small: true);
    }

    public static ToolStripMenuItem TrayItem(string label, Action action)
    {
        var item = new ToolStripMenuItem(label, null, (_, _) => action())
        {
            Padding = new Padding(12, 7, 12, 7)
        };
        return item;
    }

    public static GraphicsPath RoundedRectangle(Rectangle bounds, int radius) => RoundedRectangle((RectangleF)bounds, radius);

    public static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return path;
        float diameter = 2 * Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2);
        if (diameter < 2)
        {
            path.AddRectangle(bounds);
            return path;
        }
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Icon CreateIcon(Size size)
    {
        using Stream resource = typeof(Appearance).Assembly.GetManifestResourceStream("Chalkak.Icon")!;
        return new Icon(resource, size);
    }

    public static Color Blend(Color bottom, Color top, float amount) => Color.FromArgb(
        (int)Math.Round(bottom.R + (top.R - bottom.R) * amount),
        (int)Math.Round(bottom.G + (top.G - bottom.G) * amount),
        (int)Math.Round(bottom.B + (top.B - bottom.B) * amount));

    /// <summary>Uses the dark system scroll bars on a scrollable control (Windows 10 1809 and later).</summary>
    public static void DarkScrollBars(Control control)
    {
        void Apply()
        {
            try { SetWindowTheme(control.Handle, "DarkMode_Explorer", null); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        }
        if (control.IsHandleCreated)
            Apply();
        control.HandleCreated += (_, _) => Apply();
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string? application, string? idList);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    internal sealed class StyledButton : Button
    {
        private ButtonTone tone;
        private bool hovered;
        private bool pressed;
        private bool selected;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal EditorIcon? Glyph { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool Selectable { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal Color? InkOverride { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal Color? FillOverride { get; set; }

        public StyledButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Font = UiFont(9f);
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal ButtonTone Tone
        {
            get => tone;
            set
            {
                tone = value;
                BackColor = value switch { ButtonTone.Primary => Accent, ButtonTone.Danger => Recording, ButtonTone.Ghost => Color.Transparent, _ => Surface };
                ForeColor = value is ButtonTone.Primary or ButtonTone.Danger ? Background : Foreground;
                Invalidate();
            }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool Selected
        {
            get => selected;
            set
            {
                if (selected == value)
                    return;
                selected = value;
                AccessibilityNotifyClients(System.Windows.Forms.AccessibleEvents.StateChange, -1);
                Invalidate();
            }
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            if (Glyph is null || string.IsNullOrEmpty(Text))
            {
                Size basic = base.GetPreferredSize(proposedSize);
                basic.Height = Math.Max(basic.Height, LogicalToDeviceUnits(32));
                return basic;
            }
            Size text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int width = Padding.Left + LogicalToDeviceUnits(18) + LogicalToDeviceUnits(6) + text.Width + Padding.Right;
            return new Size(Math.Max(width, MinimumSize.Width), Math.Max(LogicalToDeviceUnits(32), Math.Max(MinimumSize.Height, text.Height + Padding.Vertical)));
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override AccessibleObject CreateAccessibilityInstance() => new SelectableAccessible(this);

        protected override void OnPaint(PaintEventArgs e)
        {
            Color backdrop = BackdropOf(this);
            e.Graphics.Clear(backdrop);
            bool emphasis = tone is ButtonTone.Primary or ButtonTone.Danger;
            Color baseFill = FillOverride ?? (tone switch
            {
                ButtonTone.Primary => Accent,
                ButtonTone.Danger => Recording,
                ButtonTone.Ghost => backdrop,
                _ => Surface
            });
            Color fill;
            if (!Enabled)
                fill = tone == ButtonTone.Ghost ? backdrop : Blend(backdrop, Surface, .55f);
            else if (selected)
                fill = pressed ? AccentPressed : hovered ? AccentHover : Accent;
            else if (emphasis)
                fill = pressed ? Blend(baseFill, Color.Black, .12f) : hovered ? Blend(baseFill, Color.White, .22f) : baseFill;
            else
                fill = pressed ? PressedSurface : hovered ? HoverSurface : baseFill;

            int radius = LogicalToDeviceUnits(6);
            bool focus = Focused && ShowFocusCues && Enabled;
            PaintFrame(e.Graphics, ClientRectangle, radius, fill, focus ? (emphasis || selected ? Foreground : Accent) : fill, focus ? 2f : 1f);

            Color ink = InkOverride is Color custom && !selected && Enabled ? custom
                : !Enabled ? Subtle
                : selected || emphasis ? Background : ForeColor;
            int iconSize = LogicalToDeviceUnits(18);
            if (Glyph is EditorIcon icon && string.IsNullOrEmpty(Text))
                EditorIcons.Draw(e.Graphics, ClientSize, iconSize, ink, icon);
            else if (Glyph is EditorIcon leading)
            {
                Size text = TextRenderer.MeasureText(e.Graphics, Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                int gap = LogicalToDeviceUnits(6);
                int total = iconSize + gap + text.Width;
                int x = Math.Max(Padding.Left, (Width - total) / 2);
                EditorIcons.Draw(e.Graphics, new Rectangle(x, (Height - iconSize) / 2, iconSize, iconSize), ink, leading);
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(x + iconSize + gap, 0, Width - x - iconSize - gap, Height), ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            }
            else
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }

        private sealed class SelectableAccessible(StyledButton owner) : ButtonBaseAccessibleObject(owner)
        {
            public override AccessibleStates State => owner.Selectable && owner.Selected ? base.State | AccessibleStates.Pressed : base.State;
        }
    }

    private sealed class KeyboardMenu : ContextMenuStrip
    {
        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (keyData is not (Keys.Up or Keys.Down or Keys.Home or Keys.End))
                return base.ProcessDialogKey(keyData);

            var commands = Items.OfType<ToolStripMenuItem>().Where(item => item.Available && item.Enabled).ToArray();
            if (commands.Length == 0)
                return true;

            int selected = Array.FindIndex(commands, item => item.Selected);
            int next = keyData switch
            {
                Keys.Home => 0,
                Keys.End => commands.Length - 1,
                Keys.Up => selected <= 0 ? commands.Length - 1 : selected - 1,
                _ => (selected + 1) % commands.Length
            };
            commands[next].Select();
            return true;
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            if (IsHandleCreated)
                RoundCorners(Handle, small: true);
        }
    }

    internal sealed class MenuRenderer : ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Overlay);

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Outline);
            e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || !e.Item.Selected || e.ToolStrip is not { } strip)
                return;

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new SolidBrush(Accent);
            int left = Math.Max(2, (int)Math.Round(4 * strip.DeviceDpi / 96d));
            int visibleWidth = Math.Min(e.Item.Width, strip.ClientSize.Width - e.Item.Bounds.X);
            using var shape = RoundedRectangle(new Rectangle(left, 1, visibleWidth - left * 2, e.Item.Height - 2), left + 2);
            e.Graphics.FillPath(fill, shape);
            e.Graphics.SmoothingMode = SmoothingMode.None;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            bool shortcut = e.Item is ToolStripMenuItem menuItem && e.Text == menuItem.ShortcutKeyDisplayString;
            e.TextColor = !e.Item.Enabled ? Subtle : e.Item.Selected ? Background : shortcut ? Muted : Foreground;
            e.TextRectangle = new Rectangle(e.TextRectangle.X, 0, e.TextRectangle.Width, e.Item.Height);
            e.TextFormat = (e.TextFormat & ~TextFormatFlags.Bottom) | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item is { Selected: true } ? Background : Muted;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var bounds = e.ImageRectangle;
            using var pen = new Pen(e.Item.Selected ? Background : Accent, Math.Max(1.5f, bounds.Height / 9f))
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float x = bounds.Left, y = bounds.Top, w = bounds.Width, h = bounds.Height;
            e.Graphics.DrawLines(pen, new[] { new PointF(x + w * .22f, y + h * .52f), new PointF(x + w * .42f, y + h * .72f), new PointF(x + w * .78f, y + h * .3f) });
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Divider);
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }
    }
}

/// <summary>A container that paints its own fill, so child controls can blend into it.</summary>
internal interface ISurface
{
    Color SurfaceColor { get; }
}
