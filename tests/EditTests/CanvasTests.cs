using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Chalkak;

internal static class CanvasTests
{
    public static void Run(Action<string, bool> check)
    {
        Crop(check);
        ZoomOut(check);
        SavedAtScaleOne(check);
        SavedWhereShown(check);
        Blur(check);
    }

    private static void Crop(Action<string, bool> check)
    {
        using (var image = Pictures.Solid(200, 100, Color.White))
        using (var driver = new CanvasDriver(image))
        {
            Rectangle view = driver.View;
            driver.Drag(AnnotationKind.Crop, new Point(view.Left, view.Top + 20), new Point(view.Right + 50, view.Bottom + 50));
            check("crop reaches the right and bottom edges", driver.Canvas.ResultSize == new Size(200, 80));
        }

        // Each pixel carries its own position, so the saved corner tells which pixel the crop starts at.
        using (var image = Pictures.Make(40, 40, (x, y) => Color.FromArgb(x, y, 0)))
        using (var driver = new CanvasDriver(image, 400, 400))
        {
            driver.Zoom(8);
            driver.Drag(AnnotationKind.Crop, driver.At(10.875f, 5), driver.At(20.875f, 15));
            using Bitmap result = driver.Canvas.Render();
            check("crop start rounds to the nearest pixel boundary", result.GetPixel(0, 0).R == 11);
            check("crop end rounds to the nearest pixel boundary", result.Width == 10 && result.Height == 10);
        }
    }

    private static void ZoomOut(Action<string, bool> check)
    {
        using (var image = new Bitmap(12000, 300))
        using (var driver = new CanvasDriver(image))
        {
            float fitted = driver.Canvas.ViewScale;
            driver.Canvas.ZoomOut();
            check("zooming out below the smallest step does nothing",
                fitted < .1f && driver.Canvas.ViewScale == fitted && driver.Canvas.Fitting);
        }

        using (var image = new Bitmap(200, 100))
        using (var driver = new CanvasDriver(image))
        {
            driver.Canvas.ZoomOut();
            check("zooming out still steps down", driver.Canvas.ViewScale == .75f);
        }
    }

    /// <summary>At 100% the saved marks are pixel for pixel what GDI+ draws at the pointer's image pixels.</summary>
    private static void SavedAtScaleOne(Action<string, bool> check)
    {
        using var image = Pictures.Make(200, 150, (x, y) => Color.FromArgb(x, 90 + y, 200));
        using var driver = new CanvasDriver(image);
        check("the reference picture is shown at 100%", driver.Canvas.ViewScale == 1f);

        void Case(string name, AnnotationKind kind, Action<Graphics> expected, params Point[] points)
        {
            driver.Drag(kind, driver.At(points[0].X, points[0].Y), points.Skip(1).Select(point => driver.At(point.X, point.Y)).ToArray());
            using Bitmap result = driver.Canvas.Render();
            using Bitmap reference = image.Clone(new Rectangle(Point.Empty, image.Size), PixelFormat.Format24bppRgb);
            using (var target = Graphics.FromImage(reference))
            {
                target.SmoothingMode = SmoothingMode.AntiAlias;
                expected(target);
            }
            check($"{name} saves the same pixels at 100%", Pictures.Same(result, reference));
            driver.Canvas.Undo();
        }

        // The line width chosen for an image this small is 3 px.
        const float width = 3;
        Color coral = CanvasDriver.Coral;
        Pen Make(Color color, float size) => new(color, size) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        void Outlined(Action<Pen> draw)
        {
            using Pen halo = Make(Appearance.Charcoal, width + 2), ink = Make(coral, width);
            draw(halo);
            draw(ink);
        }

        Case("rectangle", AnnotationKind.Rectangle, g => Outlined(pen => g.DrawRectangle(pen, 20, 20, 60, 40)), new(20, 20), new(80, 60));
        Case("ellipse", AnnotationKind.Ellipse, g => Outlined(pen => g.DrawEllipse(pen, 90, 20, 60, 50)), new(90, 20), new(150, 70));
        Case("line", AnnotationKind.Line, g => Outlined(pen => g.DrawLine(pen, 100, 80, 180, 120)), new(100, 80), new(180, 120));
        Case("arrow", AnnotationKind.Arrow, g =>
        {
            using var path = new GraphicsPath();
            PointF start = new(20, 80), end = new(90, 100);
            path.AddLine(start, end);
            float dx = end.X - start.X, dy = end.Y - start.Y, length = MathF.Sqrt(dx * dx + dy * dy);
            float head = Math.Min(length * .4f, width * 5);
            var basePoint = new PointF(end.X - dx / length * head, end.Y - dy / length * head);
            var wing = new PointF(-dy / length * head * .55f, dx / length * head * .55f);
            path.StartFigure();
            path.AddLines([new PointF(basePoint.X + wing.X, basePoint.Y + wing.Y), end, new PointF(basePoint.X - wing.X, basePoint.Y - wing.Y)]);
            Outlined(pen => g.DrawPath(pen, path));
        }, new(20, 80), new(90, 100));
        Case("pen", AnnotationKind.Pen, g => Outlined(pen => g.DrawLines(pen, [new PointF(20, 110), new(40, 120), new(60, 105), new(80, 130)])),
            new(20, 110), new(40, 120), new(60, 105), new(80, 130));
        Case("highlight", AnnotationKind.Highlight, g =>
        {
            using var marker = new Pen(Color.FromArgb(128, coral), width * 4)
                { LineJoin = LineJoin.Round, StartCap = LineCap.Square, EndCap = LineCap.Square };
            g.DrawLines(marker, [new PointF(100, 130), new(180, 140)]);
        }, new(100, 130), new(180, 140));
    }

