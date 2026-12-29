using System.ComponentModel;
using System.Globalization;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using Chalkak;

internal static class CaptureTests
{
    private const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;
    private static int failed, passed;

    [STAThread]
    private static int Main()
    {
        // No message loop runs here, so awaited work must not be posted back to this thread.
        WindowsFormsSynchronizationContext.AutoInstall = false;
        string folder = Directory.CreateTempSubdirectory("chalkak-capture-tests-").FullName;
        try
        {
            Run("gif recording", () => GifRecording(folder));
            Run("scroll read failures", ScrollReadFailures);
            Run("scroll judgement", ScrollJudgement);
            Run("gif auto-save", () => GifAutoSave(folder));
            Run("captured pointer", CapturedPointer);
            Run("pinned copy", PinnedCopy);
            Run("capture names", CaptureNames);
            Run("new files", () => NewFiles(Directory.CreateDirectory(Path.Combine(folder, "new")).FullName));
            Run("save settings", SaveSettingsRead);
            Run("image saving", () => ImageSaving(Directory.CreateDirectory(Path.Combine(folder, "images")).FullName));
            Run("recent listing", () => RecentListing(Directory.CreateDirectory(Path.Combine(folder, "recent")).FullName));
            Run("capture messages", CaptureMessages);
            Run("settings page", SettingsPageApply);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
        }
        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    private static void Check(string name, bool ok)
    {
        if (ok)
            passed++;
        else
        {
            failed++;
            Console.WriteLine("FAIL " + name);
        }
    }

    private static void Run(string group, Action tests)
    {
        try { tests(); }
        catch (Exception ex) { Check($"{group}: {ex.GetType().Name}: {ex.Message}", false); }
    }

    // ---- GIF recording ----

    /// <summary>
    /// Records with a simulated screen: one entry of <paramref name="screen"/> per read, null for a read that fails.
    /// Recording stops at the last entry.
    /// </summary>
    private static (int Duration, int Reads, Exception? Error) Record(string path, params Color?[] screen)
    {
        using var stop = new CancellationTokenSource();
        int reads = 0;
        try
        {
            GifRecorder.RecordAsync(new Rectangle(0, 0, 32, 32), path, 20, showCursor: false, clicks: null, stop.Token, painter =>
            {
                Color? colour = screen[Math.Min(reads, screen.Length - 1)];
                if (++reads >= screen.Length)
                    stop.Cancel();
                if (colour is null)
                    throw new Win32Exception(5);
                painter.Clear(colour.Value);
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex) { return (0, reads, ex); }
        return (GifTimeline.Read(path).Duration, reads, null);
    }

    private static void GifRecording(string folder)
    {
        // At 20 frames a second five reads span four intervals of 50 ms, about 20 hundredths of a second.
        var middle = Record(Path.Combine(folder, "middle.gif"), Color.Red, null, null, null, Color.Blue);
        Check($"gif: failed reads are skipped and the length is kept ({middle.Duration} cs, {middle.Error?.Message})",
            middle.Error is null && middle.Duration >= 18);
        var start = Record(Path.Combine(folder, "start.gif"), null, null, null, null, Color.Red);
        Check($"gif: a late first frame covers the start ({start.Duration} cs, {start.Error?.Message})",
            start.Error is null && start.Duration >= 18);
        var never = Record(Path.Combine(folder, "never.gif"), null, null, null);
        Check($"gif: a recording without any frame fails after trying again ({never.Reads} reads)",
            never.Error is Win32Exception && never.Reads == 3);
    }

    // ---- scrolling capture ----

    private static readonly ScrollTiming Fast = new(FirstWait: 1, Poll: 1, NoMovement: 5, Longest: 200, Budget: 60_000);

    /// <summary>A page whose every row differs, or, with a line pitch, text lines with blank rows between them.</summary>
    private static Bitmap Page(int width, int height, int linePitch = 0)
    {
        var page = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        BitmapData data = page.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        var row = new byte[width * 3];
        var random = new Random(width * 7919 + height);
        for (int y = 0; y < height; y++)
        {
            bool blank = linePitch > 0 && y % linePitch >= linePitch / 2;
            for (int x = 0; x < width; x++)
            {
                byte value = !blank && random.Next(5) == 0 ? (byte)random.Next(120) : (byte)255;
                row[x * 3] = row[x * 3 + 1] = row[x * 3 + 2] = value;
            }
            Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
        }
        page.UnlockBits(data);
        return page;
    }

    private static Bitmap Part(Bitmap page, int top, int height) =>
        page.Clone(new Rectangle(0, top, page.Width, height), PixelFormat.Format24bppRgb);

    private static bool SamePixels(Bitmap image, Bitmap page)
    {
        if (image.Width != page.Width || image.Height > page.Height)
            return false;
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                if (image.GetPixel(x, y) != page.GetPixel(x, y))
                    return false;
        return true;
    }

    private sealed class Surface(Bitmap page, int height, int pixelsPerNotch, Func<int, bool>? fails = null, int start = 0) : IScrollSurface
    {
        private int top = start;
        public int Top => top;
        public int Reads { get; private set; }
        public bool Interrupted => false;

        public Task<Bitmap> GrabAsync()
        {
            int read = ++Reads;
            if (fails?.Invoke(read) == true)
                throw new Win32Exception(5);
            return Task.FromResult(Part(page, top, height));
        }

        public void Scroll(int delta) =>
            top = Math.Clamp(top + delta * pixelsPerNotch / ScrollCapture.Notch, 0, page.Height - height);
    }

    private static (Bitmap? Image, ScrollEnd End, Exception? Error) Scroll(Surface surface, bool fromTop = false)
    {
        try
        {
            var (image, end) = ScrollCapture.RunAsync(surface, fromTop, timing: Fast).GetAwaiter().GetResult();
            return (image, end, null);
        }
        catch (Exception ex) { return (null, default, ex); }
    }

    private static void ScrollReadFailures()
    {
        const string unreadable = "화면을 읽지 못해 여기까지 캡처했어요";
        using var page = Page(300, 900);

        var whole = Scroll(new Surface(page, 300, 100));
        using (whole.Image)
            Check("scroll: a page without failures is stitched whole", whole.Image?.Height == 900 && SamePixels(whole.Image, page));

        var once = Scroll(new Surface(page, 300, 100, read => read == 4));
        using (once.Image)
            Check($"scroll: one failed read is tried again ({once.Error?.Message})",
                once.Image?.Height == 900 && once.End == whole.End && SamePixels(once.Image, page));

        // Fails from a place on the page rather than from a number of reads, which depends on timing.
        Surface? stopping = null;
        stopping = new Surface(page, 300, 100, _ => stopping!.Top > 300);
        var lasting = Scroll(stopping);
        using (lasting.Image)
            Check($"scroll: a lasting failure keeps what was stitched ({lasting.Image?.Height}, {lasting.Error?.Message})",
                lasting.Image is { Height: > 300 and < 900 } && SamePixels(lasting.Image, page));
        Check($"scroll: a lasting failure says why ({ScrollCapture.Describe(lasting.End)})",
            lasting.Error is null && ScrollCapture.Describe(lasting.End) == unreadable);

        var never = new Surface(page, 300, 100, _ => true);
        var nothing = Scroll(never);
        Check($"scroll: no frame at all still fails after trying again ({never.Reads} reads)",
            nothing.Error is Win32Exception && never.Reads == 2);

        // Going to the top first: the one frame in hand is kept when the screen stops being readable on the way.
        var climbing = Scroll(new Surface(page, 300, 100, read => read > 1, start: 600), fromTop: true);
        using (climbing.Image)
        using (Bitmap held = Part(page, 600, 300))
            Check($"scroll: a failure on the way to the top keeps the frame in hand ({climbing.Error?.Message})",
                climbing.Image?.Height == 300 && SamePixels(climbing.Image, held) &&
                ScrollCapture.Describe(climbing.End) == unreadable);

        using var tall = Page(300, 2000);
        var fromStart = Scroll(new Surface(tall, 300, 100, start: 1700), fromTop: true);
        using (fromStart.Image)
            Check($"scroll: full rows are followed to the top and stitched whole ({fromStart.Image?.Height}, {fromStart.End})",
                fromStart.Image?.Height == 2000 && SamePixels(fromStart.Image, tall));
    }

    private static StitchStep Stitch(ScrollStitcher stitcher, Bitmap frame, int expected)
    {
        StitchStep step = stitcher.Add(frame, new FrameSignature(frame), expected);
        if (step != StitchStep.Added)
            frame.Dispose();
        return step;
    }

    private static void ScrollJudgement()
    {
        // Stitching stays exact to the pixel for low and tall areas.
        var wrong = new List<string>();
        foreach (int height in new[] { 16, 31, 33, 64, 100, 300 })
            foreach (int shift in new[] { 1, height / 3, height / 2 })
            {
                const int steps = 6;
                using var page = Page(300, height + shift * steps);
                using var stitcher = new ScrollStitcher(ScrollCapture.MaximumHeight);
                for (int i = 0; i <= steps; i++)
                    Stitch(stitcher, Part(page, i * shift, height), i == 0 ? 0 : shift);
                using Bitmap result = stitcher.Compose();
                if (result.Height != page.Height || !SamePixels(result, page))
                    wrong.Add($"{height}/{shift}");
            }
        Check($"stitch: exact to the pixel (wrong: {string.Join(" ", wrong)})", wrong.Count == 0);

        using (var page = Page(300, 600))
        using (Bitmap first = Part(page, 0, 100))
        using (Bitmap second = Part(page, 120, 100))
            Check("scroll: full rows without any overlap are not called unchanged",
                FrameSignature.Match(new FrameSignature(first), new FrameSignature(second)) is null);

        using (var page = Page(300, 300))
        using (var changed = (Bitmap)page.Clone())
        using (var other = Page(300, 900))
        {
            // A banner or video as wide as the area, between rows that stay put.
            using (var graphics = Graphics.FromImage(changed))
                graphics.DrawImage(other, new Rectangle(0, 100, 300, 120), new Rectangle(0, 500, 300, 120), GraphicsUnit.Pixel);
            Check("scroll: something wide animating on a full page is still unchanged",
                FrameSignature.Match(new FrameSignature(page), new FrameSignature(changed)) is { Shift: 0 });
        }

        using (var page = Page(300, 900))
        using (Bitmap first = Part(page, 0, 300))
        using (Bitmap second = Part(page, 500, 300))
        {
            // A fixed header stays while the page jumps past the overlap under it.
            using (var graphics = Graphics.FromImage(second))
                graphics.DrawImage(first, new Rectangle(0, 0, 300, 60), new Rectangle(0, 0, 300, 60), GraphicsUnit.Pixel);
            Check("scroll: a jump under a fixed header is not called unchanged",
                FrameSignature.Match(new FrameSignature(first), new FrameSignature(second)) is null);
        }

        using (var page = Page(300, 100, linePitch: 20))
        using (var changed = (Bitmap)page.Clone())
        {
            for (int x = 0; x < 32; x++)
                for (int y = 40; y < 50; y++)
                    changed.SetPixel(x, y, x % 2 == 0 ? Color.Red : Color.Blue);
            Check("scroll: something animating between blank rows is still unchanged",
                FrameSignature.Match(new FrameSignature(page), new FrameSignature(changed)) is { Shift: 0 });
        }

        const string advice = "영역을 더 높게 잡아 주세요";
        using (var page = Page(300, 600))
        {
            var low = Scroll(new Surface(page, 100, 120));
            using (low.Image)
                Check($"scroll: a low area is told to be taller ({ScrollCapture.Describe(low.End)})",
                    ScrollCapture.Describe(low.End)?.Contains(advice) == true && low.Image?.Height == 100);
        }
        using (var page = Page(300, 600, linePitch: 20))
        {
            // The lines land on the same rows after a notch of six lines.
            var low = Scroll(new Surface(page, 100, 120));
            using (low.Image)
                Check($"scroll: a low area of text lines is told to be taller ({ScrollCapture.Describe(low.End)})",
                    ScrollCapture.Describe(low.End)?.Contains(advice) == true);
        }
        using (var page = Page(300, 100))
        {
            var still = Scroll(new Surface(page, 100, 120));
            using (still.Image)
                Check($"scroll: a low area that does not move is reported as not scrolling ({still.End})", still.End == ScrollEnd.Static);
        }
        using (var page = Page(300, 1600))
        {
            var jumped = Scroll(new Surface(page, 400, 500));
            using (jumped.Image)
                Check($"scroll: a tall area that loses the page says the screen changed ({jumped.End})", jumped.End == ScrollEnd.Lost);
        }
    }

    // ---- GIF preview ----

    private static void GifAutoSave(string folder)
    {
        string path = Path.Combine(folder, "preview.gif");
        var recorded = Record(path, Color.Red, Color.Blue);
        if (recorded.Error is not null)
            throw recorded.Error;

        int attempts = 0;
        using var preview = new GifPreview(path, _ => false, newRecording: true, autoSave: _ =>
        {
            attempts++;
            return Task.FromResult(false);
        });
        _ = preview.Handle;
        var closing = typeof(GifPreview).GetMethod("OnFormClosing", Hidden)!;
        bool Close()
        {
            var args = new FormClosingEventArgs(CloseReason.UserClosing, false);
            closing.Invoke(preview, [args]);
            Application.DoEvents();
            return !args.Cancel;
        }

        bool first = Close();
        Check("gif preview: the first close saves automatically and stays open when that fails", !first && attempts == 1);

        // Answers the "unsaved work" question, if it appears, with "keep working".
        bool asked = false;
        using var answer = new System.Windows.Forms.Timer { Interval = 50 };
        answer.Tick += (_, _) =>
        {
            Form? question = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "찰칵 · 저장 확인");
            if (question is null)
                return;
            asked = true;
            question.DialogResult = DialogResult.Cancel;
        };
        answer.Start();
        Close();
        answer.Stop();
        Check($"gif preview: the next close asks instead of saving again ({attempts} attempts)", asked && attempts == 1);
    }

    // ---- captured pointer ----

    private static void CapturedPointer()
    {
        var desktop = new Rectangle(0, 0, 800, 600);
        using var overlay = new CaptureOverlay(new CapturePreferences(), recording: false, null, desktop, [desktop], [], new Bitmap(800, 600));
        using ScreenPointer pointer = ScreenPointer.Snapshot() ?? throw new InvalidOperationException("No cursor to copy.");
        FieldInfo Field(string name) => typeof(CaptureOverlay).GetField(name, Hidden)!;
        void Call(string name, object argument) => typeof(CaptureOverlay).GetMethod(name, Hidden)!.Invoke(overlay, [argument]);
        Rectangle Placement() => (Rectangle)Field("pointerPlacement").GetValue(overlay)!;
        Rectangle Selected() => (Rectangle)Field("selected").GetValue(overlay)!;

        Field("pointer").SetValue(overlay, pointer);
        Call("UpdateSelection", new Rectangle(100, 100, 300, 300));
        Call("MovePointerPreview", new Point(390, 390));
        Rectangle placed = Placement();
        // Ctrl+arrows: shrink until the selection edge cuts across the pointer.
        Call("Grow", new Point(-(Selected().Right - placed.Left - placed.Width / 2), -(Selected().Bottom - placed.Top - placed.Height / 2)));
        Rectangle shrunk = Placement();
        Check($"pointer: shrinking the selection keeps its shape ({placed.Size} then {shrunk.Size})", shrunk.Size == placed.Size);
        Check("pointer: shrinking the selection keeps it inside", Selected().Contains(shrunk));
        Call("Grow", new Point(Selected().Width < 300 ? 300 - Selected().Width : 0, Selected().Height < 300 ? 300 - Selected().Height : 0));
        Check($"pointer: growing back returns it to its place ({placed} then {Placement()})", Placement() == placed);
    }

    // ---- pinned capture ----

    private static void PinnedCopy()
    {
        var copies = new (string Name, Action<PinnedCapture> Copy)[]
        {
            ("menu", pin => pin.Controls[0].ContextMenuStrip!.Items[0].PerformClick()),
            ("Ctrl+C", pin =>
            {
                object[] arguments = [new Message(), Keys.Control | Keys.C];
                typeof(PinnedCapture).GetMethod("ProcessCmdKey", Hidden)!.Invoke(pin, arguments);
            })
        };
        foreach (var (name, copy) in copies)
        {
            var retry = new TaskCompletionSource();
            Bitmap? received = null;
            Color? read = null;
            var commands = new PinCommands(async image =>
            {
                received = image;
                await retry.Task;
                try { read = image.GetPixel(0, 0); }
                catch (ArgumentException) { }
                return true;
            }, _ => true, _ => { }, () => { });
            var source = new Bitmap(60, 40);
            using (var graphics = Graphics.FromImage(source))
                graphics.Clear(Color.Lime);
            var pin = new PinnedCapture(source, new Rectangle(10, 10, 60, 40), commands);
            copy(pin);
            pin.Dispose();
            retry.SetResult();
            Check($"pin: a copy from the {name} outlives the closed pin", read?.ToArgb() == Color.Lime.ToArgb());
            bool released = false;
            try { _ = received!.Width; }
            catch (ArgumentException) { released = true; }
            Check($"pin: the copy from the {name} is released afterwards", released);
        }
    }

    // ---- file names ----

    private static void CaptureNames()
    {
        var at = new DateTime(2026, 12, 26, 15, 30, 12, 345);
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            // A calendar with other year numbers must not leak into file names.
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            Check("names: chalkak rule", FileNaming.Stem(FileNameStyle.Chalkak, at) == "chalkak-20261226-153012");
            Check("names: Korean rule", FileNaming.Stem(FileNameStyle.Korean, at) == "찰칵 2026-12-26 153012");
            Check("names: timestamp rule", FileNaming.Stem(FileNameStyle.Timestamp, at) == "2026-12-26_15-30-12");
        }
        finally { CultureInfo.CurrentCulture = previous; }

        Check("names: the first candidate has no number", FileNaming.Candidate("shot", "png", 1) == "shot.png");
        Check("names: later candidates are numbered", FileNaming.Candidate("shot", "jpg", 2) == "shot (2).jpg" &&
            FileNaming.Candidate("shot", "gif", 99) == "shot (99).gif");

        foreach (string name in new[]
        {
            "chalkak-20261226-153012.png", "찰칵 2026-12-26 153012.jpg", "2026-12-26_15-30-12.gif",
            "chalkak-20261226-153012 (2).png", "찰칵 2026-12-26 153012 (10).jpeg", "2026-12-26_15-30-12 (99).png",
            "chalkak-20261226-153012-1234567.png", "CHALKAK-20261226-153012.PNG"
        })
            Check($"names: {name} is a capture", FileNaming.IsCaptureName(name));
        foreach (string name in new[]
        {
            "photo.png", "chalkak.png", "2026-12-26.png", "chalkak-notes.png", "chalkak-20261226-153012-edited.png",
            "chalkak-20261226-153012 - 복사본.png", "my 찰칵 2026-12-26 153012.png", "2026-12-26_15-30-12 (a).png", "찰칵.png"
        })
            Check($"names: {name} is not a capture", !FileNaming.IsCaptureName(name));
    }

    private static void NewFiles(string folder)
    {
        string Write(string text) => ChalkakContext.WriteNewFile(folder, "shot", "png", path => File.WriteAllText(path, text));
        string Name(string path) => Path.GetFileName(path);

        string first = Write("one"), second = Write("two"), third = Write("three");
        Check($"new file: the name is used as it is when free ({Name(first)})", Name(first) == "shot.png");
        Check($"new file: a second save in the same second is numbered ({Name(second)}, {Name(third)})",
            Name(second) == "shot (2).png" && Name(third) == "shot (3).png");
        Check("new file: earlier files are left as they were", File.ReadAllText(first) == "one" && File.ReadAllText(second) == "two");

        // A file that turns up while this one is being written must not be overwritten either.
        string late = ChalkakContext.WriteNewFile(folder, "late", "png", path =>
        {
            File.WriteAllText(Path.Combine(folder, "late.png"), "someone else");
            File.WriteAllText(path, "mine");
        });
        Check($"new file: a name taken during the save is skipped ({Name(late)})",
            Name(late) == "late (2).png" && File.ReadAllText(Path.Combine(folder, "late.png")) == "someone else");

        for (int i = 4; i <= 99; i++)
            File.WriteAllText(Path.Combine(folder, $"shot ({i}).png"), "taken");
        int before = Directory.GetFiles(folder).Length;
        Exception? full = null;
        try { Write("too many"); }
        catch (Exception ex) { full = ex; }
        Check($"new file: it gives up after the 99th number ({full?.GetType().Name})", full is IOException);
        Check("new file: nothing is left behind when it gives up", Directory.GetFiles(folder).Length == before);

        Exception? failed = null;
        try { ChalkakContext.WriteNewFile(folder, "broken", "png", path => { File.WriteAllText(path, "half"); throw new InvalidOperationException(); }); }
        catch (Exception ex) { failed = ex; }
        Check("new file: a failed save leaves no file", failed is InvalidOperationException && Directory.GetFiles(folder).Length == before);

        int writes = 0;
        Exception? gone = null;
        try { ChalkakContext.WriteNewFile(Path.Combine(folder, "missing"), "shot", "png", path => { writes++; File.WriteAllText(path, ""); }); }
        catch (Exception ex) { gone = ex; }
        Check($"new file: a missing folder fails at once ({writes} writes, {gone?.GetType().Name})", writes == 1 && gone is DirectoryNotFoundException);
        Check("new file: a name in use is worth the next number",
            ChalkakContext.NameTaken(new IOException("", unchecked((int)0x800700B7))) && ChalkakContext.NameTaken(new IOException("", unchecked((int)0x80070050))));
        Check("new file: another failure is not retried under the next number",
            !ChalkakContext.NameTaken(new IOException("", unchecked((int)0x80070020))) && !ChalkakContext.NameTaken(new IOException("", unchecked((int)0x80070005))) &&
            !ChalkakContext.NameTaken(new DirectoryNotFoundException()));
    }

    // ---- save settings ----

    private static void SaveSettingsRead()
    {
        CapturePreferences Read(string json) => CapturePreferences.Parse(json);
        CapturePreferences fresh = Read("{}");
        Check("settings: saving a region copy is off by default", !fresh.AutoSaveRegion);
        Check("settings: the default name, format and quality", fresh.FileNameStyle == FileNameStyle.Chalkak &&
            fresh.SaveFormat == SaveFormat.Png && fresh.JpegQuality == 92);

        CapturePreferences chosen = Read("""{"AutoSaveRegion":true,"FileNameStyle":2,"SaveFormat":1,"JpegQuality":70}""");
        Check("settings: chosen values are read back", chosen.AutoSaveRegion && chosen.FileNameStyle == FileNameStyle.Timestamp &&
            chosen.SaveFormat == SaveFormat.Jpeg && chosen.JpegQuality == 70);

        foreach (int quality in new[] { 100, 92, 85, 70 })
            Check($"settings: JPEG quality {quality} is offered", Read($$"""{"JpegQuality":{{quality}}}""").JpegQuality == quality);

        CapturePreferences odd = Read("""{"FileNameStyle":9,"SaveFormat":-1,"JpegQuality":50}""");
        Check("settings: values that are not offered fall back", odd.FileNameStyle == FileNameStyle.Chalkak &&
            odd.SaveFormat == SaveFormat.Png && odd.JpegQuality == 92);

        CapturePreferences older = Read("""{"AnnotationNumberDiameter":48}""");
        Check("settings: the badge size of an older version moves into the editor choices", older.Editor?.NumberDiameter == 48);
        CapturePreferences both = Read("""{"AnnotationNumberDiameter":48,"Editor":{"NumberDiameter":36,"BlurRadius":14}}""");
        Check("settings: stored editor choices win over the older badge size",
            both.Editor is { NumberDiameter: 36, BlurRadius: 14 });
    }

    // ---- saving images ----

    private static void ImageSaving(string folder)
    {
        Check("save window: PNG comes first by default", ChalkakContext.ImageSaveType(SaveFormat.Png) is ("PNG 이미지 (*.png)|*.png|JPEG 이미지 (*.jpg)|*.jpg;*.jpeg", "png"));
        Check("save window: JPEG comes first when chosen", ChalkakContext.ImageSaveType(SaveFormat.Jpeg) is ("JPEG 이미지 (*.jpg)|*.jpg;*.jpeg|PNG 이미지 (*.png)|*.png", "jpg"));

        var at = new DateTime(2026, 12, 26, 15, 30, 12);
        var (filter, extension) = ChalkakContext.ImageSaveType(SaveFormat.Jpeg);
        using (var dialog = ChalkakContext.SaveDialog("찰칵 · PNG 저장", filter, extension, folder, FileNameStyle.Korean, at))
            Check($"save window: it opens on the chosen format and name ({dialog.FileName})", dialog.Title == "찰칵 · PNG 저장" &&
                dialog.FilterIndex == 1 && dialog.DefaultExt == "jpg" && dialog.FileName == "찰칵 2026-12-26 153012.jpg" && dialog.InitialDirectory == folder);
        File.WriteAllText(Path.Combine(folder, "찰칵 2026-12-26 153012.jpg"), "");
        using (var dialog = ChalkakContext.SaveDialog("찰칵 · PNG 저장", filter, extension, folder, FileNameStyle.Korean, at))
            Check($"save window: the suggested name is one the folder does not have ({dialog.FileName})", dialog.FileName == "찰칵 2026-12-26 153012 (2).jpg");

        using var image = new Bitmap(128, 128);
        var random = new Random(1);
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
                image.SetPixel(x, y, Color.FromArgb(random.Next(256), random.Next(256), random.Next(256)));
        long Size(string name, bool jpeg, int quality)
        {
            string path = Path.Combine(folder, name);
            ChalkakContext.WriteImage(image, path, jpeg, quality);
            byte[] head = File.ReadAllBytes(path).Take(2).ToArray();
            Check($"image: {name} is written in its format", jpeg ? head is [0xFF, 0xD8] : head is [0x89, 0x50]);
            return new FileInfo(path).Length;
        }
        long best = Size("best.jpg", true, 100), low = Size("low.jpg", true, 70);
        Size("plain.png", false, 70);
        Check($"image: the JPEG quality is applied ({best} and {low} bytes)", low < best * 3 / 4);
    }

    // ---- recent results ----

    private static void RecentListing(string folder)
    {
        string[] captures =
        [
            "chalkak-20261226-153012.png", "찰칵 2026-12-26 153012.jpg", "2026-12-26_15-30-12 (2).gif", "chalkak-20261226-153012-1234567.png"
        ];
        foreach (string name in captures.Concat(["photo.png", "2026-12-26.png", "chalkak-notes.png", "chalkak-20261226-153012.txt", "my shot.png"]))
            File.WriteAllText(Path.Combine(folder, name), "");
        var list = typeof(ChalkakContext).GetMethod("RecentList", BindingFlags.NonPublic | BindingFlags.Static)!;
        // A file the person named in the save window is listed because it was remembered, whatever it is called.
        RecentFile[] remembered = [new(Path.Combine(folder, "my shot.png"), DateTime.Now)];
        var results = (RecentResult[])list.Invoke(null, [remembered, Array.Empty<RecentResult>(), folder])!;
        string[] listed = results.Select(result => Path.GetFileName(result.Path!)).Order(StringComparer.Ordinal).ToArray();
        string[] expected = captures.Append("my shot.png").Order(StringComparer.Ordinal).ToArray();
        Check($"recent: captures under every name rule, and remembered files ({string.Join(", ", listed)})", listed.SequenceEqual(expected));
    }

    // ---- capture notices ----

    private static void CaptureMessages()
    {
        Check("notice: copied and saved", ChalkakContext.CaptureMessage(true, true) == "복사하고 저장했어요");
        Check("notice: copied only", ChalkakContext.CaptureMessage(true, false) == "클립보드에 복사했어요");
        Check("notice: saved only", ChalkakContext.CaptureMessage(false, true) == "자동 저장했어요");
        Check("notice: neither", ChalkakContext.CaptureMessage(false, false) is null);

        var size = new Size(1920, 1080);
        string Detail(string? note, bool copyFailed, bool saveFailed, string? saved) => ChalkakContext.CaptureDetail(note, copyFailed, saveFailed, saved, size);
        Check("notice detail: saved shows the file name", Detail(null, false, false, @"C:\shots\a.png") == "a.png");
        Check("notice detail: nothing saved shows the size", Detail(null, false, false, null) == "1920 × 1080 px");
        Check("notice detail: a failed save is said, since its own notice is replaced",
            Detail(null, false, true, null) == "저장 폴더에는 저장하지 못했어요");
        Check("notice detail: a failed copy is said beside the saved file",
            Detail(null, true, false, @"C:\shots\a.png") == "클립보드에는 복사하지 못했어요 · a.png");
        Check("notice detail: the scroll note comes first", Detail("화면을 읽지 못해 여기까지 캡처했어요", false, false, null) ==
            "화면을 읽지 못해 여기까지 캡처했어요 · 1920 × 1080 px");
    }

    // ---- settings page ----

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(child => Descendants(child).Prepend(child));

    private static void SettingsPageApply()
    {
        var settings = new CapturePreferences { JpegQuality = 85, FileNameStyle = FileNameStyle.Korean };
        bool canSave = false;
        using var page = new SettingsPage(settings, () => canSave, () => false, _ => true, () => Task.FromResult(""));
        T Find<T>(Func<T, bool> match) where T : Control => Descendants(page).OfType<T>().First(match);
        CheckBox Toggle(string text) => Find<CheckBox>(box => box.Text == text);
        ComboBox Choice(string name) => Find<ComboBox>(box => box.AccessibleName == name);
        string Example() => Find<Label>(label => label.Text.StartsWith("예: ")).Text;
        void Apply() => typeof(Control).GetMethod("OnClick", Hidden)!.Invoke(Find<Button>(button => button.Text == "적용"), [EventArgs.Empty]);
        (bool, FileNameStyle, SaveFormat, int) Values() => (settings.AutoSaveRegion, settings.FileNameStyle, settings.SaveFormat, settings.JpegQuality);

        Check("page: the automatic save option no longer promises PNG", Toggle("전체 화면 캡처와 GIF를 자동 저장") is not null);
        CheckBox region = Toggle("복사할 때 저장 폴더에도 저장");
        Check("page: the current values are shown", !region.Checked && Choice("파일 이름").SelectedIndex == 1 &&
            Choice("기본 형식").SelectedIndex == 0 && Choice("JPEG 품질").Text == "보통 (85)");
        Check($"page: the example follows the rule in use ({Example()})", Example().StartsWith("예: 찰칵 "));
        Choice("파일 이름").SelectedIndex = 2;
        Check($"page: the example follows the chosen rule ({Example()})",
            System.Text.RegularExpressions.Regex.IsMatch(Example(), @"^예: \d{4}-\d\d-\d\d_\d\d-\d\d-\d\d$"));

        region.Checked = true;
        Choice("기본 형식").SelectedIndex = 1;
        Choice("JPEG 품질").SelectedIndex = 3;
        Apply();
        Check($"page: a failed save puts the values back {Values()}", Values() == (false, FileNameStyle.Korean, SaveFormat.Png, 85));
        canSave = true;
        Apply();
        Check($"page: applying keeps the chosen values {Values()}", Values() == (true, FileNameStyle.Timestamp, SaveFormat.Jpeg, 70));
    }
}
