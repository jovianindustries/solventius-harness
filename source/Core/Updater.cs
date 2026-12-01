using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace SolventiusHarness.Core;

public sealed class GitHubRelease
{
    public string? TagName { get; set; }
    public bool Draft { get; set; }
    public bool Prerelease { get; set; }
    public List<GitHubAsset>? Assets { get; set; }
}

public sealed class GitHubAsset
{
    public string? Name { get; set; }
    public string? Url { get; set; }
    public string? BrowserDownloadUrl { get; set; }

    public string? DownloadUrl => Url ?? BrowserDownloadUrl;
}

public sealed class UpdateCheckState
{
    public string? Date { get; set; }
    public int Count { get; set; }
    public string? LatestVersion { get; set; }
}

public sealed class Updater
{
    public const string Repo = "jovianindustries/solventius-harness";
    public const string SumsFile = "SHA256SUMS";
    public const string OldSuffix = ".old";
    public const string NewSuffix = ".new";
    public const string Nightly = "nightly";
    public const int MaxChecksPerDay = 20;
    public const string WriteProtected = "Unable to update, please remove write protection (maybe solv is already running).";

    public string? ExePath { get; set; } = Environment.ProcessPath;
    public string RuntimeId { get; set; } = RuntimeInformation.RuntimeIdentifier;
    public string RestartHint { get; set; } = "Start solv again to use the new version.";
    public string LocalVersion { get; set; } = typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    public string CacheFolder { get; set; } = Path.Combine(AppFolder.Current, AppFolder.ConfigFolder, "cache");
    public string LatestReleaseUrl { get; set; } = $"https://api.github.com/repos/{Repo}/releases/latest";
    public string ReleasesUrl { get; set; } = $"https://api.github.com/repos/{Repo}/releases?per_page=30";
    public bool IsWindows { get; set; } = OperatingSystem.IsWindows();
    public HttpMessageHandler? Handler { get; set; }
    public string CheckFile { get; set; } = Path.Combine(AppFolder.Current, AppFolder.ConfigFolder, "update-check.json");
    public Func<DateOnly> Today { get; set; } = () => DateOnly.FromDateTime(DateTime.Now);
    public TimeSpan CheckTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public UserPath UserPath { get; set; } = new();

    public static Task<int> RunAsync(TextWriter output, CancellationToken ct, bool nightly = false)
    {
        return new Updater().UpdateAsync(output, ct, nightly);
    }

    public static GitHubRelease? Newest(IEnumerable<GitHubRelease>? releases)
    {
        GitHubRelease? newest = null;
        foreach (GitHubRelease release in releases ?? [])
        {
            if (release.Draft || release.TagName?.TrimStart('v') is not { } version || ParseVersion(version) is null)
            {
                continue;
            }
            if (newest == null || CompareVersions(version, newest.TagName!.TrimStart('v')) > 0)
            {
                newest = release;
            }
        }
        return newest;
    }

