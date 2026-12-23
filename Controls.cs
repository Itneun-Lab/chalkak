using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Chalkak;

/// <summary>Small factories for consistently styled text.</summary>
internal static class Ui
{
    public static Label Text(string text, Font? font = null, Color? color = null, Padding? margin = null) => new()
    {
        Text = text, AutoSize = true, Font = font ?? Appearance.UiFont(9f), ForeColor = color ?? Appearance.Foreground,
        BackColor = Color.Transparent, Margin = margin ?? Padding.Empty, UseMnemonic = false
    };

    public static Label Muted(string text, Padding? margin = null) =>
        Text(text, Appearance.UiFont(8.75f), Appearance.Muted, margin);

    public static Label Heading(string text, Padding? margin = null) =>
        Text(text, Appearance.HeadingFont, Appearance.Foreground, margin ?? new Padding(0, 0, 0, 8));

    public static Label Overline(string text, Padding? margin = null) =>
        Text(text, Appearance.UiFont(8.25f, FontStyle.Bold), Appearance.Subtle, margin ?? new Padding(2, 0, 0, 6));

    /// <summary>Puts line breaks only between words. GDI otherwise splits Korean words between syllables.</summary>
    public static string BreakAtSpaces(string text, Font font, int width)
    {
        var lines = new List<string>();
        foreach (string paragraph in text.Split('\n'))
        {
            string line = "";
            foreach (string word in paragraph.Split(' '))
            {
                string candidate = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && TextRenderer.MeasureText(candidate, font, Size.Empty, TextFormatFlags.SingleLine).Width > width)
                {
                    lines.Add(line);
                    line = word;
                }
                else
                    line = candidate;
            }
            lines.Add(line);
        }
        return string.Join("\n", lines);
    }

    public static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty, BackColor = Color.Transparent };
        row.Controls.AddRange(controls);
        return row;
    }
}

/// <summary>A rounded panel. Child controls placed on it inherit its fill.</summary>
internal class Card : Panel, ISurface
{
    private Color fill = Appearance.Card;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Fill { get => fill; set { fill = value; BackColor = value; Invalidate(); } }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Border { get; set; } = Appearance.Divider;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radius { get; set; } = 10;
    public Color SurfaceColor => fill;

    public Card()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        BackColor = fill;
        Padding = new Padding(16, 14, 16, 14);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Appearance.BackdropOf(this));
        Appearance.PaintFrame(e.Graphics, ClientRectangle, LogicalToDeviceUnits(Radius), fill, Border);
    }
}

/// <summary>An on/off switch. It stays a CheckBox so assistive technology sees a toggle.</summary>
internal sealed class ToggleSwitch : CheckBox
{
    private bool hovered;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? Description { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool SwitchFirst { get; set; }

    public ToggleSwitch(string text, bool on, string? description = null)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = text;
        Checked = on;
        Description = description;
        Cursor = Cursors.Hand;
        Font = Chalkak.Appearance.UiFont(9f);
        ForeColor = Chalkak.Appearance.Foreground;
        UseMnemonic = false;
        if (description is not null)
            AccessibleDescription = description;
    }

    private Size Track => new(LogicalToDeviceUnits(36), LogicalToDeviceUnits(20));

