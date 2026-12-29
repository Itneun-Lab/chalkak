# Run with the sandbox-ui-test skill and a published Chalkak.exe.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ChalkakScenarioWindows {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string title);
    public static IntPtr FindByTitle(string title) { return FindWindow(null, title); }
    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    public static uint ProcessId(string title) {
        uint id;
        GetWindowThreadProcessId(FindByTitle(title), out id);
        return id;
    }
    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr word, IntPtr data);
    public static void CloseWindow(IntPtr window) { PostMessage(window, 0x10, IntPtr.Zero, IntPtr.Zero); }
    public static void UpArrow() {
        Key(0x26, 0x48, true);
    }
    public static void Key(byte key, byte scan, bool extended) {
        uint flags = extended ? 1u : 0u;
        keybd_event(key, scan, flags, UIntPtr.Zero);
        keybd_event(key, scan, flags | 2u, UIntPtr.Zero);
    }
    public static void CaptureChord(byte key, byte scan) {
        keybd_event(0x11, 0x1d, 0, UIntPtr.Zero);
        keybd_event(0x10, 0x2a, 0, UIntPtr.Zero);
        Key(key, scan, false);
        keybd_event(0x10, 0x2a, 2, UIntPtr.Zero);
        keybd_event(0x11, 0x1d, 2, UIntPtr.Zero);
    }
    public static bool ReserveChord(uint key) { return RegisterHotKey(IntPtr.Zero, 311, 6, key); }
    public static void ReleaseChord() { UnregisterHotKey(IntPtr.Zero, 311); }
    public static void DrawStroke(int x, int y) {
        SetCursorPos(x, y);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        try {
            System.Threading.Thread.Sleep(70);
            SetCursorPos(x + 29, y - 23);
            System.Threading.Thread.Sleep(70);
            SetCursorPos(x + 58, y + 6);
            System.Threading.Thread.Sleep(70);
        } finally { mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
    }
}
'@

function Get-ChalkakWindow([string]$name) {
    $handle = [ChalkakScenarioWindows]::FindByTitle($name)
    if ($handle -ne [IntPtr]::Zero -and [ChalkakScenarioWindows]::IsWindowVisible($handle)) {
        return [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    }
}

function Wait-ChalkakWindow([string]$name) {
    $deadline = (Get-Date).AddSeconds(6)
    do {
        $found = Get-ChalkakWindow $name
        if ($found) { return $found }
        Start-Sleep -Milliseconds 150
    } while ((Get-Date) -lt $deadline)
    throw "Visible window not found: $name"
}

function Wait-ChalkakHidden([string]$name) {
    $deadline = (Get-Date).AddSeconds(5)
    do {
        if (-not (Get-ChalkakWindow $name)) { return $true }
        Start-Sleep -Milliseconds 125
    } while ((Get-Date) -lt $deadline)
    return $false
}

$title = '찰칵 (chalkak)'
$appPath = 'C:\sbx\app\Chalkak.exe'
$root = [System.Windows.Automation.AutomationElement]::RootElement

function Find-TrayControl([string]$pattern) {
    $condition = [System.Windows.Automation.Condition]::TrueCondition
    $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition) |
        Where-Object { $_.Current.ClassName -like 'SystemTray.*' -and -not $_.Current.IsOffscreen -and $_.Current.Name -match $pattern } |
        Select-Object -First 1
}

function Get-ChalkakTrayIcon {
    $tray = Find-TrayControl '^찰칵 \(chalkak\)$'
    if (-not $tray) {
        $overflow = Find-TrayControl 'hidden icons|system tray overflow|숨겨진 아이콘|시스템 트레이 오버플로'
        if ($overflow) { Click-Element $overflow }
        $deadline = (Get-Date).AddSeconds(5)
        do {
            $tray = Find-TrayControl '^찰칵 \(chalkak\)$'
            if ($tray) { return $tray }
            Start-Sleep -Milliseconds 180
        } while ((Get-Date) -lt $deadline)
    }
    if (-not $tray) { throw 'Could not locate the Chalkak notification area icon.' }
    return $tray
}

function Close-ToTray($window) {
    Set-Foreground $window
    Send-Keys '%{F4}'
    Start-Sleep -Milliseconds 250
}

function Show-Setting($window, [string]$name, [string]$type) {
    # Settings below the first screen have to be scrolled into view before a click can reach them; focusing does that.
    (Find-Element -Root $window -Name $name -ControlType $type).SetFocus()
    Start-Sleep -Milliseconds 200
}

function Choose-Combo($window, [string]$name, [int]$index) {
    $choice = Find-Element -Root $window -Name $name -ControlType ComboBox
    Click-Element $choice
    [ChalkakScenarioWindows]::Key(0x24, 0x47, $true)
    for ($i = 0; $i -lt $index; $i++) { [ChalkakScenarioWindows]::Key(0x28, 0x50, $true) }
    [ChalkakScenarioWindows]::Key(0x0d, 0x1c, $false)
    Start-Sleep -Milliseconds 200
}

