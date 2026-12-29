using System.Globalization;
using System.Text.RegularExpressions;

namespace Chalkak;

// The settings file stores the number: add new rules at the end and never reorder.
internal enum FileNameStyle { Chalkak, Korean, Timestamp }

/// <summary>The names captures are saved under, and how the recent results tell them from other files in the save folder.</summary>
internal static partial class FileNaming
{
    /// <summary>The highest number put after a name that is taken.</summary>
    public const int LastAttempt = 99;

    private const string ChalkakFormat = "'chalkak'-yyyyMMdd-HHmmss";
    private const string KoreanFormat = "'찰칵' yyyy-MM-dd HHmmss";
    private const string TimestampFormat = "yyyy-MM-dd_HH-mm-ss";
    // Every rule, and the name used before there was a choice.
    private static readonly string[] CaptureFormats = [ChalkakFormat, KoreanFormat, TimestampFormat, "'chalkak'-yyyyMMdd-HHmmss-fffffff"];

    public static string Stem(FileNameStyle style, DateTime at) => at.ToString(style switch
    {
        FileNameStyle.Korean => KoreanFormat,
        FileNameStyle.Timestamp => TimestampFormat,
        _ => ChalkakFormat
    }, CultureInfo.InvariantCulture);

    public static string Candidate(string stem, string extension, int attempt) =>
        attempt <= 1 ? $"{stem}.{extension}" : $"{stem} ({attempt}).{extension}";

    /// <summary>
    /// The first candidate that <paramref name="folder"/> does not have yet. It is only a suggestion for the save window:
    /// a file saved without asking settles its number as it is moved into place.
    /// </summary>
    public static string FirstFree(string folder, string stem, string extension)
    {
        int attempt = 1;
        while (attempt < LastAttempt && File.Exists(Path.Combine(folder, Candidate(stem, extension, attempt))))
            attempt++;
        return Candidate(stem, extension, attempt);
    }

    /// <summary>Whether the name is one Chalkak gives its captures, in any letter case; the extension is not looked at.</summary>
    public static bool IsCaptureName(string fileName) =>
        DateTime.TryParseExact(Number().Replace(Path.GetFileNameWithoutExtension(fileName).ToLowerInvariant(), ""), CaptureFormats,
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    [GeneratedRegex(@" \([0-9]+\)\z")]
    private static partial Regex Number();
}
