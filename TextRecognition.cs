using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using WinLanguage = Windows.Globalization.Language;

namespace Chalkak;

/// <summary>An OCR language Windows has installed: its tag and the name shown to the user.</summary>
internal sealed record OcrLanguage(string Tag, string Name);

internal enum TextRecognitionFailure { NoLanguage, Unavailable }

/// <summary>Thrown when Windows text recognition cannot run at all, as opposed to finding no text.</summary>
internal sealed class TextRecognitionException(TextRecognitionFailure failure, Exception? inner = null)
    : Exception(failure == TextRecognitionFailure.NoLanguage ? "No OCR language is installed." : "Windows text recognition is unavailable.", inner)
{
    public TextRecognitionFailure Failure { get; } = failure;
}

/// <summary>
/// Reads the text in a captured image with the OCR built into Windows (Windows.Media.Ocr), the engine PowerToys Text Extractor uses.
/// The image is enlarged 1.5 times first: at screen size the engine drops Korean letters and whole lines.
/// </summary>
internal static class TextRecognition
{
    public const double Enlargement = 1.5;
    /// <summary>Smallest side handed to the engine; a smaller image is framed with its own corner colour.</summary>
    public const int MinimumSide = 80;

    /// <summary>The installed OCR languages, which come with the Windows display languages.</summary>
    public static IReadOnlyList<OcrLanguage> Languages()
    {
        try
        {
            return OcrEngine.AvailableRecognizerLanguages.Select(language => new OcrLanguage(language.LanguageTag, language.NativeName)).ToArray();
        }
        catch (Exception ex)
        {
            throw new TextRecognitionException(TextRecognitionFailure.Unavailable, ex);
        }
    }

    /// <summary>The OCR language Windows picks for the user's profile languages, or null.</summary>
    public static string? ProfileLanguage()
    {
        try
        {
            return OcrEngine.TryCreateFromUserProfileLanguages()?.RecognizerLanguage.LanguageTag;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The saved language if installed, then the profile language, then the first installed one. A region tag such as ko-KR
    /// matches an installed ko. Returns the installed tag, or null when none is installed.
    /// </summary>
    public static string? ChooseLanguage(string? saved, string? profile, IReadOnlyList<string> installed) =>
        Match(saved, installed) ?? Match(profile, installed) ?? installed.FirstOrDefault();

    private static string? Match(string? tag, IReadOnlyList<string> installed)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return null;
        return installed.FirstOrDefault(candidate => candidate.Equals(tag, StringComparison.OrdinalIgnoreCase))
            ?? installed.FirstOrDefault(candidate => Primary(candidate).Equals(Primary(tag), StringComparison.OrdinalIgnoreCase));
    }

    private static string Primary(string tag)
    {
        int dash = tag.IndexOf('-');
        return dash < 0 ? tag : tag[..dash];
    }

    /// <summary>The size the image is enlarged to: 1.5 times, smaller if the longer side would pass <paramref name="maximum"/>.</summary>
    public static Size ScaledSize(Size source, int maximum)
    {
        double scale = Math.Min(Enlargement, (double)maximum / Math.Max(source.Width, source.Height));
        return new Size(Math.Clamp((int)Math.Round(source.Width * scale), 1, maximum), Math.Clamp((int)Math.Round(source.Height * scale), 1, maximum));
    }

    public static Size PaddedSize(Size scaled) => new(Math.Max(scaled.Width, MinimumSide), Math.Max(scaled.Height, MinimumSide));

    /// <summary>The recognized lines without blank ones; for Japanese and Chinese also without the spaces between their characters.</summary>
    public static string JoinLines(IEnumerable<string> lines, string? languageTag = null)
    {
        bool unspaced = languageTag is not null && Primary(languageTag).ToLowerInvariant() is "ja" or "zh";
        return string.Join("\r\n", lines.Select(line => line.Trim()).Where(line => line.Length > 0)
            .Select(line => unspaced ? RemoveCjkSpaces(line) : line));
    }

    /// <summary>Removes the spaces that have a CJK character on both sides; the engine puts one between any two characters.</summary>
    private static string RemoveCjkSpaces(string line)
    {
        var result = new StringBuilder(line.Length);
        Rune previous = default;
        int spaces = 0;
        foreach (Rune rune in line.EnumerateRunes())
        {
            if (rune.Value == ' ')
            {
                spaces++;
                continue;
            }
            if (spaces > 0 && !(IsCjk(previous) && IsCjk(rune)))
                result.Append(' ', spaces);
            spaces = 0;
            result.Append(rune.ToString());
            previous = rune;
        }
        return result.ToString();
    }

    /// <summary>Han, hiragana, katakana and full-width punctuation. Full-width letters and digits are not included.</summary>
    private static bool IsCjk(Rune rune) => rune.Value is
        (>= 0x3001 and <= 0x30FF) or     // CJK punctuation, hiragana, katakana
        (>= 0x31F0 and <= 0x31FF) or     // katakana phonetic extensions
        (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0x20000 and <= 0x3FFFF) or // Han
        (>= 0xFF01 and <= 0xFF0F) or (>= 0xFF1A and <= 0xFF20) or (>= 0xFF3B and <= 0xFF40) or (>= 0xFF5B and <= 0xFF9F); // full-width punctuation, half-width katakana

    /// <summary>The first line shortened for a notification, with the line count when there are more.</summary>
    public static string Describe(string text, int limit = 40)
    {
        string[] lines = text.Split("\r\n");
        string first = lines[0].Length > limit ? lines[0][..limit] + "…" : lines[0];
        return lines.Length > 1 ? $"{first} · {lines.Length}줄" : first;
    }

    /// <summary>Reads the text in <paramref name="source"/>, one line per OCR line; empty when there is none. Call it off the UI thread.</summary>
    public static async Task<string> RecognizeAsync(Bitmap source, string languageTag)
    {
        OcrEngine engine;
        int maximum;
        try
        {
            engine = OcrEngine.TryCreateFromLanguage(new WinLanguage(languageTag))
                ?? throw new TextRecognitionException(TextRecognitionFailure.NoLanguage);
            maximum = (int)OcrEngine.MaxImageDimension;
        }
        catch (Exception ex) when (ex is not TextRecognitionException)
        {
            throw new TextRecognitionException(TextRecognitionFailure.Unavailable, ex);
        }
        using SoftwareBitmap bitmap = Prepare(source, maximum);
        OcrResult result = await engine.RecognizeAsync(bitmap);
        return JoinLines(result.Lines.Select(line => line.Text), languageTag);
    }

    private static SoftwareBitmap Prepare(Bitmap source, int maximum)
    {
        Size scaled = ScaledSize(source.Size, maximum);
        Size canvas = PaddedSize(scaled);
        using var image = new Bitmap(canvas.Width, canvas.Height, PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(image))
        using (var edges = new ImageAttributes())
        {
            // Opaque all over: the padding takes the corner colour, and no pixel stays transparent for the engine.
            graphics.Clear(source.GetPixel(0, 0));
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            // Mirrored edges keep bicubic sampling past the border from fading the outermost pixels.
            edges.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(source, new Rectangle((canvas.Width - scaled.Width) / 2, (canvas.Height - scaled.Height) / 2, scaled.Width, scaled.Height),
                0, 0, source.Width, source.Height, GraphicsUnit.Pixel, edges);
        }
        BitmapData data = image.LockBits(new Rectangle(Point.Empty, canvas), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            byte[] pixels = new byte[data.Stride * canvas.Height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            return SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, canvas.Width, canvas.Height, BitmapAlphaMode.Premultiplied);
        }
        finally
        {
            image.UnlockBits(data);
        }
    }
}
