using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
async Task Throws<T>(string name, Func<Task> act) where T : Exception
{
    try { await act(); Check(name + " (no exception)", false); }
    catch (T) { Check(name, true); }
    catch (Exception ex) { Check($"{name} ({ex.GetType().Name})", false); }
}

// Versions
Check("parse v1.3.2", UpdateChecker.ParseVersion("v1.3.2") == new Version(1, 3, 2));
Check("parse rc", UpdateChecker.ParseVersion("1.3.2-rc.1") == new Version(1, 3, 2));
Check("parse build metadata", UpdateChecker.ParseVersion("1.3.0+abc123") == new Version(1, 3, 0));
Check("parse rejects 2 or 4 parts", UpdateChecker.ParseVersion("1.3") is null && UpdateChecker.ParseVersion("1.3.0.1") is null);
Check("parse rejects junk", UpdateChecker.ParseVersion("latest") is null && UpdateChecker.ParseVersion("") is null && UpdateChecker.ParseVersion(null) is null);
Check("prerelease label", UpdateChecker.IsPrerelease("1.3.2-rc.1+abc") && !UpdateChecker.IsPrerelease("1.3.2+abc-def") && !UpdateChecker.IsPrerelease("v1.3.2"));
Check("newer number", UpdateChecker.IsNewer("v1.3.2", "1.3.1+abc"));
Check("same is not newer", !UpdateChecker.IsNewer("v1.3.2", "1.3.2"));
Check("final after its rc", UpdateChecker.IsNewer("v1.3.2", "1.3.2-rc.1+abc"));
Check("rc not newer than same final", !UpdateChecker.IsNewer("v1.3.2-rc.2", "1.3.2"));

// Finding releases
byte[] msi = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("chalkak-msi-", 20000)));
string msiHash = Convert.ToHexStringLower(SHA256.HashData(msi));
string Release(string tag, bool pre = false, bool draft = false, bool hash = true, string? name = null, string host = "https://example.test")
{
    name ??= $"Chalkak-Setup-{tag.TrimStart('v')}.msi";
    var assets = new List<object> { new { name, browser_download_url = $"{host}/dl/{name}" } };
    if (hash)
        assets.Add(new { name = name + ".sha256", browser_download_url = $"{host}/dl/{name}.sha256" });
    return JsonSerializer.Serialize(new { tag_name = tag, prerelease = pre, draft, html_url = $"https://example.test/rel/{tag}", assets });
}

var routes = new Dictionary<string, Func<HttpResponseMessage>>();
var handler = new FakeHandler(routes);
using var http = UpdateChecker.CreateClient(handler);
const string Base = "https://example.test/api/releases";
Environment.SetEnvironmentVariable(UpdateChecker.ReleasesVariable, Base + "/");
Check("endpoint override", UpdateChecker.ReleasesUrl == Base);
HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
var none = CancellationToken.None;

routes[Base + "/latest"] = () => Json(Release("v1.3.2"));
var found = await UpdateChecker.FindAsync(http, "1.3.1", false, none);
Check("latest newer", found is { Tag: "v1.3.2", InstallerName: "Chalkak-Setup-1.3.2.msi" } && found.Version == new Version(1, 3, 2));
Check("accept header", handler.LastAccept?.Contains("application/vnd.github+json") == true);
Check("user agent", handler.LastAgent?.StartsWith("Chalkak/") == true);
Check("same version", await UpdateChecker.FindAsync(http, "1.3.2", false, none) is null);
Check("older", await UpdateChecker.FindAsync(http, "1.4.0", false, none) is null);
routes[Base + "/latest"] = () => Json(Release("v1.3.2", hash: false));
Check("missing checksum asset", await UpdateChecker.FindAsync(http, "1.3.1", false, none) is null);
routes[Base + "/latest"] = () => Json(Release("v1.3.2", name: "Other.zip"));
Check("missing installer asset", await UpdateChecker.FindAsync(http, "1.3.1", false, none) is null);
routes[Base + "/latest"] = () => Json(Release("v1.3.2", host: "http://example.test"));
Check("plain http asset refused", await UpdateChecker.FindAsync(http, "1.3.1", false, none) is null);
routes[Base + "/latest"] = () => Json(Release("v1.3.2", host: "http://localhost:8080"));
Check("loopback http asset allowed", await UpdateChecker.FindAsync(http, "1.3.1", false, none) is not null);
routes[Base + "/latest"] = () => new HttpResponseMessage(HttpStatusCode.NotFound);
Check("404 means none", await UpdateChecker.FindAsync(http, "1.3.1", false, none) is null);
routes[Base + "/latest"] = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);
await Throws<HttpRequestException>("500 throws", () => UpdateChecker.FindAsync(http, "1.3.1", false, none));
routes[Base + "/latest"] = () => Json("{not json");
await Throws<JsonException>("bad json throws", () => UpdateChecker.FindAsync(http, "1.3.1", false, none));
routes[Base + "/latest"] = () => Json(Release("v1.3.2-rc.1", pre: true));
Check("stable channel ignores pre-release", await UpdateChecker.FindAsync(http, "1.3.1", false, none) is null);