function Save-Artifact([string]$title, [string]$name) {
    $dialog = Wait-ChalkakWindow $title
    Set-Foreground $dialog
    $path = Join-Path (Get-SbxOutDir) $name
    Send-Keys '^a'
    Send-Keys $path -Literal
    Send-Keys '{ENTER}'
    Start-Sleep -Milliseconds 750
    return $path
}

function Set-CaptureToggle($window, [string]$name, [bool]$enabled) {
    $control = Find-Element -Root $window -Name $name -ControlType CheckBox
    $pattern = $control.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if (($pattern.Current.ToggleState -eq 'On') -ne $enabled) { Click-Element $control }
}

function Choose-AnnotationColor($window, [string]$name, [switch]$Screenshot) {
    # The editor shows its colors as swatch buttons in the properties panel, named after each color.
    Click-Element (Find-Element -Root $window -Name $name -ControlType Button)
    if ($Screenshot) { Save-Screenshot 'editor-color-menu' -Window $window | Out-Null }
}

function Set-ShortcutBox($window, [string]$name, [byte]$key, [byte]$scan) {
    # Shortcut boxes record the chord that is pressed after clicking them (Ctrl+Shift+key here).
    Click-Element (Find-Element -Root $window -Name $name)
    Start-Sleep -Milliseconds 150
    [ChalkakScenarioWindows]::CaptureChord($key, $scan)
    Start-Sleep -Milliseconds 250
}

function Open-TrayMenu {
    Click-Element (Get-ChalkakTrayIcon) -Right
    Find-Element -Root $root -Name '찰칵 열기' -TimeoutSec 4
}

function Has-AccentFill([string]$path, $item) {
    $screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $rect = $item.Current.BoundingRectangle
    $image = New-Object System.Drawing.Bitmap($path)
    try {
        $y = [int]($rect.Top + $rect.Height / 2) - $screen.Top
        $left = [Math]::Max(0, [int]$rect.Left - $screen.Left)
        $right = [Math]::Min($image.Width - 1, [int]$rect.Right - $screen.Left - 1)
        $accentPixels = 0
        for ($x = $left; $x -le $right; $x++) {
            $color = $image.GetPixel($x, $y)
            if ($color.R -eq 127 -and $color.G -eq 212 -and $color.B -eq 255) { $accentPixels++ }
        }
        return $accentPixels -ge 20
    } finally { $image.Dispose() }
}

$app = [Diagnostics.Process]::Start($appPath)
$mainWindow = Wait-ChalkakWindow $title
Assert-Equal 'The main window appears at startup' $app.Id ([ChalkakScenarioWindows]::ProcessId($title)) | Out-Null
Close-ToTray $mainWindow
$closePrompt = Wait-ChalkakWindow '찰칵 · 창 닫기'
Assert-True 'The first close offers tray and exit choices' ($null -ne (Find-Element -Root $closePrompt -Name '종료' -ControlType Button)) | Out-Null
Save-Screenshot 'close-choice' -Window $closePrompt | Out-Null
Click-Element (Find-Element -Root $closePrompt -Name '트레이로 보내기' -ControlType Button)
Assert-True 'Choosing tray hides the main window and keeps the app running' ((Wait-ChalkakHidden $title) -and -not $app.HasExited) | Out-Null
$tray = Get-ChalkakTrayIcon
Click-Element $tray
$mainWindow = Wait-ChalkakWindow $title
Assert-Equal 'A single tray click opens the main window' $app.Id ([ChalkakScenarioWindows]::ProcessId($title)) | Out-Null
Save-Screenshot 'home' -Window $mainWindow | Out-Null
Click-Element (Find-Element -Root $mainWindow -Name '단축키' -ControlType Button)
Set-ShortcutBox $mainWindow '캡처 키' 0x44 0x20
Set-ShortcutBox $mainWindow 'GIF 녹화 키' 0x44 0x20
$applyShortcuts = Find-Element -Root $mainWindow -Name '단축키 적용' -ControlType Button
Click-Element $applyShortcuts
Assert-True 'Duplicate shortcut assignments are rejected' ($null -ne (Find-Element -Root $mainWindow -Name '캡처와 GIF에는 서로 다른 단축키를 사용해 주세요.')) | Out-Null
Set-ShortcutBox $mainWindow 'GIF 녹화 키' 0x4a 0x24
Click-Element $applyShortcuts
Assert-True 'Custom shortcuts can be applied without restarting' ($null -ne (Find-Element -Root $mainWindow -Name '단축키를 저장했어요')) | Out-Null
Save-Screenshot 'shortcut-settings' -Window $mainWindow | Out-Null

