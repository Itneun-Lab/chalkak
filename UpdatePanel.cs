namespace Chalkak;

/// <summary>
/// What the two update panels share: the download panel in Chalkak (<see cref="UpdateProgress"/>) and the install panel the
/// update helper shows after Chalkak closes (<see cref="UpdateInstaller.WindowSource"/>). Same size, place and colours, so the
/// person sees one panel. The colours are the app's (<c>Appearance</c>); this file stays free of it so the update tests can use it.
/// </summary>
internal static class UpdatePanel
{
    public const int Width = 320, Height = 78, Margin = 16;
    public const double Opacity = .92;
    public const string FontName = "Malgun Gothic";
    public static readonly Color Background = Color.FromArgb(24, 28, 35);
    public static readonly Color Edge = Color.FromArgb(58, 68, 82);
    public static readonly Color Title = Color.FromArgb(236, 242, 249);
    public static readonly Color Detail = Color.FromArgb(160, 174, 191);
    public static readonly Color Bar = Color.FromArgb(127, 212, 255);
    public static readonly Color Failed = Color.FromArgb(255, 120, 136);

    /// <summary>
    /// A point on the monitor the download panel is on, handed to the helper so that its install panel comes up there too.
    /// Null without a download panel.
    /// </summary>
    public static Point? Anchor { get; set; }

    public static Point AnchorFor(Rectangle work) => new(work.Left + work.Width / 2, work.Top + work.Height / 2);

    /// <summary>"12초", or "1분 5초" from a minute on.</summary>
    public static string Elapsed(TimeSpan time)
    {
        int seconds = Math.Max(0, (int)time.TotalSeconds);
        return seconds < 60 ? $"{seconds}초" : $"{seconds / 60}분 {seconds % 60}초";
    }
}
