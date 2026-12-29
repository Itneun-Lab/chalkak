using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Chalkak;

internal enum UpdateMode { Notify, Auto, Off }

/// <summary>A release newer than the running app, with its installer and the checksum published beside it.</summary>
internal sealed record UpdateRelease(Version Version, string Tag, string InstallerName, Uri InstallerUrl, Uri HashUrl, Uri? Page);

/// <summary>A downloaded installer whose SHA-256 matched the published checksum.</summary>
internal sealed record UpdatePackage(string Path, string Sha256, Version Version);

/// <summary>
/// Finds newer releases of Chalkak on GitHub and downloads their installer. Nothing here needs a GitHub account:
/// the release repository is public, and the app carries no token.
/// </summary>
internal static class UpdateChecker
{
    public const string DefaultReleases = "https://api.github.com/repos/Itneun-Lab/chalkak/releases";
    /// <summary>Points the app at another releases endpoint, for tests.</summary>
    public const string ReleasesVariable = "CHALKAK_UPDATE_URL";
    public const long MaximumBytes = 300L * 1024 * 1024;
    /// <summary>A download that receives nothing for this long is given up, so a stalled connection cannot hang it.</summary>
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(60);
    private const string InstallerPrefix = "Chalkak-Setup-";

    public static string ReleasesUrl =>
        Environment.GetEnvironmentVariable(ReleasesVariable) is { Length: > 0 } url ? url.TrimEnd('/') : DefaultReleases;

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Chalkak", "updates");

    /// <summary>The running version as built, such as <c>1.3.1</c> or <c>1.3.2-rc.1+commit</c>.</summary>
    public static string CurrentText => Application.ProductVersion;

    public static Version CurrentVersion => ParseVersion(CurrentText) ?? new Version(0, 0, 0);

