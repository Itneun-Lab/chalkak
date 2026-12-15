using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Chalkak;

internal sealed class ClickIndicators : IDisposable
{
    private const int MouseLowLevel = 14;
    private const int LeftDown = 0x0201;
    private const int RightDown = 0x0204;
    private const int MiddleDown = 0x0207;
    private const int DurationMilliseconds = 600;
    private const int RepeatMilliseconds = 400;
    private readonly Rectangle area;
    private readonly float scale;
    private readonly MouseCallback callback;
    private readonly IntPtr handle;
    private readonly Pulse[] pulses = new Pulse[8];
    private int next;

    public ClickIndicators(Rectangle area)
    {
        this.area = area;
        scale = Math.Max(1, Math.Max(area.Width, area.Height) / 960f);
        callback = OnMouse;
        handle = SetWindowsHookEx(MouseLowLevel, callback, GetModuleHandle(null), 0);
        if (handle == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "마우스 클릭 강조를 시작할 수 없습니다.");
    }

    public void DrawFrame(Graphics target)
    {
        Span<Pulse> recent = stackalloc Pulse[pulses.Length];
        long now = Environment.TickCount64;
        lock (pulses)
        {
            for (int i = 0; i < pulses.Length; i++)
                if (pulses[i].ShownAt < 0)
                    pulses[i] = pulses[i] with { ShownAt = now };
            pulses.AsSpan().CopyTo(recent);
        }
        var previousSmoothing = target.SmoothingMode;
        target.SmoothingMode = SmoothingMode.AntiAlias;
        try
        {
            foreach (Pulse pulse in recent)
            {
                long age = now - pulse.ShownAt;
                if (pulse.Button == 0 || age >= DurationMilliseconds)
                    continue;

                float progress = (float)age / DurationMilliseconds;
                float radius = (11f + 5f * progress) * scale;
                float x = pulse.Position.X - area.Left;
                float y = pulse.Position.Y - area.Top;
                int alpha = (int)(255 - 150 * progress);
                Color accent = pulse.Button switch
                {
                    RightDown => Color.FromArgb(255, 102, 153),
                    MiddleDown => Color.FromArgb(255, 204, 51),
                    _ => Color.FromArgb(51, 204, 255)
                };
                using var shadow = new Pen(Color.FromArgb(alpha * 2 / 3, Appearance.Charcoal), 5f * scale);
                using var ring = new Pen(Color.FromArgb(alpha, accent), 3f * scale);
                DrawRing(radius);
                if (pulse.Repeated)
                    DrawRing(radius + 5f * scale);

                void DrawRing(float r)
                {
                    target.DrawEllipse(shadow, x - r, y - r, r * 2, r * 2);
                    target.DrawEllipse(ring, x - r, y - r, r * 2, r * 2);
                }
            }
        }
        finally { target.SmoothingMode = previousSmoothing; }
    }

    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        int kind = message.ToInt32();
        if (code == 0 && kind is LeftDown or RightDown or MiddleDown)
        {
            var position = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, sizeof(int)));
            if (area.Contains(position))
            {
                lock (pulses)
                {
                    long now = Environment.TickCount64;
                    int repeat = -1;
                    for (int i = 0; i < pulses.Length; i++)
                    {
                        Pulse previous = pulses[i];
                        if (previous.Button == kind && now - previous.ReceivedAt <= RepeatMilliseconds &&
                            Math.Abs(position.X - previous.Position.X) <= 4 * scale &&
                            Math.Abs(position.Y - previous.Position.Y) <= 4 * scale &&
                            (repeat < 0 || previous.ReceivedAt > pulses[repeat].ReceivedAt))
                            repeat = i;
                    }
                    pulses[repeat >= 0 ? repeat : next] = new Pulse(position, now, -1, kind, repeat >= 0);
                    if (repeat < 0)
                        next = (next + 1) % pulses.Length;
                }
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    public void Dispose()
    {
        UnhookWindowsHookEx(handle);
        GC.KeepAlive(callback);
    }

    private readonly record struct Pulse(Point Position, long ReceivedAt, long ShownAt, int Button, bool Repeated);
    private delegate IntPtr MouseCallback(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int type, MouseCallback callback, IntPtr module, uint threadId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
}
