using System.Runtime.InteropServices;

namespace Chalkak;

/// <summary>
/// Opens the real confirmation dialog and update panel on a desktop of their own, so nothing appears on the screen in use.
/// </summary>
internal static class DialogTests
{
    private const uint GenericAll = 0x10000000;

    public static void Run(Action<string, bool> check)
    {
        // A thread can only move to another desktop before it owns a window, so these run on a new one. It is not a
        // single-threaded apartment because COM gives those a window at the start; nothing here needs one.
        Exception? error = null;
        var thread = new Thread(() =>
        {
            IntPtr desktop = CreateDesktop("chalkak-tests-" + Environment.ProcessId, null, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
            if (desktop == IntPtr.Zero || !SetThreadDesktop(desktop))
            {
                error = new System.ComponentModel.Win32Exception();
                return;
            }
            try
            {
                Dialogs(check);
                Panel(check);
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.Start();
        thread.Join();
        if (error is not null)
            Console.WriteLine(error);
        check("dialogs ran on their own desktop", error is null);
    }

    private static void Dialogs(Action<string, bool> check)
    {
        void Detached(string name, Form? owner)
        {
            var (bounds, topMost, inTaskbar, accepted) = Ask(owner, DialogResult.Cancel);
            Rectangle work = Screen.FromRectangle(bounds).WorkingArea;
            check($"{name}: centred on the screen", Math.Abs(Middle(bounds).X - Middle(work).X) <= 1 && Math.Abs(Middle(bounds).Y - Middle(work).Y) <= 1);
            check($"{name}: in front of other windows", topMost);
            check($"{name}: can be found in the taskbar", inTaskbar);
            check($"{name}: cancel declines", !accepted);
        }

        Detached("no owner", null);
        using var owner = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(60, 40, 700, 500) };
        _ = owner.Handle;
        Detached("hidden owner", owner);
        owner.Show();
        owner.WindowState = FormWindowState.Minimized;
        Detached("minimized owner", owner);

        owner.WindowState = FormWindowState.Normal;
        var (over, _, listed, yes) = Ask(owner, DialogResult.OK);
        check("visible owner: centred on it", Math.Abs(Middle(over).X - Middle(owner.Bounds).X) <= 1 && Math.Abs(Middle(over).Y - Middle(owner.Bounds).Y) <= 1);
        check("visible owner: no taskbar button of its own", !listed);
        check("visible owner: OK accepts", yes);
    }

    private static void Panel(Action<string, bool> check)
    {
        static UpdateProgress? Shown() => Application.OpenForms.OfType<UpdateProgress>().SingleOrDefault();

        UpdateProgress.Waiting();
        check("waiting opens no panel by itself", Shown() is null);
        UpdateProgress.Begin("9.8.7");
        UpdateProgress.Report(99);
        check("downloading shows the percentage", Shown()!.Line.StartsWith("9.8.7 받는 중 99%"));
        UpdateProgress.Waiting();
        check("waiting replaces the percentage", Shown()!.Line == "9.8.7 확인을 기다리고 있어요");
        UpdateProgress.Preparing("9.8.7");
        check("preparing replaces waiting", Shown()!.Line == "9.8.7 설치를 준비해요");
        UpdateProgress.End();
        check("the panel closes", Shown() is null);
    }

    /// <summary>Opens the dialog, reads how it is shown, then answers it.</summary>
    private static (Rectangle Bounds, bool TopMost, bool InTaskbar, bool Accepted) Ask(Form? owner, DialogResult answer)
    {
        (Rectangle, bool, bool) seen = default;
        using var timer = new System.Windows.Forms.Timer { Interval = 50 };
        timer.Tick += (_, _) =>
        {
            if (Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "찰칵 · 확인") is not { Visible: true } dialog)
                return;
            timer.Stop();
            seen = (dialog.Bounds, (GetWindowLong(dialog.Handle, -20) & 0x8) != 0, dialog.ShowInTaskbar);
            dialog.DialogResult = answer;
        };
        timer.Start();
        bool accepted = CaptureWindows.Confirm(owner, "업데이트하고 다시 시작할까요?", "고정한 캡처와 최근 결과는 닫혀요.", "업데이트");
        return (seen.Item1, seen.Item2, seen.Item3, accepted);
    }

    private static Point Middle(Rectangle area) => new(area.Left + area.Width / 2, area.Top + area.Height / 2);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, string? device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
}