# Record Ctrl+Shift+B before reserving it: once another process owns the hotkey, the keystroke never reaches the box.
Set-ShortcutBox $mainWindow '캡처 키' 0x42 0x30
if (-not [ChalkakScenarioWindows]::ReserveChord(0x42)) { throw 'Could not reserve the conflict-testing hotkey in the sandbox.' }
try {
    Click-Element $applyShortcuts
    Assert-True 'A shortcut registered by another process is rejected' ($null -ne (Find-Element -Root $mainWindow -Name 'Ctrl+Shift+B을(를) 등록할 수 없어요. 다른 조합을 선택해 주세요.')) | Out-Null
} finally { [ChalkakScenarioWindows]::ReleaseChord() }

Set-Foreground $mainWindow
[ChalkakScenarioWindows]::CaptureChord(0x44, 0x20)
$overlay = Wait-ChalkakWindow '찰칵 · 캡처 영역 선택'
Assert-True 'The previous custom screenshot shortcut still works after a rejected change' ($null -ne $overlay) | Out-Null
Set-Foreground $overlay
Send-Keys '{ESC}'
$mainWindow = Wait-ChalkakWindow $title
Set-Foreground $mainWindow
[ChalkakScenarioWindows]::CaptureChord(0x4a, 0x24)
$overlay = Wait-ChalkakWindow '찰칵 · GIF 영역 선택'
Assert-True 'The new GIF shortcut opens recording selection' ($null -ne $overlay) | Out-Null
Set-Foreground $overlay
Send-Keys '{ESC}'
$mainWindow = Wait-ChalkakWindow $title
Click-Element (Find-Element -Root $mainWindow -Name '설정' -ControlType Button)
$copyOption = Find-Element -Root $mainWindow -Name '전체 화면 캡처를 클립보드에 복사' -ControlType CheckBox
Assert-True 'Settings opens inside the main window' ($null -ne $copyOption -and -not (Get-ChalkakWindow '찰칵 · 설정')) | Out-Null
$toggle = $copyOption.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
if ($toggle.Current.ToggleState -eq 'On') { Click-Element $copyOption }
Set-CaptureToggle $mainWindow '전체 화면 캡처 후 스크린샷 편집기 열기' $false
Set-CaptureToggle $mainWindow '전체 화면 캡처와 GIF를 자동 저장' $false
Click-Element (Find-Element -Root $mainWindow -Name '적용' -ControlType Button)
Assert-True 'Applying settings shows confirmation in the main window' ($null -ne (Find-Element -Root $mainWindow -Name '설정을 저장했어요')) | Out-Null
Save-Screenshot 'settings' -Window $mainWindow | Out-Null
Set-Foreground $mainWindow
Click-Element (Find-Element -Root $mainWindow -Name '캡처' -ControlType Button)

Click-Element (Find-Element -Root $mainWindow -Name '캡처 시작' -ControlType Button)
$overlay = Wait-ChalkakWindow '찰칵 · 캡처 영역 선택'
Assert-True 'The main window hides during screenshot selection' (-not (Get-ChalkakWindow $title)) | Out-Null
Set-Foreground $overlay
Send-Keys '{ESC}'
$mainWindow = Wait-ChalkakWindow $title
Assert-True 'The main window returns after canceling capture' ($null -ne $mainWindow) | Out-Null

Set-Foreground $mainWindow
Click-Element (Find-Element -Root $mainWindow -Name '캡처 시작' -ControlType Button)
$overlay = Wait-ChalkakWindow '찰칵 · 캡처 영역 선택'
$screen = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
$left = $screen.Left + 140
$top = $screen.Top + 165
Drag-Point -X $left -Y $top -ToX ($left + 300) -ToY ($top + 180)
Choose-Combo $overlay '테두리' 1
Set-CaptureToggle $overlay '커서 표시' $false
$withoutCursor = Save-Screenshot 'screenshot-before-cursor'
Set-CaptureToggle $overlay '커서 표시' $true
Move-Pointer -X ($left + 135) -Y ($top + 85)
Save-Screenshot 'screenshot-options' | Out-Null
Click-Element (Find-Element -Root $overlay -Name '저장' -ControlType Button)
$pngPath = Save-Artifact '찰칵 · PNG 저장' 'bordered.png'
Assert-True 'A bordered PNG saves to disk' (Test-Path -LiteralPath $pngPath) | Out-Null
if (Test-Path -LiteralPath $pngPath) {
    $png = New-Object System.Drawing.Bitmap($pngPath)
    try {
        Assert-Equal 'The screenshot keeps its original dimensions' '301x181' ("$($png.Width)x$($png.Height)") | Out-Null
        Assert-Equal 'The selected white border is saved into the PNG' ([System.Drawing.Color]::White.ToArgb()) ($png.GetPixel(20, 1).ToArgb()) | Out-Null
        $baseline = New-Object System.Drawing.Bitmap($withoutCursor)
        $desktop = [System.Windows.Forms.SystemInformation]::VirtualScreen
        try {
            $changedPixels = 0
            for ($y = 80; $y -lt 110; $y++) {
                for ($x = 130; $x -lt 160; $x++) {
                    if ($png.GetPixel($x, $y).ToArgb() -ne $baseline.GetPixel($left - $desktop.Left + $x, $top - $desktop.Top + $y).ToArgb()) {
                        $changedPixels++
                    }
                }
            }
            Assert-True 'The pointer is drawn in the PNG at the selected location' ($changedPixels -ge 15) | Out-Null
        } finally { $baseline.Dispose() }
    } finally { $png.Dispose() }
}