    public override Size GetPreferredSize(Size proposedSize)
    {
        Size text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        int width = text.Width + Track.Width + LogicalToDeviceUnits(SwitchFirst ? 18 : 30);
        int height = Math.Max(LogicalToDeviceUnits(SwitchFirst ? 28 : 36), text.Height + LogicalToDeviceUnits(8));
        if (!string.IsNullOrEmpty(Description))
        {
            Size detail = TextRenderer.MeasureText(Description, Chalkak.Appearance.For(this, Chalkak.Appearance.CaptionFont), Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            width = Math.Max(width, detail.Width + Track.Width + LogicalToDeviceUnits(24));
            height = Math.Max(height, text.Height + detail.Height + LogicalToDeviceUnits(14));
        }
        return new Size(width, height);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Chalkak.Appearance.BackdropOf(this));
        Size track = Track;
        int trackX = SwitchFirst ? 0 : Width - track.Width - LogicalToDeviceUnits(2);
        var trackBounds = new Rectangle(trackX, (Height - track.Height) / 2, track.Width, track.Height);
        Color ink = Enabled ? ForeColor : Chalkak.Appearance.Subtle;

        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (Focused && ShowFocusCues)
        {
            using var ring = Chalkak.Appearance.RoundedRectangle(RectangleF.Inflate(trackBounds, 3, 3), track.Height / 2f + 3);
            using var focus = new Pen(Chalkak.Appearance.Accent, 1.5f);
            g.DrawPath(focus, ring);
        }
        using (var shape = Chalkak.Appearance.RoundedRectangle(RectangleF.Inflate(trackBounds, -.5f, -.5f), track.Height / 2f))
        {
            Color fill = !Enabled ? Chalkak.Appearance.Surface : Checked ? (hovered ? Chalkak.Appearance.AccentHover : Chalkak.Appearance.Accent) : hovered ? Chalkak.Appearance.HoverSurface : Chalkak.Appearance.Surface;
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, shape);
            if (!Checked)
            {
                using var edge = new Pen(Enabled ? Chalkak.Appearance.Muted : Chalkak.Appearance.Outline, 1.2f);
                g.DrawPath(edge, shape);
            }
        }
        int knob = Checked ? track.Height - LogicalToDeviceUnits(8) : track.Height - LogicalToDeviceUnits(10);
        int knobX = Checked ? trackBounds.Right - knob - (track.Height - knob) / 2 : trackBounds.Left + (track.Height - knob) / 2;
        using (var thumb = new SolidBrush(Checked ? Chalkak.Appearance.Background : Enabled ? Chalkak.Appearance.Muted : Chalkak.Appearance.Outline))
            g.FillEllipse(thumb, knobX, trackBounds.Top + (track.Height - knob) / 2f, knob, knob);

        int textLeft = SwitchFirst ? track.Width + LogicalToDeviceUnits(10) : 0;
        int textRight = SwitchFirst ? Width : trackX - LogicalToDeviceUnits(12);
        var textArea = Rectangle.FromLTRB(textLeft, 0, Math.Max(textLeft, textRight), Height);
        if (string.IsNullOrEmpty(Description))
            TextRenderer.DrawText(g, Text, Font, textArea, ink, Chalkak.Appearance.ChoiceTextFlags);
        else
        {
            Size title = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding);
            Size detail = TextRenderer.MeasureText(g, Description, Chalkak.Appearance.For(this, Chalkak.Appearance.CaptionFont), Size.Empty, TextFormatFlags.NoPadding);
            int gap = LogicalToDeviceUnits(3);
            int top = (Height - title.Height - detail.Height - gap) / 2;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(textArea.Left, top, textArea.Width, title.Height), ink,
                Chalkak.Appearance.ChoiceTextFlags | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, Description, Chalkak.Appearance.For(this, Chalkak.Appearance.CaptionFont), new Rectangle(textArea.Left, top + title.Height + gap, textArea.Width, detail.Height),
                Enabled ? Chalkak.Appearance.Muted : Chalkak.Appearance.Subtle, Chalkak.Appearance.ChoiceTextFlags | TextFormatFlags.NoPadding);
        }
    }
}

/// <summary>A sidebar navigation entry.</summary>
internal sealed class NavButton : Button
{
    private bool hovered;
    private bool selected;
    private readonly EditorIcon glyph;