    public async Task<string?> CheckForUpdateAsync(CancellationToken ct)
    {
        if (CannotUpdateReason() is not null)
        {
            return null;
        }
        try
        {
            var state = ReadCheckState();
            string today = Today().ToString("yyyy-MM-dd");
            if (state.Date != today)
            {
                state = new UpdateCheckState { Date = today, LatestVersion = state.LatestVersion };
            }
            if (state.Count < MaxChecksPerDay)
            {
                state.Count++;
                WriteCheckState(state);
                using var client = CreateClient(CheckTimeout);
                using var response = await client.GetAsync(LatestReleaseUrl, ct);
                if (response.IsSuccessStatusCode)
                {
                    var release = JsonSerializer.Deserialize(await response.Content.ReadAsStringAsync(ct), Json.Api.GitHubRelease);
                    if (release?.TagName?.TrimStart('v') is { } latest && ParseVersion(latest) is not null)
                    {
                        state.LatestVersion = latest;
                        WriteCheckState(state);
                    }
                }
            }
            return state.LatestVersion is { } version && ParseVersion(version) is not null && CompareVersions(version, LocalVersion) > 0 ? version : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private UpdateCheckState ReadCheckState()
    {
        try
        {
            return File.Exists(CheckFile) ? JsonSerializer.Deserialize(File.ReadAllText(CheckFile), Json.Api.UpdateCheckState) ?? new() : new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    private void WriteCheckState(UpdateCheckState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CheckFile)!);
        File.WriteAllText(CheckFile, JsonSerializer.Serialize(state, Json.Api.UpdateCheckState));
    }

    private string? CannotUpdateReason()
    {
        if (string.IsNullOrEmpty(ExePath) || Path.GetFileNameWithoutExtension(ExePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            || File.Exists(Path.Combine(Path.GetDirectoryName(ExePath) ?? ".", "solv.dll")))
        {
            return "Unable to update: this is a development build. Run --update from an installed solv release, not through dotnet.";
        }
        if (SystemName(RuntimeId) is null)
        {
            return $"Unable to update: there is no release build for this system ({RuntimeId}).";
        }
        if (ParseVersion(LocalVersion) is null)
        {
            return $"Unable to update: the version of this build is not known ({LocalVersion}).";
        }
        return null;
    }

    private HttpClient CreateClient(TimeSpan timeout)
    {
        var client = Handler is null ? new HttpClient() : new HttpClient(Handler, false);
        client.Timeout = timeout;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SolventiusHarness-Updater");
        return client;
    }

    private static Task<HttpResponseMessage> DownloadAsync(HttpClient client, string url, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/octet-stream");
        return client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    public async Task<int> UpdateAsync(TextWriter output, CancellationToken ct, bool nightly = false)
    {
        if (CannotUpdateReason() is { } reason)
        {
            output.WriteLine(reason);
            return 1;
        }
        string system = SystemName(RuntimeId)!;
        string exeFolder = Path.GetDirectoryName(ExePath) ?? ".";
        if (!CanWriteFolder(exeFolder))
        {
            output.WriteLine(WriteProtected);
            return 1;
        }

        using var client = CreateClient(TimeSpan.FromMinutes(5));
        try
        {
            return await UpdateWithAsync(client, system, exeFolder, nightly, output, ct);
        }
        catch (HttpRequestException e)
        {
            output.WriteLine($"Unable to update: cannot reach GitHub ({e.Message}).");
            return 1;
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            output.WriteLine("Unable to update: GitHub did not answer in time.");
            return 1;
        }
    }

    private async Task<int> UpdateWithAsync(HttpClient client, string system, string exeFolder, bool nightly, TextWriter output, CancellationToken ct)
    {
        output.WriteLine(nightly ? "Checking for a new nightly build..." : "Checking for a new version...");
        using var response = await client.GetAsync(nightly ? ReleasesUrl : LatestReleaseUrl, ct);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            output.WriteLine("Unable to update: GitHub limits the number of requests. Try again later.");
            return 1;
        }
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            output.WriteLine("Unable to update: no release found on GitHub.");
            return 1;
        }
        if (!response.IsSuccessStatusCode)
        {
            output.WriteLine($"Unable to update: GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}.");
            return 1;
        }

        GitHubRelease? release;
        try
        {
            string text = await response.Content.ReadAsStringAsync(ct);
            release = nightly ? Newest(JsonSerializer.Deserialize(text, Json.Api.ListGitHubRelease)) : JsonSerializer.Deserialize(text, Json.Api.GitHubRelease);
        }
        catch (JsonException)
        {
            release = null;
        }
        string remoteVersion = release?.TagName?.TrimStart('v') ?? string.Empty;
        if (ParseVersion(remoteVersion) is null)
        {
            output.WriteLine("Unable to update: the latest release on GitHub has no valid version.");
            return 1;
        }
        if (CompareVersions(remoteVersion, LocalVersion) <= 0)
        {
            output.WriteLine("Solv is up-to-date");
            return 0;
        }

        string assetName = AssetName(remoteVersion, system);
        var asset = release!.Assets?.FirstOrDefault(a => a.Name == assetName);
        var sums = release.Assets?.FirstOrDefault(a => a.Name == SumsFile);
        if (asset?.DownloadUrl is null)
        {
            output.WriteLine($"Unable to update: release {remoteVersion} has no download for {system}.");
            return 1;
        }
        if (sums?.DownloadUrl is null)
        {
            output.WriteLine($"Unable to update: release {remoteVersion} has no {SumsFile} file to check the download.");
            return 1;
        }

        using var sumsResponse = await DownloadAsync(client, sums.DownloadUrl, ct);
        if (!sumsResponse.IsSuccessStatusCode)
        {
            output.WriteLine($"Unable to update: the download of {SumsFile} failed ({(int)sumsResponse.StatusCode} {sumsResponse.ReasonPhrase}).");
            return 1;
        }
        string? expectedHash = FindHash(await sumsResponse.Content.ReadAsStringAsync(ct), assetName);
        if (expectedHash is null)
        {
            output.WriteLine($"Unable to update: {SumsFile} has no entry for {assetName}.");
            return 1;
        }

        string zipPath = Path.Combine(CacheFolder, assetName);
        string partPath = zipPath + ".part";
        try
        {
            Directory.CreateDirectory(CacheFolder);
            if (File.Exists(zipPath) && await HashOfAsync(zipPath, ct) == expectedHash)
            {
                output.WriteLine($"Using the downloaded {assetName} from {CacheFolder}.");
            }
            else
            {
                output.WriteLine($"Downloading {assetName}...");
                using (var download = await DownloadAsync(client, asset.DownloadUrl, ct))
                {
                    if (!download.IsSuccessStatusCode)
                    {
                        output.WriteLine($"Unable to update: the download of {assetName} failed ({(int)download.StatusCode} {download.ReasonPhrase}).");
                        return 1;
                    }
                    await using var file = File.Create(partPath);
                    await download.Content.CopyToAsync(file, ct);
                }
                if (await HashOfAsync(partPath, ct) != expectedHash)
                {
                    File.Delete(partPath);
                    output.WriteLine("Unable to update: the download is damaged (SHA-256 does not match). Try again.");
                    return 1;
                }
                File.Move(partPath, zipPath, true);
            }
        }
        catch (Exception e) when (e is HttpRequestException or HttpIOException)
        {
            TryDelete(partPath);
            output.WriteLine($"Unable to update: the download of {assetName} failed ({e.Message}). Try again.");
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"Unable to update: cannot write the download to {CacheFolder} ({e.Message}).");
            return 1;
        }

        string newPath = ExePath + NewSuffix;
        string binaryName = IsWindows ? "solv.exe" : "solv";
        try
        {
            if (!ExtractBinary(zipPath, binaryName, newPath))
            {
                output.WriteLine($"Unable to update: {assetName} has no {binaryName}.");
                return 1;
            }
        }
        catch (InvalidDataException)
        {
            TryDelete(zipPath);
            output.WriteLine($"Unable to update: {assetName} is not a valid zip file. Try again.");
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(newPath);
            output.WriteLine(WriteProtected);
            return 1;
        }

        try
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(newPath, File.GetUnixFileMode(ExePath!) | UnixFileMode.UserExecute);
            }
            Replace(ExePath!, newPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(newPath);
            output.WriteLine(WriteProtected);
            return 1;
        }

        try
        {
            Directory.Delete(CacheFolder, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        output.WriteLine($"Solv updated from {LocalVersion} to {remoteVersion}. {RestartHint}");
        if (UserPath.EnsureOnPath(exeFolder) is { } pathMessage)
        {
            output.WriteLine(pathMessage);
        }
        return 0;
    }

    private void Replace(string exePath, string newPath)
    {
        if (!IsWindows)
        {
            File.Move(newPath, exePath, true);
            return;
        }
        string oldPath = exePath + OldSuffix;
        if (!TryDelete(oldPath))
        {
            oldPath = $"{exePath}.{DateTime.Now:yyyyMMddHHmmssfff}{OldSuffix}";
        }
        File.Move(exePath, oldPath);
        try
        {
            File.Move(newPath, exePath);
        }
        catch
        {
            File.Move(oldPath, exePath);
            throw;
        }
    }

    public static void RemoveOldBinary()
    {
        if (Environment.ProcessPath is { } exe)
        {
            RemoveOldBinaries(exe);
        }
    }

    public static void RemoveOldBinaries(string exe)
    {
        string? folder = Path.GetDirectoryName(exe);
        if (folder is null)
        {
            return;
        }
        try
        {
            foreach (var path in Directory.GetFiles(folder, Path.GetFileName(exe) + "*" + OldSuffix))
            {
                TryDelete(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static bool ExtractBinary(string zipPath, string binaryName, string destination)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entry = archive.Entries.FirstOrDefault(e => e.Name == binaryName);
        if (entry is null)
        {
            return false;
        }
        entry.ExtractToFile(destination, true);
        return true;
    }

    public static string? SystemName(string runtimeId)
    {
        return runtimeId switch
        {
            "win-x64" => "windows-x64",
            "linux-x64" => "linux-x64",
            "linux-musl-x64" => "linux-x64-musl",
            "osx-arm64" => "macos-arm64",
            "osx-x64" => "macos-x64",
            _ => null
        };
    }

    public static string AssetName(string version, string system)
    {
        return $"solventius-harness-{version}-{system}.zip";
    }

    public static string? FindHash(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].Trim().TrimStart('*') == fileName)
            {
                return parts[0].ToLowerInvariant();
            }
        }
        return null;
    }

    public static (int Major, int Minor, int Patch, string? Pre)? ParseVersion(string text)
    {
        string version = text.Trim().TrimStart('v');
        int plus = version.IndexOf('+');
        if (plus >= 0)
        {
            version = version[..plus];
        }
        var split = version.Split('-', 2);
        var numbers = split[0].Split('.');
        if (numbers.Length != 3 || !int.TryParse(numbers[0], out int major) || !int.TryParse(numbers[1], out int minor) || !int.TryParse(numbers[2], out int patch))
        {
            return null;
        }
        return (major, minor, patch, split.Length == 2 ? split[1] : null);
    }

    public static int CompareVersions(string left, string right)
    {
        var a = ParseVersion(left) ?? throw new ArgumentException($"Not a version: {left}", nameof(left));
        var b = ParseVersion(right) ?? throw new ArgumentException($"Not a version: {right}", nameof(right));
        int core = (a.Major, a.Minor, a.Patch).CompareTo((b.Major, b.Minor, b.Patch));
        if (core != 0)
        {
            return core;
        }
        if (a.Pre is null || b.Pre is null)
        {
            return (a.Pre is null).CompareTo(b.Pre is null);
        }
        var leftParts = a.Pre.Split('.');
        var rightParts = b.Pre.Split('.');
        for (int i = 0; i < Math.Min(leftParts.Length, rightParts.Length); i++)
        {
            bool leftNumber = int.TryParse(leftParts[i], out int l);
            bool rightNumber = int.TryParse(rightParts[i], out int r);
            int result = leftNumber && rightNumber ? l.CompareTo(r)
                : leftNumber ? -1
                : rightNumber ? 1
                : string.CompareOrdinal(leftParts[i], rightParts[i]);
            if (result != 0)
            {
                return Math.Sign(result);
            }
        }
        return leftParts.Length.CompareTo(rightParts.Length);
    }

    private static async Task<string> HashOfAsync(string path, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
    }

    private static bool CanWriteFolder(string folder)
    {
        try
        {
            string probe = Path.Combine(folder, ".solv-update-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