    /// <summary>Zoomed in, a mark has to be saved where it was seen while drawing: under the pointer.</summary>
    private static void SavedWhereShown(Action<string, bool> check)
    {
        using var white = Pictures.Solid(40, 40, Color.White);
        foreach (float zoom in new[] { 4f, 8f })
        {
            void Case(string name, Action<CanvasDriver> draw, Rectangle measured, PointF expected, bool both, float tolerance = .2f)
            {
                using var driver = new CanvasDriver(white, 400, 400);
                driver.Zoom(zoom);
                draw(driver);
                driver.Canvas.CancelOrDeselect();
                Rectangle view = driver.View;
                using Bitmap saved = driver.Canvas.Render();
                using Bitmap shown = driver.Paint();
                int scale = (int)zoom;
                PointF inFile = Pictures.InkCentre(saved, measured);
                PointF onScreen = Pictures.InkCentre(shown, new Rectangle(view.Left + measured.Left * scale,
                    view.Top + measured.Top * scale, measured.Width * scale, measured.Height * scale));
                check($"{name} at {zoom * 100}% is saved on the clicked pixel",
                    Math.Abs(inFile.X - expected.X) < tolerance && (!both || Math.Abs(inFile.Y - expected.Y) < tolerance));
                check($"{name} at {zoom * 100}% is saved where it was shown",
                    Math.Abs((onScreen.X - view.Left) / zoom - inFile.X) < .2f && (!both || Math.Abs((onScreen.Y - view.Top) / zoom - inFile.Y) < .2f));
            }

            var column = new Rectangle(0, 15, 21, 10);
            var onPixel = new PointF(10.5f, 20);
            Case("line", d => d.Drag(AnnotationKind.Line, d.At(10.5f, 10.5f), d.At(10.5f, 30.5f)), column, onPixel, false);
            Case("pen", d => d.Drag(AnnotationKind.Pen, d.At(10.5f, 10.5f), d.At(10.5f, 20.5f), d.At(10.5f, 30.5f)), column, onPixel, false);
            Case("rectangle", d => d.Drag(AnnotationKind.Rectangle, d.At(10.5f, 10.5f), d.At(30.5f, 30.5f)), column, onPixel, false);
            Case("ellipse", d => d.Drag(AnnotationKind.Ellipse, d.At(10.5f, 10.5f), d.At(30.5f, 30.5f)),
                new Rectangle(0, 0, 40, 40), new PointF(20.5f, 20.5f), true, .3f);
            // The digit sits a little off the middle of its badge, so the badge is located less exactly.
            Case("number", d => d.Drag(AnnotationKind.Number, d.At(20.5f, 20.5f)),
                new Rectangle(0, 0, 40, 40), new PointF(20.5f, 20.5f), true, .7f);
        }

        // Areas work in whole pixels, so their preview and the saved file already agree and have to stay that way.
        using var varied = Pictures.Make(40, 40, (x, y) => Color.FromArgb(x * 6, y * 6, (x + y) % 2 * 200));
        foreach (AnnotationKind kind in new[] { AnnotationKind.Erase, AnnotationKind.Mosaic })
        {
            using var driver = new CanvasDriver(varied, 400, 400);
            driver.Zoom(4);
            driver.Drag(kind, driver.At(5.5f, 5.5f), driver.At(25.5f, 25.5f));
            driver.Canvas.CancelOrDeselect();
            using Bitmap saved = driver.Canvas.Render();
            check($"{kind} changes the area", saved.GetPixel(5, 5) != varied.GetPixel(5, 5) && saved.GetPixel(4, 4) == varied.GetPixel(4, 4));
            check($"{kind} is saved as shown", ShownAs(driver, saved, 4));
        }
    }

