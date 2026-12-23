namespace Chalkak;

internal readonly record struct ShortcutSet(Keys Screenshot, Keys Gif, Keys FullScreen, Keys Scroll, Keys Repeat, Keys Text);

internal static class CaptureShortcut
{
    public const Keys DefaultScreenshot = Keys.Control | Keys.Shift | Keys.S;
    public const Keys DefaultGif = Keys.Control | Keys.Shift | Keys.G;
    public const Keys DefaultFullScreen = Keys.None;
    public const Keys DefaultScroll = Keys.None;
    public const Keys DefaultRepeat = Keys.None;
    public const Keys DefaultText = Keys.None;

    // Letters, digits and function keys need two modifiers so a global hotkey never swallows ordinary typing or app shortcuts.
    private static readonly Keys[] ComboModifiers = [Keys.Control | Keys.Shift, Keys.Control | Keys.Alt,
        Keys.Alt | Keys.Shift, Keys.Control | Keys.Alt | Keys.Shift];

    private static bool IsComboKey(Keys code) => code is >= Keys.A and <= Keys.Z or >= Keys.D0 and <= Keys.D9 or >= Keys.F1 and <= Keys.F11;

    public static bool IsSupported(Keys key)
    {
        if (key == Keys.None)
            return true;
        Keys code = key & Keys.KeyCode;
        Keys modifiers = key & Keys.Modifiers;
        if (code == Keys.PrintScreen)
            return (modifiers & ~(Keys.Control | Keys.Alt | Keys.Shift)) == 0;
        return IsComboKey(code) && ComboModifiers.Contains(modifiers);
    }

    public static string Explain(Keys key)
    {
        Keys code = key & Keys.KeyCode;
        if (code == Keys.None || !IsComboKey(code) && code != Keys.PrintScreen)
            return "문자·숫자·F1~F11 또는 Print Screen을 눌러 주세요";
        return "Ctrl·Alt·Shift 중 두 개 이상과 함께 눌러 주세요";
    }

    public static string Format(Keys key)
    {
        if (key == Keys.None)
            return "";
        string modifiers = FormatModifiers(key & Keys.Modifiers, empty: "");
        string name = KeyName(key & Keys.KeyCode);
        return modifiers.Length == 0 ? name : $"{modifiers}+{name}";
    }

    public static string FormatModifiers(Keys modifiers, string empty = "사용 안 함")
    {
        var names = new List<string>(3);
        if ((modifiers & Keys.Control) != 0) names.Add("Ctrl");
        if ((modifiers & Keys.Alt) != 0) names.Add("Alt");
        if ((modifiers & Keys.Shift) != 0) names.Add("Shift");
        return names.Count == 0 ? empty : string.Join('+', names);
    }

    private static string KeyName(Keys code) => code switch
    {
        >= Keys.D0 and <= Keys.D9 => ((int)(code - Keys.D0)).ToString(),
        Keys.PrintScreen => "Print Screen",
        _ => code.ToString()
    };
}