string list = "[" + string.Join(",", Release("v1.4.0", draft: true), Release("v1.2.9"), Release("v1.3.3", hash: false),
    Release("v1.3.2-rc.1", pre: true), Release("v1.3.1")) + "]";
routes[Base + "?per_page=10"] = () => Json(list);
var pre = await UpdateChecker.FindAsync(http, "1.3.1", true, none);
Check("pre-release channel: highest usable, skipping draft, older and incomplete", pre is { Tag: "v1.3.2-rc.1", InstallerName: "Chalkak-Setup-1.3.2-rc.1.msi" });
using (var doc = JsonDocument.Parse(list))
    Check("stable on a list skips pre-release and draft", UpdateChecker.Choose(doc.RootElement, "1.3.1", false) is null);
using (var doc = JsonDocument.Parse("[" + Release("v1.3.2-rc.1", pre: true) + "," + Release("v1.3.2") + "]"))
    Check("final preferred over its rc", UpdateChecker.Choose(doc.RootElement, "1.3.1", true)?.Tag == "v1.3.2");
using (var doc = JsonDocument.Parse("[" + Release("v1.3.2") + "]"))
    Check("rc install moves to final", UpdateChecker.Choose(doc.RootElement, "1.3.2-rc.1+abc", true)?.Tag == "v1.3.2");

// Downloads
string folder = Path.Combine(Path.GetTempPath(), "chalkak update tests " + Guid.NewGuid().ToString("N")[..6] + " it's");
var release = new UpdateRelease(new Version(1, 3, 2), "v1.3.2", "Chalkak-Setup-1.3.2.msi",
    new Uri("https://example.test/dl/Chalkak-Setup-1.3.2.msi"), new Uri("https://example.test/dl/Chalkak-Setup-1.3.2.msi.sha256"), null);
int msiRequests = 0;
routes["https://example.test/dl/Chalkak-Setup-1.3.2.msi"] = () => { msiRequests++; return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(msi) }; };
routes["https://example.test/dl/Chalkak-Setup-1.3.2.msi.sha256"] = () => Json(msiHash.ToUpperInvariant() + "  Chalkak-Setup-1.3.2.msi\r\n");
Directory.CreateDirectory(folder);
File.WriteAllText(Path.Combine(folder, "Chalkak-Setup-1.3.1.msi"), "old");
File.WriteAllText(Path.Combine(folder, "install.log"), "log");
var reports = new List<int>();
var package = await UpdateChecker.DownloadAsync(http, release, folder, none, progress: new ListProgress(reports));
Check("progress rises in whole percents to 100", reports.Count >= 2 && reports[^1] == 100 && reports.SequenceEqual(reports.Order().Distinct()));
Check("download ok", File.ReadAllBytes(package.Path).SequenceEqual(msi) && package.Sha256 == msiHash && package.Version == new Version(1, 3, 2));
Check("old installer removed, log kept", !File.Exists(Path.Combine(folder, "Chalkak-Setup-1.3.1.msi")) && File.Exists(Path.Combine(folder, "install.log")));
Check("no partial file left", !Directory.EnumerateFiles(folder, "*.part").Any());
await UpdateChecker.DownloadAsync(http, release, folder, none);
Check("verified copy reused", msiRequests == 1);

