using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Chalkak;

/// <summary>What the update helper shows while Windows Installer runs.</summary>
internal enum ProgressWindow
{
    /// <summary>A small panel in the corner, like the download panel (<see cref="UpdatePanel"/>), with the elapsed time.</summary>
    Show,
    /// <summary>Builds the panel's code but shows nothing; tests use it to catch a panel that no longer compiles.</summary>
    CompileOnly,
    None
}

/// <summary>
/// Runs a downloaded installer after Chalkak has closed. A hidden PowerShell helper waits for this process to exit,
/// checks the installer's hash again, installs the per-user MSI quietly while a corner panel shows that it is installing,
/// writes the result where the next start of Chalkak reads it, and can start the app again.
/// </summary>
internal static class UpdateInstaller
{
    /// <summary>Held by the helper while it installs; a Chalkak started meanwhile waits for it instead of locking the files.</summary>
    public const string LockName = @"Local\Chalkak.Updating";
    /// <summary>Set by the helper once its panel is up (or could not be), so Chalkak can keep its own panel until then.</summary>
    public const string PanelReadyName = @"Local\Chalkak.UpdatePanelReady";
    /// <summary>The helper's own outcomes, besides Windows Installer's exit codes.</summary>
    public const int StillRunning = -3, ChangedInstaller = -2, HelperFailed = -1;

    public static string InstalledPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Chalkak", "Chalkak.exe");

    public static string LogPath => Path.Combine(UpdateChecker.Folder, "install.log");

    public static string ResultPath => Path.Combine(UpdateChecker.Folder, "result.txt");

