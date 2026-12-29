using System.Drawing.Text;
using Chalkak;

int failed = 0, passed = 0;
void Check(string name, bool ok)
{
    if (ok)
        passed++;
    else
    {
        failed++;
        Console.WriteLine("FAIL " + name);
    }
}

// Enlargement: 1.5 times, the longer side never past the engine's limit
Check("small area 1.5x", TextRecognition.ScaledSize(new Size(400, 100), 10000) == new Size(600, 150));
Check("long side capped", TextRecognition.ScaledSize(new Size(960, 8000), 10000) == new Size(1200, 10000));
Check("taller than limit shrinks", TextRecognition.ScaledSize(new Size(1000, 20000), 10000) == new Size(500, 10000));
Check("6667 px stays within limit", TextRecognition.ScaledSize(new Size(6667, 10), 10000).Width <= 10000);
Check("never below 1 px", TextRecognition.ScaledSize(new Size(30000, 1), 10000).Height >= 1);
Check("tiny area padded", TextRecognition.PaddedSize(new Size(45, 18)) == new Size(80, 80));
Check("one side padded", TextRecognition.PaddedSize(new Size(600, 30)) == new Size(600, 80));
Check("large area not padded", TextRecognition.PaddedSize(new Size(600, 150)) == new Size(600, 150));

// Language: saved, then the Windows profile language, then the first installed
string[] installed = ["en-US", "ko"];
Check("saved kept", TextRecognition.ChooseLanguage("en-US", "ko", installed) == "en-US");
Check("saved ignores case", TextRecognition.ChooseLanguage("EN-us", "ko", installed) == "en-US");
Check("profile when nothing saved", TextRecognition.ChooseLanguage(null, "ko", installed) == "ko");
Check("profile region tag matches", TextRecognition.ChooseLanguage(null, "ko-KR", installed) == "ko");
Check("uninstalled saved falls back", TextRecognition.ChooseLanguage("ja", "ko-KR", installed) == "ko");
Check("first installed otherwise", TextRecognition.ChooseLanguage(null, null, installed) == "en-US");
Check("blank saved ignored", TextRecognition.ChooseLanguage(" ", "ko", installed) == "ko");
Check("none installed", TextRecognition.ChooseLanguage("ko", "ko", []) is null);

// Lines and the notification summary
Check("lines joined", TextRecognition.JoinLines(["첫 줄", "둘째 줄"]) == "첫 줄\r\n둘째 줄");
Check("blank lines dropped", TextRecognition.JoinLines([" a ", "", "  ", "b"]) == "a\r\nb");
Check("no lines", TextRecognition.JoinLines([]) == "");

// Japanese and Chinese: the engine puts a space between characters
Check("japanese spaces removed", TextRecognition.JoinLines(["今 日 は 晴 れ"], "ja") == "今日は晴れ");
Check("latin on the left keeps its space", TextRecognition.JoinLines(["Windows の 設定"], "ja") == "Windows の設定");
Check("latin keeps its space", TextRecognition.JoinLines(["Windows の 設 定"], "ja") == "Windows の設定");
Check("chinese punctuation joined", TextRecognition.JoinLines(["你 好 ， 世 界 。"], "zh-Hans-CN") == "你好，世界。");
Check("katakana and brackets joined", TextRecognition.JoinLines(["「 デ ー タ 」"], "ja-JP") == "「データ」");
Check("rare han joined", TextRecognition.JoinLines(["\U00020BB7 野 家"], "JA") == "\U00020BB7野家");
Check("digits keep their spaces", TextRecognition.JoinLines(["第 3 章"], "ja") == "第 3 章");
Check("japanese lines still split", TextRecognition.JoinLines([" 晴 れ ", "", "曇 り"], "ja") == "晴れ\r\n曇り");
Check("korean unchanged", TextRecognition.JoinLines(["오늘 은 맑음"], "ko") == "오늘 은 맑음");
Check("hanja in korean unchanged", TextRecognition.JoinLines(["大 韓"], "ko-KR") == "大 韓");
Check("english unchanged", TextRecognition.JoinLines(["a b c"], "en-US") == "a b c");
Check("describe one line", TextRecognition.Describe("hello") == "hello");
Check("describe lines", TextRecognition.Describe("a\r\nb\r\nc") == "a · 3줄");
Check("describe long line", TextRecognition.Describe(new string('가', 50)) == new string('가', 40) + "…");

// A real pass through Windows OCR
IReadOnlyList<OcrLanguage> languages = [];
try { languages = TextRecognition.Languages(); }
catch (TextRecognitionException ex) { Console.WriteLine("SKIP real recognition: " + ex.Message); }
if (languages.Count == 0)
    Console.WriteLine("SKIP real recognition: no OCR language installed");
else
{
    Check("language names", languages.All(language => language.Tag.Length > 0 && language.Name.Length > 0));
    string tag = TextRecognition.ChooseLanguage("en-US", null, languages.Select(language => language.Tag).ToArray())!;
    using var sample = new Bitmap(420, 64);
    using (var graphics = Graphics.FromImage(sample))
    {
        graphics.Clear(Color.White);
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Segoe UI", 24, GraphicsUnit.Pixel);
        graphics.DrawString("Chalkak 2026 OCR", font, Brushes.Black, 8, 14);
    }
    string text = await TextRecognition.RecognizeAsync(sample, tag);
    Check($"reads printed text ({tag}: {text})", text.Contains("2026"));
    using var blank = new Bitmap(20, 10);
    using (var graphics = Graphics.FromImage(blank))
        graphics.Clear(Color.White);
    Check("tiny blank image", await TextRecognition.RecognizeAsync(blank, tag) == "");
}

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