routes["https://example.test/dl/Chalkak-Setup-1.3.2.msi.sha256"] = () => Json(new string('a', 64));
await Throws<InvalidDataException>("hash mismatch", () => UpdateChecker.DownloadAsync(http, release, folder, none));
Check("mismatch leaves nothing", !Directory.EnumerateFiles(folder, "Chalkak-Setup-*").Any());
routes["https://example.test/dl/Chalkak-Setup-1.3.2.msi.sha256"] = () => Json("nothex");
await Throws<InvalidDataException>("bad checksum format", () => UpdateChecker.DownloadAsync(http, release, folder, none));
routes["https://example.test/dl/Chalkak-Setup-1.3.2.msi.sha256"] = () => Json(msiHash);
routes["https://example.test/dl/Chalkak-Setup-1.3.2.msi"] = () =>
{
    var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(msi) };
    response.Content.Headers.ContentLength = UpdateChecker.MaximumBytes + 1;
    return response;
};
await Throws<InvalidDataException>("declared size too large", () => UpdateChecker.DownloadAsync(http, release, folder, none));
routes["https://example.test/dl/Chalkak-Setup-1.3.2.msi"] = () => new HttpResponseMessage(HttpStatusCode.NotFound);
await Throws<HttpRequestException>("installer 404", () => UpdateChecker.DownloadAsync(http, release, folder, none));
routes["https://example.test/dl/Chalkak-Setup-1.3.2.msi"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream(1000)) };
var clock = Stopwatch.StartNew();
await Throws<OperationCanceledException>("stalled body is cancelled", () => UpdateChecker.DownloadAsync(http, release, folder, none, TimeSpan.FromMilliseconds(300)));
Check("stall gives up quickly", clock.Elapsed < TimeSpan.FromSeconds(10));
Check("after failures no partial file", !Directory.EnumerateFiles(folder, "*.part").Any());

File.WriteAllText(Path.Combine(folder, "Chalkak-Setup-1.3.1.msi"), "x");
File.WriteAllText(Path.Combine(folder, "Chalkak-Setup-1.3.2.msi"), "x");
File.WriteAllText(Path.Combine(folder, "Chalkak-Setup-1.3.3-rc.1.msi"), "x");
File.WriteAllText(Path.Combine(folder, "Chalkak-Setup-1.3.3.msi.part"), "x");
UpdateChecker.CleanUp(folder, new Version(1, 3, 2));
string[] left = Directory.EnumerateFiles(folder, "Chalkak-Setup-*").Select(path => Path.GetFileName(path)!).OrderBy(name => name).ToArray();
Check("cleanup keeps only newer installers", left.SequenceEqual(["Chalkak-Setup-1.3.3-rc.1.msi"]));
UpdateChecker.CleanUp(Path.Combine(folder, "missing"), new Version(1, 3, 1));

// Installer helper
Check("installed path, any case", UpdateInstaller.IsInstalled(UpdateInstaller.InstalledPath.ToUpperInvariant()));
Check("other paths are not installed", !UpdateInstaller.IsInstalled(@"D:\dist\Chalkak.exe") && !UpdateInstaller.IsInstalled(null) && !UpdateInstaller.IsInstalled("bad\0path"));

string resultFile = Path.Combine(folder, "result.txt");
File.WriteAllText(resultFile, "1603 1.3.2\r\n");
Check("result read", UpdateInstaller.TakeResult(resultFile) == (1603, new Version(1, 3, 2)));
Check("result removed after reading", !File.Exists(resultFile) && UpdateInstaller.TakeResult(resultFile) is null);
File.WriteAllText(resultFile, "garbage");
Check("bad result ignored", UpdateInstaller.TakeResult(resultFile) is null && !File.Exists(resultFile));

string odd = @"C:\Users\A B’s o'k\AppData\Local\Chalkak\updates\Chalkak-Setup-1.3.2.msi";
string oddScript = UpdateInstaller.Script(1234, new UpdatePackage(odd, msiHash, new Version(1, 3, 2)), @"C:\Users\A B’s o'k\result.txt",
    @"C:\Users\A B’s o'k\log.txt", @"C:\Users\A B’s o'k\Programs\Chalkak\Chalkak.exe", tray: true);
