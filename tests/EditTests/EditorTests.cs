using System.Text.Json;

namespace Chalkak;

internal static class EditorTests
{
    public static void Run(Action<string, bool> check)
    {
        BlurTool(check);
        ExportSize(check);
        Preferences(check);
    }

    private static void BlurTool(Action<string, bool> check)
    {
        using var image = Pictures.Solid(200, 100, Color.White);
        using var editor = new EditorDriver(image);
        AnnotationCanvas canvas = editor.Canvas.Canvas;
        editor.Press(Keys.B);
        check("B picks the blur tool", canvas.Kind == AnnotationKind.Blur);
        ComboBox? strength = editor.Named<ComboBox>("흐림 강도");
        check("the blur tool offers its strength, normal to start", strength is { SelectedIndex: 1 });
        if (strength is null)
            return;

        strength.SelectedIndex = 3;
        check("choosing a strength sets the radius of new blurs", canvas.BlurRadius == 24);
        editor.Canvas.Drag(AnnotationKind.Blur, editor.Canvas.At(20, 20), editor.Canvas.At(90, 70));
        check("a drawn blur has the chosen strength and stays selected",
            canvas.SelectedBlurRadius == 24 && strength.SelectedIndex == 3);
        strength.SelectedIndex = 0;
        check("the strength of a selected blur can be changed", canvas.SelectedBlurRadius == 4);

        editor.Press(Keys.M);
        check("the mosaic tool gets its own strength list back",
            strength.AccessibleName == "모자이크 강도" && strength.SelectedIndex == 1);
        strength.SelectedIndex = 3;
        check("a mosaic strength leaves the blur strength alone", canvas.MosaicCellSize == 40 && canvas.BlurRadius == 24);
    }

    private static void ExportSize(Action<string, bool> check)
    {
        check("half of 200 × 100 is 100 × 50", AnnotationEditor.ExportSize(new Size(200, 100), 50) == new Size(100, 50));
        check("a scaled side is never smaller than 1 px", AnnotationEditor.ExportSize(new Size(3, 3), 25) == new Size(1, 1));

        var flat = Color.FromArgb(60, 120, 200);
        using var image = Pictures.Solid(200, 100, flat);
        using (var editor = new EditorDriver(image))
        {
            ComboBox? size = editor.Named<ComboBox>("내보낼 크기");
            check("the editor offers an export size, 100% to start",
                size is { SelectedIndex: 0 } && size.Items.Count == 4 && Equals(size.Items[2], "50% · 100 × 50"));
            if (size is null)
                return;

            editor.Canvas.Drag(AnnotationKind.Line, editor.Canvas.At(20, 50), editor.Canvas.At(180, 50));
            using (Bitmap full = editor.Editor.Render())
            using (Bitmap canvas = editor.Canvas.Canvas.Render())
                check("at 100% the editor hands out the canvas picture unchanged", Pictures.Same(full, canvas));
            editor.Canvas.Canvas.Undo();

            size.SelectedIndex = 2;
            using (Bitmap half = editor.Editor.Render())
            {
                // Sampling past the edges would darken the outermost pixels.
                check("a smaller export keeps its colour up to the edges",
                    half.Size == new Size(100, 50) && Pictures.Same(half, Pictures.Solid(100, 50, flat)));
                check("a smaller export keeps the resolution", half.HorizontalResolution == image.HorizontalResolution);
            }

            editor.Press(Keys.Control | Keys.S);
            editor.Press(Keys.Control | Keys.C);
            EditorDriver.Click(editor.ButtonShowing("고정")!);
            var expected = new Size(100, 50);
            check("save, copy and pin get the chosen size", editor.Saved == expected && editor.Copied == expected && editor.Pinned == expected);
            Button? copied = editor.ButtonShowing("복사 완료");
            size.SelectedIndex = 1;
            check("changing the export size takes back the copied mark", copied is { Text: "복사" });

            editor.Canvas.Drag(AnnotationKind.Crop, editor.Canvas.At(0, 0), editor.Canvas.At(100, 80));
            check("the offered sizes follow a crop",
                size.SelectedIndex == 1 && Equals(size.Items[1], "75% · 75 × 60") && Equals(size.Items[0], "100% · 100 × 80"));
        }

        using (var editor = new EditorDriver(image))
        {
            ComboBox size = editor.Named<ComboBox>("내보낼 크기")!;
            check("a new editor has nothing unsaved", size.SelectedIndex == 0 && !editor.Editor.HasUnsavedChanges);
            size.SelectedIndex = 2;
            check("choosing another export size counts as a change", editor.Editor.HasUnsavedChanges);
            size.SelectedIndex = 0;
            check("going back to the size not yet exported is no change", !editor.Editor.HasUnsavedChanges);
            size.SelectedIndex = 2;
            editor.Press(Keys.Control | Keys.S);
            check("saving clears the change", !editor.Editor.HasUnsavedChanges);
            size.SelectedIndex = 0;
            check("leaving the saved size is a change again", editor.Editor.HasUnsavedChanges);
        }

        using (var editor = new EditorDriver(image))
        {
            Button? save = editor.Named<Button>("PNG 저장");
            check("the save button keeps its accessible name", save is { Text: "저장" });

            Form form = editor.Editor;
            form.Size = form.MinimumSize;
            form.PerformLayout();
            Button fit = editor.Named<Button>("화면에 맞춤")!;
            check("the bottom bar fits the smallest window", fit.Right <= fit.Parent!.ClientSize.Width);
        }
    }

