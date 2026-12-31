using System.Drawing.Imaging;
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

// Opacity percent to alpha
Check("alpha 100", MarkStyle.Alpha(100) == 255);
Check("alpha 75", MarkStyle.Alpha(75) == 191);
Check("alpha 50", MarkStyle.Alpha(50) == 128);
Check("alpha 25", MarkStyle.Alpha(25) == 64);
Check("alpha 0", MarkStyle.Alpha(0) == 0);

// Choices: every value has its label, and the default fill opacity is one of them
Check("border labels", MarkStyle.BorderLabels.Length == MarkStyle.BorderOpacities.Length);
Check("fill labels", MarkStyle.FillLabels.Length == MarkStyle.FillOpacities.Length);
Check("default fill offered", MarkStyle.FillOpacities.Contains(MarkStyle.DefaultFillOpacity));

Color coral = Color.FromArgb(255, 99, 117), sky = Color.FromArgb(77, 166, 255);
bool Is((int Border, Color? Fill) style, int border, Color? fill) =>
    style.Border == border && style.Fill?.ToArgb() == fill?.ToArgb();

// Border changed: a shape never ends up with neither border nor fill
Check("no border fills with line colour", Is(MarkStyle.BorderChanged(0, null, coral), 0, coral));
Check("filled colour is opaque", Is(MarkStyle.BorderChanged(0, null, Color.FromArgb(40, coral)), 0, coral));
Check("no border keeps the fill", Is(MarkStyle.BorderChanged(0, sky, coral), 0, sky));
Check("translucent border adds no fill", Is(MarkStyle.BorderChanged(50, null, coral), 50, null));
Check("solid border adds no fill", Is(MarkStyle.BorderChanged(100, null, coral), 100, null));
Check("translucent border keeps the fill", Is(MarkStyle.BorderChanged(25, sky, coral), 25, sky));

// Fill changed
Check("removing fill brings border back", Is(MarkStyle.FillChanged(0, null), 100, null));
Check("removing fill keeps translucent border", Is(MarkStyle.FillChanged(50, null), 50, null));
Check("removing fill keeps solid border", Is(MarkStyle.FillChanged(100, null), 100, null));
Check("fill without border stays", Is(MarkStyle.FillChanged(0, sky), 0, sky));
Check("fill keeps the border", Is(MarkStyle.FillChanged(75, sky), 75, sky));

// Fill area: inside the line only under a translucent border
var bounds = new RectangleF(10, 20, 100, 50);
var inside = new RectangleF(13, 23, 94, 44);
Check("solid border fills whole bounds", MarkStyle.FillBounds(bounds, 100, 6) == bounds);
Check("no border fills whole bounds", MarkStyle.FillBounds(bounds, 0, 6) == bounds);
Check("border 99 deflated", MarkStyle.FillBounds(bounds, 99, 6) == inside);
Check("border 50 deflated", MarkStyle.FillBounds(bounds, 50, 6) == inside);
Check("border 1 deflated", MarkStyle.FillBounds(bounds, 1, 6) == inside);
var narrow = new RectangleF(0, 0, 6, 40);
Check("empty width keeps bounds", MarkStyle.FillBounds(narrow, 50, 6) == narrow);
var flat = new RectangleF(0, 0, 40, 5);
Check("negative height keeps bounds", MarkStyle.FillBounds(flat, 50, 6) == flat);

// The commonest colour
bool Same(Color a, Color b) => a.ToArgb() == b.ToArgb();
Color Gray(int value) => Color.FromArgb(value, value, value);
Color Common(params Color[] colors) => MarkStyle.Dominant(colors.Select(color => color.ToArgb()).ToArray());

Check("majority colour", Same(Common(sky, coral, Color.White, coral, sky, coral), coral));
// 200 and 207 agree in their top five bits and 199 does not; their mean, 203.5, rounds up.
Check("near colours averaged", Same(Common(Gray(199), Gray(200), Gray(207)), Gray(204)));
Check("tie goes to the first seen", Same(Common(coral, sky, sky, coral), coral));
Check("tie the other way round", Same(Common(sky, coral, coral, sky), sky));
Check("result is opaque", Same(Common(Color.FromArgb(40, coral)), coral));
Check("no pixels is white", Same(MarkStyle.Dominant([]), Color.White));

