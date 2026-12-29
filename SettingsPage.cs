using System.ComponentModel;
using System.Diagnostics;

namespace Chalkak;

internal sealed class SettingsPage : Panel
{
    private readonly CapturePreferences settings;
    private readonly ComboBox closeBehavior;
    private readonly Label updateStatus;
    private readonly ComboBox nameStyle;
    private readonly Label nameExample;

    public SettingsPage(CapturePreferences settings, Func<bool> save, Func<bool> startupEnabled, Func<bool, bool> setStartup,
        Func<Task<string>> checkUpdate)
    {
        this.settings = settings;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        BackColor = Appearance.Background;
        Font = Appearance.UiFont(9f);

        var scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Appearance.Background, Padding = new Padding(0, 0, 6, 0) };
        var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
            BackColor = Appearance.Background, Margin = Padding.Empty };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var clipboard = Option("전체 화면 캡처를 클립보드에 복사", settings.CopyScreenshot, "캡처 결과를 바로 다른 앱에 붙여넣을 수 있어요.");
        var autosave = Option("전체 화면 캡처와 GIF를 자동 저장", settings.AutoSave, "녹화한 GIF도 저장 폴더에 날짜·시간 이름으로 저장해요.");
        var preview = Option("전체 화면 캡처 후 스크린샷 편집기 열기", settings.ShowScreenshotResult, "주석을 단 뒤 완료하면 위의 동작을 이어서 해요.");
        stack.Controls.Add(Ui.Overline("전체 화면 캡처 후"));
        stack.Controls.Add(Group(clipboard, autosave, preview));

        var regionSave = Option("복사할 때 저장 폴더에도 저장", settings.AutoSaveRegion, "영역·창 캡처를 복사하면 저장 폴더에도 날짜·시간 이름으로 저장해요.");
        stack.Controls.Add(Ui.Overline("영역 캡처 후", new Padding(2, 18, 0, 6)));
        stack.Controls.Add(Group(regionSave));

        var toast = Option("복사한 뒤 미리보기 알림 표시", settings.ShowCopyToast, "편집·저장·고정 버튼이 있는 작은 알림을 잠시 보여줘요.");
        var session = Option("복사하거나 고정한 캡처를 이번 실행 동안만 최근 결과에 표시", settings.RememberSessionResults, "저장하지 않은 캡처도 모아 줘요. 앱을 종료하면 목록에서 사라져요.");
        stack.Controls.Add(Ui.Overline("알림과 기록", new Padding(2, 18, 0, 6)));
        stack.Controls.Add(Group(toast, session));

        stack.Controls.Add(Ui.Overline("저장 위치", new Padding(2, 18, 0, 6)));
        var folder = new PathField(settings.SaveFolder) { Anchor = AnchorStyles.Left | AnchorStyles.Right, Height = 34, Margin = new Padding(0, 0, 8, 0) };
        var browse = Appearance.Button("변경", ButtonTone.Secondary, EditorIcon.Folder);
        browse.Margin = new Padding(0, 0, 8, 0);
        browse.Anchor = AnchorStyles.Left;
        var openFolder = Appearance.Button("폴더 열기", ButtonTone.Secondary, EditorIcon.OpenExternal);
        openFolder.Margin = Padding.Empty;
        openFolder.Anchor = AnchorStyles.Left;
        var folderRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 6, 0, 6), BackColor = Appearance.Card };
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        folderRow.Controls.Add(folder, 0, 0);
        folderRow.Controls.Add(browse, 1, 0);
        folderRow.Controls.Add(openFolder, 2, 0);
        var folderHint = Ui.Text("자동 저장한 파일과 최근 결과를 이 폴더에서 찾아요.", Appearance.CaptionFont, Appearance.Muted, new Padding(0, 2, 0, 6));
        stack.Controls.Add(Group(folderRow, folderHint));

        // The items follow the order of FileNameStyle, SaveFormat and CapturePreferences.JpegQualities.
        nameStyle = Appearance.Choice("파일 이름", 170);
        nameStyle.Items.AddRange(["chalkak-날짜-시간", "찰칵 날짜 시간", "날짜_시간"]);
        nameExample = Ui.Text("", Appearance.CaptionFont, Appearance.Muted, new Padding(0, 0, 10, 0));
        nameStyle.SelectedIndex = Enum.IsDefined(settings.FileNameStyle) ? (int)settings.FileNameStyle : 0;
        ShowNameExample();
        var saveFormat = Appearance.Choice("기본 형식", 170);
        saveFormat.Items.AddRange(["PNG", "JPEG"]);
        saveFormat.SelectedIndex = Enum.IsDefined(settings.SaveFormat) ? (int)settings.SaveFormat : 0;
        var jpegQuality = Appearance.Choice("JPEG 품질", 170);
        jpegQuality.Items.AddRange(["최고 (100)", "높음 (92)", "보통 (85)", "낮음 (70)"]);
        jpegQuality.SelectedIndex = Math.Max(0, Array.IndexOf(CapturePreferences.JpegQualities, settings.JpegQuality));
        var formatHint = Ui.Text("같은 이름이 있으면 (2)처럼 번호를 붙여요. GIF는 파일 이름 규칙만 따라요.",
            Appearance.CaptionFont, Appearance.Muted, new Padding(0, 2, 0, 6));
        stack.Controls.Add(Ui.Overline("파일 형식", new Padding(2, 18, 0, 6)));
        stack.Controls.Add(Group(ChoiceRow("파일 이름", nameStyle, nameExample), ChoiceRow("기본 형식", saveFormat),
            ChoiceRow("JPEG 품질", jpegQuality), formatHint));

        bool startupOn = startupEnabled();
        var startup = Option("Windows 시작 시 자동 실행", startupOn, "로그인하면 알림 영역에서 조용히 시작해요.");
        closeBehavior = Appearance.Choice("창을 닫을 때", 170);
        closeBehavior.Items.AddRange(["매번 묻기", "트레이로 보내기", "종료"]);
        SyncCloseBehavior();
        var closeLabel = Ui.Text("창을 닫을 때", Appearance.UiFont(9f), Appearance.Foreground);
        closeLabel.Anchor = AnchorStyles.Left;
        closeBehavior.Anchor = AnchorStyles.Right;
        closeBehavior.Margin = Padding.Empty;
        var closeRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 8, 0, 8), BackColor = Appearance.Card };
        closeRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        closeRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        closeRow.Controls.Add(closeLabel, 0, 0);
        closeRow.Controls.Add(closeBehavior, 1, 0);
        stack.Controls.Add(Ui.Overline("시작과 종료", new Padding(2, 18, 0, 6)));
        stack.Controls.Add(Group(startup, closeRow));

        var updateMode = Appearance.Choice("새 버전이 나오면", 170);
        updateMode.Items.AddRange(["알림 후 설치", "자동 설치", "확인 안 함"]);
        updateMode.SelectedIndex = Enum.IsDefined(settings.UpdateMode) ? (int)settings.UpdateMode : 0;
        var updateLabel = Ui.Text("새 버전이 나오면", Appearance.UiFont(9f), Appearance.Foreground);
        updateLabel.Anchor = AnchorStyles.Left;
        updateMode.Anchor = AnchorStyles.Right;
        updateMode.Margin = Padding.Empty;
        var updateRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 8, 0, 8), BackColor = Appearance.Card };
        updateRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        updateRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        updateRow.Controls.Add(updateLabel, 0, 0);
        updateRow.Controls.Add(updateMode, 1, 0);
        updateStatus = Ui.Text(LastChecked(), Appearance.UiFont(9f), Appearance.Muted);
        updateStatus.Anchor = AnchorStyles.Left;
        var checkNow = Appearance.Button("지금 확인", ButtonTone.Secondary);
        checkNow.Anchor = AnchorStyles.Right;
        checkNow.Margin = Padding.Empty;
        var checkRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 8, 0, 8), BackColor = Appearance.Card };
        checkRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        checkRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        checkRow.Controls.Add(updateStatus, 0, 0);
        checkRow.Controls.Add(checkNow, 1, 0);
        var updateHint = Ui.Text("자동 설치는 받아 둔 새 버전을 캡처·녹화 중이 아니고 메인 창이 닫혀 있을 때, 또는 찰칵을 종료할 때 설치해요.",
            Appearance.CaptionFont, Appearance.Muted, new Padding(0, 2, 0, 6));
        stack.Controls.Add(Ui.Overline("업데이트", new Padding(2, 18, 0, 6)));
        stack.Controls.Add(Group(updateRow, checkRow, updateHint));
        Appearance.DarkScrollBars(scroller);
        scroller.Controls.Add(stack);

        var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2, Padding = new Padding(0, 14, 0, 0), BackColor = Appearance.Background };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var apply = Appearance.Button("적용", ButtonTone.Primary, EditorIcon.Check);
        apply.MinimumSize = new Size(96, 34);
        apply.Margin = Padding.Empty;
        var status = Ui.Text("", Appearance.UiFont(9f), Appearance.Muted, new Padding(12, 0, 0, 0));
        status.Anchor = AnchorStyles.Left;
        footer.Controls.Add(apply, 0, 0);
        footer.Controls.Add(status, 1, 0);

        Controls.Add(scroller);
        Controls.Add(footer);

        browse.Click += (_, _) =>
        {
            IsChoosingFolder = true;
            try
            {
                using var picker = new FolderBrowserDialog { SelectedPath = folder.Path, Description = "찰칵 저장 폴더", UseDescriptionForTitle = true };
                if (picker.ShowDialog(FindForm()) == DialogResult.OK)
                    folder.Path = picker.SelectedPath;
            }
            finally { IsChoosingFolder = false; }
        };
        openFolder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(folder.Path);
                Process.Start(new ProcessStartInfo(folder.Path) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or NotSupportedException)
            {
                ShowStatus("저장 폴더를 열 수 없어요", error: true);
            }
        };
        apply.Click += (_, _) =>
        {
            var previous = (settings.CopyScreenshot, settings.AutoSave, settings.ShowScreenshotResult, settings.SaveFolder, settings.CloseBehavior, settings.RememberSessionResults, settings.ShowCopyToast,
                settings.AutoSaveRegion, settings.FileNameStyle, settings.SaveFormat, settings.JpegQuality);
            (settings.CopyScreenshot, settings.AutoSave, settings.ShowScreenshotResult, settings.SaveFolder, settings.CloseBehavior, settings.RememberSessionResults, settings.ShowCopyToast,
                settings.AutoSaveRegion, settings.FileNameStyle, settings.SaveFormat, settings.JpegQuality) =
                (clipboard.Checked, autosave.Checked, preview.Checked, folder.Path, (CloseBehavior)Math.Max(0, closeBehavior.SelectedIndex), session.Checked, toast.Checked,
                regionSave.Checked, (FileNameStyle)Math.Max(0, nameStyle.SelectedIndex), (SaveFormat)Math.Max(0, saveFormat.SelectedIndex),
                CapturePreferences.JpegQualities[Math.Max(0, jpegQuality.SelectedIndex)]);
            var previousMode = settings.UpdateMode;
            settings.UpdateMode = (UpdateMode)Math.Max(0, updateMode.SelectedIndex);
            bool saved = save();
            if (!saved)
            {
                (settings.CopyScreenshot, settings.AutoSave, settings.ShowScreenshotResult, settings.SaveFolder, settings.CloseBehavior, settings.RememberSessionResults, settings.ShowCopyToast,
                    settings.AutoSaveRegion, settings.FileNameStyle, settings.SaveFormat, settings.JpegQuality) = previous;
                settings.UpdateMode = previousMode;
            }
            bool startupApplied = true;
            if (saved && startup.Checked != startupOn)
            {
                startupApplied = setStartup(startup.Checked);
                if (startupApplied)
                    startupOn = startup.Checked;
                else
                    startup.Checked = startupOn;
            }
            ShowStatus(!saved ? "설정을 저장할 수 없어요" : !startupApplied ? "자동 실행을 바꿀 수 없어요" : "설정을 저장했어요", error: !saved || !startupApplied);
        };
        foreach (CheckBox option in new[] { clipboard, autosave, preview, regionSave, session, toast, startup })
            option.CheckedChanged += (_, _) => status.Text = string.Empty;
        foreach (ComboBox choice in new[] { nameStyle, saveFormat, jpegQuality })
            choice.SelectedIndexChanged += (_, _) => status.Text = string.Empty;
        nameStyle.SelectedIndexChanged += (_, _) => ShowNameExample();
        VisibleChanged += (_, _) => ShowNameExample();
        folder.PathChanged += (_, _) => status.Text = string.Empty;
        closeBehavior.SelectedIndexChanged += (_, _) => status.Text = string.Empty;
        updateMode.SelectedIndexChanged += (_, _) => status.Text = string.Empty;
        checkNow.Click += async (_, _) =>
        {
            checkNow.Enabled = false;
            updateStatus.ForeColor = Appearance.Muted;
            updateStatus.Text = "확인하는 중이에요…";
            string result = await checkUpdate();
            if (IsDisposed)
                return;
            updateStatus.Text = result;
            checkNow.Enabled = true;
        };

        void ShowStatus(string text, bool error)
        {
            status.ForeColor = error ? Appearance.Danger : Appearance.Success;
            status.Text = text;
        }
    }

    public bool IsChoosingFolder { get; private set; }

    /// <summary>Mentions a newer release found in the background; otherwise shows when the last check ran.</summary>
    public void ShowUpdate(string? version)
    {
        updateStatus.ForeColor = version is null ? Appearance.Muted : Appearance.Accent;
        updateStatus.Text = version is null ? LastChecked() : $"새 버전이 있어요 ({version}).";
    }

    /// <summary>The name a capture taken now would get under the chosen rule.</summary>
    private void ShowNameExample() =>
        nameExample.Text = "예: " + FileNaming.Stem((FileNameStyle)Math.Max(0, nameStyle.SelectedIndex), DateTime.Now);

    private string LastChecked() => settings.LastUpdateCheck is DateTime last
        ? $"마지막 확인: {last:yyyy-MM-dd HH:mm}"
        : "아직 확인하지 않았어요";

    public void SyncCloseBehavior() => closeBehavior.SelectedIndex = Enum.IsDefined(settings.CloseBehavior) ? (int)settings.CloseBehavior : 0;

    private static ToggleSwitch Option(string text, bool enabled, string description) => new(text, enabled, description)
    {
        Anchor = AnchorStyles.Left | AnchorStyles.Right, Height = 54, Margin = Padding.Empty
    };

    /// <summary>A label on the left and a list on the right, with an optional note just before the list.</summary>
    private static TableLayoutPanel ChoiceRow(string text, ComboBox choice, Label? note = null)
    {
        var label = Ui.Text(text, Appearance.UiFont(9f), Appearance.Foreground);
        label.Anchor = AnchorStyles.Left;
        choice.Anchor = AnchorStyles.Right;
        choice.Margin = Padding.Empty;
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 8, 0, 8), BackColor = Appearance.Card };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(label, 0, 0);
        if (note is not null)
        {
            note.Anchor = AnchorStyles.Right;
            row.Controls.Add(note, 1, 0);
        }
        row.Controls.Add(choice, 2, 0);
        return row;
    }

    private static CardTable Group(params Control[] rows)
    {
        var card = new CardTable { Dock = DockStyle.Fill, Margin = Padding.Empty };
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0 && rows[i] is not Label)
                card.Controls.Add(new Panel { Height = 1, Anchor = AnchorStyles.Left | AnchorStyles.Right, BackColor = Appearance.Divider, Margin = Padding.Empty });
            card.Controls.Add(rows[i]);
        }
        return card;
    }
}