Check("encoding round trip", Encoding.Unicode.GetString(Convert.FromBase64String(UpdateInstaller.Encode(oddScript))) == oddScript);
string[] literals = PowerShellLiterals(oddScript, out int parseErrors);
Check("helper parses in Windows PowerShell", parseErrors == 0);
Check("helper shows the install panel", oddScript.Contains("[ChalkakUpdateWindow]::Start(") && oddScript.Contains("1.3.2 설치 중") &&
    oddScript.Contains(UpdateInstaller.PanelReadyName) && oddScript.IndexOf("::Start(") < oddScript.IndexOf("Wait-Process"));
Check("helper without panel has no panel code", !UpdateInstaller.Script(1234, new UpdatePackage(odd, msiHash, new Version(1, 3, 2)), @"C:\r.txt", @"C:\l.txt",
    null, tray: false, window: ProgressWindow.None).Contains("ChalkakUpdateWindow"));
Check("elapsed time text", UpdatePanel.Elapsed(TimeSpan.FromSeconds(12.7)) == "12초" && UpdatePanel.Elapsed(TimeSpan.FromSeconds(65)) == "1분 5초");
Check("odd paths survive quoting", literals.Contains($"\"{odd}\"") && literals.Contains(@"C:\Users\A B’s o'k\Programs\Chalkak\Chalkak.exe"));

// Run the helper for real with a stand-in for msiexec. cmd.exe cannot write to paths with typographic quotes, so this folder avoids them.
string run = Path.Combine(folder, "run A B o'k");
Directory.CreateDirectory(run);
string fakeMsi = Path.Combine(run, "fakemsi.cmd"), relaunch = Path.Combine(run, "relaunch.cmd");
File.WriteAllText(fakeMsi, "@echo %* > \"%~dp0msi-args.txt\"\r\n@exit /b 3010\r\n");
File.WriteAllText(relaunch, "@echo %* > \"%~dp0relaunch-args.txt\"\r\n");
string installer = Path.Combine(run, "Chalkak-Setup-1.3.2.msi");
File.WriteAllBytes(installer, msi);
var good = new UpdatePackage(installer, msiHash, new Version(1, 3, 2));

// Reproduce a launch from PowerShell 7: with its module path, Windows PowerShell missed Get-FileHash and the update failed.
Environment.SetEnvironmentVariable("PSModulePath", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "Modules") +
    ";" + Environment.GetEnvironmentVariable("PSModulePath"));
