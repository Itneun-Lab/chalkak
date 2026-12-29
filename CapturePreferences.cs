using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chalkak;

internal sealed class CapturePreferences
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Chalkak", "settings.json");

    public const int HistoryLimit = 12;
    public const int DefaultJpegQuality = 92;
    public static readonly int[] JpegQualities = [100, DefaultJpegQuality, 85, 70];
    public bool CopyScreenshot { get; set; } = true;
    public bool AutoSave { get; set; }
    public bool ShowScreenshotResult { get; set; }
    /// <summary>Whether copying a region or window on the capture screen also saves it into the save folder.</summary>
    public bool AutoSaveRegion { get; set; }
    public FileNameStyle FileNameStyle { get; set; }
    public SaveFormat SaveFormat { get; set; }
    public int JpegQuality { get; set; } = DefaultJpegQuality;
    public CloseBehavior CloseBehavior { get; set; }
    public ScreenshotBorder ScreenshotBorder { get; set; }
    public int GifFrameRate { get; set; } = 10;
    public int GifMaximumEdge { get; set; } = 1280;
    public bool ShowScreenshotCursor { get; set; }
    public bool ShowGifCursor { get; set; }
    public bool ShowGifClicks { get; set; }
    public bool RememberSessionResults { get; set; } = true;
    public bool ShowCopyToast { get; set; } = true;
    public bool ScrollFromTop { get; set; } = true;
    public int RepeatInterval { get; set; } = 5;
    public bool RepeatSkipSame { get; set; } = true;
    /// <summary>The badge size before <see cref="Editor"/> existed. Still written so an older version keeps it.</summary>
    public int AnnotationNumberDiameter { get; set; } = AnnotationCanvas.DefaultNumberDiameter;
    /// <summary>The editor's colours, weights and strengths from last time; the editor checks them when it opens.</summary>
    public EditorPreferences? Editor { get; set; }
    public List<RecentFile> RecentFiles { get; set; } = [];
    public List<GifPreset> GifPresets { get; set; } = [];
    public Keys ScreenshotHotkey { get; set; } = CaptureShortcut.DefaultScreenshot;
    public Keys GifHotkey { get; set; } = CaptureShortcut.DefaultGif;
    public Keys FullScreenHotkey { get; set; } = CaptureShortcut.DefaultFullScreen;
    public Keys ScrollHotkey { get; set; } = CaptureShortcut.DefaultScroll;
    public Keys RepeatHotkey { get; set; } = CaptureShortcut.DefaultRepeat;
    public Keys TextHotkey { get; set; } = CaptureShortcut.DefaultText;
    /// <summary>The OCR language last chosen on the text capture screen; null until one is chosen.</summary>
    public string? OcrLanguage { get; set; }
    public string SaveFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Chalkak");
    public List<CaptureArea> History { get; set; } = [];
    public UpdateMode UpdateMode { get; set; }
    public DateTime? LastUpdateCheck { get; set; }
    /// <summary>Not shown in the settings page: lets a test machine take pre-releases too.</summary>
    public bool UpdatePrerelease { get; set; }
    /// <summary>A version whose install failed; automatic installs skip it until a newer one appears.</summary>
    public string? FailedUpdate { get; set; }

    public static CapturePreferences Load()
    {
        try
        {
            return Parse(File.ReadAllText(SettingsPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new CapturePreferences();
        }
    }

    /// <summary>Reads the text of a settings file, putting back the default for any value that is not offered.</summary>
    internal static CapturePreferences Parse(string json)
    {
        var settings = JsonSerializer.Deserialize<CapturePreferences>(json);
        if (settings is not { History: not null } || string.IsNullOrWhiteSpace(settings.SaveFolder))
            return new CapturePreferences();
        settings.RecentFiles ??= [];
        settings.GifPresets ??= [];
        settings.GifPresets = settings.GifPresets.Where(preset => preset is { Name.Length: > 0 and <= 24 } &&
            GifRecorder.FrameRates.Contains(preset.FrameRate)).Take(12).ToList();
        if (!CaptureShortcut.IsSupported(settings.ScreenshotHotkey))
            settings.ScreenshotHotkey = CaptureShortcut.DefaultScreenshot;
        if (!CaptureShortcut.IsSupported(settings.GifHotkey) || (settings.GifHotkey != Keys.None && settings.GifHotkey == settings.ScreenshotHotkey))
            settings.GifHotkey = settings.ScreenshotHotkey == CaptureShortcut.DefaultGif ? Keys.None : CaptureShortcut.DefaultGif;
        if (!CaptureShortcut.IsSupported(settings.FullScreenHotkey) || (settings.FullScreenHotkey != Keys.None &&
                (settings.FullScreenHotkey == settings.ScreenshotHotkey || settings.FullScreenHotkey == settings.GifHotkey)))
            settings.FullScreenHotkey = Keys.None;
        if (!CaptureShortcut.IsSupported(settings.ScrollHotkey) || (settings.ScrollHotkey != Keys.None &&
                (settings.ScrollHotkey == settings.ScreenshotHotkey || settings.ScrollHotkey == settings.GifHotkey || settings.ScrollHotkey == settings.FullScreenHotkey)))
            settings.ScrollHotkey = Keys.None;
        if (!CaptureShortcut.IsSupported(settings.RepeatHotkey) || (settings.RepeatHotkey != Keys.None &&
                (settings.RepeatHotkey == settings.ScreenshotHotkey || settings.RepeatHotkey == settings.GifHotkey ||
                 settings.RepeatHotkey == settings.FullScreenHotkey || settings.RepeatHotkey == settings.ScrollHotkey)))
            settings.RepeatHotkey = Keys.None;
        if (!CaptureShortcut.IsSupported(settings.TextHotkey) || (settings.TextHotkey != Keys.None &&
                (settings.TextHotkey == settings.ScreenshotHotkey || settings.TextHotkey == settings.GifHotkey ||
                 settings.TextHotkey == settings.FullScreenHotkey || settings.TextHotkey == settings.ScrollHotkey ||
                 settings.TextHotkey == settings.RepeatHotkey)))
            settings.TextHotkey = Keys.None;
        if (!RepeatSession.Intervals.Contains(settings.RepeatInterval))
            settings.RepeatInterval = 5;
        if (!Enum.IsDefined(settings.UpdateMode))
            settings.UpdateMode = UpdateMode.Notify;
        if (!Enum.IsDefined(settings.FileNameStyle))
            settings.FileNameStyle = FileNameStyle.Chalkak;
        if (!Enum.IsDefined(settings.SaveFormat))
            settings.SaveFormat = SaveFormat.Png;
        if (!JpegQualities.Contains(settings.JpegQuality))
            settings.JpegQuality = DefaultJpegQuality;
        settings.Editor ??= new EditorPreferences { NumberDiameter = settings.AnnotationNumberDiameter };
        return settings;
    }

    public void Remember(Rectangle bounds)
    {
        var area = new CaptureArea(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        History.RemoveAll(previous => previous == area);
        History.Insert(0, area);
        if (History.Count > HistoryLimit)
            History.RemoveRange(HistoryLimit, History.Count - HistoryLimit);
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        string temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporaryPath, SettingsPath, overwrite: true);
    }
}

internal enum CloseBehavior { Ask, Tray, Exit }
internal enum ScreenshotBorder { None, Light, Dark, Accent }
internal enum SaveFormat { Png, Jpeg }
internal sealed record RecentFile(string Path, DateTime SavedAt);
internal sealed record GifPreset(string Name, int FrameRate, bool Cursor, bool Clicks);

internal readonly record struct CaptureArea(int X, int Y, int Width, int Height)
{
    [JsonIgnore]
    public Rectangle Bounds => new(X, Y, Width, Height);
}