// The colour around an area
Bitmap Picture(int width, int height, Color background)
{
    var picture = new Bitmap(width, height, PixelFormat.Format24bppRgb);
    Paint(picture, new Rectangle(0, 0, width, height), background);
    return picture;
}
void Paint(Bitmap picture, Rectangle area, Color color)
{
    for (int y = area.Top; y < area.Bottom; y++)
    {
        for (int x = area.Left; x < area.Right; x++)
            picture.SetPixel(x, y, color);
    }
}
bool Around(Bitmap picture, Rectangle area, Color expected) => Same(MarkStyle.Surrounding(picture, area), expected);

var block = new Rectangle(5, 5, 8, 6);
using (var picture = Picture(30, 30, Color.White))
{
    Paint(picture, Rectangle.Inflate(block, 1, 1), sky);
    Paint(picture, block, coral);
    Check("solid ring, inside and far pixels ignored", Around(picture, block, sky));
}
using (var picture = Picture(20, 20, Color.White))
{
    var corner = new Rectangle(0, 0, 8, 6);
    Paint(picture, new Rectangle(0, 0, 9, 7), sky);
    Paint(picture, corner, coral);
    Check("area touching the image edge", Around(picture, corner, sky));
    var far = new Rectangle(12, 14, 8, 6);
    Paint(picture, Rectangle.FromLTRB(11, 13, 20, 20), sky);
    Paint(picture, far, coral);
    Check("area touching the far edge", Around(picture, far, sky));
}
using (var picture = Picture(10, 8, sky))
{
    Paint(picture, new Rectangle(1, 1, 8, 6), coral);
    Check("area is the whole image", Around(picture, new Rectangle(0, 0, 10, 8), sky));
}
using (var picture = Picture(20, 20, Color.Black))
{
    // After a crop to the white card, the black border around it is gone and must not count.
    var card = new Rectangle(2, 2, 16, 16);
    Paint(picture, card, Color.White);
    var edge = new Rectangle(2, 2, 6, 4);
    Check("uncropped ring takes the border", Same(MarkStyle.Surrounding(picture, edge), Color.Black));
    Check("area at the crop edge", Same(MarkStyle.Surrounding(picture, edge, card), Color.White));
    Check("area reaching past the crop", Same(MarkStyle.Surrounding(picture, new Rectangle(0, 0, 8, 6), card), Color.White));
    Check("area is the whole crop", Same(MarkStyle.Surrounding(picture, card, card), Color.White));
    Check("area outside the crop", Same(MarkStyle.Surrounding(picture, new Rectangle(0, 0, 2, 2), card), Color.White));
}
foreach (var (width, height) in new[] { (1, 1), (1, 5), (5, 1), (2, 2) })
{
    using var picture = Picture(width, height, sky);
    Check($"whole {width}x{height} image", Around(picture, new Rectangle(0, 0, width, height), sky));
}
using (var picture = Picture(20, 20, coral))
{
    Paint(picture, Rectangle.Inflate(block, 1, 1), sky);
    for (int x = 4; x < 14; x += 3)
        picture.SetPixel(x, 4, Color.Black);
    for (int x = 5; x < 14; x += 3)
        picture.SetPixel(x, 11, Color.White);
    picture.SetPixel(4, 7, coral);
    picture.SetPixel(13, 8, Color.Black);
    Check("noisy ring", Around(picture, block, sky));
}
using (var picture = Picture(5, 5, Color.Black))
{
    // Corners coral, three sides sky: coral wins only if the corners are read.
    foreach (var (x, y) in new[] { (1, 1), (3, 1), (1, 3), (3, 3) })
        picture.SetPixel(x, y, coral);
    foreach (var (x, y) in new[] { (2, 1), (2, 3), (1, 2) })
        picture.SetPixel(x, y, sky);
    Check("corners belong to the ring", Around(picture, new Rectangle(2, 2, 1, 1), coral));
}

// The canvas and the editor are controls, so their checks run on a single-threaded apartment.
var ui = new Thread(() =>
{
    CanvasTests.Run(Check);
    EditorTests.Run(Check);
});
ui.SetApartmentState(ApartmentState.STA);
ui.Start();
ui.Join();
DialogTests.Run(Check);

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
