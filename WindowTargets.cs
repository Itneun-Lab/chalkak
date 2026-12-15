using System.Runtime.InteropServices;
using System.Text;

namespace Chalkak;

internal static class WindowTargets
{
    public static IntPtr ExternalForeground()
    {
        IntPtr window = GetForegroundWindow();
        return IsExternalVisible(window) ? window : IntPtr.Zero;
    }

    public static void ReturnTo(IntPtr previous, IntPtr home)
    {
        if (!IsExternalVisible(previous))
            return;
        const uint leavePositionAndFocus = 0x0001 | 0x0002 | 0x0010;
        SetForegroundWindow(previous);
        SetWindowPos(home, previous, 0, 0, 0, 0, leavePositionAndFocus);
    }

    private static bool IsExternalVisible(IntPtr window)
    {
        if (window == IntPtr.Zero || !IsWindowVisible(window) || IsIconic(window))
            return false;
        GetWindowThreadProcessId(window, out uint process);
        return process != 0 && process != Environment.ProcessId;
    }

    /// <param name="includePages">Also list the page area inside Chromium-based browsers (Whale, Chrome, Edge), ahead of the
    /// window around it, so a scrolling capture can pick the page without the tabs, address bar and side panels.</param>
    /// <param name="includeRegions">Also list the parts inside each window (its content area and child windows such as a file
    /// list, a side panel or a browser's page), smallest first and ahead of the window, so pointing inside a window picks the part
    /// under the pointer. Parts along the window's top edge are left out, so its title bar still picks the whole window.</param>
    public static Rectangle[] Visible(Rectangle desktop, bool includePages = false, bool includeRegions = false)
    {
        var windows = new List<Rectangle>();
        var caption = new StringBuilder(2);
        EnumWindows((window, _) =>
        {
            if (TryTarget(window, desktop, caption, out Rectangle area))
            {
                if (includeRegions)
                    windows.AddRange(Regions(window, area));
                else if (includePages)
                    windows.AddRange(PageAreas(window, area));
                windows.Add(area);
            }
            return true;
        }, IntPtr.Zero);
        return windows.ToArray();
    }