$mainWindow = Wait-ChalkakWindow $title
Click-Element (Find-Element -Root $mainWindow -Name '캡처 시작' -ControlType Button)
$overlay = Wait-ChalkakWindow '찰칵 · 캡처 영역 선택'
Drag-Point -X $left -Y $top -ToX ($left + 300) -ToY ($top + 180)
Move-Pointer -X ($left + 297) -Y ($top + 178)
Click-Element (Find-Element -Root $overlay -Name '저장' -ControlType Button)
$edgePath = Save-Artifact '찰칵 · PNG 저장' 'cursor-at-edge.png'
if (Test-Path -LiteralPath $edgePath) {
    $edge = New-Object System.Drawing.Bitmap($edgePath)
    $baseline = New-Object System.Drawing.Bitmap($withoutCursor)
    $desktop = [System.Windows.Forms.SystemInformation]::VirtualScreen
    try {
        $edgeCursorPixels = 0
        for ($y = 144; $y -lt 178; $y++) {
            for ($x = 265; $x -lt 298; $x++) {
                if ($edge.GetPixel($x, $y).ToArgb() -ne $baseline.GetPixel($left - $desktop.Left + $x, $top - $desktop.Top + $y).ToArgb()) {
                    $edgeCursorPixels++
                }
            }
        }
        Assert-True 'The bottom-right edge keeps the entire cursor in the PNG' ($edgeCursorPixels -ge 80) "Changed pixels: $edgeCursorPixels" | Out-Null
    } finally { $edge.Dispose(); $baseline.Dispose() }
} else {
    Assert-True 'The screenshot with a cursor at the edge saves to disk' $false | Out-Null
}

$mainWindow = Wait-ChalkakWindow $title
Click-Element (Find-Element -Root $mainWindow -Name 'GIF 녹화' -ControlType Button)
$overlay = Wait-ChalkakWindow '찰칵 · GIF 영역 선택'
Drag-Point -X $left -Y $top -ToX ($left + 600) -ToY ($top + 180)
Choose-Combo $overlay '프레임률' 0
Set-CaptureToggle $overlay '커서 표시' $true
Set-CaptureToggle $overlay '클릭 강조' $true
Save-Screenshot 'gif-options' | Out-Null
Click-Element (Find-Element -Root $overlay -Name '녹화 시작' -ControlType Button)
$outline = Wait-ChalkakWindow '찰칵 · 녹화 영역'
$controls = Wait-ChalkakWindow '찰칵 · GIF 녹화'
$border = $outline.Current.BoundingRectangle
Assert-True 'A recording outline surrounds the selected area' ($border.Left -lt $left -and $border.Top -lt $top -and $border.Right -gt ($left + 600) -and $border.Bottom -gt ($top + 180)) | Out-Null
Start-Sleep -Milliseconds 1000
Assert-True 'The outline stays visible during recording' (-not $outline.Current.IsOffscreen) | Out-Null
Click-Point -X ($left + 100) -Y ($top + 100)
Move-Pointer -X ($left + 230) -Y ($top + 100)
Start-Sleep -Milliseconds 650
Save-Screenshot 'recording' | Out-Null
Click-Element (Find-Element -Root $controls -Name '정지' -ControlType Button)
$preview = Wait-ChalkakWindow '찰칵 · GIF 미리보기'
Choose-Combo $preview 'GIF 해상도' 1
Assert-True 'The outline disappears when recording stops' (-not (Get-ChalkakWindow '찰칵 · 녹화 영역')) | Out-Null
Save-Screenshot 'gif-preview' -Window $preview | Out-Null