    /// <summary>
    /// Reads the numeric part of a tag or product version: <c>v1.3.2</c>, <c>1.3.2-rc.1</c> and <c>1.3.2+commit</c> are all 1.3.2.
    /// Windows Installer compares only these three fields, so the app does too.
    /// </summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        string value = text.Trim();
        if (value.StartsWith('v') || value.StartsWith('V'))
            value = value[1..];
        int end = value.IndexOfAny(['-', '+']);
        if (end >= 0)
            value = value[..end];
        if (value.Count(c => c == '.') != 2 || !Version.TryParse(value, out Version? version))
            return null;
        return new Version(version.Major, version.Minor, version.Build);
    }

    /// <summary>Whether a version carries a pre-release label, as in <c>1.3.2-rc.1</c>. Build metadata after '+' does not count.</summary>
    public static bool IsPrerelease(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        int build = text.IndexOf('+');
        return (build >= 0 ? text[..build] : text).Contains('-');
    }

    /// <summary>
    /// A release is newer when its numbers are higher, or when they are equal and it is the final release of the
    /// pre-release that is running (1.3.2-rc.1 → 1.3.2). The installer accepts that same-version upgrade too.
    /// </summary>
    public static bool IsNewer(string tag, string current)
    {
        if (ParseVersion(tag) is not { } version)
            return false;
        Version running = ParseVersion(current) ?? new Version(0, 0, 0);
        return version > running || (version == running && IsPrerelease(current) && !IsPrerelease(tag));
    }

    public static HttpClient CreateClient(HttpMessageHandler? handler = null)
    {
        var http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromMinutes(10);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Chalkak", CurrentVersion.ToString()));
        return http;
    }

    /// <summary>
    /// Returns the newest release that is newer than <paramref name="current"/>, or null when there is nothing to install.
    /// Pre-releases count only when <paramref name="prerelease"/> is set. Network and format problems throw.
    /// </summary>
    public static async Task<UpdateRelease?> FindAsync(HttpClient http, string current, bool prerelease, CancellationToken token)
    {
        string url = prerelease ? ReleasesUrl + "?per_page=10" : ReleasesUrl + "/latest";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using HttpResponseMessage response = await http.SendAsync(request, token);
        // A repository without any published release answers /latest with 404.
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        await using Stream body = await response.Content.ReadAsStreamAsync(token);
        using JsonDocument document = await JsonDocument.ParseAsync(body, cancellationToken: token);
        return Choose(document.RootElement, current, prerelease);
    }

    /// <summary>
    /// Picks the highest usable release from one release object (/latest) or a list (/releases). A list is not trusted
    /// to be in version order, and a release still missing its files is skipped rather than ending the search.
    /// </summary>
    public static UpdateRelease? Choose(JsonElement root, string current, bool prerelease)
    {
        IEnumerable<JsonElement> releases = root.ValueKind switch
        {
            JsonValueKind.Array => root.EnumerateArray(),
            JsonValueKind.Object => [root],
            _ => throw new JsonException("Unexpected release list")
        };
        UpdateRelease? best = null;
        foreach (JsonElement release in releases)
        {
            if (release.ValueKind != JsonValueKind.Object || Flag(release, "draft") || (!prerelease && Flag(release, "prerelease")))
                continue;
            if (Read(release, current) is not { } candidate)
                continue;
            if (best is null || candidate.Version > best.Version ||
                (candidate.Version == best.Version && IsPrerelease(best.Tag) && !IsPrerelease(candidate.Tag)))
                best = candidate;
        }
        return best;
    }

    private static UpdateRelease? Read(JsonElement release, string current)
    {
        string? tag = Text(release, "tag_name");
        if (tag is null || !IsNewer(tag, current) || ParseVersion(tag) is not { } version)
            return null;
        if (!release.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        // Keeps the order of the release's list, which decides between installers none of which is named after the tag.
        var files = new OrderedDictionary<string, Uri>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            if (asset.ValueKind == JsonValueKind.Object && Text(asset, "name") is { } name && WebAddress(Text(asset, "browser_download_url")) is { } address)
                files.TryAdd(name, address);
        }
        // Only an installer with its checksum beside it can be verified; of several, the one named after the tag.
        string[] verifiable = [.. files.Keys.Where(name =>
            name.StartsWith(InstallerPrefix, StringComparison.OrdinalIgnoreCase) && name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) &&
            name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && files.ContainsKey(name + ".sha256"))];
        string tagged = InstallerPrefix + tag.TrimStart('v', 'V') + ".msi";
        string? installer = verifiable.FirstOrDefault(name => name.Equals(tagged, StringComparison.OrdinalIgnoreCase)) ?? verifiable.FirstOrDefault();
        if (installer is null)
            return null;
        return new UpdateRelease(version, tag, installer, files[installer], files[installer + ".sha256"], WebAddress(Text(release, "html_url")));
    }

    /// <summary>
    /// Downloads the installer into <paramref name="folder"/> and returns it once its SHA-256 matches the published checksum.
    /// A copy already there with the right hash is reused; anything else from earlier updates is removed first.
    /// Receiving nothing for <paramref name="readTimeout"/> (default <see cref="ReadTimeout"/>) cancels the download.
    /// <paramref name="progress"/> gets each new whole percent, when the server sends the size.
    /// </summary>
    public static async Task<UpdatePackage> DownloadAsync(HttpClient http, UpdateRelease release, string folder, CancellationToken token,
        TimeSpan? readTimeout = null, IProgress<int>? progress = null)
    {
        TimeSpan idle = readTimeout ?? ReadTimeout;
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(token);
        watchdog.CancelAfter(idle);

        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, release.InstallerName);
        string expected = ReadChecksum(await http.GetStringAsync(release.HashUrl, watchdog.Token));
        if (File.Exists(target) && await HashAsync(target, token) == expected)
            return new UpdatePackage(target, expected, release.Version);

        foreach (string old in Directory.EnumerateFiles(folder, InstallerPrefix + "*"))
            TryDelete(old);
        string partial = target + ".part";
        try
        {
            string actual;
            watchdog.CancelAfter(idle);
            using (HttpResponseMessage response = await http.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, watchdog.Token))
            {
                response.EnsureSuccessStatusCode();
                long? length = response.Content.Headers.ContentLength;
                if (length > MaximumBytes)
                    throw new InvalidDataException("설치 파일이 너무 커요.");
                int reported = -1;
                await using Stream source = await response.Content.ReadAsStreamAsync(watchdog.Token);
                await using var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[81920];
                long total = 0;
                while (true)
                {
                    watchdog.CancelAfter(idle);
                    int read = await source.ReadAsync(buffer, watchdog.Token);
                    if (read == 0)
                        break;
                    total += read;
                    if (total > MaximumBytes)
                        throw new InvalidDataException("설치 파일이 너무 커요.");
                    sha.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), watchdog.Token);
                    if (progress is not null && length > 0)
                    {
                        int percent = (int)Math.Min(100, total * 100 / length.Value);
                        if (percent != reported)
                            progress.Report(reported = percent);
                    }
                }
                actual = Convert.ToHexStringLower(sha.GetHashAndReset());
            }
            if (actual != expected)
                throw new InvalidDataException("받은 설치 파일이 게시된 SHA-256과 달라요.");
            File.Move(partial, target, overwrite: true);
            return new UpdatePackage(target, expected, release.Version);
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    /// <summary>Reads a checksum file in the <c>sha256sum</c> format: the hash, then optionally the file name.</summary>
    public static string ReadChecksum(string content)
    {
        string hash = content.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant() ?? "";
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("SHA-256 파일 형식이 올바르지 않아요.");
        return hash;
    }

    /// <summary>Removes installers that are not newer than the running version, such as the one just installed.</summary>
    public static void CleanUp(string folder, Version current)
    {
        try
        {
            if (!Directory.Exists(folder))
                return;
            foreach (string file in Directory.EnumerateFiles(folder, InstallerPrefix + "*"))
            {
                string name = Path.GetFileName(file);
                string version = name[InstallerPrefix.Length..].Replace(".msi.part", "").Replace(".msi", "");
                if (file.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || ParseVersion(version) is not { } found || found <= current)
                    TryDelete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static async Task<string> HashAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
    }

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    /// Without code signing, HTTPS is what keeps the installer and its checksum intact on the way, so plain HTTP is
    /// accepted only from this machine, for tests. .NET never follows a redirect from HTTPS down to HTTP.
    /// </summary>
    private static Uri? WebAddress(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out Uri? uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ? uri : null;

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
