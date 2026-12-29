namespace Chalkak;

/// <summary>Editor choices kept between sessions. Values not offered by the editor fall back to its defaults.</summary>
internal sealed class EditorPreferences
{
    public int? MarkColor { get; set; }        // ARGB; null = first palette colour
    public int? FillColor { get; set; }        // ARGB; null = no fill
    public int FillOpacity { get; set; } = MarkStyle.DefaultFillOpacity;
    public int BorderOpacity { get; set; } = 100;
    public float Weight { get; set; } = 1f;
    public float TextScale { get; set; } = 1f;
    public int NumberDiameter { get; set; } = AnnotationCanvas.DefaultNumberDiameter;
    public int MosaicCellSize { get; set; } = AnnotationCanvas.DefaultMosaicCellSize;
    public int BlurRadius { get; set; } = AnnotationCanvas.DefaultBlurRadius;

    /// <summary>A copy of stored values that holds only what the editor offers. Custom colours are kept, made opaque.</summary>
    internal static EditorPreferences Normalize(EditorPreferences stored)
    {
        var defaults = new EditorPreferences();
        static T Offered<T>(T value, T[] choices, T fallback) => Array.IndexOf(choices, value) >= 0 ? value : fallback;
        static int? Opaque(int? argb) => argb | unchecked((int)0xFF000000);

        int? fill = Opaque(stored.FillColor);
        int border = Offered(stored.BorderOpacity, MarkStyle.BorderOpacities, defaults.BorderOpacity);
        return new EditorPreferences
        {
            MarkColor = Opaque(stored.MarkColor),
            FillColor = fill,
            FillOpacity = Offered(stored.FillOpacity, MarkStyle.FillOpacities, defaults.FillOpacity),
            // A shape with neither a border nor a fill would not show at all.
            BorderOpacity = border == 0 && fill is null ? defaults.BorderOpacity : border,
            Weight = Offered(stored.Weight, AnnotationEditor.Weights, defaults.Weight),
            TextScale = Offered(stored.TextScale, AnnotationEditor.TextScales, defaults.TextScale),
            NumberDiameter = Offered(stored.NumberDiameter, AnnotationEditor.NumberSizes, defaults.NumberDiameter),
            MosaicCellSize = Offered(stored.MosaicCellSize, AnnotationEditor.MosaicSizes, defaults.MosaicCellSize),
            BlurRadius = Offered(stored.BlurRadius, AnnotationEditor.BlurRadii, defaults.BlurRadius)
        };
    }
}
