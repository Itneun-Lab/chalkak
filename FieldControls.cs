namespace Chalkak;

/// <summary>A rounded card that lays out its rows in a single stretching column.</summary>
internal sealed class CardTable : TableLayoutPanel, ISurface
{
    public Color SurfaceColor => Appearance.Card;

    public CardTable()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Appearance.Card;
        ColumnCount = 1;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18, 6, 18, 6);
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Appearance.BackdropOf(this));
        Appearance.PaintFrame(e.Graphics, ClientRectangle, LogicalToDeviceUnits(10), Appearance.Card, Appearance.Divider);
    }
}

/// <summary>Shows a folder path in a field that matches the other inputs.</summary>
internal sealed class PathField : Control
{
    private readonly ToolTip tip = new();
    private string path;
    public event EventHandler? PathChanged;

    public PathField(string path)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        this.path = path;
        AccessibleName = "저장 폴더";
        AccessibleRole = AccessibleRole.Text;
        AccessibleDescription = path;
        Font = Appearance.UiFont(9f);
        tip.SetToolTip(this, path);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Path
    {
        get => path;
        set
        {
            if (path == value)
                return;
            path = value;
            AccessibleDescription = value;
            tip.SetToolTip(this, value);
            Invalidate();
            PathChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Appearance.BackdropOf(this));
        Appearance.PaintFrame(g, ClientRectangle, LogicalToDeviceUnits(6), Appearance.Surface, Appearance.Blend(Appearance.Surface, Appearance.Outline, .55f));
        int icon = LogicalToDeviceUnits(16);
        int x = LogicalToDeviceUnits(10);
        EditorIcons.Draw(g, new Rectangle(x, (Height - icon) / 2, icon, icon), Appearance.Muted, EditorIcon.Folder);
        TextRenderer.DrawText(g, path, Font, Rectangle.FromLTRB(x + icon + LogicalToDeviceUnits(8), 0, Width - LogicalToDeviceUnits(8), Height),
            Appearance.Foreground, Appearance.ChoiceTextFlags | TextFormatFlags.PathEllipsis);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            tip.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Records a global shortcut: click it, then press the key combination.</summary>
internal sealed class ShortcutBox : Control
{
    private Keys value;
    private bool recording;
    private Keys held;
    private string? problem;
    public event EventHandler? ValueChanged;

    public ShortcutBox(string name, Keys initial)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        value = initial;
        AccessibleName = name;
        AccessibleRole = AccessibleRole.HotkeyField;
        ImeMode = ImeMode.Disable;
        Cursor = Cursors.Hand;
        Font = Appearance.UiFont(9f);
        Size = new Size(240, 36);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Keys Value
    {
        get => value;
        set
        {
            this.value = value;
            problem = null;
            AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            Invalidate();
        }
    }

    public bool IsRecording => recording;

    /// <summary>Takes a combination while recording. Returns false when the box is not waiting for one.</summary>
    public bool Accept(Keys combination)
    {
        if (!recording)
            return false;
        if (combination == Keys.None || !CaptureShortcut.IsSupported(combination))
        {
            problem = CaptureShortcut.Explain(combination);
            Invalidate();
            return true;
        }
        recording = false;
        held = Keys.None;
        Value = combination;
        ValueChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void Begin()
    {
        recording = true;
        held = Keys.None;
        problem = null;
        Invalidate();
    }

    private void Stop()
    {
        recording = false;
        held = Keys.None;
        problem = null;
        Invalidate();
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new BoxAccessible(this);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
            return;
        if (!Focused)
            Focus();
        Begin();
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Begin(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Stop(); }

    protected override bool IsInputKey(Keys keyData) => recording && (keyData & Keys.KeyCode) != Keys.Tab || base.IsInputKey(keyData);

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        Keys code = keyData & Keys.KeyCode;
        Keys modifiers = keyData & Keys.Modifiers;
        if (!recording)
        {
            if (code is Keys.Enter or Keys.Space && modifiers == Keys.None)
            {
                Begin();
                return true;
            }
            return base.ProcessCmdKey(ref message, keyData);
        }
        if (code == Keys.Tab && modifiers is Keys.None or Keys.Shift)
            return base.ProcessCmdKey(ref message, keyData);
        if (modifiers == Keys.None && code == Keys.Escape)
        {
            Stop();
            return true;
        }
        if (modifiers == Keys.None && code is Keys.Back or Keys.Delete)
        {
            recording = false;
            Value = Keys.None;
            ValueChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        if (code is Keys.ShiftKey or Keys.ControlKey or Keys.Menu or Keys.LWin or Keys.RWin)
        {
            held = modifiers;
            problem = null;
            Invalidate();
            return true;
        }
        Accept(keyData);
        return true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (!recording)
            return;
        // Windows reports Print Screen to applications only when the key is released.
        if (e.KeyCode == Keys.PrintScreen)
        {
            Accept(Keys.PrintScreen | e.Modifiers);
            e.Handled = true;
            return;
        }
        held = ModifierKeys;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        int Px(int logical) => LogicalToDeviceUnits(logical);
        g.Clear(Appearance.BackdropOf(this));
        Appearance.PaintFrame(g, ClientRectangle, Px(6), recording ? Appearance.AccentTint : Appearance.Surface,
            recording ? Appearance.Accent : Focused ? Appearance.Outline : Appearance.Blend(Appearance.Surface, Appearance.Outline, .55f), recording ? 1.5f : 1f);
        int x = Px(8);
        Font chip = Appearance.For(this, Appearance.UiFont(8.5f, FontStyle.Bold));
        int chipHeight = chip.Height + Px(4);
        int chipTop = (Height - chipHeight) / 2;

        void Chips(string text, Color ink)
        {
            foreach (string part in text.Split('+'))
            {
                Appearance.DrawKeyChip(g, part, chip, new Point(x, chipTop), Appearance.HoverSurface, ink, out Size size);
                x += size.Width + Px(4);
            }
        }
        void Note(string text, Color ink, Font? font = null) =>
            TextRenderer.DrawText(g, text, font ?? Font, Rectangle.FromLTRB(x + Px(2), 0, Width - Px(8), Height), ink, Appearance.ChoiceTextFlags);

        if (recording && problem is not null)
            Note(problem, Appearance.Danger, Appearance.For(this, Appearance.CaptionFont));
        else if (recording && held != Keys.None)
        {
            Chips(CaptureShortcut.FormatModifiers(held), Appearance.Foreground);
            Note("…", Appearance.Muted);
        }
        else if (recording)
            Note("키 조합을 누르세요 · Esc 취소", Appearance.Accent);
        else if (value == Keys.None)
            Note("사용 안 함", Appearance.Subtle);
        else
            Chips(CaptureShortcut.Format(value), Appearance.Foreground);
    }

    private sealed class BoxAccessible(ShortcutBox owner) : ControlAccessibleObject(owner)
    {
        public override string? Value
        {
            get => owner.value == Keys.None ? "사용 안 함" : CaptureShortcut.Format(owner.value);
            set { }
        }

        public override AccessibleRole Role => AccessibleRole.HotkeyField;
    }
}