using (var sleeper = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command Start-Sleep 2") { CreateNoWindow = true, UseShellExecute = false })!)
{
    clock.Restart();
    // No panel here: compiling it takes a second or two, which would let this timing check pass without the wait.
    RunHelper(UpdateInstaller.Script(sleeper.Id, good, resultFile, Path.Combine(run, "log.txt"), relaunch, tray: true, fakeMsi, waitSeconds: 30,
        ProgressWindow.None));
    Check("helper waits for the old process", clock.Elapsed >= TimeSpan.FromSeconds(1.5));
}
await WaitFor(() => File.Exists(Path.Combine(run, "relaunch-args.txt")));
string helperError = ReadOrEmpty(UpdateInstaller.ErrorPath(resultFile)).Trim();
Check("helper ran without errors" + (helperError.Length > 0 ? ": " + helperError : ""), helperError.Length == 0);
Check("msiexec arguments quoted", ReadOrEmpty(Path.Combine(run, "msi-args.txt")).Trim() ==
    $"/i \"{installer}\" /qn /norestart /l*v \"{Path.Combine(run, "log.txt")}\"");
Check("result written", UpdateInstaller.TakeResult(resultFile) == (3010, new Version(1, 3, 2)));
Check("relaunched in tray", ReadOrEmpty(Path.Combine(run, "relaunch-args.txt")).Trim() == "--tray");

File.Delete(Path.Combine(run, "msi-args.txt"));
File.Delete(Path.Combine(run, "relaunch-args.txt"));
RunHelper(UpdateInstaller.Script(Environment.ProcessId + 100000, good with { Sha256 = new string('b', 64) }, resultFile, Path.Combine(run, "log.txt"),
    relaunch, tray: false, fakeMsi, waitSeconds: 1, ProgressWindow.CompileOnly));
await WaitFor(() => File.Exists(Path.Combine(run, "relaunch-args.txt")));
// The panel's C# is compiled for real (Add-Type) but not shown; a compile error would land in the helper error file.
helperError = ReadOrEmpty(UpdateInstaller.ErrorPath(resultFile)).Trim();
Check("install panel compiles" + (helperError.Length > 0 ? ": " + helperError : ""), helperError.Length == 0);
Check("changed installer not run", !File.Exists(Path.Combine(run, "msi-args.txt")) && UpdateInstaller.TakeResult(resultFile)?.Code == UpdateInstaller.ChangedInstaller);

File.Delete(Path.Combine(run, "relaunch-args.txt"));
RunHelper(UpdateInstaller.Script(Environment.ProcessId, good, resultFile, Path.Combine(run, "log.txt"), relaunch, tray: false, fakeMsi, waitSeconds: 1,
    ProgressWindow.None));
await Task.Delay(1500);
Check("still-running app: nothing installed or relaunched", !File.Exists(Path.Combine(run, "msi-args.txt")) &&
    !File.Exists(Path.Combine(run, "relaunch-args.txt")) && UpdateInstaller.TakeResult(resultFile)?.Code == UpdateInstaller.StillRunning);

Directory.Delete(folder, true);
Console.WriteLine($"passed {passed}, failed {failed}");
return failed == 0 ? 0 : 1;

static string ReadOrEmpty(string path) => File.Exists(path) ? File.ReadAllText(path) : "";

static void RunHelper(string script)
{
    // Same start settings as the app. When this runs under PowerShell 7 (as in CI), that also covers the inherited module path.
    using var helper = Process.Start(UpdateInstaller.StartInfo(script))!;
    helper.WaitForExit(60_000);
}

static async Task WaitFor(Func<bool> condition)
{
    for (int i = 0; i < 50 && !condition(); i++)
        await Task.Delay(100);
}

static string[] PowerShellLiterals(string script, out int errors)
{
    string file = Path.Combine(Path.GetTempPath(), $"chalkak-helper-{Guid.NewGuid():N}.ps1");
    File.WriteAllText(file, script, new UTF8Encoding(true));
    const string probe = "$e=$null;$t=$null;$a=[System.Management.Automation.Language.Parser]::ParseFile($args[0],[ref]$t,[ref]$e);" +
        "'errors=' + $e.Count;$a.FindAll({$args[0] -is [System.Management.Automation.Language.StringConstantExpressionAst]},$true)|%{'['+$_.Value+']'}";
    var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
    {
        CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
    };
    foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-Command",
        "[Console]::OutputEncoding=[Text.Encoding]::UTF8; & {" + probe + "} " + "'" + file.Replace("'", "''") + "'" })
        info.ArgumentList.Add(argument);
    using var parser = Process.Start(info)!;
    string[] output = parser.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    parser.WaitForExit();
    File.Delete(file);
    errors = output.FirstOrDefault(line => line.StartsWith("errors=")) is { } line ? int.Parse(line[7..]) : -1;
    return output.Where(line => line.StartsWith('[') && line.EndsWith(']')).Select(line => line[1..^1]).ToArray();
}

sealed class FakeHandler(Dictionary<string, Func<HttpResponseMessage>> routes) : HttpMessageHandler
{
    public string? LastAccept, LastAgent;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        LastAccept = request.Headers.Accept.ToString();
        LastAgent = request.Headers.UserAgent.ToString();
        return Task.FromResult(routes.TryGetValue(request.RequestUri!.ToString(), out var make) ? make() : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

/// <summary>Sends a few bytes and then nothing, like a connection that stopped mid-download.</summary>
/// <summary>Records reports on the calling thread, unlike Progress&lt;T&gt;, so the check sees them all at once.</summary>
sealed class ListProgress(List<int> reports) : IProgress<int>
{
    public void Report(int value) => reports.Add(value);
}

sealed class StallingStream(int bytes) : Stream
{
    private int left = bytes;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => 0; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
    {
        if (left > 0)
        {
            int count = Math.Min(left, buffer.Length);
            buffer.Span[..count].Fill((byte)'x');
            left -= count;
            return count;
        }
        await Task.Delay(Timeout.Infinite, token);
        return 0;
    }
}