Click-Element (Find-Element -Root $preview -Name 'GIF 저장' -ControlType Button)
$file = Save-Artifact '찰칵 · GIF 저장' 'recorded.gif'
Assert-True 'The recorded GIF saves to disk' (Test-Path -LiteralPath $file) | Out-Null
if (Test-Path -LiteralPath $file) {
    Assert-True 'A mostly still GIF with cursor movement stays below 200 KiB' ((Get-Item -LiteralPath $file).Length -lt 200KB) | Out-Null
    $gif = [System.Drawing.Image]::FromFile($file)
    try {
        Assert-True 'The saved GIF contains multiple frames' ($gif.GetFrameCount([System.Drawing.Imaging.FrameDimension]::Time) -gt 1) | Out-Null
        Assert-Equal 'The GIF respects the chosen 480 px limit' 480 $gif.Width | Out-Null
        Assert-Equal 'The GIF scaling keeps the aspect ratio' 145 $gif.Height | Out-Null
        $delays = $gif.GetPropertyItem(0x5100).Value
        Assert-True 'The selected 5 fps is reflected in GIF frame delays' ([BitConverter]::ToInt32($delays, 0) -ge 17) | Out-Null
        $frame = New-Object System.Drawing.Bitmap($gif)
        try {
            $outlinePixels = 0
            for ($x = 0; $x -lt $frame.Width; $x++) {
                $pixel = $frame.GetPixel($x, $frame.Height - 1)
                if ($pixel.R -ge 210 -and $pixel.G -in (70..150) -and $pixel.B -in (80..165)) { $outlinePixels++ }
            }
            Assert-True 'The recording outline is excluded from the GIF' ($outlinePixels -lt ($frame.Width / 2)) | Out-Null
        } finally { $frame.Dispose() }

        $clickMarked = $false
        $cursorDrawn = $false
        $frameCount = $gif.GetFrameCount([System.Drawing.Imaging.FrameDimension]::Time)
        for ($index = 0; $index -lt $frameCount -and (-not $clickMarked -or -not $cursorDrawn); $index++) {
            $gif.SelectActiveFrame([System.Drawing.Imaging.FrameDimension]::Time, $index) | Out-Null
            $frame = New-Object System.Drawing.Bitmap($gif)
            try {
                $cyan = 0
                $dark = 0
                for ($y = 62; $y -lt 104; $y++) {
                    for ($x = 62; $x -lt 100; $x++) {
                        $pixel = $frame.GetPixel($x, $y)
                        if ($pixel.R -le 105 -and $pixel.G -ge 150 -and $pixel.B -ge 200 -and $pixel.B -gt $pixel.G) { $cyan++ }
                    }
                    for ($x = 178; $x -lt 211; $x++) {
                        $pixel = $frame.GetPixel($x, $y)
                        if ($pixel.R -lt 70 -and $pixel.G -lt 70 -and $pixel.B -lt 70) { $dark++ }
                    }
                }
                if ($cyan -ge 8) { $clickMarked = $true }
                if ($dark -ge 12) { $cursorDrawn = $true }
            } finally { $frame.Dispose() }
        }
        Assert-True 'The GIF draws a ring at the recorded click position' $clickMarked | Out-Null
        Assert-True 'The GIF records the cursor after it moves' $cursorDrawn | Out-Null
    } finally { $gif.Dispose() }
}

Set-Foreground $preview
Send-Keys '{ESC}'
$mainWindow = Wait-ChalkakWindow $title
Close-ToTray $mainWindow
Assert-True 'Closing the main window leaves the tray process running' ((-not (Get-ChalkakWindow $title)) -and -not $app.HasExited) | Out-Null
Assert-True 'The remembered tray choice skips the next close prompt' (-not (Get-ChalkakWindow '찰칵 · 창 닫기')) | Out-Null

$open = Open-TrayMenu
$snap = Find-Element -Root $root -Name '캡처' -TimeoutSec 4
$rect = $snap.Current.BoundingRectangle
Move-Pointer -X ([int]($rect.Left + $rect.Width / 2)) -Y ([int]($rect.Top + $rect.Height / 2))
Start-Sleep -Milliseconds 250
$hover = Save-Screenshot 'tray-mouse-focus'
Assert-True 'Tray hover uses the high-contrast accent fill' (Has-AccentFill $hover $snap) | Out-Null
[ChalkakScenarioWindows]::UpArrow()
Start-Sleep -Milliseconds 250
$key = Save-Screenshot 'tray-keyboard-focus'
Assert-True 'Tray keyboard selection uses the same accent fill' (Has-AccentFill $key $open) | Out-Null
Click-Element $open
$mainWindow = Wait-ChalkakWindow $title
Assert-Equal 'The tray opens the original app window' $app.Id ([ChalkakScenarioWindows]::ProcessId($title)) | Out-Null
Close-ToTray $mainWindow

Open-TrayMenu | Out-Null
Click-Element (Find-Element -Root $root -Name '캡처' -TimeoutSec 4)
$overlay = Wait-ChalkakWindow '찰칵 · 캡처 영역 선택'
Assert-True 'Right-clicking the tray still provides direct screenshot capture' ($null -ne $overlay) | Out-Null
Set-Foreground $overlay
Send-Keys '{ESC}'