    public NavButton(string text, EditorIcon glyph)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = text;
        this.glyph = glyph;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        Font = Appearance.UiFont(9.25f);
        Height = 40;
        Margin = new Padding(0, 0, 0, 2);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => selected;
        set { selected = value; AccessibilityNotifyClients(AccessibleEvents.StateChange, -1); Invalidate(); }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override AccessibleObject CreateAccessibilityInstance() => new NavAccessible(this);

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Color backdrop = Appearance.BackdropOf(this);
        g.Clear(backdrop);
        int radius = LogicalToDeviceUnits(8);
        if (selected || hovered)
            Appearance.FillRounded(g, ClientRectangle, radius, selected ? Appearance.AccentTint : Appearance.Blend(backdrop, Appearance.HoverSurface, .7f));
        if (selected)
        {
            int bar = LogicalToDeviceUnits(3);
            int barHeight = Height / 2;
            Appearance.FillRounded(g, new RectangleF(LogicalToDeviceUnits(1), (Height - barHeight) / 2f, bar, barHeight), bar / 2f, Appearance.Accent);
        }
        if (Focused && ShowFocusCues)
            Appearance.PaintFrame(g, ClientRectangle, radius, Color.Transparent, Appearance.Accent, 1.5f);
        int icon = LogicalToDeviceUnits(18);
        int left = LogicalToDeviceUnits(14);
        Color ink = selected ? Appearance.Accent : hovered ? Appearance.Foreground : Appearance.Muted;
        EditorIcons.Draw(g, new Rectangle(left, (Height - icon) / 2, icon, icon), ink, glyph);
        TextRenderer.DrawText(g, Text, selected ? Appearance.For(this, Appearance.UiFont(9.25f, FontStyle.Bold)) : Font,
            Rectangle.FromLTRB(left + icon + LogicalToDeviceUnits(12), 0, Width - LogicalToDeviceUnits(8), Height),
            selected ? Appearance.Foreground : ink, Appearance.ChoiceTextFlags);
    }

    private sealed class NavAccessible(NavButton owner) : ButtonBaseAccessibleObject(owner)
    {
        public override AccessibleStates State => owner.selected ? base.State | AccessibleStates.Selected : base.State;
    }
}

/// <summary>
/// A large card that starts a capture mode. A tall card shows the icon above the title; a short one, used when the cards
/// sit in two rows, puts the title beside the icon so that the description keeps two lines.
/// </summary>
internal sealed class ActionCard : Button
{
    private readonly EditorIcon glyph;
    private readonly Color tint;
    private readonly string description;
    private string shortcut = "";
    private bool hovered;
    private bool pressed;

