using System.Reflection;

namespace Chalkak;

/// <summary>Drives an <see cref="AnnotationEditor"/> without showing it: keys and mouse events are passed in directly.</summary>
internal sealed class EditorDriver : IDisposable
{
    public AnnotationEditor Editor { get; }
    public CanvasDriver Canvas { get; }
    /// <summary>The size of the last picture the editor handed out to be copied, saved or pinned.</summary>
    public Size? Copied { get; private set; }
    public Size? Saved { get; private set; }
    public Size? Pinned { get; private set; }

    public EditorDriver(Bitmap image, EditorPreferences? preferences = null, Action<EditorPreferences>? savePreferences = null)
    {
        Editor = new AnnotationEditor(image,
            picture =>
            {
                Copied = picture.Size;
                return Task.FromResult(true);
            },
            picture =>
            {
                Saved = picture.Size;
                return true;
            },
            picture => Pinned = picture.Size,
            protectChanges: false, preferences, savePreferences);
        _ = Editor.Handle;
        Canvas = new CanvasDriver(Find<AnnotationCanvas>(Editor).Single());
    }

    /// <summary>Sends a key the way the form receives its shortcuts.</summary>
    public void Press(Keys key)
    {
        MethodInfo method = typeof(AnnotationEditor).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!;
        method.Invoke(Editor, [new Message(), key]);
    }

    /// <summary>The control with this accessible name, or null when the editor has none.</summary>
    public T? Named<T>(string name) where T : Control => Find<T>(Editor).FirstOrDefault(control => control.AccessibleName == name);

    public Button? ButtonShowing(string text) => Find<Button>(Editor).FirstOrDefault(button => button.Text == text);

    /// <summary>Clicks a button of the unshown form, which <see cref="Button.PerformClick"/> would ignore.</summary>
    public static void Click(Button button) =>
        typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, [EventArgs.Empty]);

    private static IEnumerable<T> Find<T>(Control parent) where T : Control
    {
        foreach (Control child in parent.Controls)
        {
            if (child is T match)
                yield return match;
            foreach (T inner in Find<T>(child))
                yield return inner;
        }
    }

    public void Dispose() => Editor.Dispose();
}