Open-TrayMenu | Out-Null
Click-Element (Find-Element -Root $root -Name 'GIF 녹화' -TimeoutSec 4)
$overlay = Wait-ChalkakWindow '찰칵 · GIF 영역 선택'
Assert-True 'Right-clicking the tray still provides direct GIF capture' ($null -ne $overlay) | Out-Null
Set-Foreground $overlay
Send-Keys '{ESC}'

$settingsPath = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Chalkak\settings.json'
$stored = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
Assert-Equal 'The applied clipboard setting is written to disk' $false $stored.CopyScreenshot | Out-Null
Assert-Equal 'The capture area is written to disk' "$left,$top,601,181" ("{0},{1},{2},{3}" -f $stored.History[0].X, $stored.History[0].Y, $stored.History[0].Width, $stored.History[0].Height) | Out-Null
Assert-Equal 'The last GIF frame rate is remembered' 5 $stored.GifFrameRate | Out-Null
Assert-Equal 'The last screenshot border is remembered' 1 $stored.ScreenshotBorder | Out-Null
Assert-True 'The screenshot cursor setting is remembered' $stored.ShowScreenshotCursor | Out-Null
Assert-True 'The GIF cursor and click settings are remembered' ($stored.ShowGifCursor -and $stored.ShowGifClicks) | Out-Null

Open-TrayMenu | Out-Null
Click-Element (Find-Element -Root $root -Name '종료' -TimeoutSec 4)
if (-not $app.WaitForExit(6000)) { throw 'Chalkak did not exit from the tray.' }
$restarted = [Diagnostics.Process]::Start($appPath)
$mainWindow = Wait-ChalkakWindow $title
Set-Foreground $mainWindow
[ChalkakScenarioWindows]::CaptureChord(0x44, 0x20)
$overlay = Wait-ChalkakWindow '찰칵 · 캡처 영역 선택'
Assert-True 'The custom screenshot shortcut survives complete app restart' ($null -ne $overlay) | Out-Null
Set-Foreground $overlay
Send-Keys 'r'
$capture = Find-Element -Root $overlay -Name '복사' -ControlType Button -TimeoutSec 4
Assert-True 'R restores the saved capture area after a complete app restart' ($null -ne $capture) | Out-Null
Save-Screenshot 'recalled-after-restart' | Out-Null
Send-Keys '{ESC}'

$mainWindow = Wait-ChalkakWindow $title
Click-Element (Find-Element -Root $mainWindow -Name '설정' -ControlType Button)
Set-CaptureToggle $mainWindow '전체 화면 캡처 후 스크린샷 편집기 열기' $false
Set-CaptureToggle $mainWindow '전체 화면 캡처를 클립보드에 복사' $false
Set-CaptureToggle $mainWindow '전체 화면 캡처와 GIF를 자동 저장' $true
Click-Element (Find-Element -Root $mainWindow -Name '적용' -ControlType Button)
Click-Element (Find-Element -Root $mainWindow -Name '캡처' -ControlType Button)
Click-Element (Find-Element -Root $mainWindow -Name '캡처 시작' -ControlType Button)
$overlay = Wait-ChalkakWindow '찰칵 · 캡처 영역 선택'
Drag-Point -X $left -Y $top -ToX ($left + 420) -ToY ($top + 240)
Choose-Combo $overlay '테두리' 0
Set-CaptureToggle $overlay '커서 표시' $false
Click-Element (Find-Element -Root $overlay -Name '편집' -ControlType Button)
$editor = Wait-ChalkakWindow '찰칵 · 스크린샷 편집'
Assert-True 'The Edit action opens the screenshot editor with the full-screen editor option off' ($null -ne $editor) | Out-Null
$canvas = (Find-Element -Root $editor -Name '편집 캔버스').Current.BoundingRectangle
$imageX = [int][Math]::Floor($canvas.X + ($canvas.Width - 421) / 2)
$imageY = [int][Math]::Floor($canvas.Y + ($canvas.Height - 241) / 2)
Drag-Point -X ($imageX + 35) -Y ($imageY + 32) -ToX ($imageX + 156) -ToY ($imageY + 102)
Click-Element (Find-Element -Root $editor -Name '원' -ControlType Button)
Choose-AnnotationColor $editor '하늘색' -Screenshot
Drag-Point -X ($imageX + 260) -Y ($imageY + 142) -ToX ($imageX + 365) -ToY ($imageY + 201)
$undo = Find-Element -Root $editor -Name '실행 취소' -ControlType Button
$redo = Find-Element -Root $editor -Name '다시 실행' -ControlType Button
Assert-True 'Drawing enables undo' $undo.Current.IsEnabled | Out-Null
Assert-True 'Redo is unavailable before the first undo' (-not $redo.Current.IsEnabled) | Out-Null
Click-Element $undo
Assert-True 'Undo enables redo' $redo.Current.IsEnabled | Out-Null
Click-Element $redo
Assert-True 'The redo button restores the undone annotation' (-not $redo.Current.IsEnabled) | Out-Null
Set-Foreground $editor
Send-Keys '^z'
Assert-True 'Ctrl+Z undoes an annotation' $redo.Current.IsEnabled | Out-Null
Send-Keys '^y'
Assert-True 'Ctrl+Y redoes an annotation' (-not $redo.Current.IsEnabled) | Out-Null
Send-Keys '^z'
Send-Keys '^+z'
Assert-True 'Ctrl+Shift+Z also redoes an annotation' (-not $redo.Current.IsEnabled) | Out-Null
Click-Element (Find-Element -Root $editor -Name 'PNG 저장' -ControlType Button)
$redoPath = Save-Artifact '찰칵 · PNG 저장' 'redo-restored.png'
$redoImage = New-Object System.Drawing.Bitmap($redoPath)
try {
    $restored = 0
    for ($y = 139; $y -le 204; $y++) {
        for ($x = 257; $x -le 368; $x++) {
            $pixel = $redoImage.GetPixel($x, $y)
            if ($pixel.R -eq 127 -and $pixel.G -eq 212 -and $pixel.B -eq 255) { $restored++ }
        }
    }
    Assert-True 'Redo restores the original annotation and color in the PNG' ($restored -gt 50) | Out-Null
} finally { $redoImage.Dispose() }
Click-Element $undo