    public ActionCard(string title, string description, EditorIcon glyph, Color tint)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = title;
        AccessibleName = title;
        AccessibleDescription = description;
        this.description = description;
        this.glyph = glyph;
        this.tint = tint;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        Font = Appearance.UiFont(11.5f, FontStyle.Bold);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Shortcut
    {
        get => shortcut;
        set { shortcut = value; AccessibleDescription = value.Length > 0 ? $"{description} · 단축키 {value}" : description; Invalidate(); }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int Px(int value) => LogicalToDeviceUnits(value);
        g.Clear(Appearance.BackdropOf(this));
        Color fill = pressed ? Appearance.Blend(Appearance.Card, tint, .1f) : hovered ? Appearance.CardHover : Appearance.Card;
        Color border = Focused && ShowFocusCues ? tint : hovered ? Appearance.Blend(Appearance.Divider, tint, .45f) : Appearance.Divider;
        Appearance.PaintFrame(g, ClientRectangle, Px(12), fill, border, Focused && ShowFocusCues ? 2f : 1f);

        bool compact = Height < Px(130);
        int pad = compact ? Px(14) : Px(18);
        int tile = compact ? Px(34) : Px(44);
        var tileBounds = new Rectangle(pad, pad, tile, tile);
        Appearance.FillRounded(g, tileBounds, Px(compact ? 9 : 10), Appearance.Blend(fill, tint, hovered ? .26f : .18f));
        EditorIcons.Draw(g, Rectangle.Inflate(tileBounds, -Px(compact ? 8 : 11), -Px(compact ? 8 : 11)), tint, glyph);

        // The shortcut sits in the top right corner, level with the icon on a short card.
        int x = Width - pad;
        int shortcutLeft;
        if (shortcut.Length == 0)
        {
            Font caption = Appearance.For(this, Appearance.CaptionFont);
            Size none = TextRenderer.MeasureText(g, "단축키 없음", caption, Size.Empty, TextFormatFlags.NoPadding);
            shortcutLeft = x - none.Width;
            TextRenderer.DrawText(g, "단축키 없음", caption, new Point(shortcutLeft, compact ? pad + (tile - none.Height) / 2 : pad + Px(4)),
                Appearance.Subtle, TextFormatFlags.NoPadding);
        }
        else
        {
            Font chipFont = Appearance.For(this, Appearance.UiFont(8.25f, FontStyle.Bold));
            var keys = shortcut.Split('+');
            var sizes = keys.Select(key => Appearance.MeasureKeyChip(key, chipFont)).ToArray();
            int gap = Px(4);
            int total = sizes.Sum(size => size.Width) + gap * (keys.Length - 1);
            int top = compact ? pad + (tile - sizes[0].Height) / 2 : pad + Px(2);
            int cx = shortcutLeft = x - total;
            for (int i = 0; i < keys.Length; i++)
            {
                Appearance.DrawKeyChip(g, keys[i], chipFont, new Point(cx, top), Appearance.Blend(fill, Appearance.Surface, .9f), Appearance.Muted, out Size chip);
                cx += chip.Width + gap;
            }
        }

        Size title = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding);
        Rectangle titleBounds = compact
            ? new Rectangle(tileBounds.Right + Px(10), pad + (tile - title.Height) / 2, Math.Max(0, shortcutLeft - Px(8) - tileBounds.Right - Px(10)), title.Height)
            : new Rectangle(pad, pad + tile + Px(14), Width - pad * 2, title.Height);
        TextRenderer.DrawText(g, Text, Font, titleBounds, Appearance.Foreground, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        int detailTop = compact ? tileBounds.Bottom + Px(8) : titleBounds.Bottom + Px(5);
        var detail = new Rectangle(pad, detailTop, Width - pad * 2, Height - detailTop - Px(compact ? 8 : 12));
        TextRenderer.DrawText(g, description, Appearance.For(this, Appearance.UiFont(8.75f)), detail, Appearance.Muted, Appearance.LabelFlags | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>A thumbnail tile for a saved or copied capture.</summary>
internal sealed class ResultCard : Button
{
    private Bitmap? thumbnail;
    private bool hovered;
    private bool selected;
    private readonly string badge;
    private readonly string caption;

    public ResultCard(string badge, string caption, string name, string description)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        this.badge = badge;
        this.caption = caption;
        Text = caption;
        AccessibleName = name;
        AccessibleDescription = description;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        Font = Appearance.UiFont(8.5f);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Bitmap? Thumbnail
    {
        get => thumbnail;
        set { thumbnail?.Dispose(); thumbnail = value; Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => selected;
        set { selected = value; AccessibilityNotifyClients(AccessibleEvents.StateChange, -1); Invalidate(); }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override AccessibleObject CreateAccessibilityInstance() => new CardAccessible(this);

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int Px(int value) => LogicalToDeviceUnits(value);
        g.Clear(Appearance.BackdropOf(this));
        int radius = Px(9);
        Color fill = hovered ? Appearance.CardHover : Appearance.Card;
        Appearance.PaintFrame(g, ClientRectangle, radius, fill, fill);

        int captionHeight = Px(30);
        var image = new Rectangle(Px(5), Px(5), Width - Px(10), Height - captionHeight - Px(5));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var clip = Appearance.RoundedRectangle(image, Px(6)))
        {
            using var well = new SolidBrush(Appearance.Canvas);
            g.FillPath(well, clip);
            if (thumbnail is not null && image.Width > 0 && image.Height > 0)
            {
                GraphicsState state = g.Save();
                g.SetClip(clip);
                double scale = Math.Max((double)image.Width / thumbnail.Width, (double)image.Height / thumbnail.Height);
                if (thumbnail.Width < image.Width / 2 || thumbnail.Height < image.Height / 2)
                    scale = Math.Min((double)image.Width / thumbnail.Width, (double)image.Height / thumbnail.Height);
                var size = new SizeF((float)(thumbnail.Width * scale), (float)(thumbnail.Height * scale));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(thumbnail, new RectangleF(image.Left + (image.Width - size.Width) / 2, image.Top + (image.Height - size.Height) / 2, size.Width, size.Height));
                g.Restore(state);
            }
            else
                EditorIcons.Draw(g, new Rectangle(image.Left + (image.Width - Px(22)) / 2, image.Top + (image.Height - Px(22)) / 2, Px(22), Px(22)), Appearance.Outline, EditorIcon.Image);
        }

        Font badgeFont = Appearance.UiFont(7.5f, FontStyle.Bold);
        Color badgeColor = badge == "GIF" ? Appearance.Recording : badge == "PNG" || badge == "JPG" ? Appearance.Accent : Appearance.Success;
        Appearance.DrawKeyChip(g, badge, badgeFont, new Point(image.Left + Px(6), image.Top + Px(6)), Color.FromArgb(225, Appearance.Background), badgeColor, out _);

        TextRenderer.DrawText(g, caption, Font, Rectangle.FromLTRB(Px(9), image.Bottom, Width - Px(8), Height), hovered || selected ? Appearance.Foreground : Appearance.Muted,
            Appearance.ChoiceTextFlags);
        if (selected || (Focused && ShowFocusCues))
            Appearance.PaintFrame(g, ClientRectangle, radius, Color.Transparent, Appearance.Accent, 2f);
        else if (hovered)
            Appearance.PaintFrame(g, ClientRectangle, radius, Color.Transparent, Appearance.Outline);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Thumbnail = null;
        base.Dispose(disposing);
    }

    private sealed class CardAccessible(ResultCard owner) : ButtonBaseAccessibleObject(owner)
    {
        public override AccessibleStates State => owner.selected ? base.State | AccessibleStates.Selected : base.State;
    }
}

/// <summary>What a swatch stands for: its colour, or a choice that has no fixed colour.</summary>
internal enum SwatchLook { Color, None, Sample }

/// <summary>A round colour choice. Its accessible name is the colour's name.</summary>
internal sealed class SwatchButton : Button
{
    private bool hovered;
    private bool selected;
    private Color swatch;
    private bool empty;
    private SwatchLook look;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Swatch { get => swatch; set { swatch = value; Invalidate(); } }

    /// <summary>Shows a dashed ring with a plus sign, for a colour the person has not picked yet.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Empty { get => empty; set { empty = value; Invalidate(); } }

    /// <summary><see cref="SwatchLook.None"/> shows a ring with a slash through it instead of a colour,
    /// <see cref="SwatchLook.Sample"/> a ring around an eyedropper.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public SwatchLook Look { get => look; set { look = value; Invalidate(); } }

    public SwatchButton(string name, Color swatch)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        this.swatch = swatch;
        AccessibleName = name;
        Text = "";
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        Size = new Size(30, 30);
        Margin = new Padding(0, 0, 6, 6);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => selected;
        set { if (selected == value) return; selected = value; AccessibilityNotifyClients(AccessibleEvents.StateChange, -1); Invalidate(); }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override AccessibleObject CreateAccessibilityInstance() => new SwatchAccessible(this);

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Appearance.BackdropOf(this));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float size = Math.Min(Width, Height);
        var outer = new RectangleF((Width - size) / 2f + 1, (Height - size) / 2f + 1, size - 2, size - 2);
        if (selected || hovered || (Focused && ShowFocusCues))
        {
            using var ring = new Pen(selected || Focused ? Appearance.Accent : Appearance.Outline, LogicalToDeviceUnits(2));
            g.DrawEllipse(ring, RectangleF.Inflate(outer, -1, -1));
        }
        var dot = RectangleF.Inflate(outer, -LogicalToDeviceUnits(5), -LogicalToDeviceUnits(5));
        if (look == SwatchLook.None)
        {
            using var line = new Pen(hovered || selected ? Appearance.Foreground : Appearance.Muted, LogicalToDeviceUnits(1));
            g.DrawEllipse(line, dot);
            // From the lower left to the upper right of the ring, at 45°.
            float inset = dot.Width * (1 - MathF.Sqrt(.5f)) / 2;
            g.DrawLine(line, dot.Left + inset, dot.Bottom - inset, dot.Right - inset, dot.Top + inset);
            return;
        }
        if (look == SwatchLook.Sample)
        {
            Color ink = hovered || selected ? Appearance.Foreground : Appearance.Muted;
            using var line = new Pen(ink, LogicalToDeviceUnits(1));
            g.DrawEllipse(line, dot);
            float icon = dot.Width * .72f;
            EditorIcons.Draw(g, Rectangle.Round(new RectangleF(dot.X + (dot.Width - icon) / 2, dot.Y + (dot.Height - icon) / 2, icon, icon)),
                ink, EditorIcon.Sample);
            return;
        }
        if (empty)
        {
            using var dashed = new Pen(hovered ? Appearance.Foreground : Appearance.Muted, LogicalToDeviceUnits(1)) { DashStyle = DashStyle.Dot };
            g.DrawEllipse(dashed, dot);
            float plus = dot.Width * .62f;
            EditorIcons.Draw(g, Rectangle.Round(new RectangleF(dot.X + (dot.Width - plus) / 2, dot.Y + (dot.Height - plus) / 2, plus, plus)),
                hovered ? Appearance.Foreground : Appearance.Muted, EditorIcon.Plus);
            return;
        }
        using var brush = new SolidBrush(Swatch);
        g.FillEllipse(brush, dot);
        if (Swatch.GetBrightness() < .2f || Swatch.GetBrightness() > .9f)
        {
            using var edge = new Pen(Appearance.Outline);
            g.DrawEllipse(edge, dot);
        }
        if (selected)
        {
            float mark = dot.Width * .55f;
            var check = new RectangleF(dot.X + (dot.Width - mark) / 2, dot.Y + (dot.Height - mark) / 2, mark, mark);
            EditorIcons.Draw(g, Rectangle.Round(check), Swatch.GetBrightness() > .55f ? Appearance.Charcoal : Color.White, EditorIcon.Check);
        }
    }

    private sealed class SwatchAccessible(SwatchButton owner) : ButtonBaseAccessibleObject(owner)
    {
        public override AccessibleStates State => owner.selected ? base.State | AccessibleStates.Selected : base.State;
    }
}

/// <summary>Chooses a start and end point on a timeline measured in hundredths of a second.</summary>
internal sealed class RangeSlider : Control
{
    private int maximum = 100;
    private int start;
    private int end = 100;
    private int dragging = -1;
    private int focusThumb;
    private int hover = -1;
    public event EventHandler? RangeChanged;