    private static void Preferences(Action<string, bool> check)
    {
        int teal = Color.FromArgb(12, 140, 130).ToArgb(), pink = Color.FromArgb(250, 180, 200).ToArgb();
        var broken = EditorPreferences.Normalize(new EditorPreferences
        {
            MarkColor = teal, FillOpacity = 33, BorderOpacity = 33, Weight = 3.3f, TextScale = -1f,
            NumberDiameter = -5, MosaicCellSize = -1, BlurRadius = -8
        });
        check("a weight the editor does not offer becomes normal", broken.Weight == 1f);
        check("negative and unlisted sizes go back to their defaults", broken is
        {
            FillOpacity: MarkStyle.DefaultFillOpacity, BorderOpacity: 100, TextScale: 1f, NumberDiameter: AnnotationCanvas.DefaultNumberDiameter,
            MosaicCellSize: AnnotationCanvas.DefaultMosaicCellSize, BlurRadius: AnnotationCanvas.DefaultBlurRadius
        });
        check("a custom colour is kept", broken.MarkColor == teal);
        check("a colour is stored opaque", EditorPreferences.Normalize(new EditorPreferences { MarkColor = 0x00102030 }).MarkColor
            == unchecked((int)0xFF102030));
        check("no border without a fill brings the border back",
            EditorPreferences.Normalize(new EditorPreferences { BorderOpacity = 0 }).BorderOpacity == 100
            && EditorPreferences.Normalize(new EditorPreferences { BorderOpacity = 0, FillColor = pink }).BorderOpacity == 0);

        var chosen = new EditorPreferences
        {
            MarkColor = teal, FillColor = pink, FillOpacity = 75, BorderOpacity = 25, Weight = 1.6f, TextScale = 1.5f,
            NumberDiameter = 36, MosaicCellSize = 40, BlurRadius = 14
        };
        string json = JsonSerializer.Serialize(chosen);
        check("preferences survive the settings file",
            JsonSerializer.Serialize(EditorPreferences.Normalize(JsonSerializer.Deserialize<EditorPreferences>(json)!)) == json);

        using var image = Pictures.Solid(200, 100, Color.White);
        using (var editor = new EditorDriver(image, new EditorPreferences()))
            check("no stored colour means the first palette colour",
                editor.Canvas.Canvas.MarkColor.ToArgb() == CanvasDriver.Coral.ToArgb());

        var saved = new List<EditorPreferences>();
        using (var editor = new EditorDriver(image, chosen, saved.Add))
        {
            AnnotationCanvas canvas = editor.Canvas.Canvas;
            check("the editor starts with the stored choices", canvas.MarkColor.ToArgb() == teal && canvas.MarkFill?.ToArgb() == pink
                && canvas is { MarkFillOpacity: 75, MarkBorder: 25, MarkWeight: 1.6f, TextScale: 1.5f, NumberDiameter: 36,
                    MosaicCellSize: 40, BlurRadius: 14 });
            editor.Press(Keys.R);
            ComboBox weight = editor.Named<ComboBox>("두께")!;
            check("the lists show the stored choices", weight.SelectedIndex == 2);

            // Changing the tool is remembered; changing one mark afterwards is not.
            weight.SelectedIndex = 3;
            editor.Canvas.Drag(AnnotationKind.Rectangle, editor.Canvas.At(20, 20), editor.Canvas.At(90, 70));
            editor.Press(Keys.V);
            editor.Canvas.Drag(AnnotationKind.Select, editor.Canvas.At(20, 45));
            weight.SelectedIndex = 0;
            check("a single mark can differ from the tool choice", canvas.SelectedWeight == .6f && canvas.MarkWeight == 2.4f);
            check("nothing is saved while the editor is open", saved.Count == 0);
            editor.Editor.Close();
        }
        check("closing the editor saves once", saved.Count == 1);
        chosen.Weight = 2.4f;
        check("the tool choices are what gets saved", saved.Count == 1 && JsonSerializer.Serialize(saved[0]) == JsonSerializer.Serialize(chosen));
    }
}