Click-Element (Find-Element -Root $editor -Name '화살표' -ControlType Button)
Choose-AnnotationColor $editor '코랄'
Assert-True 'Choosing a color preserves the redo history' $redo.Current.IsEnabled | Out-Null
Drag-Point -X ($imageX + 210) -Y ($imageY + 125) -ToX ($imageX + 307) -ToY ($imageY + 54)
Assert-True 'Drawing a new annotation clears the old redo history' (-not $redo.Current.IsEnabled) | Out-Null
Click-Element (Find-Element -Root $editor -Name '텍스트' -ControlType Button)
Choose-AnnotationColor $editor '노랑'
Click-Point -X ($imageX + 44) -Y ($imageY + 160)
$textDialog = Wait-ChalkakWindow '찰칵 · 텍스트 추가'
Set-ElementText (Find-Element -Root $textDialog -Name '추가할 텍스트' -ControlType Edit) '확인' | Out-Null
Click-Element (Find-Element -Root $textDialog -Name '추가' -ControlType Button)
Click-Element (Find-Element -Root $editor -Name '펜' -ControlType Button)
Choose-AnnotationColor $editor '하늘색'
[ChalkakScenarioWindows]::DrawStroke(($imageX + 180), ($imageY + 194))
Start-Sleep -Milliseconds 160
Click-Element (Find-Element -Root $editor -Name '모자이크' -ControlType Button)
Drag-Point -X ($imageX + 275) -Y ($imageY + 151) -ToX ($imageX + 371) -ToY ($imageY + 213)
Save-Screenshot 'annotated-preview' -Window $editor | Out-Null
Click-Element (Find-Element -Root $editor -Name 'PNG 저장' -ControlType Button)
$editedPath = Save-Artifact '찰칵 · PNG 저장' 'annotated.png'
$editImage = New-Object System.Drawing.Bitmap($editedPath)
try {
    Assert-Equal 'Edited PNG preserves image dimensions' '421x241' ("$($editImage.Width)x$($editImage.Height)") | Out-Null
    $coralPixels = 0
    $arrowPixels = 0
    $textPixels = 0
    $ellipsePixels = 0
    for ($y = 0; $y -lt $editImage.Height; $y++) {
        for ($x = 0; $x -lt $editImage.Width; $x++) {
            $pixel = $editImage.GetPixel($x, $y)
            $coral = $pixel.R -ge 244 -and $pixel.G -ge 85 -and $pixel.G -le 114 -and $pixel.B -ge 103 -and $pixel.B -le 132
            if ($coral -and $x -ge 32 -and $x -le 160 -and $y -ge 29 -and $y -le 105) { $coralPixels++ }
            if ($coral -and $x -ge 205 -and $x -le 310 -and $y -ge 49 -and $y -le 128) { $arrowPixels++ }
            if ($pixel.R -eq 255 -and $pixel.G -eq 211 -and $pixel.B -eq 84 -and $x -ge 42 -and $x -le 88 -and $y -ge 155 -and $y -le 187) { $textPixels++ }
            if ($pixel.R -eq 127 -and $pixel.G -eq 212 -and $pixel.B -eq 255 -and $x -ge 256 -and $x -le 369 -and $y -ge 138 -and $y -le 205) { $ellipsePixels++ }
        }
    }
    Assert-True 'The PNG contains the highlighted rectangle' ($coralPixels -gt 200) | Out-Null
    Assert-True 'The PNG contains the arrow' ($arrowPixels -gt 100) | Out-Null
    Assert-True 'The PNG contains the Korean text' ($textPixels -gt 12) | Out-Null
    Assert-True 'The undone ellipse is omitted in the PNG' ($ellipsePixels -eq 0) | Out-Null
    $penPixels = 0
    for ($y = 168; $y -lt 175; $y++) {
        for ($x = 204; $x -lt 214; $x++) {
            $pixel = $editImage.GetPixel($x, $y)
            if ($pixel.R -eq 127 -and $pixel.G -eq 212 -and $pixel.B -eq 255) { $penPixels++ }
        }
    }
    Assert-True 'The freehand pen saves a bent stroke in the PNG' ($penPixels -gt 8) | Out-Null
    $block = $editImage.GetPixel(280, 156).ToArgb()
    Assert-Equal 'Mosaic renders a uniform block in the saved PNG' $block ($editImage.GetPixel(285, 160).ToArgb()) | Out-Null
} finally { $editImage.Dispose() }