    public RangeSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Height = 46;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.Slider;
        AccessibleName = "GIF 구간";
        Font = Appearance.UiFont(8f);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum { get => maximum; set { maximum = Math.Max(1, value); end = Math.Min(end, maximum); start = Math.Min(start, end); Invalidate(); } }
    public int Start => start;
    public int End => end;

    public void SetRange(int from, int to, bool notify = false)
    {
        from = Math.Clamp(from, 0, maximum);
        to = Math.Clamp(to, 0, maximum);
        if (from > to)
            (from, to) = (to, from);
        if (from == start && to == end)
            return;
        (start, end) = (from, to);
        AccessibleDescription = $"{start / 100d:0.00}초부터 {end / 100d:0.00}초까지";
        Invalidate();
        if (notify)
            RangeChanged?.Invoke(this, EventArgs.Empty);
    }

    private Rectangle TrackBounds => new(LogicalToDeviceUnits(10), LogicalToDeviceUnits(10), Math.Max(1, Width - LogicalToDeviceUnits(20)), LogicalToDeviceUnits(6));
    private float XFor(int value) => TrackBounds.Left + (float)value / maximum * TrackBounds.Width;
    private int ValueAt(int x) => (int)Math.Round(Math.Clamp((x - TrackBounds.Left) / (float)TrackBounds.Width, 0, 1) * maximum);

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Appearance.BackdropOf(this));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle track = TrackBounds;
        Appearance.FillRounded(g, track, track.Height / 2f, Appearance.Surface);
        float left = XFor(start), right = XFor(end);
        Appearance.FillRounded(g, new RectangleF(left, track.Top, Math.Max(2, right - left), track.Height), track.Height / 2f, Enabled ? Appearance.Accent : Appearance.Outline);

