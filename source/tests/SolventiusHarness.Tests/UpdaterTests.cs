using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class UpdaterTests : IDisposable
{
    private const string ReleaseUrl = "https://api.test/releases/latest";
    private const string ListUrl = "https://api.test/releases?per_page=30";
    private const string ZipUrl = "https://api.test/assets/1";
    private const string SumsUrl = "https://api.test/assets/2";
    private const string AssetName = "solventius-harness-1.2.0-windows-x64.zip";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"solv-update-{Guid.NewGuid():N}");
    private readonly FakeGitHub _github = new();
    private readonly StringWriter _output = new();

    private string ExePath => Path.Combine(_folder, "solv.exe");
    private string CacheFolder => Path.Combine(_folder, ".solv", "cache");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public UpdaterTests()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(ExePath, "old binary");
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private Updater NewUpdater(string localVersion = "1.1.0+abc1234", bool isWindows = true)
    {
        return new Updater
        {
            ExePath = ExePath,
            RuntimeId = "win-x64",
            LocalVersion = localVersion,
            CacheFolder = CacheFolder,
            LatestReleaseUrl = ReleaseUrl,
            ReleasesUrl = ListUrl,
            IsWindows = isWindows,
            Handler = _github,
            UserPath = new UserPath
            {
                IsWindows = true,
                ReadWindowsUserPath = () => _userPath,
                ReadWindowsMachinePath = () => @"C:\Windows",
                WriteWindowsUserPath = value => _userPath = value
            }
        };
    }

    private string? _userPath = @"C:\tools";

    private static byte[] ReleaseZip(string binaryName = "solv.exe", string content = "new binary")
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            using var writer = new StreamWriter(archive.CreateEntry($"solventius-harness-1.2.0-windows-x64/{binaryName}").Open());
            writer.Write(content);
        }
        return memory.ToArray();
    }

    private void PublishRelease(string tag = "v1.2.0", byte[]? zip = null, string? sums = null, string assetName = AssetName)
    {
        zip ??= ReleaseZip();
        sums ??= $"{Convert.ToHexStringLower(SHA256.HashData(zip))}  {AssetName}\n";
        _github.Responses[ReleaseUrl] = () => Ok(
            $$"""{"tag_name":"{{tag}}","assets":[{"name":"{{assetName}}","url":"{{ZipUrl}}","browser_download_url":"https://github.test/release.zip"},{"name":"SHA256SUMS","url":"{{SumsUrl}}","browser_download_url":"https://github.test/SHA256SUMS"}]}""");
        _github.Responses[ZipUrl] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        _github.Responses[SumsUrl] = () => Ok(sums);
    }

    private static HttpResponseMessage Ok(string body)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };
    }

    [Fact]
    public async Task Downloads_use_the_api_address_not_the_website()
    {
        PublishRelease();

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(0, code);
        Assert.Contains(ZipUrl, _github.Requested);
        Assert.Contains(SumsUrl, _github.Requested);
        Assert.DoesNotContain(_github.Requested, u => u.StartsWith("https://github.test/"));
    }

    [Fact]
    public async Task Website_address_is_used_when_the_release_has_no_api_address()
    {
        var zip = ReleaseZip();
        string sums = $"{Convert.ToHexStringLower(SHA256.HashData(zip))}  {AssetName}\n";
        _github.Responses[ReleaseUrl] = () => Ok(
            $$"""{"tag_name":"v1.2.0","assets":[{"name":"{{AssetName}}","browser_download_url":"https://github.test/release.zip"},{"name":"SHA256SUMS","browser_download_url":"https://github.test/SHA256SUMS"}]}""");
        _github.Responses["https://github.test/release.zip"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        _github.Responses["https://github.test/SHA256SUMS"] = () => Ok(sums);

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(0, code);
        Assert.Equal("new binary", File.ReadAllText(ExePath));
    }

    [Fact]
    public async Task Same_version_says_up_to_date_and_downloads_nothing()
    {
        PublishRelease(tag: "v1.1.0");

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(0, code);
        Assert.Contains("Solv is up-to-date", _output.ToString());
        Assert.DoesNotContain(ZipUrl, _github.Requested);
        Assert.Equal("old binary", File.ReadAllText(ExePath));
    }

    [Fact]
    public async Task Newer_local_dev_build_is_not_downgraded()
    {
        PublishRelease(tag: "v1.2.0");

        int code = await NewUpdater("1.2.1-dev.4+abc1234").UpdateAsync(_output, Ct);

        Assert.Equal(0, code);
        Assert.Contains("Solv is up-to-date", _output.ToString());
        Assert.Equal("old binary", File.ReadAllText(ExePath));
    }

    [Fact]
    public async Task Newer_release_replaces_the_exe_keeps_the_old_one_aside_and_cleans_the_cache()
    {
        PublishRelease();

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(0, code);
        Assert.Equal("new binary", File.ReadAllText(ExePath));
        Assert.Equal("old binary", File.ReadAllText(ExePath + Updater.OldSuffix));
        Assert.False(File.Exists(ExePath + Updater.NewSuffix));
        Assert.False(Directory.Exists(CacheFolder));
        Assert.Contains("1.2.0", _output.ToString());
    }

    [Fact]
    public async Task A_locked_old_binary_does_not_block_the_update()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "an open file can be deleted on Unix");
        PublishRelease();
        File.WriteAllText(ExePath + Updater.OldSuffix, "still running");

        int code;
        using (new FileStream(ExePath + Updater.OldSuffix, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            code = await NewUpdater().UpdateAsync(_output, Ct);
        }

        Assert.Equal(0, code);
        Assert.Equal("new binary", File.ReadAllText(ExePath));
        Assert.Equal("still running", File.ReadAllText(ExePath + Updater.OldSuffix));
        var aside = Directory.GetFiles(_folder, Path.GetFileName(ExePath) + ".*" + Updater.OldSuffix)
            .Single(p => p != ExePath + Updater.OldSuffix);
        Assert.Equal("old binary", File.ReadAllText(aside));
    }

    [Fact]
    public void Old_binaries_are_removed_at_start_and_others_are_kept()
    {
        File.WriteAllText(ExePath + Updater.OldSuffix, "a");
        File.WriteAllText(ExePath + ".20261121153000123" + Updater.OldSuffix, "b");
        var other = Path.Combine(_folder, "notes.old");
        File.WriteAllText(other, "c");

        Updater.RemoveOldBinaries(ExePath);

        Assert.True(File.Exists(ExePath));
        Assert.Empty(Directory.GetFiles(_folder, Path.GetFileName(ExePath) + "*" + Updater.OldSuffix));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task Successful_update_adds_the_exe_folder_to_the_path_when_missing()
    {
        PublishRelease();

        await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal($@"C:\tools;{_folder}", _userPath);
        Assert.Contains($"Added {_folder} to your PATH", _output.ToString());
    }

    [Fact]
    public async Task Successful_update_leaves_the_path_alone_when_the_folder_is_on_it()
    {
        PublishRelease();
        _userPath = $@"C:\tools;{_folder}\";

        await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal($@"C:\tools;{_folder}\", _userPath);
        Assert.DoesNotContain("PATH", _output.ToString());
    }

    [Fact]
    public async Task Failed_update_does_not_touch_the_path()
    {
        PublishRelease(sums: $"{new string('0', 64)}  {AssetName}\n");

        await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(@"C:\tools", _userPath);
    }

    [Fact]
    public async Task Unix_replace_moves_the_new_file_over_the_old_one()
    {
        PublishRelease(zip: ReleaseZip("solv"));
        File.Move(ExePath, Path.Combine(_folder, "solv"));
        var updater = NewUpdater(isWindows: false);
        updater.ExePath = Path.Combine(_folder, "solv");

        int code = await updater.UpdateAsync(_output, Ct);

        Assert.Equal(0, code);
        Assert.Equal("new binary", File.ReadAllText(updater.ExePath));
        Assert.False(File.Exists(updater.ExePath + Updater.OldSuffix));
    }

    [Fact]
    public async Task A_valid_cached_download_is_reused()
    {
        var zip = ReleaseZip();
        PublishRelease(zip: zip);
        Directory.CreateDirectory(CacheFolder);
        File.WriteAllBytes(Path.Combine(CacheFolder, AssetName), zip);
        _github.Responses.Remove(ZipUrl);

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(0, code);
        Assert.DoesNotContain(ZipUrl, _github.Requested);
        Assert.Equal("new binary", File.ReadAllText(ExePath));
    }

    [Fact]
    public async Task A_damaged_cached_download_is_downloaded_again()
    {
        PublishRelease();
        Directory.CreateDirectory(CacheFolder);
        File.WriteAllText(Path.Combine(CacheFolder, AssetName), "half a zip");

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(0, code);
        Assert.Contains(ZipUrl, _github.Requested);
        Assert.Equal("new binary", File.ReadAllText(ExePath));
    }

    [Fact]
    public async Task Hash_mismatch_stops_the_update_and_keeps_nothing()
    {
        PublishRelease(sums: $"{new string('0', 64)}  {AssetName}\n");

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains("damaged", _output.ToString());
        Assert.Equal("old binary", File.ReadAllText(ExePath));
        Assert.Empty(Directory.GetFiles(CacheFolder));
    }

    [Fact]
    public async Task Locked_exe_gives_the_write_protection_message_and_keeps_the_download()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows blocks a rename of an open file.");
        PublishRelease();

        int code;
        using (File.Open(ExePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            code = await NewUpdater().UpdateAsync(_output, Ct);
        }

        Assert.Equal(1, code);
        Assert.Contains(Updater.WriteProtected, _output.ToString());
        Assert.Equal("old binary", File.ReadAllText(ExePath));
        Assert.False(File.Exists(ExePath + Updater.NewSuffix));
        Assert.True(File.Exists(Path.Combine(CacheFolder, AssetName)));
    }

    [Fact]
    public async Task Missing_asset_for_this_system_is_an_error()
    {
        PublishRelease(assetName: "solventius-harness-1.2.0-linux-x64.zip");

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains("no download for windows-x64", _output.ToString());
    }

    [Fact]
    public async Task Zip_without_the_binary_is_an_error()
    {
        PublishRelease(zip: ReleaseZip("README.md"));

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains("has no solv.exe", _output.ToString());
        Assert.Equal("old binary", File.ReadAllText(ExePath));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "limits the number of requests")]
    [InlineData(HttpStatusCode.TooManyRequests, "limits the number of requests")]
    [InlineData(HttpStatusCode.NotFound, "no release found")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    public async Task GitHub_errors_give_a_message(HttpStatusCode status, string expected)
    {
        _github.Responses[ReleaseUrl] = () => new HttpResponseMessage(status);

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains(expected, _output.ToString());
    }

    [Fact]
    public async Task Failed_checksum_download_names_the_file_and_the_status()
    {
        PublishRelease();
        _github.Responses[SumsUrl] = () => new HttpResponseMessage(HttpStatusCode.GatewayTimeout);

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains("the download of SHA256SUMS failed (504 Gateway Timeout)", _output.ToString());
        Assert.DoesNotContain("cannot reach GitHub", _output.ToString());
    }

    [Fact]
    public async Task Failed_zip_download_names_the_file_and_the_status()
    {
        PublishRelease();
        _github.Responses[ZipUrl] = () => new HttpResponseMessage(HttpStatusCode.GatewayTimeout);

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains($"the download of {AssetName} failed (504", _output.ToString());
        Assert.Equal("old binary", File.ReadAllText(ExePath));
    }

    [Fact]
    public async Task Download_that_breaks_off_says_so_and_leaves_no_part_file()
    {
        PublishRelease();
        _github.Responses[ZipUrl] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) };

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains($"the download of {AssetName} failed", _output.ToString());
        Assert.DoesNotContain("cannot reach GitHub", _output.ToString());
        Assert.Empty(Directory.GetFiles(CacheFolder));
        Assert.Equal("old binary", File.ReadAllText(ExePath));
    }

    private sealed class BrokenStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Offline_gives_a_message()
    {
        _github.Responses[ReleaseUrl] = () => throw new HttpRequestException("No such host is known.");

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains("cannot reach GitHub", _output.ToString());
    }

    [Fact]
    public async Task Running_through_dotnet_is_refused()
    {
        var updater = NewUpdater();
        updater.ExePath = Path.Combine(_folder, "dotnet.exe");

        int code = await updater.UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains("not through dotnet", _output.ToString());
        Assert.Empty(_github.Requested);
    }

    [Fact]
    public async Task Development_build_with_solv_dll_beside_the_exe_is_refused()
    {
        File.WriteAllText(Path.Combine(_folder, "solv.dll"), "managed code");

        int code = await NewUpdater().UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains("development build", _output.ToString());
        Assert.Empty(_github.Requested);
        Assert.Equal("old binary", File.ReadAllText(ExePath));
    }

    [Fact]
    public async Task Unknown_system_is_refused()
    {
        var updater = NewUpdater();
        updater.RuntimeId = "linux-arm64";

        int code = await updater.UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains("linux-arm64", _output.ToString());
    }

    [Fact]
    public async Task Unknown_local_version_is_refused()
    {
        int code = await NewUpdater("unknown").UpdateAsync(_output, Ct);

        Assert.Equal(1, code);
        Assert.Contains("not known", _output.ToString());
    }

    private string CheckFile => Path.Combine(_folder, ".solv", "update-check.json");

    private Updater Checker(string localVersion = "1.1.0+abc1234", string today = "2026-11-08")
    {
        var updater = NewUpdater(localVersion);
        updater.CheckFile = CheckFile;
        updater.Today = () => DateOnly.Parse(today);
        return updater;
    }

    [Fact]
    public async Task Check_returns_the_newer_version_and_counts_the_check()
    {
        PublishRelease();

        string? newer = await Checker().CheckForUpdateAsync(Ct);

        Assert.Equal("1.2.0", newer);
        string state = File.ReadAllText(CheckFile);
        Assert.Contains("\"count\":1", state);
        Assert.Contains("\"latest_version\":\"1.2.0\"", state);
        Assert.DoesNotContain(ZipUrl, _github.Requested);
    }

    [Fact]
    public async Task Check_returns_nothing_when_up_to_date()
    {
        PublishRelease(tag: "v1.1.0");

        Assert.Null(await Checker().CheckForUpdateAsync(Ct));
    }

    [Fact]
    public async Task Check_stops_asking_GitHub_after_the_daily_limit_but_still_reports_the_last_answer()
    {
        PublishRelease();
        for (int i = 0; i < Updater.MaxChecksPerDay; i++)
        {
            await Checker().CheckForUpdateAsync(Ct);
        }
        _github.Requested.Clear();

        string? newer = await Checker().CheckForUpdateAsync(Ct);

        Assert.Empty(_github.Requested);
        Assert.Equal("1.2.0", newer);
    }

    [Fact]
    public async Task Check_counter_resets_when_the_day_changes()
    {
        PublishRelease();
        for (int i = 0; i < Updater.MaxChecksPerDay; i++)
        {
            await Checker().CheckForUpdateAsync(Ct);
        }
        _github.Requested.Clear();

        await Checker(today: "2026-11-09").CheckForUpdateAsync(Ct);

        Assert.Single(_github.Requested);
        Assert.Contains("\"count\":1", File.ReadAllText(CheckFile));
    }

    [Fact]
    public async Task Check_is_silent_when_offline_and_still_counts()
    {
        _github.Responses[ReleaseUrl] = () => throw new HttpRequestException("No such host is known.");

        Assert.Null(await Checker().CheckForUpdateAsync(Ct));
        Assert.Contains("\"count\":1", File.ReadAllText(CheckFile));
    }

    [Fact]
    public async Task Check_is_silent_when_GitHub_refuses()
    {
        _github.Responses[ReleaseUrl] = () => new HttpResponseMessage(HttpStatusCode.Forbidden);

        Assert.Null(await Checker().CheckForUpdateAsync(Ct));
    }

    [Fact]
    public async Task Check_ignores_a_damaged_state_file()
    {
        PublishRelease();
        Directory.CreateDirectory(Path.GetDirectoryName(CheckFile)!);
        File.WriteAllText(CheckFile, "{ broken");

        Assert.Equal("1.2.0", await Checker().CheckForUpdateAsync(Ct));
        Assert.Contains("\"count\":1", File.ReadAllText(CheckFile));
    }

    [Fact]
    public async Task Check_is_skipped_for_a_development_build()
    {
        PublishRelease();
        File.WriteAllText(Path.Combine(_folder, "solv.dll"), "managed code");

        Assert.Null(await Checker().CheckForUpdateAsync(Ct));
        Assert.Empty(_github.Requested);
        Assert.False(File.Exists(CheckFile));
    }

    [Theory]
    [InlineData("1.2.0", "1.1.9", 1)]
    [InlineData("1.2.0", "1.2.0+abc", 0)]
    [InlineData("v1.2.0", "1.2.0", 0)]
    [InlineData("1.2.0", "1.2.0-dev.5+abc", 1)]
    [InlineData("1.2.1-dev.5", "1.2.0", 1)]
    [InlineData("1.2.1-dev.10", "1.2.1-dev.9", 1)]
    [InlineData("1.2.0-dirty", "1.2.0", -1)]
    [InlineData("0.10.0", "0.9.9", 1)]
    public void Versions_compare_as_semver(string left, string right, int expected)
    {
        Assert.Equal(expected, Math.Sign(Updater.CompareVersions(left, right)));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("1.2")]
    [InlineData("")]
    [InlineData("1.x.0")]
    public void Invalid_versions_do_not_parse(string text)
    {
        Assert.Null(Updater.ParseVersion(text));
    }

    [Theory]
    [InlineData("win-x64", "windows-x64")]
    [InlineData("linux-x64", "linux-x64")]
    [InlineData("linux-musl-x64", "linux-x64-musl")]
    [InlineData("osx-arm64", "macos-arm64")]
    [InlineData("osx-x64", "macos-x64")]
    [InlineData("win-arm64", null)]
    public void Runtime_ids_map_to_release_system_names(string runtimeId, string? expected)
    {
        Assert.Equal(expected, Updater.SystemName(runtimeId));
    }

    [Fact]
    public void Hash_is_found_by_file_name()
    {
        string sums = "AAAA  solventius-harness-1.2.0-linux-x64.zip\nbbbb  solventius-harness-1.2.0-windows-x64.zip\n";

        Assert.Equal("aaaa", Updater.FindHash(sums, "solventius-harness-1.2.0-linux-x64.zip"));
        Assert.Equal("bbbb", Updater.FindHash(sums, "solventius-harness-1.2.0-windows-x64.zip"));
        Assert.Null(Updater.FindHash(sums, "solventius-harness-1.2.0-macos-x64.zip"));
    }

    private static string ReleaseJson(string tag, bool prerelease = false, bool draft = false, string? assetName = null)
    {
        assetName ??= $"solventius-harness-{tag.TrimStart('v')}-windows-x64.zip";
        return $$"""{"tag_name":"{{tag}}","prerelease":{{(prerelease ? "true" : "false")}},"draft":{{(draft ? "true" : "false")}},"assets":[{"name":"{{assetName}}","url":"{{ZipUrl}}"},{"name":"SHA256SUMS","url":"{{SumsUrl}}"}]}""";
    }

    private void PublishList(string newestTag, params string[] releases)
    {
        var zip = ReleaseZip(content: "nightly binary");
        string assetName = $"solventius-harness-{newestTag.TrimStart('v')}-windows-x64.zip";
        _github.Responses[ListUrl] = () => Ok($"[{string.Join(",", releases)}]");
        _github.Responses[ZipUrl] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        _github.Responses[SumsUrl] = () => Ok($"{Convert.ToHexStringLower(SHA256.HashData(zip))}  {assetName}\n");
    }

    [Fact]
    public async Task Nightly_installs_the_newest_pre_release()
    {
        PublishList("v1.2.0-dev.7", ReleaseJson("v1.1.0"), ReleaseJson("v1.2.0-dev.7", prerelease: true), ReleaseJson("v1.2.0-dev.12", draft: true));

        int code = await NewUpdater().UpdateAsync(_output, Ct, nightly: true);

        Assert.Equal(0, code);
        Assert.Equal("nightly binary", File.ReadAllText(ExePath));
        Assert.Contains(ListUrl, _github.Requested);
        Assert.DoesNotContain(ReleaseUrl, _github.Requested);
        Assert.Contains("Solv updated from 1.1.0+abc1234 to 1.2.0-dev.7. Start solv again to use the new version.", _output.ToString());
    }

    [Fact]
    public async Task The_success_line_ends_with_the_restart_hint()
    {
        PublishList("v1.2.0-dev.7", ReleaseJson("v1.2.0-dev.7", prerelease: true));
        var updater = NewUpdater();
        updater.RestartHint = "Type /restart to use the new version.";

        await updater.UpdateAsync(_output, Ct, nightly: true);

        Assert.Contains("to 1.2.0-dev.7. Type /restart to use the new version.", _output.ToString());
    }

    [Fact]
    public async Task Nightly_takes_a_newer_stable_release_over_an_older_pre_release()
    {
        PublishList("v1.2.0", ReleaseJson("v1.2.0-dev.9", prerelease: true), ReleaseJson("v1.2.0"));

        int code = await NewUpdater("1.2.0-dev.9+abc1234").UpdateAsync(_output, Ct, nightly: true);

        Assert.Equal(0, code);
        Assert.Contains("to 1.2.0", _output.ToString());
        Assert.Equal("nightly binary", File.ReadAllText(ExePath));
    }

    [Fact]
    public async Task Nightly_on_the_newest_build_is_up_to_date()
    {
        PublishList("v1.2.0-dev.9", ReleaseJson("v1.2.0-dev.9", prerelease: true), ReleaseJson("v1.1.0"));

        int code = await NewUpdater("1.2.0-dev.9+abc1234").UpdateAsync(_output, Ct, nightly: true);

        Assert.Equal(0, code);
        Assert.Contains("Solv is up-to-date", _output.ToString());
        Assert.Equal("old binary", File.ReadAllText(ExePath));
    }

    [Fact]
    public async Task The_normal_update_never_asks_for_the_release_list()
    {
        PublishRelease(tag: "v1.1.0");

        await NewUpdater().UpdateAsync(_output, Ct);

        Assert.DoesNotContain(ListUrl, _github.Requested);
    }

    [Theory]
    [InlineData("1.2.0-dev.10", "1.2.0-dev.9", "1.1.0")]
    [InlineData("1.2.0", "1.2.0-dev.30", "1.2.0")]
    public void Newest_compares_dev_numbers_as_numbers_and_skips_drafts(string expected, params string[] versions)
    {
        var releases = versions.Select(v => new GitHubRelease { TagName = $"v{v}", Prerelease = v.Contains('-') })
            .Append(new GitHubRelease { TagName = "v9.9.9", Draft = true })
            .Append(new GitHubRelease { TagName = "nightly" })
            .Prepend(new GitHubRelease { TagName = $"v{expected}" });

        Assert.Equal($"v{expected}", Updater.Newest(releases)?.TagName);
    }

    [Fact]
    public void Newest_of_nothing_is_null()
    {
        Assert.Null(Updater.Newest([]));
        Assert.Null(Updater.Newest(null));
    }

    private sealed class FakeGitHub : HttpMessageHandler
    {
        public Dictionary<string, Func<HttpResponseMessage>> Responses { get; } = [];
        public List<string> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            Requested.Add(url);
            if (url.StartsWith("https://api.test/assets/"))
            {
                Assert.Contains("application/octet-stream", request.Headers.Accept.ToString());
            }
            Assert.False(string.IsNullOrEmpty(request.Headers.UserAgent.ToString()));
            return Task.FromResult(Responses.TryGetValue(url, out var respond) ? respond() : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
