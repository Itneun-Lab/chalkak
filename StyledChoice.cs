using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Chalkak;

internal sealed class StyledChoice : ComboBox
{
    private bool hovered;

    public StyledChoice(string name, int width)
    {
        AccessibleName = name;
        Width = width;
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        BackColor = Appearance.Surface;
        ForeColor = Appearance.Foreground;
        DrawMode = DrawMode.OwnerDrawFixed;
        Margin = new Padding(0, 3, 6, 3);
        Font = Appearance.UiFont(9f);
        // A drop-down list sets its own height from its item height. Layouts size a control that is not auto-sized from
        // the height last set in code, which is WinForms' smaller estimate (28 px instead of 38 px at 120 DPI), and so cut
        // the bottom off; auto-sized, they ask GetPreferredSize, which reports the height the list really has.
        AutoSize = true;
        UpdateItemMetrics();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); UpdateItemMetrics(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); UpdateItemMetrics(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); UpdateItemMetrics(); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Invalidate(); }

    public override Size GetPreferredSize(Size proposedSize)
    {
        // The width asked for is a minimum: the picker widens, within a limit, until its longest item shows whole, which
        // matters where a width set for one DPI meets text drawn for another. The height is the one the window has,
        // which can exceed WinForms' estimate.
        Size preferred = base.GetPreferredSize(proposedSize);
        int fitting = Math.Min(FittingWidth(), LogicalToDeviceUnits(MaximumWidth));
        return new Size(Math.Max(preferred.Width, fitting), Math.Max(preferred.Height, Height));
    }

    /// <summary>The widest a picker grows for its items, in logical pixels; longer items, such as long preset names, end in an ellipsis.</summary>
    private const int MaximumWidth = 220;

    /// <summary>The width at which the longest item fits between the left inset and the caret, as <see cref="DrawPicker"/> lays them out.</summary>
    private int FittingWidth()
    {
        int text = 0;
        foreach (object item in Items)
            text = Math.Max(text, TextRenderer.MeasureText(GetItemText(item), Font, Size.Empty, Appearance.ChoiceTextFlags & ~TextFormatFlags.EndEllipsis).Width);
        return text + LogicalToDeviceUnits(9) + LogicalToDeviceUnits(25);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        // The list changes its own height when its item height changes (on creation and after a DPI change).
        if (IsHandleCreated)
            LayOutContainers();
    }

    /// <summary>
    /// Lays out every auto-sized container from this picker up to the first fixed one: they measured the picker before
    /// its height or items changed, and keep the old size until laid out again.
    /// </summary>
    private void LayOutContainers()
    {
        Control child = this;
        for (Control? parent = Parent; parent is not null; child = parent, parent = parent.Parent)
        {
            parent.PerformLayout(child, nameof(Bounds));
            if (!parent.AutoSize)
                break;
        }
    }

    private bool layoutPending;

    /// <summary>Items changed after the window exists, as when a preset list is reloaded; fit the width to them once they are all in.</summary>
    private void ItemsChanged()
    {
        if (layoutPending || !IsHandleCreated)
            return;
        layoutPending = true;
        BeginInvoke(() =>
        {
            layoutPending = false;
            if (!IsDisposed)
                LayOutContainers();
        });
    }

    protected override void OnDropDown(EventArgs e)
    {
        int textWidth = 0;
        foreach (object item in Items)
            textWidth = Math.Max(textWidth, TextRenderer.MeasureText(GetItemText(item), Font).Width);
        int padding = LogicalToDeviceUnits(16);
        int scroll = Items.Count > MaxDropDownItems ? LogicalToDeviceUnits(18) : 0;
        DropDownWidth = Math.Min(Screen.FromControl(this).WorkingArea.Width, Math.Max(Width, textWidth + padding + scroll));
        base.OnDropDown(e);
        Invalidate();
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var fill = new SolidBrush(selected ? Appearance.Accent : Appearance.Overlay);
        e.Graphics.FillRectangle(fill, e.Bounds);
        if (e.Index >= 0)
        {
            Rectangle label = Rectangle.Inflate(e.Bounds, -LogicalToDeviceUnits(7), 0);
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, label,
                selected ? Appearance.Background : Appearance.Foreground, Appearance.ChoiceTextFlags);
        }
    }

    protected override void WndProc(ref Message message)
    {
        const int paintMessage = 0x000f;
        const int printClientMessage = 0x0318;
        const int addString = 0x0143, deleteString = 0x0144, insertString = 0x014A, resetContent = 0x014B;
        if (message.Msg is addString or deleteString or insertString or resetContent)
        {
            base.WndProc(ref message);
            ItemsChanged();
            return;
        }
        if (message.Msg is not (paintMessage or printClientMessage) || !IsHandleCreated)
        {
            base.WndProc(ref message);
            return;
        }

        if (message.WParam != IntPtr.Zero)
        {
            using var canvas = Graphics.FromHdc(message.WParam);
            DrawPicker(canvas);
        }
        else if (message.Msg == paintMessage)
        {
            IntPtr dc = BeginPaint(Handle, out PaintData paint);
            try
            {
                if (dc != IntPtr.Zero)
                {
                    using var canvas = Graphics.FromHdc(dc);
                    DrawPicker(canvas);
                }
            }
            finally { EndPaint(Handle, ref paint); }
        }
        message.Result = IntPtr.Zero;
    }

    private void UpdateItemMetrics()
    {
        int row = Math.Max(Font.Height + LogicalToDeviceUnits(10), LogicalToDeviceUnits(26));
        if (ItemHeight != row)
            ItemHeight = row;
        // Until the window exists, WinForms' estimate is the only height there is; afterwards the list keeps its own.
        if (!IsHandleCreated)
            Height = PreferredHeight;
        Parent?.PerformLayout(this, nameof(Bounds));
    }

    private void DrawPicker(Graphics canvas)
    {
        int Px(int value) => LogicalToDeviceUnits(value);
        canvas.Clear(Appearance.BackdropOf(this));
        bool active = Enabled && (Focused || DroppedDown);
        Appearance.PaintFrame(canvas, ClientRectangle, Px(6), !Enabled ? Appearance.Blend(Appearance.BackdropOf(this), Appearance.Surface, .5f)
            : hovered ? Appearance.HoverSurface : Appearance.Surface,
            active ? Appearance.Accent : hovered ? Appearance.Outline : Appearance.Blend(Appearance.Surface, Appearance.Outline, .55f), active ? 1.5f : 1f);
        var label = Rectangle.FromLTRB(Px(9), 0, Math.Max(Px(9), Width - Px(25)), Height);
        if (SelectedIndex >= 0)
            TextRenderer.DrawText(canvas, GetItemText(SelectedItem), Font, label, Enabled ? Appearance.Foreground : Appearance.Subtle, Appearance.ChoiceTextFlags);

        canvas.SmoothingMode = SmoothingMode.AntiAlias;
        int caret = Width - Px(13);
        int middle = Height / 2;
        using var pen = new Pen(active ? Appearance.Accent : Appearance.Muted, Math.Max(1.2f, Px(1) * 1.4f))
            { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        canvas.DrawLines(pen, new Point[] { new(caret - Px(4), middle - Px(2)), new(caret, middle + Px(2)), new(caret + Px(4), middle - Px(2)) });
    }

    [StructLayout(LayoutKind.Sequential, Size = 72)]
    private struct PaintData { public IntPtr Hdc; }

    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr window, out PaintData paint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr window, ref PaintData paint);
}