    /// <summary>
    /// Only a copy installed by the MSI updates itself. A development build, or one copied elsewhere, would be replaced by
    /// a second installed copy instead, so those only point to the release page.
    /// </summary>
    public static bool IsInstalled(string? processPath)
    {
        if (string.IsNullOrEmpty(processPath))
            return false;
        try
        {
            return string.Equals(Path.GetFullPath(processPath), Path.GetFullPath(InstalledPath), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// The helper's PowerShell. Paths go in single-quoted literals, with the double quotes msiexec needs inside them.
    /// It installs nothing while the old process is still alive or when the installer no longer has the verified hash.
    /// </summary>
    public static string Script(int processId, UpdatePackage package, string resultPath, string log, string? relaunch, bool tray,
        string? installerProgram = null, int waitSeconds = 60, ProgressWindow window = ProgressWindow.Show, Point? anchor = null)
    {
        string msiexec = Literal(installerProgram ?? Path.Combine(Environment.SystemDirectory, "msiexec.exe"));
        string errorPath = Literal(ErrorPath(resultPath));
        string version = package.Version.ToString();
        // The lock comes first, so a Chalkak started from here on waits (Program.Main) instead of holding the files.
        var lines = new List<string>
        {
            $"$lock = New-Object System.Threading.Mutex($false, {Literal(LockName)})",
            "try { [void]$lock.WaitOne() } catch [System.Threading.AbandonedMutexException] { }",
            "$panel = $null",
            "$code = " + HelperFailed,
            $"Remove-Item -LiteralPath {errorPath} -ErrorAction SilentlyContinue"
        };
        // Then the panel: building it takes a few seconds (Add-Type compiles it), and Chalkak keeps its own panel up until
        // this one shows, so the person never sees nothing. Whatever goes wrong with it only costs the panel.
        if (window != ProgressWindow.None)
        {
            lines.Add("try {");
            lines.Add("  Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @'");
            lines.Add(WindowSource);
            lines.Add("'@");
            if (window == ProgressWindow.Show)
            {
                string text = string.Join(", ", new[] { "찰칵 업데이트", $"{version} 설치를 준비해요", $"{version} 설치 중",
                    $"{version} 설치를 마쳤어요", "업데이트를 설치하지 못했어요", "초", "분" }.Select(Literal));
                string at = anchor is { } point ? FormattableString.Invariant($"[int[]]@({point.X}, {point.Y})") : "$null";
                lines.Add($"  $panel = [ChalkakUpdateWindow]::Start([string[]]@({text}), ${(relaunch is null ? "true" : "false")}, {at})");
            }
            lines.Add($"}} catch {{ try {{ Add-Content -LiteralPath {errorPath} -Encoding UTF8 -Value ('progress window: ' + ($_ | Out-String)) }} catch {{ }} }}");
            if (window == ProgressWindow.Show)
                lines.Add($"try {{ $ready = [System.Threading.EventWaitHandle]::OpenExisting({Literal(PanelReadyName)}); try {{ [void]$ready.Set() }} finally {{ $ready.Dispose() }} }} catch {{ }}");
        }
        lines.AddRange(
        [
            "try {",
            $"  Wait-Process -Id {processId} -Timeout {waitSeconds} -ErrorAction SilentlyContinue",
            $"  if (Get-Process -Id {processId} -ErrorAction SilentlyContinue) {{ $code = {StillRunning} }}",
            $"  elseif ((Get-FileHash -LiteralPath {Literal(package.Path)} -Algorithm SHA256 -ErrorAction SilentlyContinue).Hash -ne {Literal(package.Sha256)}) {{ $code = {ChangedInstaller} }}",
            "  else {",
            "    if ($panel) { try { $panel.Installing() } catch { } }",
            $"    $exit = (Start-Process -FilePath {msiexec} -ArgumentList @('/i', {Literal(Quoted(package.Path))}, '/qn', '/norestart', '/l*v', {Literal(Quoted(log))}) -Wait -PassThru).ExitCode",
            "    if ($null -ne $exit) { $code = $exit }",
            "  }",
            $"}} catch {{ try {{ Add-Content -LiteralPath {errorPath} -Encoding UTF8 -Value ($_ | Out-String) }} catch {{ }} }}",
            $"try {{ Set-Content -LiteralPath {Literal(resultPath)} -Value \"$code {package.Version}\" -Encoding ASCII }} catch {{ }}",
            "$lock.ReleaseMutex()",
            // Lets the panel show the outcome (or close, when Chalkak starts again and says it itself) before this process ends.
            "if ($panel) { try { $panel.Finish($code -eq 0 -or $code -eq 3010 -or $code -eq 1641) } catch { } }"
        ]);
        if (relaunch is not null)
            lines.Add($"if ($code -ne {StillRunning}) {{ Start-Process -FilePath {Literal(relaunch)}{(tray ? $" -ArgumentList '{StartupRegistration.TrayArgument}'" : "")} }}");
        return string.Join("\n", lines);
    }

    /// <summary>
    /// The helper's corner panel, compiled by Windows PowerShell 5.1's Add-Type, so C# 5 only. It matches the download panel
    /// (<see cref="UpdatePanel"/>) and runs on its own thread while the script waits and installs: "preparing" until
    /// <c>Installing()</c>, then the elapsed install time with a moving bar until <c>Finish(bool)</c>. When Chalkak will not
    /// start again it shows the outcome for a few seconds; otherwise it closes and the new Chalkak says it. It never takes focus.
    /// Text comes from the script as {title, preparing, installing, installed, failed, seconds, minutes}.
    /// </summary>
    internal static readonly string WindowSource = $$"""
        using System;
        using System.Drawing;
        using System.Runtime.InteropServices;
        using System.Threading;
        using System.Windows.Forms;

        public class ChalkakUpdateWindow : Form
        {
            [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
            [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
            [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point point, uint flags);
            [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
            [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
            static bool perMonitor;

            readonly string[] text;
            readonly bool lingers;
            readonly System.Windows.Forms.Timer clock = new System.Windows.Forms.Timer();
            readonly float scale;
            Thread thread;
            DateTime installStarted;
            DateTime finished;
            bool succeeded;
            volatile int stage;

            /// <summary>
            /// Shows the panel on its own thread and returns once it is up. Anything that goes wrong on that thread is caught
            /// there (an exception escaping it would end the whole helper before it installs) and thrown here for the script
            /// to log; a panel that is not up within 15 seconds is given up and closed if it appears later.
            /// </summary>
            public static ChalkakUpdateWindow Start(string[] text, bool lingers, int[] anchor)
            {
                try { perMonitor = SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch (Exception) { }
                if (!perMonitor)
                    try { SetProcessDPIAware(); } catch (Exception) { }
                object gate = new object();
                ChalkakUpdateWindow window = null;
                bool abandoned = false;
                Exception failure = null;
                ManualResetEvent shown = new ManualResetEvent(false);
                Thread thread = new Thread(delegate()
                {
                    try
                    {
                        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, true);
                        Application.EnableVisualStyles();
                        ChalkakUpdateWindow created = new ChalkakUpdateWindow(text, lingers, anchor);
                        created.Shown += delegate
                        {
                            lock (gate)
                            {
                                if (abandoned)
                                    created.Close();
                                else
                                    window = created;
                            }
                            shown.Set();
                        };
                        Application.Run(created);
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { shown.Set(); }
                });
                thread.SetApartmentState(ApartmentState.STA);
                thread.IsBackground = true;
                thread.Start();
                shown.WaitOne(15000);
                lock (gate)
                {
                    if (window == null)
                    {
                        abandoned = true;
                        if (failure != null)
                            throw new InvalidOperationException("The update panel failed.", failure);
                        return null;
                    }
                    window.thread = thread;
                    return window;
                }
            }

            ChalkakUpdateWindow(string[] text, bool lingers, int[] anchor)
            {
                this.text = text;
                this.lingers = lingers;
                // Per-monitor where Windows allows it, so the panel is as sharp and as large as Chalkak's on that monitor.
                // The monitor Chalkak's own panel was on; the pointer's when there was none (an install on quit).
                Point target = anchor != null ? new Point(anchor[0], anchor[1]) : Cursor.Position;
                uint dpi = 0;
                if (perMonitor)
                {
                    try
                    {
                        uint x, y;
                        if (GetDpiForMonitor(MonitorFromPoint(target, 2), 0, out x, out y) == 0)
                            dpi = x;
                    }
                    catch (Exception) { }
                }
                if (dpi == 0)
                    using (Graphics screen = Graphics.FromHwnd(IntPtr.Zero))
                        dpi = (uint)screen.DpiX;
                scale = dpi / 96f;
                Text = text[0];
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                BackColor = Color.FromArgb({{UpdatePanel.Background.R}}, {{UpdatePanel.Background.G}}, {{UpdatePanel.Background.B}});
                Opacity = {{UpdatePanel.Opacity.ToString(System.Globalization.CultureInfo.InvariantCulture)}};
                DoubleBuffered = true;
                Size = new Size(Px({{UpdatePanel.Width}}), Px({{UpdatePanel.Height}}));
                Rectangle work = Screen.FromPoint(target).WorkingArea;
                Location = new Point(work.Right - Width - Px({{UpdatePanel.Margin}}), work.Bottom - Height - Px({{UpdatePanel.Margin}}));
                clock.Interval = 50;
                clock.Tick += delegate { Tick(); };
                clock.Start();
            }

            /// <summary>Windows Installer starts now; the elapsed time counts from here.</summary>
            public void Installing()
            {
                installStarted = DateTime.Now;
                stage = 1;
            }

            /// <summary>The install ended. Waits, at most a few seconds, until the panel has shown that and closed.</summary>
            public void Finish(bool succeeded)
            {
                this.succeeded = succeeded;
                finished = DateTime.Now;
                stage = 2;
                if (thread != null)
                    thread.Join(5000);
            }

            int Px(int value) { return (int)Math.Round(value * scale); }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams parameters = base.CreateParams;
                    parameters.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008;
                    return parameters;
                }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                try { int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch (Exception) { }
            }

            protected override void OnMouseClick(MouseEventArgs e)
            {
                base.OnMouseClick(e);
                Close();
            }

            void Tick()
            {
                if (stage == 2 && (!lingers || DateTime.Now - finished > TimeSpan.FromSeconds(3)))
                {
                    Close();
                    return;
                }
                Invalidate();
            }

            string Elapsed()
            {
                int seconds = Math.Max(0, (int)(DateTime.Now - installStarted).TotalSeconds);
                return seconds < 60 ? seconds + text[5] : seconds / 60 + text[6] + " " + seconds % 60 + text[5];
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(BackColor);
                Color outline = Color.FromArgb({{UpdatePanel.Edge.R}}, {{UpdatePanel.Edge.G}}, {{UpdatePanel.Edge.B}});
                using (Pen edge = new Pen(outline))
                    g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
                int now = stage;
                bool done = now == 2;
                Color tone = done && !succeeded ? Color.FromArgb({{UpdatePanel.Failed.R}}, {{UpdatePanel.Failed.G}}, {{UpdatePanel.Failed.B}})
                    : Color.FromArgb({{UpdatePanel.Bar.R}}, {{UpdatePanel.Bar.G}}, {{UpdatePanel.Bar.B}});
                TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
                using (Font strong = new Font("{{UpdatePanel.FontName}}", 12f * scale, FontStyle.Bold, GraphicsUnit.Pixel))
                    TextRenderer.DrawText(g, text[0], strong, new Rectangle(Px(16), Px(14), Width - Px(32), Px(20)),
                        Color.FromArgb({{UpdatePanel.Title.R}}, {{UpdatePanel.Title.G}}, {{UpdatePanel.Title.B}}), flags);
                string line = done ? (succeeded ? text[3] : text[4]) : now == 1 ? text[2] + " · " + Elapsed() : text[1];
                using (Font caption = new Font("{{UpdatePanel.FontName}}", 11f * scale, GraphicsUnit.Pixel))
                    TextRenderer.DrawText(g, line, caption, new Rectangle(Px(16), Px(36), Width - Px(32), Px(18)),
                        Color.FromArgb({{UpdatePanel.Detail.R}}, {{UpdatePanel.Detail.G}}, {{UpdatePanel.Detail.B}}), flags);
                Rectangle track = new Rectangle(Px(16), Height - Px(18), Width - Px(32), Px(4));
                using (SolidBrush brush = new SolidBrush(outline))
                    g.FillRectangle(brush, track);
                using (SolidBrush brush = new SolidBrush(tone))
                {
                    if (done)
                        g.FillRectangle(brush, track);
                    else
                    {
                        // No percentage comes from a quiet install, so a segment sweeps across instead.
                        double phase = (Environment.TickCount & int.MaxValue) % 1600 / 1600.0;
                        int width = track.Width / 3;
                        Rectangle bar = Rectangle.Intersect(track, new Rectangle(track.Left - width + (int)((track.Width + width) * phase), track.Top, width, track.Height));
                        if (bar.Width > 0)
                            g.FillRectangle(brush, bar);
                    }
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                    clock.Dispose();
                base.Dispose(disposing);
            }
        }
        """;

    /// <summary>
    /// Whether the update to <paramref name="target"/> took, judged by the version now running. A release candidate has the
    /// number of the release it leads to, so a pre-release still on that number is judged by the installer's exit code.
    /// 3010 is left out there: the old build still running means the files wait for Windows to restart.
    /// </summary>
    public static bool Succeeded(int code, Version target, string currentText)
    {
        Version current = UpdateChecker.ParseVersion(currentText) ?? new Version(0, 0, 0);
        if (current == target && UpdateChecker.IsPrerelease(currentText))
            return code is 0 or 1641;
        return current >= target;
    }

    /// <summary>
    /// Drops indentation, blank lines and comment lines, which keeps the command line well under Windows' 32,767 characters.
    /// Nothing else changes: a script that unpacks itself and runs the result is what antivirus software looks for. The
    /// here-string holds C#, where comments start with // and a leading # is code; its closing mark stays in column 1.
    /// </summary>
    public static string Compact(string script)
    {
        var lines = new List<string>();
        string? closer = null; // The closing mark of the here-string being read.
        foreach (string line in script.Split('\n').Select(raw => raw.TrimEnd('\r')))
        {
            string code = line.Trim();
            if (closer is not null && line.StartsWith(closer, StringComparison.Ordinal))
                closer = null;
            else if (code.Length == 0 || code.StartsWith(closer is null ? "#" : "//", StringComparison.Ordinal))
                continue;
            else if (closer is not null && code.StartsWith(closer, StringComparison.Ordinal))
            {
                // Indented, so not the end of the here-string; it must not become one.
                lines.Add(line);
                continue;
            }
            else if (closer is null && (code.EndsWith(" @'", StringComparison.Ordinal) || code.EndsWith(" @\"", StringComparison.Ordinal)))
                closer = code[^1] + "@";
            lines.Add(code);
        }
        return string.Join("\n", lines);
    }

    public static string HelperScript(UpdatePackage package, bool relaunch, bool tray) =>
        Script(Environment.ProcessId, package, ResultPath, LogPath, relaunch ? InstalledPath : null, tray, anchor: UpdatePanel.Anchor);

    /// <summary>Where the helper writes the error that stopped it, next to the result file.</summary>
    public static string ErrorPath(string resultPath) => Path.Combine(Path.GetDirectoryName(resultPath)!, "helper-error.txt");

    public static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    /// <summary>A hidden Windows PowerShell 5.1 running the script.</summary>
    public static ProcessStartInfo StartInfo(string script)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-EncodedCommand", Encode(Compact(script)) })
            info.ArgumentList.Add(argument);
        // Started from PowerShell 7, Chalkak inherits its module path, and Windows PowerShell would then miss Get-FileHash. Without it, 5.1 uses its own.
        info.Environment.Remove("PSModulePath");
        return info;
    }

    /// <summary>
    /// Starts the helper. The caller exits right after this returns true, or after <paramref name="panelReady"/> (an event named
    /// <see cref="PanelReadyName"/>, created before this call) is set, to keep its own panel up until the helper's appears.
    /// </summary>
    public static bool TryStart(UpdatePackage package, bool relaunch, bool tray)
    {
        string script = HelperScript(package, relaunch, tray);
        try
        {
            using Process? helper = Process.Start(StartInfo(script));
            return helper is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>Reads and removes what the last helper left: its exit code and the version it tried to install.</summary>
    public static (int Code, Version Target)? TakeResult(string resultPath)
    {
        try
        {
            if (!File.Exists(resultPath))
                return null;
            string[] parts = File.ReadAllText(resultPath).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            File.Delete(resultPath);
            return parts.Length == 2 && int.TryParse(parts[0], out int code) && UpdateChecker.ParseVersion(parts[1]) is { } target
                ? (code, target) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Waits while an update helper installs, so a Chalkak started by hand does not hold the files it replaces.</summary>
    public static void WaitForInstall()
    {
        try
        {
            using var updating = new Mutex(false, LockName);
            bool owned;
            try { owned = updating.WaitOne(TimeSpan.FromMinutes(5)); }
            catch (AbandonedMutexException) { owned = true; }
            if (owned)
                updating.ReleaseMutex();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { }
    }

    /// <summary>PowerShell also ends a single-quoted string at the typographic quotes, so each of those is doubled too.</summary>
    private static string Literal(string text)
    {
        var literal = new StringBuilder("'");
        foreach (char c in text)
        {
            literal.Append(c);
            if (c is '\'' or '‘' or '’' or '‚' or '‛')
                literal.Append(c);
        }
        return literal.Append('\'').ToString();
    }

    private static string Quoted(string path) => "\"" + path + "\"";
}