[System.Windows.Forms.Clipboard]::Clear()
Click-Element (Find-Element -Root $editor -Name '복사' -ControlType Button)
Find-Element -Root $editor -Name '복사 완료' -ControlType Button | Out-Null
$savedDir = (Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json).SaveFolder
$before = @(Get-ChildItem -LiteralPath $savedDir -Filter '*.png' -ErrorAction SilentlyContinue).Count
Click-Element (Find-Element -Root $editor -Name '완료' -ControlType Button)
$mainWindow = Wait-ChalkakWindow $title
$clipboardImage = [System.Windows.Forms.Clipboard]::GetImage()
Assert-True 'The editor Copy action copies the edited image' ($null -ne $clipboardImage -and $clipboardImage.Width -eq 421) | Out-Null
Assert-Equal 'Completing a manual edit leaves automatic PNG saving to full-screen capture' $before (@(Get-ChildItem -LiteralPath $savedDir -Filter '*.png' -ErrorAction SilentlyContinue).Count) | Out-Null
if ($clipboardImage) { $clipboardImage.Dispose() }

Click-Element (Find-Element -Root $mainWindow -Name '설정' -ControlType Button)
Set-CaptureToggle $mainWindow '전체 화면 캡처 후 스크린샷 편집기 열기' $false
Set-CaptureToggle $mainWindow '전체 화면 캡처와 GIF를 자동 저장' $false
Show-Setting $mainWindow '창을 닫을 때' ComboBox
Choose-Combo $mainWindow '창을 닫을 때' 0
Click-Element (Find-Element -Root $mainWindow -Name '적용' -ControlType Button)
Close-ToTray $mainWindow
$closePrompt = Wait-ChalkakWindow '찰칵 · 창 닫기'
Click-Element (Find-Element -Root $closePrompt -Name '다음부터 이 동작 사용' -ControlType CheckBox)
Click-Element (Find-Element -Root $closePrompt -Name '종료' -ControlType Button)
Assert-True 'Choosing exit in the close prompt ends the app' ($restarted.WaitForExit(6000)) | Out-Null

$folderApp = [Diagnostics.Process]::Start($appPath)
try {
    $mainWindow = Wait-ChalkakWindow $title
    Set-Foreground $mainWindow
    Click-Element (Find-Element -Root $mainWindow -Name '설정' -ControlType Button)
    Show-Setting $mainWindow '폴더 열기' Button
    Click-Element (Find-Element -Root $mainWindow -Name '폴더 열기' -ControlType Button)
    $folderExplorer = $null
    $deadline = (Get-Date).AddSeconds(8)
    do {
        $folderExplorer = Get-TopWindows | Where-Object { $_.ClassName -eq 'CabinetWClass' -and $_.Name -like '*Chalkak*' } | Select-Object -First 1
        if (-not $folderExplorer) { Start-Sleep -Milliseconds 200 }
    } while (-not $folderExplorer -and (Get-Date) -lt $deadline)
    Assert-True 'The save-folder button opens File Explorer' ($null -ne $folderExplorer) | Out-Null
    if ($folderExplorer) {
        Save-Screenshot 'save-folder' -Window $folderExplorer.Element | Out-Null
        [ChalkakScenarioWindows]::CloseWindow([IntPtr]$folderExplorer.Element.Current.NativeWindowHandle)
    }
} finally {
    if (-not $folderApp.HasExited) { $folderApp.Kill(); $folderApp.WaitForExit() }
}