        for (int i = 0; i < 2; i++)
        {
            float x = i == 0 ? left : right;
            var thumb = new RectangleF(x - LogicalToDeviceUnits(6), track.Top + track.Height / 2f - LogicalToDeviceUnits(10), LogicalToDeviceUnits(12), LogicalToDeviceUnits(20));
            Appearance.FillRounded(g, thumb, LogicalToDeviceUnits(4), Enabled ? Appearance.Foreground : Appearance.Muted);
            if (Focused && focusThumb == i || dragging == i || hover == i)
            {
                using var ring = Appearance.RoundedRectangle(RectangleF.Inflate(thumb, 2, 2), LogicalToDeviceUnits(5));
                using var pen = new Pen(Appearance.Accent, 2f);
                g.DrawPath(pen, ring);
            }
            using var grip = new Pen(Appearance.Background, 1.2f);
            g.DrawLine(grip, x, thumb.Top + thumb.Height * .3f, x, thumb.Bottom - thumb.Height * .3f);
        }

        int labelsTop = track.Bottom + LogicalToDeviceUnits(10);
        int steps = Math.Clamp(Width / LogicalToDeviceUnits(90), 1, 10);
        for (int i = 0; i <= steps; i++)
        {
            int value = maximum * i / steps;
            float x = XFor(value);
            using var tick = new Pen(Appearance.Outline);
            g.DrawLine(tick, x, track.Bottom + LogicalToDeviceUnits(3), x, track.Bottom + LogicalToDeviceUnits(7));
            string label = $"{value / 100d:0.0}s";
            Size size = TextRenderer.MeasureText(g, label, Font, Size.Empty, TextFormatFlags.NoPadding);
            int lx = (int)Math.Clamp(x - size.Width / 2f, 0, Width - size.Width);
            TextRenderer.DrawText(g, label, Font, new Point(lx, labelsTop), Appearance.Subtle, TextFormatFlags.NoPadding);
        }
    }

    private int HitThumb(int x)
    {
        float left = XFor(start), right = XFor(end);
        float tolerance = LogicalToDeviceUnits(10);
        float toLeft = Math.Abs(x - left), toRight = Math.Abs(x - right);
        if (Math.Min(toLeft, toRight) > tolerance)
            return -1;
        if (Math.Abs(toLeft - toRight) < .5f)
            return x < left ? 0 : 1;
        return toLeft < toRight ? 0 : 1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Enabled || e.Button != MouseButtons.Left)
            return;
        Focus();
        int value = ValueAt(e.X);
        dragging = HitThumb(e.X);
        if (dragging < 0)
            dragging = Math.Abs(value - start) <= Math.Abs(value - end) ? 0 : 1;
        focusThumb = dragging;
        MoveThumb(dragging, value);
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging >= 0)
            MoveThumb(dragging, ValueAt(e.X));
        else
        {
            int next = HitThumb(e.X);
            if (next != hover) { hover = next; Invalidate(); }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = -1; Capture = false; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Home or Keys.End || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int step = e.Shift ? 100 : 10;
        int current = focusThumb == 0 ? start : end;
        switch (e.KeyCode)
        {
            case Keys.Left: MoveThumb(focusThumb, current - step); e.Handled = true; break;
            case Keys.Right: MoveThumb(focusThumb, current + step); e.Handled = true; break;
            case Keys.Home: MoveThumb(focusThumb, 0); e.Handled = true; break;
            case Keys.End: MoveThumb(focusThumb, maximum); e.Handled = true; break;
            case Keys.Space: focusThumb = 1 - focusThumb; Invalidate(); e.Handled = true; break;
        }
    }

    private void MoveThumb(int thumb, int value)
    {
        int gap = Math.Min(10, maximum);
        if (thumb == 0)
            SetRange(Math.Clamp(value, 0, Math.Max(0, end - gap)), end, notify: true);
        else
            SetRange(start, Math.Clamp(value, Math.Min(start + gap, maximum), maximum), notify: true);
    }
}