    private static void Blur(Action<string, bool> check)
    {
        // Single black and white pixels: the sharpest detail there is.
        using var sharp = Pictures.Make(80, 80, (x, y) => (x + y) % 2 == 0 ? Color.Black : Color.White);
        using (var driver = new CanvasDriver(sharp, 400, 400))
        {
            driver.Zoom(4);
            driver.Drag(AnnotationKind.Blur, driver.At(20, 20), driver.At(60, 60));
            using Bitmap blurred = driver.Canvas.Render();
            var area = new Rectangle(20, 20, 41, 41);
            check("blur smooths the detail in its area", Every(blurred, area, pixel => pixel.R is > 90 and < 165));
            check("blur leaves the rest of the picture alone", Every(blurred, new Rectangle(0, 0, 80, 80),
                (x, y, pixel) => area.Contains(x, y) || pixel.ToArgb() == sharp.GetPixel(x, y).ToArgb()));
            driver.Canvas.Undo();
            using Bitmap undone = driver.Canvas.Render();
            driver.Canvas.Redo();
            using Bitmap redone = driver.Canvas.Render();
            check("a blur can be undone and redone", Pictures.Same(undone, sharp) && Pictures.Same(redone, blurred));
        }

        using (var flat = Pictures.Solid(80, 80, Color.FromArgb(60, 120, 200)))
        using (var driver = new CanvasDriver(flat, 400, 400))
        {
            driver.Drag(AnnotationKind.Blur, driver.At(0, 0), new Point(400, 400));
            using Bitmap result = driver.Canvas.Render();
            check("blur keeps a flat colour up to the picture edges", driver.Canvas.CanUndo && Pictures.Same(result, flat));
        }

        using (var halves = Pictures.Make(80, 80, (x, y) => x < 40 ? Color.Black : Color.White))
        using (var driver = new CanvasDriver(halves, 400, 400))
        {
            driver.Zoom(4);
            driver.Canvas.BlurRadius = 4;
            driver.Drag(AnnotationKind.Blur, driver.At(10, 10), driver.At(70, 70));
            using Bitmap weak = driver.Canvas.Render();
            bool started = driver.Canvas.SelectedBlurRadius == 4;
            driver.Canvas.SetSelectedBlurRadius(24);
            using Bitmap strong = driver.Canvas.Render();
            check("a stronger blur spreads further", started && driver.Canvas.SelectedBlurRadius == 24
                && weak.GetPixel(30, 40).R < 20 && strong.GetPixel(30, 40).R > 60);

            driver.Drag(AnnotationKind.Select, driver.At(70, 70), driver.At(75, 75));
            using Bitmap resized = driver.Canvas.Render();
            check("a blur can be resized by its corner", strong.GetPixel(40, 73) == halves.GetPixel(40, 73)
                && resized.GetPixel(40, 73) != halves.GetPixel(40, 73));
        }

        using (var varied = Pictures.Make(40, 40, (x, y) => Color.FromArgb(x * 6, y * 6, (x + y) % 2 * 200)))
        using (var driver = new CanvasDriver(varied, 400, 400))
        {
            driver.Zoom(4);
            driver.Drag(AnnotationKind.Erase, driver.At(2.5f, 2.5f), driver.At(12.5f, 12.5f));
            driver.Drag(AnnotationKind.Blur, driver.At(5.5f, 5.5f), driver.At(25.5f, 25.5f));
            driver.Canvas.CancelOrDeselect();
            using Bitmap saved = driver.Canvas.Render();
            check("blur is saved as shown", saved.GetPixel(20, 20) != varied.GetPixel(20, 20) && ShownAs(driver, saved, 4));
        }

        // A black block on white stands for something that has to be hidden.
        using var secret = Pictures.Make(80, 80, (x, y) => x is >= 36 and < 44 && y is >= 36 and < 44 ? Color.Black : Color.White);
        foreach (bool eraseFirst in new[] { true, false })
        {
            using var driver = new CanvasDriver(secret, 400, 400);
            driver.Zoom(4);
            void Erase() => driver.Drag(AnnotationKind.Erase, driver.At(34, 34), driver.At(45, 45));
            void Smear() => driver.Drag(AnnotationKind.Blur, driver.At(20, 20), driver.At(60, 60));
            if (eraseFirst)
            {
                Erase();
                Smear();
            }
            else
            {
                Smear();
                using Bitmap before = driver.Canvas.Render();
                check("blur alone smears the block around it", before.GetPixel(32, 40).R < 250);
                Erase();
            }
            using Bitmap result = driver.Canvas.Render();
            check($"blur does not bring back content erased {(eraseFirst ? "before" : "after")} it",
                Every(result, new Rectangle(0, 0, 80, 80), pixel => pixel.ToArgb() == Color.White.ToArgb()));
        }

        using (var white = Pictures.Solid(80, 80, Color.White))
        using (var driver = new CanvasDriver(white, 400, 400))
        {
            driver.Zoom(4);
            driver.Drag(AnnotationKind.Erase, driver.At(10, 10), driver.At(45, 45));
            driver.Drag(AnnotationKind.Blur, driver.At(30, 30), driver.At(60, 60));
            using Bitmap before = driver.Canvas.Render();
            driver.Canvas.CancelOrDeselect();
            driver.Drag(AnnotationKind.Select, driver.At(15, 15));
            driver.Canvas.SetFill(Color.Red);
            using Bitmap after = driver.Canvas.Render();
            check("a new erase colour shows through the blur over it",
                before.GetPixel(48, 40).G == 255 && after.GetPixel(48, 40).G < 250);
        }

        using (var halves = Pictures.Make(80, 80, (x, y) => x < 40 ? Color.White : Color.Black))
        using (var driver = new CanvasDriver(halves, 400, 400))
        {
            driver.Drag(AnnotationKind.Crop, driver.At(0, 0), driver.At(40, 80));
            driver.Drag(AnnotationKind.Blur, driver.At(20, 10), driver.At(39.5f, 70));
            using Bitmap result = driver.Canvas.Render();
            check("blur does not read what was cropped away", result.Size == new Size(40, 80)
                && driver.Canvas.SelectedKind == AnnotationKind.Blur
                && Every(result, new Rectangle(0, 0, 40, 80), pixel => pixel.ToArgb() == Color.White.ToArgb()));
        }
    }

    private static bool Every(Bitmap picture, Rectangle area, Func<Color, bool> holds) =>
        Every(picture, area, (_, _, pixel) => holds(pixel));

    private static bool Every(Bitmap picture, Rectangle area, Func<int, int, Color, bool> holds)
    {
        for (int y = area.Top; y < area.Bottom; y++)
        {
            for (int x = area.Left; x < area.Right; x++)
            {
                if (!holds(x, y, picture.GetPixel(x, y)))
                    return false;
            }
        }
        return true;
    }

    /// <summary>True when the middle of every zoomed pixel on screen has the colour of that pixel in the saved picture.</summary>
    private static bool ShownAs(CanvasDriver driver, Bitmap saved, int zoom)
    {
        Rectangle view = driver.View;
        using Bitmap shown = driver.Paint();
        for (int y = 0; y < saved.Height; y++)
        {
            for (int x = 0; x < saved.Width; x++)
            {
                if (shown.GetPixel(view.Left + x * zoom + zoom / 2, view.Top + y * zoom + zoom / 2).ToArgb() != saved.GetPixel(x, y).ToArgb())
                    return false;
            }
        }
        return true;
    }
}
