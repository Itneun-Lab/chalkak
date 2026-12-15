using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Chalkak;

/// <summary>Shows a saved file in File Explorer.</summary>
internal static class FileLocation
{
    /// <summary>
    /// Opens the folder that holds <paramref name="path"/> with the file selected, or only the folder when the file is gone.
    /// The shell is asked directly instead of through <c>explorer.exe /select,...</c>: Explorer reads that switch itself and
    /// does not recognize it once the path is quoted for a space, so it opened the Documents folder instead.
    /// </summary>
    public static void Reveal(string path)
    {
        if (File.Exists(path) && TrySelect(path))
            return;
        string? folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            throw new DirectoryNotFoundException($"폴더를 찾을 수 없어요. {folder}");
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
    }

    private static bool TrySelect(string path)
    {
        IntPtr item = ILCreateFromPath(Path.GetFullPath(path));
        if (item == IntPtr.Zero)
            return false;
        try
        {
            // Explorer, not this process, shows the window; let it come to the front as a window started from here would.
            AllowSetForegroundWindow(AnyProcess);
            return SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0) >= 0;
        }
        finally { ILFree(item); }
    }

    private const int AnyProcess = -1;

    [DllImport("shell32.dll", EntryPoint = "ILCreateFromPathW", CharSet = CharSet.Unicode)] private static extern IntPtr ILCreateFromPath(string path);
    [DllImport("shell32.dll")] private static extern void ILFree(IntPtr list);
    [DllImport("shell32.dll")] private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr items, uint flags);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
}