    /// <summary>
    /// The browser window whose page area is exactly <paramref name="area"/>, as the capture screen offered it, or zero when
    /// the area was drawn by hand. Found the same way <see cref="Visible"/> lists pages, front to back.
    /// </summary>
    public static IntPtr PageOwner(Rectangle area, Rectangle desktop)
    {
        IntPtr owner = IntPtr.Zero;
        var caption = new StringBuilder(2);
        EnumWindows((window, _) =>
        {
            if (TryTarget(window, desktop, caption, out Rectangle frame) && frame.Contains(area) && PageAreas(window, frame).Contains(area))
            {
                owner = window;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return owner;
    }

    /// <summary>Activates a window so nothing covers it; true when it is the foreground window afterwards.</summary>
    public static bool BringToFront(IntPtr window)
    {
        SetForegroundWindow(window);
        return GetForegroundWindow() == window;
    }

    /// <summary>Whether a top-level window is one the user could pick, and its visible frame within the desktop.</summary>
    private static bool TryTarget(IntPtr window, Rectangle desktop, StringBuilder caption, out Rectangle area)
    {
        area = Rectangle.Empty;
        GetWindowThreadProcessId(window, out uint process);
        if (process == Environment.ProcessId || !IsWindowVisible(window) || IsIconic(window) ||
            GetWindowText(window, caption, caption.Capacity) == 0 ||
            (GetCloaked(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) || IsClickThrough(window))
            return false;
        if (GetFrameBounds(window, 9, out NativeRect bounds, Marshal.SizeOf<NativeRect>()) != 0 && !GetWindowRect(window, out bounds))
            return false;
        area = Rectangle.Intersect(desktop, Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
        return area.Width > 1 && area.Height > 1;
    }

    /// <summary>Chromium draws each page in a child window of this class; hidden tabs keep theirs hidden.</summary>
    private static IEnumerable<Rectangle> PageAreas(IntPtr window, Rectangle frame)
    {
        var pages = new List<Rectangle>();
        var name = new StringBuilder(64);
        EnumChildWindows(window, (child, _) =>
        {
            if (!IsWindowVisible(child) || GetClassName(child, name, name.Capacity) == 0 || name.ToString() != "Chrome_RenderWidgetHostHWND" ||
                !GetWindowRect(child, out NativeRect bounds))
                return true;
            Rectangle area = Rectangle.Intersect(frame, Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
            if (area.Width >= 120 && area.Height >= 120 && area != frame)
                pages.Add(area);
            return true;
        }, IntPtr.Zero);
        // A smaller page (a side panel) sits inside or beside the main one; offer it first where they overlap.
        return pages.Distinct().OrderBy(area => area.Width * area.Height);
    }

    /// <summary>The content area and visible child windows of a top-level window, each clipped to what its parents show.</summary>
    private static List<Rectangle> Regions(IntPtr window, Rectangle frame)
    {
        var parts = new List<Rectangle>();
        var info = new WindowInfo { Size = Marshal.SizeOf<WindowInfo>() };
        if (GetWindowInfo(window, ref info))
            parts.Add(info.Client.ToRectangle());
        int count = 0;
        EnumChildWindows(window, (child, _) =>
        {
            if (!IsWindowVisible(child) || !GetWindowRect(child, out NativeRect bounds))
                return true;
            Rectangle area = bounds.ToRectangle();
            // A child is only seen through its parents: a scrolled-away or clipped part of a panel is not on screen.
            for (IntPtr parent = GetAncestor(child, 1); parent != IntPtr.Zero && parent != window && !area.IsEmpty; parent = GetAncestor(parent, 1))
                area = GetWindowRect(parent, out NativeRect outer) ? Rectangle.Intersect(area, outer.ToRectangle()) : Rectangle.Empty;
            parts.Add(area);
            // Some programs keep thousands of child windows; the parts found so far are enough to point at.
            return ++count < MaximumChildren;
        }, IntPtr.Zero);
        return ArrangeRegions(parts, frame);
    }

    private const int MaximumChildren = 2000;
    /// <summary>Parts narrower or shorter than this (buttons, single-line boxes) are too small to aim at as a capture.</summary>
    internal const int MinimumRegion = 40;
    /// <summary>A part this close to the window's top edge is its title bar, tab strip or the whole window, not a part to pick.</summary>
    internal const int HeaderGap = 4;

    /// <summary>
    /// Keeps the parts worth offering inside <paramref name="frame"/>, smallest first, so the first one under the pointer is the
    /// most specific. Drops parts touching the top edge (so the header picks the window), ones almost as large as the window,
    /// tiny ones and duplicates.
    /// </summary>
    internal static List<Rectangle> ArrangeRegions(IEnumerable<Rectangle> parts, Rectangle frame) => parts
        .Select(part => Rectangle.Intersect(part, frame))
        .Where(part => part.Width >= MinimumRegion && part.Height >= MinimumRegion && part.Top - frame.Top >= HeaderGap &&
            !(part.Width >= frame.Width - 2 * HeaderGap && part.Height >= frame.Height - 2 * HeaderGap))
        .Distinct()
        .OrderBy(part => (long)part.Width * part.Height)
        .ToList();

    /// <summary>
    /// Click-through and fully transparent windows, such as recording frames and game or GPU overlays, cannot be what the user
    /// points at, but they often cover a whole monitor and would otherwise be picked instead of the window beneath them.
    /// </summary>
    private static bool IsClickThrough(IntPtr window)
    {
        const int extendedStyle = -20;
        const int transparent = 0x00000020, layered = 0x00080000;
        const uint alphaFlag = 0x00000002;
        int style = GetWindowLong(window, extendedStyle);
        if ((style & transparent) != 0)
            return true;
        return (style & layered) != 0 && GetLayeredWindowAttributes(window, out _, out byte alpha, out uint flags) &&
            (flags & alphaFlag) != 0 && alpha == 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Math.Max(Left, Right), Math.Max(Top, Bottom));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowInfo
    {
        public int Size;
        public NativeRect Window, Client;
        public uint Style, ExtendedStyle, Status, BorderWidth, BorderHeight;
        public ushort Type, CreatorVersion;
    }
    private delegate bool EnumCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr window, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect bounds);
    [DllImport("user32.dll")] private static extern bool GetWindowInfo(IntPtr window, ref WindowInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int GetFrameBounds(IntPtr window, int attribute, out NativeRect bounds, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int GetCloaked(IntPtr window, int attribute, out int state, int size);
}
