using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Chalkak;

/// <summary>
/// Runs a downloaded installer after Chalkak has closed. A hidden PowerShell helper waits for this process to exit,
/// checks the installer's hash again, installs the per-user MSI without any window, writes the result where the next
/// start of Chalkak reads it, and can start the app again.
/// </summary>
internal static class UpdateInstaller
{
    /// <summary>Held by the helper while it installs; a Chalkak started meanwhile waits for it instead of locking the files.</summary>
    public const string LockName = @"Local\Chalkak.Updating";
    /// <summary>The helper's own outcomes, besides Windows Installer's exit codes.</summary>
    public const int StillRunning = -3, ChangedInstaller = -2, HelperFailed = -1;

    public static string InstalledPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Chalkak", "Chalkak.exe");

    public static string LogPath => Path.Combine(UpdateChecker.Folder, "install.log");

    public static string ResultPath => Path.Combine(UpdateChecker.Folder, "result.txt");

    /// <summary>
    /// Only a copy installed by the MSI updates itself. A development build, or one copied elsewhere, would be replaced by
    /// a second installed copy instead, so those only point to the release page.
    /// </summary>
    public static bool IsInstalled(string? processPath)
    {
        if (string.IsNullOrEmpty(processPath))
            return false;
        try
        {
            return string.Equals(Path.GetFullPath(processPath), Path.GetFullPath(InstalledPath), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// The helper's PowerShell. Paths go in single-quoted literals, with the double quotes msiexec needs inside them.
    /// It installs nothing while the old process is still alive or when the installer no longer has the verified hash.
    /// </summary>
    public static string Script(int processId, UpdatePackage package, string resultPath, string log, string? relaunch, bool tray,
        string? installerProgram = null, int waitSeconds = 60)
    {
        string msiexec = Literal(installerProgram ?? Path.Combine(Environment.SystemDirectory, "msiexec.exe"));
        var lines = new List<string>
        {
            $"$lock = New-Object System.Threading.Mutex($false, {Literal(LockName)})",
            "try { [void]$lock.WaitOne() } catch [System.Threading.AbandonedMutexException] { }",
            "$code = " + HelperFailed,
            $"Remove-Item -LiteralPath {Literal(ErrorPath(resultPath))} -ErrorAction SilentlyContinue",
            "try {",
            $"  Wait-Process -Id {processId} -Timeout {waitSeconds} -ErrorAction SilentlyContinue",
            $"  if (Get-Process -Id {processId} -ErrorAction SilentlyContinue) {{ $code = {StillRunning} }}",
            $"  elseif ((Get-FileHash -LiteralPath {Literal(package.Path)} -Algorithm SHA256 -ErrorAction SilentlyContinue).Hash -ne {Literal(package.Sha256)}) {{ $code = {ChangedInstaller} }}",
            "  else {",
            $"    $exit = (Start-Process -FilePath {msiexec} -ArgumentList @('/i', {Literal(Quoted(package.Path))}, '/qn', '/norestart', '/l*v', {Literal(Quoted(log))}) -Wait -PassThru).ExitCode",
            "    if ($null -ne $exit) { $code = $exit }",
            "  }",
            $"}} catch {{ try {{ Set-Content -LiteralPath {Literal(ErrorPath(resultPath))} -Value ($_ | Out-String) }} catch {{ }} }}",
            $"try {{ Set-Content -LiteralPath {Literal(resultPath)} -Value \"$code {package.Version}\" -Encoding ASCII }} catch {{ }}",
            "$lock.ReleaseMutex()"
        };
        if (relaunch is not null)
            lines.Add($"if ($code -ne {StillRunning}) {{ Start-Process -FilePath {Literal(relaunch)}{(tray ? $" -ArgumentList '{StartupRegistration.TrayArgument}'" : "")} }}");
        return string.Join("\n", lines);
    }

    /// <summary>Where the helper writes the error that stopped it, next to the result file.</summary>
    public static string ErrorPath(string resultPath) => Path.Combine(Path.GetDirectoryName(resultPath)!, "helper-error.txt");

    public static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    /// <summary>A hidden Windows PowerShell 5.1 running the script.</summary>
    public static ProcessStartInfo StartInfo(string script)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-EncodedCommand", Encode(script) })
            info.ArgumentList.Add(argument);
        // Started from PowerShell 7, Chalkak inherits its module path, and Windows PowerShell would then miss Get-FileHash. Without it, 5.1 uses its own.
        info.Environment.Remove("PSModulePath");
        return info;
    }

    /// <summary>Starts the helper. The caller exits right after this returns true.</summary>
    public static bool TryStart(UpdatePackage package, bool relaunch, bool tray)
    {
        string script = Script(Environment.ProcessId, package, ResultPath, LogPath, relaunch ? InstalledPath : null, tray);
        try
        {
            using Process? helper = Process.Start(StartInfo(script));
            return helper is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>Reads and removes what the last helper left: its exit code and the version it tried to install.</summary>
    public static (int Code, Version Target)? TakeResult(string resultPath)
    {
        try
        {
            if (!File.Exists(resultPath))
                return null;
            string[] parts = File.ReadAllText(resultPath).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            File.Delete(resultPath);
            return parts.Length == 2 && int.TryParse(parts[0], out int code) && UpdateChecker.ParseVersion(parts[1]) is { } target
                ? (code, target) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Waits while an update helper installs, so a Chalkak started by hand does not hold the files it replaces.</summary>
    public static void WaitForInstall()
    {
        try
        {
            using var updating = new Mutex(false, LockName);
            bool owned;
            try { owned = updating.WaitOne(TimeSpan.FromMinutes(5)); }
            catch (AbandonedMutexException) { owned = true; }
            if (owned)
                updating.ReleaseMutex();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { }
    }

    /// <summary>PowerShell also ends a single-quoted string at the typographic quotes, so each of those is doubled too.</summary>
    private static string Literal(string text)
    {
        var literal = new StringBuilder("'");
        foreach (char c in text)
        {
            literal.Append(c);
            if (c is '\'' or '‘' or '’' or '‚' or '‛')
                literal.Append(c);
        }
        return literal.Append('\'').ToString();
    }

    private static string Quoted(string path) => "\"" + path + "\"";
}
