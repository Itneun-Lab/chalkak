namespace Chalkak;

// The decisions behind Toast, kept apart from the window so that the update tests can use them.

internal static class ToastPlacement
{
    /// <summary>
    /// Where a notification is created, still invisible: well inside the target monitor. A window takes the scale of the
    /// monitor it is mostly on, and from the corner of the work area that was the neighbouring one.
    /// </summary>
    public static Point BeforeShow(Rectangle work) => new(work.Left + 16, work.Top + 16);
}

/// <summary>Notices waiting for their turn, shown one at a time in the order they came.</summary>
internal sealed class ToastQueue<T> where T : class
{
    private readonly List<(string Title, T Notice)> waiting = [];

    public bool IsEmpty => waiting.Count == 0;

    /// <summary>A title that is already waiting keeps its place and takes the newer notice, such as a later version.</summary>
    public void Add(string title, T notice)
    {
        int index = waiting.FindIndex(entry => entry.Title == title);
        if (index < 0)
            waiting.Add((title, notice));
        else
            waiting[index] = (title, notice);
    }

    /// <summary>The next notice, or null while something is in the way or nothing waits.</summary>
    public T? Take(bool blocked)
    {
        if (blocked || waiting.Count == 0)
            return null;
        T notice = waiting[0].Notice;
        waiting.RemoveAt(0);
        return notice;
    }
}