/// <summary>A one-line hint in which [bracketed] words are drawn as key caps, for example "[Esc] 닫기 · [R] 이전 영역".</summary>
internal sealed class KeyHint : Control
{
    private const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;

    public KeyHint()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AccessibleRole = AccessibleRole.StaticText;
        BackColor = Appearance.Overlay;
    }

    private Font Body => Appearance.For(this, Appearance.UiFont(8.75f));
    private Font Key => Appearance.For(this, Appearance.UiFont(8f, FontStyle.Bold));

    private IEnumerable<(string Text, bool IsKey)> Segments()
    {
        foreach (string part in System.Text.RegularExpressions.Regex.Split(Text, @"(\[[^\]]+\])"))
        {
            string trimmed = part.Trim();
            if (trimmed.Length == 0)
                continue;
            bool key = trimmed.StartsWith('[') && trimmed.EndsWith(']');
            yield return (key ? trimmed[1..^1] : trimmed, key);
        }
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        AccessibleName = Text.Replace("[", "").Replace("]", "");
        if (AutoSize)
            Size = GetPreferredSize(Size.Empty);
        Invalidate();
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        int width = Arrange(null, draw: false);
        int height = Math.Max(Body.Height, Key.Height + LogicalToDeviceUnits(6)) + Padding.Vertical;
        if (MaximumSize.Width > 0)
            width = Math.Min(width, MaximumSize.Width);
        return new Size(width, height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        Arrange(e.Graphics, draw: true);
    }

    /// <summary>Measures, and optionally draws, the segments from left to right; returns the total width.</summary>
    private int Arrange(Graphics? graphics, bool draw)
    {
        int x = Padding.Left;
        int keyGap = LogicalToDeviceUnits(5), textGap = LogicalToDeviceUnits(12);
        Font body = Body, key = Key;
        int keyHeight = key.Height + 2 * Math.Max(2, key.Height / 7);
        bool previousWasKey = false;
        foreach (var (text, isKey) in Segments())
        {
            if (isKey)
            {
                Size measured = TextRenderer.MeasureText(text, key, Size.Empty, Flags);
                int chip = measured.Width + 2 * Math.Max(5, key.Height / 3);
                if (draw && graphics is not null)
                {
                    if (x + chip > Width - Padding.Right)
                        break;
                    Appearance.DrawKeyChip(graphics, text, key, new Point(x, (Height - keyHeight) / 2), Appearance.Surface, Appearance.Foreground, out _);
                }
                x += chip + keyGap;
                previousWasKey = true;
            }
            else
            {
                bool separator = text == "·";
                Size measured = TextRenderer.MeasureText(text, body, Size.Empty, Flags);
                if (draw && graphics is not null)
                {
                    if (x + measured.Width > Width - Padding.Right)
                        break;
                    TextRenderer.DrawText(graphics, text, body, new Point(x, (Height - measured.Height) / 2),
                        separator ? Appearance.Subtle : Appearance.Muted, Flags);
                }
                x += measured.Width + (separator || !previousWasKey ? keyGap + 2 : textGap);
                previousWasKey = false;
            }
        }
        return x + Padding.Right;
    }
}
