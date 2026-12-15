using System.Runtime.InteropServices;

namespace Chalkak;

internal sealed class GlobalShortcuts : NativeWindow, IDisposable
{
    private const int HotkeyMessage = 0x0312;
    private const uint NoRepeat = 0x4000;
    private const string ControlWindow = "Chalkak.Desktop.Control";
    private static readonly IntPtr MessageOnly = new(-3);
    private static readonly uint ShowHomeMessage = RegisterWindowMessage("Chalkak.Desktop.ShowHome");
    private readonly Dictionary<int, Keys> registered = [];
    public event Action<Keys>? Pressed;
    public event Action? HomeRequested;

    public GlobalShortcuts() => CreateHandle(new CreateParams { Parent = MessageOnly, Caption = ControlWindow });

    public static void RequestHome()
    {
        IntPtr window = FindWindowEx(MessageOnly, IntPtr.Zero, null, ControlWindow);
        if (window != IntPtr.Zero)
            PostMessage(window, ShowHomeMessage, IntPtr.Zero, IntPtr.Zero);
    }

    public bool IsRegistered(Keys key) => registered.ContainsValue(key);
    public string Display(Keys key) => IsRegistered(key) ? CaptureShortcut.Format(key) : "";

    public bool Register(Keys key)
    {
        if (key == Keys.None || IsRegistered(key))
            return true;

        int id = 1;
        while (registered.ContainsKey(id))
            id++;

        if (!RegisterHotKey(Handle, id, ModifiersFor(key), (uint)(key & Keys.KeyCode)))
            return false;

        registered.Add(id, key);
        return true;
    }

    public void Unregister(Keys key)
    {
        foreach (var (id, registeredKey) in registered)
        {
            if (registeredKey != key)
                continue;
            UnregisterHotKey(Handle, id);
            registered.Remove(id);
            return;
        }
    }

    public void Keep(params Keys[] keep)
    {
        foreach (Keys key in registered.Values.ToArray())
            if (!keep.Contains(key))
                Unregister(key);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == HotkeyMessage && registered.TryGetValue(message.WParam.ToInt32(), out Keys key) &&
            ((message.LParam.ToInt64() >> 16) & 0xffff) == (long)(key & Keys.KeyCode) &&
            (message.LParam.ToInt64() & 7) == (ModifiersFor(key) & 7))
            Pressed?.Invoke(key);
        else if (message.Msg == ShowHomeMessage)
            HomeRequested?.Invoke();

        base.WndProc(ref message);
    }

    public void Dispose()
    {
        foreach (int id in registered.Keys)
            UnregisterHotKey(Handle, id);

        DestroyHandle();
    }

    private static uint ModifiersFor(Keys key)
    {
        uint modifiers = NoRepeat;
        if ((key & Keys.Alt) != 0) modifiers |= 1;
        if ((key & Keys.Control) != 0) modifiers |= 2;
        if ((key & Keys.Shift) != 0) modifiers |= 4;
        return modifiers;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string caption);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
