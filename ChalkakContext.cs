using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.VisualBasic.FileIO;

namespace Chalkak;

internal enum CaptureMode { Region, Gif, FullScreen, Scroll, Repeat, Text }

internal sealed class ChalkakContext : ApplicationContext
{
    private const string AppName = "찰칵 (chalkak)";
    private const string PngFilter = "PNG 이미지 (*.png)|*.png";
    private const string JpegFilter = "JPEG 이미지 (*.jpg)|*.jpg;*.jpeg";
    private readonly CapturePreferences settings = CapturePreferences.Load();
    private readonly GlobalShortcuts shortcuts = new();
    private readonly ContextMenuStrip menu = Appearance.PopupMenu();
    private readonly Icon icon = Appearance.CreateIcon(SystemInformation.SmallIconSize);
    private readonly NotifyIcon tray;
    private readonly List<PinnedCapture> pins = [];
    private readonly PinCommands pinCommands;
    private readonly List<RecentResult> sessionResults = [];
    private CancellationTokenSource? recording;
    /// <summary>While a repeated capture runs: take a shot now, and stop.</summary>
    private (Action Shoot, Action Stop)? repeating;
    private bool exitAfterRepeat;
    private HomeWindow? home;
    private Bitmap? quickImage;
    private Rectangle quickArea;
    private bool quickSaved;
    private bool busy;
    private int recentRefresh;
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 60_000 };
    private readonly HttpClient updateHttp = UpdateChecker.CreateClient();
    /// <summary>Only the copy the MSI installed replaces itself; other builds point to the release page.</summary>
    private readonly bool installedCopy = UpdateInstaller.IsInstalled(Environment.ProcessPath);
    /// <summary>The newer release the last check found, and its installer once downloaded and verified.</summary>
    private UpdateRelease? update;
    private UpdatePackage? updatePackage;
    private Task<string>? updateCheck;
    private bool updateDownloading;
    private int downloadPercent;
    private string? updateError;
    private bool checkedThisRun;
    private string? announcedUpdate;
    /// <summary>Set once the app is closing, so nothing starts a second installer or reopens the app meanwhile.</summary>
    private bool exiting;

    public ChalkakContext()
    {
        bool[] registered = new[] { settings.ScreenshotHotkey, settings.GifHotkey, settings.FullScreenHotkey, settings.ScrollHotkey, settings.RepeatHotkey, settings.TextHotkey }
            .Where(key => key != Keys.None).Select(shortcuts.Register).ToArray();

        var open = Appearance.TrayItem("찰칵 열기", ShowHome);
        var updateItem = Appearance.TrayItem("업데이트", InstallUpdate);
        var region = Appearance.TrayItem("캡처", async () => await CaptureAsync(CaptureMode.Region, fromMenu: true));
        var repeat = Appearance.TrayItem("반복 캡처", async () => await CaptureAsync(CaptureMode.Repeat, fromMenu: true));
        var repeatStop = Appearance.TrayItem("반복 캡처 정지", StopRepeat);
        var scroll = Appearance.TrayItem("스크롤 캡처", async () => await CaptureAsync(CaptureMode.Scroll, fromMenu: true));
        var text = Appearance.TrayItem("텍스트 추출", async () => await CaptureAsync(CaptureMode.Text, fromMenu: true));
        var gif = Appearance.TrayItem("GIF 녹화", async () => await CaptureAsync(CaptureMode.Gif, fromMenu: true));
        var stop = Appearance.TrayItem("GIF 녹화 정지", StopRecording);
        var folder = Appearance.TrayItem("저장 폴더 열기", OpenSaveFolder);
        var closePins = Appearance.TrayItem("모든 고정 닫기", CloseAllPins);
        var pinSeparator = new ToolStripSeparator();
        var exit = Appearance.TrayItem("종료", Exit);
        menu.Items.AddRange([open, updateItem, new ToolStripSeparator(), region, repeat, repeatStop, scroll, text, gif, stop, new ToolStripSeparator(),
            folder, closePins, pinSeparator, exit]);
        void RefreshMenu()
        {
            open.Enabled = region.Enabled = repeat.Enabled = scroll.Enabled = text.Enabled = gif.Enabled = updateItem.Enabled = !busy;
            updateItem.Visible = update is not null;
            updateItem.Enabled &= !updateDownloading;
            updateItem.Text = update is null ? "업데이트" : updateDownloading ? $"업데이트 받는 중 ({downloadPercent}%)" :
                installedCopy ? $"업데이트 ({update.Version})" : $"새 버전 {update.Version} 보기";
            // A repeated capture can run for hours; leaving the app stops it first.
            exit.Enabled = !busy || repeating is not null;
            region.ShortcutKeyDisplayString = shortcuts.Display(settings.ScreenshotHotkey);
            repeat.ShortcutKeyDisplayString = repeatStop.ShortcutKeyDisplayString = shortcuts.Display(settings.RepeatHotkey);
            scroll.ShortcutKeyDisplayString = shortcuts.Display(settings.ScrollHotkey);
            text.ShortcutKeyDisplayString = shortcuts.Display(settings.TextHotkey);
            gif.ShortcutKeyDisplayString = stop.ShortcutKeyDisplayString = shortcuts.Display(settings.GifHotkey);
            stop.Visible = recording is not null;
            gif.Visible = recording is null;
            repeatStop.Visible = repeating is not null;
            repeat.Visible = repeating is null;
            closePins.Visible = pins.Count > 0;
            closePins.Text = pins.Count > 1 ? $"모든 고정 닫기 ({pins.Count})" : "모든 고정 닫기";
        }
        menu.Opening += (_, _) => RefreshMenu();

        tray = new NotifyIcon { Icon = icon, Text = AppName, ContextMenuStrip = menu, Visible = true };
        // NotifyIcon sizes and places the menu before Opening runs, so rows changed only there leave it floating
        // away from the icon. The right button press (also sent when the menu is opened with the keyboard) comes first.
        tray.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
                RefreshMenu();
        };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ShowHome();
        };

        pinCommands = new PinCommands(CopyFromPinAsync, SaveFromPin, EditFromPin, CloseAllPins);

        shortcuts.HomeRequested += ShowHome;
        shortcuts.Pressed += async key =>
        {
            // While a shortcut field is listening, a registered hotkey is swallowed by Windows; hand it to the field instead.
            if (home?.TryRecordShortcut(key) == true)
                return;
            // During a repeated capture the capture key takes another shot of the same area, and the repeat key stops it.
            if (repeating is { } run)
            {
                if (key == settings.ScreenshotHotkey)
                    run.Shoot();
                else if (key == settings.RepeatHotkey)
                    run.Stop();
                return;
            }
            if (key == settings.GifHotkey)
            {
                if (recording is not null)
                    StopRecording();
                else
                    await CaptureAsync(CaptureMode.Gif);
            }
            else if (key == settings.ScreenshotHotkey)
                await CaptureAsync(CaptureMode.Region);
            else if (key == settings.FullScreenHotkey)
                await CaptureAsync(CaptureMode.FullScreen);
            else if (key == settings.ScrollHotkey)
                await CaptureAsync(CaptureMode.Scroll);
            else if (key == settings.TextHotkey)
                await CaptureAsync(CaptureMode.Text);
            else if (key == settings.RepeatHotkey)
                await CaptureAsync(CaptureMode.Repeat);
        };

        // News the person did not ask for waits for the notification on screen, and for a capture to be over.
        Toast.HoldBackground = () => busy || exiting;
        if (registered.Contains(false))
            Notify("단축키 일부를 등록하지 못했어요", ToastKind.Error,
                "다른 앱이 같은 조합을 쓰고 있어요. 찰칵 열기 > 단축키에서 바꾸거나 알림 영역 메뉴로 캡처할 수 있어요.", background: true);

        UpdateChecker.CleanUp(UpdateChecker.Folder, UpdateChecker.CurrentVersion);
        ReportUpdateResult();
        updateTimer.Tick += async (_, _) => await TickUpdatesAsync();
        updateTimer.Start();
    }

    /// <summary>
    /// Tells how the last update went, whether it ran on restart or when the app was closed. A failed version is not
    /// installed automatically again, so a persistent installer error cannot restart the app over and over.
    /// </summary>
    private void ReportUpdateResult()
    {
        if (UpdateInstaller.TakeResult(UpdateInstaller.ResultPath) is not (int code, Version target))
            return;
        if (UpdateInstaller.Succeeded(code, target, UpdateChecker.CurrentText))
        {
            settings.FailedUpdate = null;
            Notify("찰칵을 업데이트했어요", ToastKind.Success, $"지금 버전: {UpdateChecker.CurrentVersion}", background: true);
        }
        else
        {
            settings.FailedUpdate = target.ToString();
            Notify(code == 3010 ? "Windows를 다시 시작하면 업데이트가 끝나요" : "업데이트를 설치하지 못했어요",
                code == 3010 ? ToastKind.Info : ToastKind.Error, code switch
                {
                    3010 => $"{target} 설치가 다시 시작을 기다리고 있어요.",
                    UpdateInstaller.StillRunning => "이전 찰칵이 제때 닫히지 않아 설치하지 않았어요. 메인 창에서 다시 시도할 수 있어요.",
                    UpdateInstaller.ChangedInstaller => "받아 둔 설치 파일이 확인한 것과 달라 설치하지 않았어요.",
                    1618 => "다른 프로그램을 설치하는 중이었어요. 잠시 뒤 메인 창에서 다시 시도해 주세요.",
                    _ => $"설치 프로그램이 코드 {code}로 끝났어요. 기록: {UpdateInstaller.LogPath}"
                }, background: true);
        }
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Automatic installs skip a version that failed before; the person can still start it by hand.</summary>
    private bool AutoInstalls => settings.UpdateMode == UpdateMode.Auto && installedCopy &&
        update is { } release && release.Version.ToString() != settings.FailedUpdate;

    private bool PackageReady => updatePackage is { } package && File.Exists(package.Path);

    /// <summary>
    /// Checks a minute after start and then once a day, waking every ten minutes. In automatic mode it also retries a
    /// failed download on each wake, and installs at the first moment nothing would be lost.
    /// </summary>
    private async Task TickUpdatesAsync()
    {
        if (exiting)
            return;
        updateTimer.Interval = 10 * 60_000;
        if (settings.UpdateMode == UpdateMode.Off)
            return;
        DateTime now = DateTime.Now;
        if (!checkedThisRun || settings.LastUpdateCheck is not DateTime last || now - last >= TimeSpan.FromHours(24) || now < last)
            await CheckUpdateAsync(manual: false);
        if (exiting || !AutoInstalls)
            return;
        if (!PackageReady)
            await DownloadUpdateAsync();
        else if (NothingToLose())
            StartUpdate(relaunch: true, tray: true);
    }

    /// <summary>Runs one check at a time; asking again while one runs waits for the same answer.</summary>
    private Task<string> CheckUpdateAsync(bool manual)
    {
        if (updateCheck is { IsCompleted: false } running)
            return running;
        return updateCheck = RunUpdateCheckAsync(manual);
    }

    private async Task<string> RunUpdateCheckAsync(bool manual)
    {
        checkedThisRun = true;
        UpdateRelease? found;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            found = await UpdateChecker.FindAsync(updateHttp, UpdateChecker.CurrentText, settings.UpdatePrerelease, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or IOException or
            FormatException or InvalidOperationException)
        {
            return "업데이트를 확인하지 못했어요. 인터넷 연결을 확인해 주세요.";
        }

        settings.LastUpdateCheck = DateTime.Now;
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        SetUpdate(found);
        if (found is null)
            return "최신 버전을 쓰고 있어요.";
        if (AutoInstalls)
            _ = DownloadUpdateAsync();
        else if (!manual && settings.UpdateMode != UpdateMode.Off && announcedUpdate != found.Tag)
        {
            announcedUpdate = found.Tag;
            Notify("찰칵 새 버전이 나왔어요", ToastKind.Info,
                installedCopy ? $"{found.Version} · 지금 업데이트하거나 나중에 메인 창에서 할 수 있어요." : $"{found.Version} · 릴리스 페이지에서 새 설치 파일을 받을 수 있어요.",
                [new ToastAction(installedCopy ? "업데이트" : "릴리스 보기", installedCopy ? EditorIcon.Check : EditorIcon.OpenExternal, InstallUpdate)], background: true);
        }
        return $"새 버전이 있어요 ({found.Version}).";
    }

    private void SetUpdate(UpdateRelease? found)
    {
        if (found?.Tag != update?.Tag)
            updatePackage = null;
        update = found;
        ShowUpdateState();
    }

    /// <summary>The main window's update button: the version to install, or how far the download has come.</summary>
    private void ShowUpdateState() =>
        home?.ShowUpdate(update?.Version.ToString(), installedCopy, updateDownloading ? downloadPercent : null);

    /// <summary>Downloads the found release once; a stalled or broken download fails within minutes and can be retried.</summary>
    private async Task<bool> DownloadUpdateAsync()
    {
        if (update is not { } release)
            return false;
        if (PackageReady)
            return true;
        if (updateDownloading)
            return false;
        updateDownloading = true;
        downloadPercent = 0;
        ShowUpdateState();
        // Reports are posted to this thread and may arrive after the download ends, so late ones are ignored.
        var progress = new Progress<int>(percent =>
        {
            if (!updateDownloading)
                return;
            downloadPercent = percent;
            ShowUpdateState();
            UpdateProgress.Report(percent);
        });
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            UpdatePackage package = await UpdateChecker.DownloadAsync(updateHttp, release, UpdateChecker.Folder, limit.Token, progress: progress);
            if (update?.Tag == release.Tag)
                updatePackage = package;
            updateError = null;
            return updatePackage is not null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or
            InvalidDataException or InvalidOperationException)
        {
            updateError = ex is OperationCanceledException ? "다운로드가 멈춰서 중단했어요. 잠시 뒤 다시 시도해 주세요." : ex.Message;
            return false;
        }
        finally
        {
            updateDownloading = false;
            ShowUpdateState();
        }
    }

    /// <summary>The person asked to update: download if needed, warn about what closes, then hand over to the installer.</summary>
    private async void InstallUpdate()
    {
        if (exiting || update is not { } release || busy || home?.IsChoosingFolder == true)
            return;
        if (!installedCopy)
        {
            OpenPage(release.Page ?? new Uri("https://github.com/Itneun-Lab/chalkak/releases"));
            return;
        }
        if (updateDownloading)
        {
            Notify("업데이트 파일을 받는 중이에요", ToastKind.Info, "다 받은 뒤 다시 눌러 주세요.");
            return;
        }
        if (!PackageReady)
        {
            // The panel stays up until Chalkak closes, and the update helper then shows its own in the same place.
            UpdateProgress.Begin(release.Version.ToString());
            if (!await DownloadUpdateAsync())
            {
                UpdateProgress.End();
                if (!exiting)
                    Notify("업데이트 파일을 받지 못했어요", ToastKind.Error, updateError);
                return;
            }
        }
        // The download took a while: the person may have started something, opened a folder picker, or quit meanwhile.
        if (exiting)
            return;
        if (busy || recording is not null || repeating is not null || home?.IsChoosingFolder == true)
        {
            UpdateProgress.End();
            Notify("업데이트를 준비했어요", ToastKind.Info, "지금 하는 작업을 마친 뒤 업데이트를 다시 눌러 주세요.");
            return;
        }

        busy = true;
        try
        {
            if (pins.Count > 0 || sessionResults.Count > 0)
            {
                UpdateProgress.Waiting();
                if (!CaptureWindows.Confirm(home, "업데이트하고 다시 시작할까요?",
                        "고정한 캡처와 이번 실행에서 복사·고정한 최근 결과는 닫혀요. 저장한 파일은 그대로 남아요.", "업데이트"))
                    return;
            }
            bool tray = home is not { Visible: true };
            // Shown while the helper builds its own panel, which then takes the same place; see StartUpdate.
            UpdateProgress.Preparing(release.Version.ToString());
            if (!StartUpdate(relaunch: true, tray, waitForPanel: true))
                Notify("업데이트를 시작하지 못했어요", ToastKind.Error, "업데이트 파일을 다시 받아 주세요.");
        }
        finally
        {
            // Still running means the update did not start. Once it has, Chalkak stays busy (tray menu off) while it waits to close.
            if (!exiting)
            {
                busy = false;
                UpdateProgress.End();
            }
        }
    }

    /// <summary>
    /// Hands the downloaded installer to the helper and closes; the helper starts the updated app again. With
    /// <paramref name="waitForPanel"/>, the windows go away at once but Chalkak (and its corner panel) stays until the helper's
    /// panel is up, at most 15 seconds, so the person always sees that the update is going on.
    /// </summary>
    private bool StartUpdate(bool relaunch, bool tray, bool waitForPanel = false)
    {
        if (exiting)
            return false;
        if (!PackageReady)
        {
            updatePackage = null;
            return false;
        }
        EventWaitHandle? panelReady = null;
        if (waitForPanel)
        {
            try
            {
                panelReady = new EventWaitHandle(false, EventResetMode.ManualReset, UpdateInstaller.PanelReadyName);
                // An event left set by an earlier helper would end the wait before this helper's panel is up.
                panelReady.Reset();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException) { }
        }
        if (!UpdateInstaller.TryStart(updatePackage!, relaunch, tray))
        {
            panelReady?.Dispose();
            return false;
        }
        exiting = true;
        updateTimer.Stop();
        if (panelReady is null)
        {
            ExitThread();
            return true;
        }
        // Nothing is left to act on while waiting; the person already agreed that pinned captures close.
        home?.Hide();
        Toast.CloseAll();
        CloseAllPins();
        this.tray.Visible = false;
        ExitWhenPanelReady(panelReady);
        return true;
    }

    private async void ExitWhenPanelReady(EventWaitHandle panelReady)
    {
        try { await Task.Run(() => panelReady.WaitOne(TimeSpan.FromSeconds(15))); }
        finally
        {
            panelReady.Dispose();
            ExitThread();
        }
    }

    /// <summary>Nothing on screen or in memory would be lost by restarting now.</summary>
    private bool NothingToLose() =>
        !busy && recording is null && repeating is null && pins.Count == 0 && sessionResults.Count == 0 &&
        home is not { Visible: true } && home?.IsChoosingFolder != true && !Toast.IsShowing;

    /// <summary>Leaves the app; in automatic mode a downloaded update is installed after it closes.</summary>
    private void Quit()
    {
        if (exiting)
            return;
        exiting = true;
        updateTimer.Stop();
        if (AutoInstalls && PackageReady)
            UpdateInstaller.TryStart(updatePackage!, relaunch: false, tray: false);
        ExitThread();
    }

    private static void OpenPage(Uri page)
    {
        try { Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    public void ShowHome()
    {
        if (busy)
            return;

        home ??= new HomeWindow(settings, new HomeCommands(
            Region: async () => await CaptureAsync(CaptureMode.Region),
            Repeat: async () => await CaptureAsync(CaptureMode.Repeat),
            Scroll: async () => await CaptureAsync(CaptureMode.Scroll),
            Gif: async () => await CaptureAsync(CaptureMode.Gif),
            SaveSettings: SaveHomePreferences,
            ApplyShortcuts: ApplyShortcuts,
            RequestClose: CloseHome,
            Recent: UseRecent,
            OpenFolder: OpenSaveFolder,
            ViewClipboard: ViewClipboard,
            StartupEnabled: StartupRegistration.IsEnabled,
            SetStartup: StartupRegistration.TrySet,
            CheckUpdate: () => CheckUpdateAsync(manual: true),
            InstallUpdate: InstallUpdate));
        ShowUpdateState();
        RefreshShortcutLabels();
        home.Reveal(activate: true);
        RefreshRecent();
    }

    private string? ApplyShortcuts(ShortcutSet set)
    {
        Keys[] keys = [set.Screenshot, set.Gif, set.FullScreen, set.Scroll, set.Repeat, set.Text];
        if (!keys.All(CaptureShortcut.IsSupported))
            return "지원되는 단축키를 선택해 주세요.";
        if (set.Screenshot != Keys.None && set.Screenshot == set.Gif)
            return "캡처와 GIF에는 서로 다른 단축키를 사용해 주세요.";
        if (keys.Where(key => key != Keys.None).GroupBy(key => key).Any(same => same.Count() > 1))
            return "같은 단축키를 두 기능에 함께 사용할 수 없어요.";

        var missing = keys.Where(key => key != Keys.None && !shortcuts.IsRegistered(key)).Distinct().ToArray();
        foreach (Keys key in missing)
        {
            if (shortcuts.Register(key))
                continue;
            foreach (Keys candidate in missing)
                shortcuts.Unregister(candidate);
            return $"{CaptureShortcut.Format(key)}을(를) 등록할 수 없어요. 다른 조합을 선택해 주세요.";
        }

        var previous = (settings.ScreenshotHotkey, settings.GifHotkey, settings.FullScreenHotkey, settings.ScrollHotkey, settings.RepeatHotkey, settings.TextHotkey);
        (settings.ScreenshotHotkey, settings.GifHotkey, settings.FullScreenHotkey, settings.ScrollHotkey, settings.RepeatHotkey, settings.TextHotkey) =
            (set.Screenshot, set.Gif, set.FullScreen, set.Scroll, set.Repeat, set.Text);
        if (!SavePreferences())
        {
            (settings.ScreenshotHotkey, settings.GifHotkey, settings.FullScreenHotkey, settings.ScrollHotkey, settings.RepeatHotkey, settings.TextHotkey) = previous;
            foreach (Keys candidate in missing)
                shortcuts.Unregister(candidate);
            return "단축키 설정을 저장할 수 없어요.";
        }

        shortcuts.Keep(keys);
        RefreshShortcutLabels();
        return null;
    }

    private void RefreshShortcutLabels() => home?.UpdateShortcuts(shortcuts.Display(settings.ScreenshotHotkey),
        shortcuts.Display(settings.RepeatHotkey), shortcuts.Display(settings.ScrollHotkey), shortcuts.Display(settings.GifHotkey));

    private void CloseHome()
    {
        if (busy || home?.IsChoosingFolder == true)
            return;

        CloseBehavior action = settings.CloseBehavior;
        if (action is not (CloseBehavior.Tray or CloseBehavior.Exit))
        {
            busy = true;
            try
            {
                (action, bool remember) = CaptureWindows.ChooseCloseBehavior(home!);
                if (remember && action != CloseBehavior.Ask)
                {
                    var previous = settings.CloseBehavior;
                    settings.CloseBehavior = action;
                    if (!SavePreferences())
                        settings.CloseBehavior = previous;
                    home!.SyncCloseBehavior();
                }
            }
            finally { busy = false; }
        }

        if (action == CloseBehavior.Tray)
            home!.Hide();
        else if (action == CloseBehavior.Exit)
            Quit();
    }

    private async Task CaptureAsync(CaptureMode mode, bool fromMenu = false)
    {
        if (busy || home?.IsChoosingFolder == true)
            return;
        // Say why text cannot be read before the capture screen opens, not after an area has been picked.
        IReadOnlyList<OcrLanguage>? textLanguages = null;
        if (mode == CaptureMode.Text && (textLanguages = TextLanguages()) is null)
            return;

        busy = true;
        Toast.CloseAll();
        bool restoreHome = home is { Visible: true, WindowState: not FormWindowState.Minimized };
        bool transitionsDisabled = false;
        bool copied = false;
        IntPtr previousWindow = IntPtr.Zero;
        try
        {
            bool waitForHome = false;
            if (restoreHome)
            {
                transitionsDisabled = Appearance.SetWindowTransitionsDisabled(home!, disabled: true);
                home!.Hide();
                // Wait for the hidden window to leave the composed desktop before reading its pixels.
                waitForHome = !DesktopCapture.WaitForComposition() || !transitionsDisabled;
            }
            if (waitForHome)
                await Task.Delay(250);
            else if (fromMenu)
                await Task.Delay(80);
            if (restoreHome)
                previousWindow = WindowTargets.ExternalForeground();

            Bitmap? screenshot = null;
            Rectangle area;
            CaptureAction action;
            // The capture screen's delay button closes it and opens it again, on what the screen shows after the countdown.
            for (int delay = 0; ; )
            {
                if (delay > 0)
                {
                    if (!await Countdown.RunAsync(delay))
                        return;
                    if (!DesktopCapture.WaitForComposition())
                        await Task.Delay(120);
                }
                if (mode == CaptureMode.FullScreen)
                {
                    screenshot = GrabFullScreen(out area);
                    action = CaptureAction.Screenshot;
                    break;
                }

                string? shownLanguage = textLanguages is null ? null : TextLanguageTag(textLanguages);
                using var overlay = new CaptureOverlay(settings, mode == CaptureMode.Gif, () => SavePreferences(),
                    scrolling: mode == CaptureMode.Scroll, repeating: mode == CaptureMode.Repeat,
                    textLanguages: textLanguages, textLanguage: shownLanguage);
                if (overlay.ShowDialog() != DialogResult.OK)
                    return;
                if (overlay.Action == CaptureAction.Delay)
                {
                    delay = overlay.DelaySeconds;
                    continue;
                }

                area = overlay.Area;
                action = overlay.Action;
                if (action == CaptureAction.Scroll)
                    settings.ScrollFromTop = overlay.ScrollFromTop;
                else if (action == CaptureAction.Repeat)
                    (settings.RepeatInterval, settings.RepeatSkipSame) = (overlay.RepeatInterval, overlay.RepeatSkipSame);
                else if (action == CaptureAction.Text)
                {
                    screenshot = overlay.GetPlainImage();
                    // The text screen has no border list, so keeping its Border would reset the saved one to none.
                    // Only a language the user switched to is saved, so an untouched list keeps following Windows.
                    if (overlay.TextLanguage is { } chosen)
                    {
                        if (chosen != shownLanguage)
                            settings.OcrLanguage = chosen;
                    }
                    else
                        (settings.ScreenshotBorder, settings.ShowScreenshotCursor) = (overlay.Border, overlay.ShowCursor);
                }
                else if (action != CaptureAction.Record)
                {
                    screenshot = overlay.GetScreenshot();
                    settings.ScreenshotBorder = overlay.Border;
                    settings.ShowScreenshotCursor = overlay.ShowCursor;
                }
                else
                {
                    settings.GifFrameRate = overlay.FrameRate;
                    settings.ShowGifCursor = overlay.ShowCursor;
                    settings.ShowGifClicks = overlay.ShowClicks;
                }
                break;
            }

            string? note = null;
            if (action == CaptureAction.Scroll)
            {
                (screenshot, note) = await ScrollCaptureAsync(area, settings.ScrollFromTop);
                action = CaptureAction.Screenshot;
            }

            if (action == CaptureAction.Text && screenshot is not null)
            {
                using (screenshot)
                    copied = await CopyTextAsync(screenshot);
                Remember(area);
            }
            else if (screenshot is not null)
            {
                using (screenshot)
                {
                    if (action == CaptureAction.Copy)
                        copied = settings.AutoSaveRegion
                            ? await CopyAndSaveAsync(screenshot, area)
                            : await CopyCaptureAsync(screenshot, area, offerActions: true);
                    else
                        await FinishScreenshotAsync(screenshot, area, action, note);
                    if (mode != CaptureMode.FullScreen)
                        Remember(area);
                }
            }
            else if (action == CaptureAction.Repeat)
                await RepeatAsync(area);
            else
                await RecordAsync(area);
        }
        catch (Exception ex)
        {
            Notify("캡처를 완료하지 못했어요", ToastKind.Error, ex.Message);
        }
        finally
        {
            busy = false;
            if (exitAfterRepeat)
                Quit();
            else if (restoreHome)
            {
                if (transitionsDisabled)
                    Appearance.SetWindowTransitionsDisabled(home!, disabled: false);
                home!.Reveal(activate: !copied);
                if (copied)
                    WindowTargets.ReturnTo(previousWindow, home.Handle);
            }
        }
    }

    /// <summary>
    /// Scrolls the chosen area down with the wheel and stitches what it shows. An outline and a progress panel stay
    /// beside the area and out of the image; Esc, a modifier key or moving the mouse stops it with what was captured so far.
    /// </summary>
    private static async Task<(Bitmap Image, string? Note)> ScrollCaptureAsync(Rectangle area, bool fromTop)
    {
        // Let the selection screen leave the composed desktop before the first frame is read.
        await Task.Delay(DesktopCapture.WaitForComposition() ? 60 : 200);
        await ScreenScrollSurface.WaitForReleaseAsync();
        // A page picked on the capture screen may be partly covered by another window; bring its browser to the front first,
        // so that the wheel and the frames both reach the page.
        IntPtr browser = WindowTargets.PageOwner(area, SystemInformation.VirtualScreen);
        if (browser != IntPtr.Zero)
        {
            WindowTargets.BringToFront(browser);
            await Task.Delay(DesktopCapture.WaitForComposition() ? 60 : 200);
        }
        using var outline = new RecordingOutline(area, Appearance.Accent);
        using var status = ScrollStatus.Create(area);
        outline.Show();
        status?.Show();
        DesktopCapture.WaitForComposition();
        using var surface = new ScreenScrollSurface(area);
        // Activating the window and resting the cursor on the page repaint it (focus, hover); let that reach the screen.
        await Task.Delay(DesktopCapture.WaitForComposition() ? 60 : 200);
        var (image, end) = await ScrollCapture.RunAsync(surface, fromTop, height => status?.Report(height));
        return (image, ScrollCapture.Describe(end));
    }

    /// <summary>Captures every monitor at once, with the cursor and border the capture screen last used.</summary>
    private Bitmap GrabFullScreen(out Rectangle area)
    {
        area = SystemInformation.VirtualScreen;
        using var pointer = settings.ShowScreenshotCursor ? ScreenPointer.Snapshot() : null;
        var image = DesktopCapture.Grab(area);
        try
        {
            var bounds = new Rectangle(Point.Empty, image.Size);
            using var painter = Graphics.FromImage(image);
            if (settings.ScreenshotBorder != ScreenshotBorder.None)
                CaptureOverlay.DrawBorder(painter, bounds, settings.ScreenshotBorder);
            if (pointer is not null)
                pointer.DrawWithin(painter, pointer.FitAt(new Point(pointer.Position.X - area.X, pointer.Position.Y - area.Y), bounds), bounds);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private async Task FinishScreenshotAsync(Bitmap screenshot, Rectangle area, CaptureAction action, string? note = null)
    {
        if (action == CaptureAction.Save)
        {
            SaveImage(screenshot);
            return;
        }
        if (action == CaptureAction.Pin)
        {
            ShowPin(screenshot, area);
            return;
        }
        if (action == CaptureAction.Edit || settings.ShowScreenshotResult)
        {
            using var editor = new AnnotationEditor(screenshot, image => CopyCaptureAsync(image, null, offerActions: false), SaveImage,
                image => ShowPin(image, area), protectChanges: action == CaptureAction.Edit || (!settings.CopyScreenshot && !settings.AutoSave),
                preferences: settings.Editor, savePreferences: chosen =>
                {
                    settings.Editor = chosen;
                    settings.AnnotationNumberDiameter = chosen.NumberDiameter;
                    SavePreferences();
                });
            editor.ShowDialog(home is { Visible: true } ? home : null);
            if (action == CaptureAction.Edit)
                return;
            using var edited = editor.Render();
            await OutputScreenshotAsync(edited, area, offerActions: false, note);
        }
        else
            await OutputScreenshotAsync(screenshot, area, offerActions: true, note);
    }

    private async Task OutputScreenshotAsync(Bitmap screenshot, Rectangle area, bool offerActions, string? note = null)
    {
        if (!settings.ShowScreenshotResult && !settings.CopyScreenshot && !settings.AutoSave)
        {
            Notify("캡처를 어디에도 보내지 않았어요", ToastKind.Info,
                "설정에서 클립보드 복사·자동 저장·편집기 열기 중 하나를 켜 주세요. 이 영역은 기록돼서 캡처 화면에서 R로 다시 고를 수 있어요.");
            return;
        }

        bool copied = settings.CopyScreenshot && await TryCopyAsync(screenshot);
        string? saved = settings.AutoSave ? await TryAutoSaveImageAsync(screenshot) : null;
        if (CaptureMessage(copied, saved is not null) is { } message)
            AnnounceCapture(message, screenshot, area,
                CaptureDetail(note, settings.CopyScreenshot && !copied, settings.AutoSave && saved is null, saved, screenshot.Size), offerActions, saved);
        if (saved is null && copied && settings.RememberSessionResults)
            await RememberSessionAsync(screenshot);
    }

    internal static string? CaptureMessage(bool copied, bool saved) => (copied, saved) switch
    {
        (true, true) => "복사하고 저장했어요",
        (true, false) => "클립보드에 복사했어요",
        (false, true) => "자동 저장했어요",
        _ => null
    };

    /// <summary>
    /// The line under a capture notice. The notice replaces the one about whichever half failed at once, so it says so itself.
    /// </summary>
    internal static string CaptureDetail(string? note, bool copyFailed, bool saveFailed, string? saved, Size size)
    {
        string? missed = copyFailed ? "클립보드에는 복사하지 못했어요" : saveFailed ? "저장 폴더에는 저장하지 못했어요" : null;
        string? name = saved is null ? null : Path.GetFileName(saved);
        string detail = (missed, name) switch
        {
            (null, null) => $"{size.Width} × {size.Height} px",
            (null, _) => name,
            (_, null) => missed,
            _ => $"{missed} · {name}"
        };
        return note is null ? detail : $"{note} · {detail}";
    }

    /// <summary>
    /// The capture screen's copy when it also saves into the save folder. Returns whether the clipboard got the image.
    /// A saved capture is in the recent results as its file, so only one that was not saved joins this run's results.
    /// </summary>
    private async Task<bool> CopyAndSaveAsync(Bitmap screenshot, Rectangle area)
    {
        bool copied = await TryCopyAsync(screenshot);
        string? saved = await TryAutoSaveImageAsync(screenshot);
        if (CaptureMessage(copied, saved is not null) is { } message)
            AnnounceCapture(message, screenshot, area, CaptureDetail(null, !copied, saved is null, saved, screenshot.Size), offerActions: true, saved);
        if (saved is null && copied && settings.RememberSessionResults)
            await RememberSessionAsync(screenshot);
        return copied;
    }

    private async Task<bool> CopyCaptureAsync(Bitmap image, Rectangle? area, bool offerActions)
    {
        if (!await TryCopyAsync(image))
            return false;
        AnnounceCapture("클립보드에 복사했어요", image, area ?? new Rectangle(Cursor.Position, image.Size), null, offerActions);
        if (settings.RememberSessionResults)
            await RememberSessionAsync(image);
        return true;
    }

    /// <summary>
    /// Shows what just happened; with the preview option on, a thumbnail with quick edit, save and pin actions.
    /// A capture saved to <paramref name="saved"/> offers its folder instead of saving again.
    /// </summary>
    private void AnnounceCapture(string message, Bitmap image, Rectangle area, string? detail, bool offerActions, string? saved = null)
    {
        detail ??= $"{image.Width} × {image.Height} px";
        ToastAction[] folder = saved is null ? [] : [RevealAction(saved)];
        if (!settings.ShowCopyToast)
        {
            Notify(message, ToastKind.Success, detail, folder);
            return;
        }
        if (!offerActions)
        {
            Toast.ShowCapture(message, image, detail, folder);
            return;
        }

        quickImage?.Dispose();
        quickImage = (Bitmap)image.Clone();
        quickArea = area;
        quickSaved = saved is not null;
        Toast.ShowCapture(message, image, detail,
        [
            new ToastAction("편집", EditorIcon.Pen, () => RunQuick(async image => await FinishScreenshotAsync(image, quickArea, CaptureAction.Edit))),
            saved is null
                ? new ToastAction("저장", EditorIcon.Save, () => RunQuick(image => { SaveImage(image); return Task.CompletedTask; }))
                : RevealAction(saved),
            // A capture that was saved is already in the recent results as its file.
            new ToastAction("고정", EditorIcon.Pin, () => RunQuick(image => { ShowPin(image, quickArea, remember: !quickSaved); return Task.CompletedTask; }))
        ]);
    }

    /// <summary>
    /// Opens the folder of a file that was just saved, with the file selected. It runs at once rather than through
    /// <see cref="RunQuick"/>, because a save made in the editor or the GIF preview announces itself while that window is still open.
    /// </summary>
    private static ToastAction RevealAction(string path) => new("폴더 열기", EditorIcon.Folder, () => RevealFile(path));

    private static void RevealFile(string path)
    {
        try { FileLocation.Reveal(path); }
        catch (Exception ex) { Notify("파일 위치를 열 수 없어요", ToastKind.Error, ex.Message); }
    }

    private async void RunQuick(Func<Bitmap, Task> action)
    {
        if (busy || quickImage is null)
            return;
        busy = true;
        Toast.CloseAll();
        try
        {
            using var image = (Bitmap)quickImage.Clone();
            await action(image);
        }
        catch (Exception ex) { Notify("작업을 완료하지 못했어요", ToastKind.Error, ex.Message); }
        finally { busy = false; }
    }

    /// <summary>Pins a copy of the image; with <paramref name="remember"/>, it also joins this run's recent results.</summary>
    private void ShowPin(Bitmap screenshot, Rectangle area, bool remember = true)
    {
        var pin = new PinnedCapture((Bitmap)screenshot.Clone(), area, pinCommands);
        // Stack a new pin a little below and to the right of one that already sits in the same place.
        for (int step = 0; step < 12 && pins.Any(other => other.Location == pin.Location); step++)
            pin.Location = new Point(pin.Left + 24, pin.Top + 24);
        pins.Add(pin);
        pin.FormClosed += (_, _) => pins.Remove(pin);
        pin.Show();
        if (remember && settings.RememberSessionResults)
            RememberPin((Bitmap)screenshot.Clone());
    }

    /// <summary>Adds a pinned capture to this run's recent results; owns <paramref name="image"/>, which callers may not keep alive.</summary>
    private async void RememberPin(Bitmap image)
    {
        using (image)
        {
            try { await RememberSessionAsync(image, pinned: true); }
            catch (Exception ex) { Debug.WriteLine(ex); }
        }
    }

    private void CloseAllPins()
    {
        foreach (PinnedCapture pin in pins.ToArray())
            pin.Close();
    }

    private async Task<bool> CopyFromPinAsync(Bitmap image)
    {
        if (!await TryCopyAsync(image))
            return false;
        Notify("클립보드에 복사했어요", ToastKind.Success, $"{image.Width} × {image.Height} px");
        return true;
    }

    private bool SaveFromPin(Bitmap image)
    {
        if (busy)
            return false;
        busy = true;
        try { return SaveImage(image); }
        finally { busy = false; }
    }

    private async void EditFromPin(Bitmap image)
    {
        using (image)
        {
            if (busy)
                return;
            busy = true;
            try { await FinishScreenshotAsync(image, new Rectangle(Cursor.Position, image.Size), CaptureAction.Edit); }
            catch (Exception ex) { Notify("편집기를 열 수 없어요", ToastKind.Error, ex.Message); }
            finally { busy = false; }
        }
    }

    private Task<bool> TryCopyAsync(Bitmap image) => TryClipboardAsync(() => Clipboard.SetImage(image));

    /// <summary>Retries briefly because another app may hold the clipboard open for a moment.</summary>
    private async Task<bool> TryClipboardAsync(Action write)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                write();
                return true;
            }
            catch (ExternalException) when (attempt < 3)
            {
                await Task.Delay(60);
            }
            catch (ExternalException)
            {
                Notify("클립보드에 복사하지 못했어요", ToastKind.Error, "다른 앱이 클립보드를 쓰고 있어요. 잠시 후 다시 시도하거나 파일로 저장해 주세요.");
                return false;
            }
        }
    }

    /// <summary>The installed OCR languages, or null after telling the user why text cannot be read.</summary>
    private static IReadOnlyList<OcrLanguage>? TextLanguages()
    {
        try
        {
            var languages = TextRecognition.Languages();
            if (languages.Count > 0)
                return languages;
            NotifyNoTextLanguage();
        }
        catch (TextRecognitionException)
        {
            Notify("이 Windows에서는 글자 인식을 쓸 수 없어요", ToastKind.Error);
        }
        return null;
    }

    private static void NotifyNoTextLanguage() => Notify("글자 인식 언어가 없어요", ToastKind.Error,
        "Windows 설정 > 시간 및 언어 > 언어 및 지역에서 언어를 추가하면 함께 설치돼요.");

    private string? TextLanguageTag(IReadOnlyList<OcrLanguage> languages) =>
        TextRecognition.ChooseLanguage(settings.OcrLanguage, TextRecognition.ProfileLanguage(), languages.Select(item => item.Tag).ToArray());

    /// <summary>Reads the text in the image off the UI thread and copies it; true when text reached the clipboard.</summary>
    private async Task<bool> CopyTextAsync(Bitmap image)
    {
        if (TextLanguages() is not { } languages || TextLanguageTag(languages) is not { } tag)
            return false;
        string name = languages.First(item => item.Tag == tag).Name;
        Task<string> reading = Task.Run(() => TextRecognition.RecognizeAsync(image, tag));
        if (await Task.WhenAny(reading, Task.Delay(400)) != reading)
            Notify("글자를 읽고 있어요", ToastKind.Info, $"{name} · 큰 영역은 몇 초 걸릴 수 있어요");
        string text;
        try
        {
            text = await reading;
        }
        catch (TextRecognitionException ex) when (ex.Failure == TextRecognitionFailure.NoLanguage)
        {
            NotifyNoTextLanguage();
            return false;
        }
        catch (TextRecognitionException ex)
        {
            Notify("이 Windows에서는 글자 인식을 쓸 수 없어요", ToastKind.Error, ex.InnerException?.Message);
            return false;
        }
        if (text.Length == 0)
        {
            Notify("글자를 찾지 못했어요", ToastKind.Info, $"인식 언어 {name}. 영역을 넓히거나 텍스트 추출 화면에서 언어를 바꿔 보세요.");
            return false;
        }
        if (!await TryClipboardAsync(() => Clipboard.SetText(text)))
            return false;
        Notify("글자를 복사했어요", ToastKind.Success, TextRecognition.Describe(text));
        return true;
    }

    private async Task RecordAsync(Rectangle area)
    {
        string temporary = Path.Combine(Path.GetTempPath(), $"chalkak-{Guid.NewGuid():N}.gif");
        try
        {
            using (var stop = new CancellationTokenSource())
            {
                recording = stop;
                var clock = Stopwatch.StartNew();
                using var clicks = settings.ShowGifClicks ? new ClickIndicators(area) : null;
                string gifShortcut = shortcuts.Display(settings.GifHotkey);
                void UpdateTray() => tray.Text = gifShortcut.Length > 0
                    ? $"찰칵 · GIF {clock.Elapsed:mm\\:ss} · {gifShortcut} 정지"
                    : $"찰칵 · GIF {clock.Elapsed:mm\\:ss} · 메뉴에서 정지";
                UpdateTray();
                using var outline = new RecordingOutline(area);
                outline.Show();
                using var controls = CaptureWindows.RecordingControls(area, clock, gifShortcut, StopRecording);
                using var trayTimer = new System.Windows.Forms.Timer { Interval = 500 };
                trayTimer.Tick += (_, _) => UpdateTray();
                trayTimer.Start();
                await Task.Delay(120);
                clock.Restart();
                int frameRate = settings.GifFrameRate;
                bool showCursor = settings.ShowGifCursor;
                await Task.Run(() => GifRecorder.RecordAsync(area, temporary, frameRate, showCursor, clicks, stop.Token));
            }

            recording = null;
            tray.Text = AppName;
            Remember(area);
            using var preview = new GifPreview(temporary, SaveGif, settings.GifMaximumEdge, newRecording: true,
                autoSave: settings.AutoSave ? async result => await AutoSaveGifAsync(result) : null);
            preview.ShowDialog();
            if (preview.SavedMaximumEdge is int savedEdge && settings.GifMaximumEdge != savedEdge)
            {
                settings.GifMaximumEdge = savedEdge;
                SavePreferences();
            }
        }
        finally
        {
            recording = null;
            tray.Text = AppName;
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
        }
    }

    private async Task<bool> AutoSaveGifAsync(string result)
    {
        string? saved = await TryAutoSaveAsync("gif", path => File.Copy(result, path));
        if (saved is not null)
            Notify("GIF를 자동 저장했어요", ToastKind.Success, Path.GetFileName(saved), [RevealAction(saved)]);
        return saved is not null;
    }

    private void StopRecording() => recording?.Cancel();

    /// <summary>
    /// Takes shots of <paramref name="area"/> on the chosen interval and whenever the capture key or the panel asks for one,
    /// writing each into a new folder in the save folder as soon as it is taken, until stopped.
    /// </summary>
    private async Task RepeatAsync(Rectangle area)
    {
        Remember(area);
        // Let the selection screen leave the composed desktop before the first shot.
        await Task.Delay(DesktopCapture.WaitForComposition() ? 60 : 200);
        var session = new RepeatSession(settings.SaveFolder, settings.RepeatInterval, settings.RepeatSkipSame, () => DesktopCapture.Grab(area));
        // Stopping from the panel's button must not tear the panel down while its click is still being handled.
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = Stopwatch.StartNew();
        string shortcut = shortcuts.Display(settings.ScreenshotHotkey);
        Exception? failure = null;
        using var outline = new RecordingOutline(area, Appearance.Accent);
        using var controls = RepeatControls.Create(area, session, clock, shortcut, () => Shoot(requested: true), Stop);
        using var timer = new System.Windows.Forms.Timer { Interval = 100 };

        void Stop() => finished.TrySetResult();
        async void Shoot(bool requested)
        {
            if (finished.Task.IsCompleted)
                return;
            try
            {
                Task? saving = session.Shoot(clock.Elapsed, requested);
                if (saving is null)
                    return;
                outline.Flash();
                await saving;
            }
            catch (Exception ex)
            {
                failure ??= session.Failure ?? ex;
                Stop();
            }
        }

        timer.Tick += (_, _) =>
        {
            if (finished.Task.IsCompleted)
                return;
            tray.Text = $"찰칵 · 반복 캡처 {session.Taken:N0}장";
            if (session.IsDue(clock.Elapsed))
                Shoot(requested: false);
        };
        outline.Show();
        controls?.Show();
        repeating = (() => Shoot(requested: true), Stop);
        try
        {
            // The outline and the panel stay out of the shots, but let them reach the screen before the first one all the same.
            DesktopCapture.WaitForComposition();
            if (session.IsDue(clock.Elapsed))
                Shoot(requested: false);
            timer.Start();
            await finished.Task;
        }
        finally
        {
            timer.Stop();
            repeating = null;
            tray.Text = AppName;
        }

        outline.Hide();
        controls?.Hide();
        try { await session.Completion; }
        catch (Exception ex) { Debug.WriteLine(ex); }
        session.RemoveIfEmpty();
        failure ??= session.Failure;
        if (exitAfterRepeat)
            return;

        ToastAction[] reveal = session.LastSaved is string last ? [RevealAction(last)] : [];
        string missed = session.Missed > 0 ? $" · 화면을 읽지 못해 {session.Missed:N0}번 건너뜀" : "";
        if (failure is not null)
            Notify("반복 캡처를 멈췄어요", ToastKind.Error, $"{session.Saved:N0}장까지 저장했어요. {failure.Message}", reveal);
        else if (session.Saved == 0)
            Notify("반복 캡처로 찍은 사진이 없어요", ToastKind.Info, session.Missed > 0 ? $"화면을 읽지 못해 {session.Missed:N0}번 건너뛰었어요."
                : shortcut.Length > 0 ? $"반복 중에 {shortcut} 키나 찍기 버튼을 누르면 한 장씩 찍어요." : "반복 중에 찍기 버튼을 누르면 한 장씩 찍어요.");
        else
            Notify($"반복 캡처 {session.Saved:N0}장을 저장했어요", ToastKind.Success,
                Path.GetFileName(session.Folder) + (session.Skipped > 0 ? $" · 같은 화면 {session.Skipped:N0}장 건너뜀" : "") + missed, reveal);
    }

    private void StopRepeat() => repeating?.Stop();

    /// <summary>Leaves the app. A repeated capture is stopped first, and the app closes once its last shots are written.</summary>
    private void Exit()
    {
        if (repeating is { } run)
        {
            exitAfterRepeat = true;
            run.Stop();
        }
        else
            Quit();
    }

    private bool SaveImage(Bitmap image)
    {
        var (filter, extension) = ImageSaveType(settings.SaveFormat);
        string? destination = ChooseDestination("찰칵 · PNG 저장", filter, extension);
        if (destination is null)
            return false;
        bool jpeg = Path.GetExtension(destination).ToLowerInvariant() is ".jpg" or ".jpeg";
        return Store(destination, path => WriteImage(image, path, jpeg, settings.JpegQuality), jpeg ? "JPEG로 저장했어요" : "PNG로 저장했어요");
    }

    private bool SaveGif(string source)
    {
        string? destination = ChooseDestination("찰칵 · GIF 저장", "GIF 애니메이션 (*.gif)|*.gif", "gif");
        return destination is not null && Store(destination, path => File.Copy(source, path), "GIF를 저장했어요");
    }

    private string? ChooseDestination(string title, string filter, string extension)
    {
        using var dialog = SaveDialog(title, filter, extension, settings.SaveFolder, settings.FileNameStyle, DateTime.Now);
        return dialog.ShowDialog(Form.ActiveForm) == DialogResult.OK ? dialog.FileName : null;
    }

    /// <summary>The save window's image types with the chosen format first, so that the window opens on it.</summary>
    internal static (string Filter, string Extension) ImageSaveType(SaveFormat format) => format == SaveFormat.Jpeg
        ? ($"{JpegFilter}|{PngFilter}", "jpg")
        : ($"{PngFilter}|{JpegFilter}", "png");

    internal static SaveFileDialog SaveDialog(string title, string filter, string extension, string folder, FileNameStyle style, DateTime at) => new()
    {
        Title = title, Filter = filter, DefaultExt = extension, AddExtension = true,
        FileName = FileNaming.FirstFree(folder, FileNaming.Stem(style, at), extension), InitialDirectory = folder
    };

    private bool Store(string destination, Action<string> save, string message)
    {
        try
        {
            WriteStaged(Path.GetDirectoryName(destination)!, save, staging => File.Move(staging, destination, overwrite: true));
            RememberFile(destination);
            Notify(message, ToastKind.Success, Path.GetFileName(destination), [RevealAction(destination)]);
            return true;
        }
        catch (Exception ex)
        {
            Notify("파일을 저장하지 못했어요", ToastKind.Error, ex.Message);
            return false;
        }
    }

    internal static void WriteImage(Bitmap image, string path, bool jpeg, int quality)
    {
        if (!jpeg)
        {
            image.Save(path, ImageFormat.Png);
            return;
        }
        ImageCodecInfo codec = ImageCodecInfo.GetImageEncoders().First(item => item.FormatID == ImageFormat.Jpeg.Guid);
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
        image.Save(path, codec, parameters);
    }

    private Task<string?> TryAutoSaveImageAsync(Bitmap image)
    {
        bool jpeg = settings.SaveFormat == SaveFormat.Jpeg;
        int quality = settings.JpegQuality;
        return TryAutoSaveAsync(jpeg ? "jpg" : "png", path => WriteImage(image, path, jpeg, quality));
    }

    private async Task<string?> TryAutoSaveAsync(string extension, Action<string> save)
    {
        try
        {
            string folder = settings.SaveFolder;
            string stem = FileNaming.Stem(settings.FileNameStyle, DateTime.Now);
            string destination = await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                return WriteNewFile(folder, stem, extension, save);
            });
            RememberFile(destination);
            return destination;
        }
        catch (Exception ex)
        {
            Notify("자동 저장하지 못했어요", ToastKind.Error, ex.Message);
            return null;
        }
    }

    private bool SaveHomePreferences()
    {
        if (!SavePreferences())
            return false;
        // Switching to automatic installs starts the download of a release found earlier.
        if (AutoInstalls && !PackageReady)
            _ = DownloadUpdateAsync();
        if (!settings.RememberSessionResults)
            sessionResults.Clear();
        RefreshRecent();
        return true;
    }

    private void RememberFile(string path)
    {
        settings.RecentFiles.RemoveAll(item => item is null || string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        settings.RecentFiles.Insert(0, new RecentFile(path, DateTime.Now));
        if (settings.RecentFiles.Count > 48)
            settings.RecentFiles.RemoveRange(48, settings.RecentFiles.Count - 48);
        SavePreferences();
        RefreshRecent();
    }

    private async Task RememberSessionAsync(Bitmap screenshot, bool pinned = false)
    {
        const long budget = 32 * 1024 * 1024;
        byte[]? bytes = await Task.Run(() =>
        {
            using var memory = new MemoryStream();
            screenshot.Save(memory, ImageFormat.Png);
            return memory.Length <= budget ? memory.ToArray() : null;
        });
        if (bytes is null || !settings.RememberSessionResults)
            return;
        sessionResults.RemoveAll(item => item.SessionImage!.AsSpan().SequenceEqual(bytes));
        sessionResults.Insert(0, new RecentResult(null, bytes, DateTime.Now, pinned));
        long used = 0;
        for (int i = 0; i < sessionResults.Count; i++)
        {
            used += sessionResults[i].SessionImage!.Length;
            if (i >= 12 || used > budget)
            {
                sessionResults.RemoveRange(i, sessionResults.Count - i);
                break;
            }
        }
        RefreshRecent();
    }

    private async void RefreshRecent()
    {
        if (home is null)
            return;
        int request = ++recentRefresh;
        var saved = settings.RecentFiles.ToArray();
        var session = sessionResults.ToArray();
        string folder = settings.SaveFolder;
        var results = await Task.Run(() => RecentList(saved, session, folder));
        if (request == recentRefresh && home is { IsDisposed: false })
            home.ShowRecent(results);
    }

    private static RecentResult[] RecentList(RecentFile[] saved, RecentResult[] session, string folder)
    {
        var entries = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in saved)
            if (item is not null && File.Exists(item.Path) && IsCaptureFile(item.Path))
                entries.TryAdd(item.Path, item.SavedAt);
        try
        {
            if (Directory.Exists(folder))
                // The save folder may be one with other pictures in it, so only files named like captures are taken.
                foreach (string path in Directory.EnumerateFiles(folder))
                    if (IsCaptureFile(path) && FileNaming.IsCaptureName(Path.GetFileName(path)) && !entries.ContainsKey(path))
                        entries.Add(path, File.GetLastWriteTime(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Debug.WriteLine(ex); }
        return entries.Select(pair => new RecentResult(pair.Key, null, pair.Value)).Concat(session)
            .OrderByDescending(item => item.SavedAt).Take(24).ToArray();

        static bool IsCaptureFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".gif" or ".jpg" or ".jpeg";
    }

    private async void UseRecent(RecentResult item, RecentAction action)
    {
        if (busy)
            return;
        busy = true;
        try
        {
            if (action == RecentAction.Locate && item.Path is string location)
                FileLocation.Reveal(location);
            else if (action == RecentAction.Delete)
                DeleteRecent(item);
            else if (item.IsGif && item.Path is string path && action == RecentAction.Copy)
            {
                var files = new System.Collections.Specialized.StringCollection { path };
                if (await TryClipboardAsync(() => Clipboard.SetFileDropList(files)))
                    Notify("GIF 파일을 복사했어요", ToastKind.Success, "탐색기나 메신저 창에 붙여 넣을 수 있어요.");
            }
            else if (item.IsGif && item.Path is string gif && action is RecentAction.Open or RecentAction.Edit)
            {
                using var preview = new GifPreview(gif, SaveGif);
                preview.ShowDialog(home);
            }
            else if (item.IsGif && action == RecentAction.Pin)
                Notify("GIF는 화면에 고정할 수 없어요", ToastKind.Info, "PNG나 JPEG 결과를 고정해 주세요.");
            else
            {
                using var image = await Task.Run(() => item.LoadBitmap());
                var area = new Rectangle(Cursor.Position, image.Size);
                if (action == RecentAction.Copy)
                {
                    if (await TryCopyAsync(image))
                        Notify("클립보드에 복사했어요", ToastKind.Success, $"{image.Width} × {image.Height} px");
                }
                else if (action == RecentAction.Pin) ShowPin(image, area, remember: false);
                else if (action == RecentAction.Edit) await FinishScreenshotAsync(image, area, CaptureAction.Edit);
                else CaptureWindows.PreviewImage(image, home, $"찰칵 · {item.Title}");
            }
        }
        catch (Exception ex)
        {
            Notify("최근 결과를 열 수 없어요", ToastKind.Error, ex.Message);
            RefreshRecent();
        }
        finally { busy = false; }
    }

    private void DeleteRecent(RecentResult item)
    {
        if (item.Path is not string file)
        {
            sessionResults.Remove(item);
            RefreshRecent();
            Notify("기록에서 지웠어요", ToastKind.Success);
            return;
        }

        string name = Path.GetFileName(file);
        if (!CaptureWindows.Confirm(home, "휴지통으로 옮길까요?", $"{name} 파일을 휴지통으로 옮겨요. 휴지통에서 다시 복원할 수 있어요.", "휴지통으로 이동", danger: true))
            return;
        try
        {
            if (File.Exists(file))
                FileSystem.DeleteFile(file, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        settings.RecentFiles.RemoveAll(entry => entry is null || string.Equals(entry.Path, file, StringComparison.OrdinalIgnoreCase));
        SavePreferences();
        RefreshRecent();
        Notify("휴지통으로 옮겼어요", ToastKind.Success, name);
    }

    private void ViewClipboard()
    {
        if (busy)
            return;
        busy = true;
        try
        {
            CaptureWindows.PreviewClipboard(home!);
        }
        catch (ExternalException)
        {
            Notify("클립보드를 열 수 없어요", ToastKind.Error, "다른 앱에서 클립보드를 쓰고 있어요. 잠시 후 다시 열어 주세요.");
        }
        finally { busy = false; }
    }

    private void OpenSaveFolder()
    {
        try
        {
            Directory.CreateDirectory(settings.SaveFolder);
            Process.Start(new ProcessStartInfo(settings.SaveFolder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) { Notify("저장 폴더를 열 수 없어요", ToastKind.Error, ex.Message); }
    }

    /// <summary>
    /// Saves a new file into <paramref name="folder"/> and returns where it went. Whether the name is free is found out
    /// only by moving the file into place, so that two saves within the same second cannot overwrite each other.
    /// </summary>
    internal static string WriteNewFile(string folder, string stem, string extension, Action<string> save)
    {
        string destination = "";
        WriteStaged(folder, save, staging =>
        {
            for (int attempt = 1; ; attempt++)
            {
                destination = Path.Combine(folder, FileNaming.Candidate(stem, extension, attempt));
                try
                {
                    File.Move(staging, destination, overwrite: false);
                    return;
                }
                catch (IOException ex) when (attempt < FileNaming.LastAttempt && NameTaken(ex)) { }
            }
        });
        return destination;
    }

    /// <summary>Whether a move failed only because the name is in use (ERROR_ALREADY_EXISTS, ERROR_FILE_EXISTS), so the next number may work.</summary>
    internal static bool NameTaken(IOException error) => error.HResult is unchecked((int)0x800700B7) or unchecked((int)0x80070050);

    /// <summary>Writes beside the destination first, so that a failed save leaves no partial file under the final name.</summary>
    private static void WriteStaged(string folder, Action<string> save, Action<string> place)
    {
        string staging = Path.Combine(folder, $".chalkak-{Guid.NewGuid():N}.tmp");
        try
        {
            save(staging);
            place(staging);
        }
        finally
        {
            try { File.Delete(staging); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
        }
    }

    private void Remember(Rectangle area)
    {
        settings.Remember(area);
        SavePreferences();
    }

    private bool SavePreferences()
    {
        try
        {
            settings.Save();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify("설정을 저장하지 못했어요", ToastKind.Error, ex.Message);
            return false;
        }
    }

    /// <summary>A background notice waits its turn; any other replaces what is on screen at once.</summary>
    private static void Notify(string message, ToastKind kind = ToastKind.Info, string? detail = null, IReadOnlyList<ToastAction>? actions = null,
        bool background = false)
    {
        if (background)
            Toast.ShowBackground(message, kind, detail, actions);
        else
            Toast.ShowMessage(message, kind, detail, actions);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            updateTimer.Stop();
            updateTimer.Dispose();
            updateHttp.Dispose();
            recording?.Cancel();
            CloseAllPins();
            Toast.CloseAll();
            UpdateProgress.End();
            home?.Dispose();
            quickImage?.Dispose();
            tray.Visible = false;
            tray.Dispose();
            icon.Dispose();
            menu.Dispose();
            shortcuts.Dispose();
        }

        base.Dispose(disposing);
    }
}
