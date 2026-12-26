using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InputSplit.Core;

namespace InputSplit.Tests;

internal static class NewFeatureTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("Product metadata comes from product.json", ProductMetadata);
        runner.Add("UpdateService compares versions like semver", CompareVersions);
        runner.AddAsync("UpdateService checks, downloads, verifies and installs", UpdateCheckAndDownload);
        runner.AddAsync("UpdateService reports check and checksum failures", UpdateFailures);
        runner.AddAsync("Backup round-trip, import merge and invalid files", BackupRoundTrip);
        runner.Add("IssueReport redacts, builds JSON and prefills the issue URL", IssueReportBehavior);
        runner.Add("InputTools detects running tools in order", InputToolDetection);
        runner.Add("UpdateInstaller verifies digests, extracts and writes a quoted script", InstallerHelpers);
    }

    private static JsonElement ProductJson()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (; directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "product.json");
            if (!File.Exists(candidate)) continue;
            using var document = JsonDocument.Parse(File.ReadAllText(candidate));
            return document.RootElement.Clone();
        }
        throw new InvalidOperationException("product.json was not found above the test output folder");
    }

    private static void ProductMetadata(TestContext t)
    {
        var product = ProductJson();
        var name = product.GetProperty("name").GetString()!;
        var id = product.GetProperty("id").GetString()!;
        var repository = product.GetProperty("repository").GetString()!;
        var owner = repository.Split('/')[0];
        var repositoryUrl = $"https://github.com/{repository}";
        var runtime = product.GetProperty("runtime").GetString()!;
        var asset = $"{name}-Desktop-0.2.0-{runtime}.zip";

        t.Eq(ProductInfo.Name, name, "assembly product name");
        t.Eq(ProductInfo.Id, id, "product id");
        t.Eq(ProductInfo.Repository, repository, "repository");
        t.Eq(ProductInfo.RepositoryUrl, repositoryUrl, "repository URL");
        t.Eq(ProductInfo.IssuesUrl, $"{repositoryUrl}/issues", "issues URL");
        t.Eq(ProductInfo.LatestReleaseUrl, $"{repositoryUrl}/releases/latest", "latest release URL");
        t.Eq(ProductInfo.ReleasesApiUrl, $"https://api.github.com/repos/{repository}/releases/latest", "releases API URL");
        t.Eq(ProductInfo.License, product.GetProperty("license").GetString(), "license");
        t.Eq(ProductInfo.EmergencyHotkey, product.GetProperty("defaultEmergencyHotkey").GetString(), "default hotkey");
        t.Eq(ProductInfo.InstallDirName, product.GetProperty("installDirName").GetString(), "install dir name");
        t.Eq(ProductInfo.UninstallGuid, product.GetProperty("uninstallGuid").GetString(), "uninstall GUID");
        t.Eq(ProductInfo.DesktopRuntime, runtime, "desktop runtime");
        t.Eq(ProductInfo.AppUserModelId, $"io.github.{owner.ToLowerInvariant()}.{id.ToLowerInvariant()}", "AUMID");
        t.Eq(ProductInfo.AppExeName, $"{name}.exe", "app executable name");
        t.Eq(ProductInfo.HelperExeName, product.GetProperty("helperExe").GetString(), "helper executable name");
        t.Eq(ProductInfo.PadExeName, product.GetProperty("padExe").GetString(), "pad executable name");
        t.Eq(ProductInfo.HookDll64Name, product.GetProperty("hookDll64").GetString(), "64-bit hook DLL name");
        t.Eq(ProductInfo.HookDll32Name, product.GetProperty("hookDll32").GetString(), "32-bit hook DLL name");
        t.Eq(NativePaths.HelperExeName, ProductInfo.HelperExeName, "NativePaths helper name");
        t.Eq(NativePaths.PadExeName, ProductInfo.PadExeName, "NativePaths pad name");
        t.Eq(NativePaths.HookDll64Name, ProductInfo.HookDll64Name, "NativePaths 64-bit hook name");
        t.Eq(NativePaths.HookDll32Name, ProductInfo.HookDll32Name, "NativePaths 32-bit hook name");
        t.Eq(ProductInfo.Version, NativePaths.AppVersion, "assembly version matches NativePaths");
        t.Eq(ProductInfo.UpdateAssetName("0.2.0"), asset, "asset name");
        t.Eq(ProductInfo.UpdateChecksumName("0.2.0"), asset + ".sha256", "checksum asset name");
    }

    private static void CompareVersions(TestContext t)
    {
        t.Check(UpdateService.CompareVersions("0.10.0", "0.9.3") > 0, "numeric comparison");
        t.Check(UpdateService.CompareVersions("1.0.0", "1.0.0") == 0, "equal versions");
        t.Check(UpdateService.CompareVersions("v0.2.0", "0.1.9") > 0, "leading v ignored");
        t.Check(UpdateService.CompareVersions("1.0.0-rc.1", "1.0.0") < 0, "prerelease ranks lower");
        t.Check(UpdateService.CompareVersions("1.0.0-rc.2", "1.0.0-rc.1") > 0, "prerelease numeric order");
        t.Check(UpdateService.CompareVersions("1.0.0-alpha", "1.0.0-beta") < 0, "prerelease labels");
    }

    private sealed class MockHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri?.ToString() ?? "");
            var response = respond(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }

    private static HttpResponseMessage Text(string text, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string ReleaseJson(string tag, string version, params (string Name, string Url, long Size)[] assets)
    {
        var assetArray = new JsonArray();
        foreach (var asset in assets)
        {
            assetArray.Add(new JsonObject
            {
                ["name"] = asset.Name,
                ["browser_download_url"] = asset.Url,
                ["size"] = asset.Size,
            });
        }
        var root = new JsonObject
        {
            ["tag_name"] = tag,
            ["html_url"] = $"{ProductInfo.RepositoryUrl}/releases/tag/{tag}",
            ["draft"] = false,
            ["prerelease"] = false,
            ["assets"] = assetArray,
        };
        return root.ToJsonString();
    }

    private static async Task UpdateCheckAndDownload(TestContext t)
    {
        var dir = t.TempDir();
        var bytes = Encoding.UTF8.GetBytes("fake zip package");
        var hash = Sha(bytes);
        var assetName = ProductInfo.UpdateAssetName("0.2.0");
        var assetUrl = $"https://example.invalid/{assetName}";
        var sumUrl = assetUrl + ".sha256";
        var handler = new MockHandler(request =>
        {
            var url = request.RequestUri?.ToString() ?? "";
            if (url == ProductInfo.ReleasesApiUrl)
                return Text(ReleaseJson("v0.2.0", "0.2.0", (assetName, assetUrl, bytes.Length), (assetName + ".sha256", sumUrl, hash.Length + assetName.Length + 2)));
            if (url == assetUrl) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            if (url == sumUrl) return Text($"{hash}  {assetName}\n");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        string? appliedPath = null;
        string? appliedVersion = null;
        using var service = new UpdateService("0.1.0", canInstall: true, http: new HttpClient(handler), downloadDir: Path.Combine(dir, "updates"), applyUpdate: (path, version) =>
        {
            appliedPath = path;
            appliedVersion = version;
            return Task.CompletedTask;
        });

        var state = await service.CheckAsync();
        t.Eq(state.Status, UpdateStatus.Ready, "downloaded update is ready");
        t.Eq(state.LatestVersion, "0.2.0", "latest version recorded");
        t.Eq(state.ReleaseUrl, $"{ProductInfo.RepositoryUrl}/releases/tag/v0.2.0", "release page recorded");
        t.Eq(state.ErrorReason, null, "no error reason");
        var path = service.ReadyInstallerPath;
        t.Check(path is not null && File.Exists(path), "package was saved");
        t.Eq(service.ReadyInstallerDigest, hash, "digest recorded");
        if (path is not null) t.Eq(File.ReadAllText(path), "fake zip package", "package content written");
        t.Check(handler.Requests.Contains(ProductInfo.ReleasesApiUrl), "release API requested");
        t.Check(handler.Requests.Contains(assetUrl), "asset URL requested");
        t.Check(handler.Requests.Contains(sumUrl), "checksum URL requested");
        t.Eq(service.ReadyInstallerPath, path, "ready path stable");

        await service.InstallAsync();
        t.Eq(appliedPath, path, "install callback got the verified package");
        t.Eq(appliedVersion, "0.2.0", "install callback got the version");
        t.Eq(service.State.Status, UpdateStatus.Installing, "state while installing");

        // Up-to-date check clears cached downloads.
        var upToDate = new MockHandler(_ => Text(ReleaseJson("v0.1.0", "0.1.0")));
        using var newer = new UpdateService("0.1.0", canInstall: true, http: new HttpClient(upToDate), downloadDir: Path.Combine(dir, "updates"));
        var current = await newer.CheckAsync();
        t.Eq(current.Status, UpdateStatus.UpToDate, "same version is up to date");
        t.Eq(newer.ReadyInstallerPath, null, "no ready package when up to date");

        // Dev build: finds the update, does not download or install.
        var devHandler = new MockHandler(request =>
        {
            var url = request.RequestUri?.ToString() ?? "";
            return url == ProductInfo.ReleasesApiUrl
                ? Text(ReleaseJson("v0.3.0", "0.3.0", (ProductInfo.UpdateAssetName("0.3.0"), "https://example.invalid/pkg.zip", 1)))
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var dev = new UpdateService("0.1.0", canInstall: false, http: new HttpClient(devHandler), downloadDir: Path.Combine(dir, "dev-updates"));
        var devState = await dev.CheckAsync();
        t.Eq(devState.Status, UpdateStatus.Available, "dev build only reports availability");
        t.Check(!devHandler.Requests.Any(url => url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)), "dev build does not download the package");
        t.Check(devState.CanInstall == false, "canInstall reflected in state");
    }

    private static async Task UpdateFailures(TestContext t)
    {
        var dir = t.TempDir();
        var assetName = ProductInfo.UpdateAssetName("0.2.0");
        const string assetUrl = "https://example.invalid/pkg.zip";
        const string sumUrl = "https://example.invalid/pkg.zip.sha256";
        var bytes = Encoding.UTF8.GetBytes("payload");
        var goodHash = Sha(bytes);

        // Bad checksum keeps the state Available and never marks the package ready.
        var badSum = new MockHandler(request =>
        {
            var url = request.RequestUri?.ToString() ?? "";
            if (url == ProductInfo.ReleasesApiUrl)
                return Text(ReleaseJson("v0.2.0", "0.2.0", (assetName, assetUrl, bytes.Length), (assetName + ".sha256", sumUrl, 70)));
            if (url == assetUrl) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            if (url == sumUrl) return Text(new string('0', 64) + "  " + assetName);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using (var service = new UpdateService("0.1.0", canInstall: true, http: new HttpClient(badSum), downloadDir: Path.Combine(dir, "bad")))
        {
            var state = await service.CheckAsync();
            t.Eq(state.Status, UpdateStatus.Available, "checksum mismatch leaves the update available");
            t.Eq(service.ReadyInstallerPath, null, "no ready package after checksum mismatch");
            t.Check(badSum.Requests.Contains(sumUrl), "checksum was fetched");
        }

        // Missing checksum asset is also not ready.
        var noSum = new MockHandler(request =>
        {
            var url = request.RequestUri?.ToString() ?? "";
            if (url == ProductInfo.ReleasesApiUrl)
                return Text(ReleaseJson("v0.2.0", "0.2.0", (assetName, assetUrl, bytes.Length)));
            if (url == assetUrl) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using (var service = new UpdateService("0.1.0", canInstall: true, http: new HttpClient(noSum), downloadDir: Path.Combine(dir, "nosum")))
        {
            var state = await service.CheckAsync();
            t.Eq(state.Status, UpdateStatus.Available, "missing checksum leaves the update available");
        }

        // 404 -> unreachable, 403 -> rateLimited.
        foreach (var (code, reason) in new[] { (HttpStatusCode.NotFound, "unreachable"), (HttpStatusCode.Forbidden, "rateLimited"), (HttpStatusCode.InternalServerError, "network") })
        {
            var handler = new MockHandler(_ => new HttpResponseMessage(code));
            using var service = new UpdateService("0.1.0", canInstall: false, http: new HttpClient(handler), downloadDir: Path.Combine(dir, "err"));
            var state = await service.CheckAsync();
            t.Eq(state.Status, UpdateStatus.Error, $"HTTP {(int)code} is an error state");
            t.Eq(state.ErrorReason, reason, $"HTTP {(int)code} error reason");
        }
    }

    private static Task BackupRoundTrip(TestContext t)
    {
        var dir = t.TempDir();
        var profilesStore = new ProfilesStore(Path.Combine(dir, "profiles.json"));
        var playtimeStore = new PlaytimeStore(Path.Combine(dir, "playtime.json"));
        var settingsStore = new SettingsStore(Path.Combine(dir, "settings.json"));
        var settings = settingsStore.Load();
        settings.Theme = "light";
        settings.CloseToTray = false;
        settings.LaunchAtLogin = false; // not in backup whitelist? it is; change later check
        settings.DefaultFeatures.Set(FeatureNames.CursorGuard, false);
        settings.GamepadTuning = new JsonObject { ["leftDeadzone"] = 12, ["remap"] = new JsonObject { ["a"] = "b" } };
        settings.Notifications = false;
        settings.OnboardingCompleted = true;

        var profileA = new ProfileRecord
        {
            Id = "profile-a",
            Name = "Celeste",
            ExeName = "Celeste.exe",
            ExePath = @"D:\Games\Celeste\Celeste.exe",
            ControllerSlot = 1,
            DisplayId = "DISPLAY2",
            DisplayName = "TV",
            MoveWindow = true,
            RestoreOnExit = false,
            Features = new FeatureFlags { ActivationShield = false },
            AutoStart = true,
            CreatedAt = "2026-01-01T00:00:00.000Z",
            UpdatedAt = "2026-01-01T00:00:00.000Z",
            LastUsedAt = "2026-01-02T00:00:00.000Z",
        };
        var backupJson = BackupService.Build(
            [profileA],
            settings,
            new Dictionary<string, PlaytimeRecord>(StringComparer.OrdinalIgnoreCase)
            {
                ["celeste.exe"] = new() { TotalMs = 120_000, Sessions = 2, LastPlayedAt = "2026-01-02T00:00:00.000Z" },
            },
            "0.1.0",
            new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero));

        using var doc = JsonDocument.Parse(backupJson);
        t.Eq(doc.RootElement.GetProperty("format").GetString(), "inputsplit-backup", "backup format literal");
        t.Eq(doc.RootElement.GetProperty("version").GetInt32(), 1, "backup version literal");
        t.Eq(doc.RootElement.GetProperty("exportedAt").GetString(), "2026-12-24T00:00:00.0000000+00:00", "exportedAt recorded");
        t.Eq(doc.RootElement.GetProperty("profiles").GetArrayLength(), 1, "profile serialized");
        t.Check(!doc.RootElement.GetProperty("settings").TryGetProperty("onboardingCompleted", out _), "person settings only");

        var parsed = BackupService.Parse(backupJson);
        t.Eq(parsed.Profiles.Count, 1, "profile parsed");
        t.Eq(parsed.Profiles[0].Features.CursorGuard, true, "feature flags parsed");
        t.Eq(parsed.Profiles[0].Features.ActivationShield, false, "disabled feature parsed");
        t.Check(parsed.Playtime is not null && parsed.Playtime["celeste.exe"].TotalMs == 120_000, "playtime parsed");

        // Seed a same-named profile with different content and an earlier playtime, then import.
        profilesStore.SaveAsync(new ProfileRecord
        {
            Name = "celeste",
            ExeName = "Celeste.exe",
            ControllerSlot = 0,
            Features = new FeatureFlags(),
            CreatedAt = "2025-12-01T00:00:00.000Z",
        }).GetAwaiter().GetResult();
        profilesStore.Load();
        playtimeStore.Load();
        var importSettings = settingsStore.Load();
        importSettings.Theme = "dark";
        importSettings.Notifications = true;
        importSettings.OnboardingCompleted = false;

        var result = BackupService.ImportAsync(parsed, profilesStore, playtimeStore, settingsStore, includeSettings: true).GetAwaiter().GetResult();
        t.Eq(result.Added, 0, "same-named profile updated, not added");
        t.Eq(result.Updated, 1, "same-named profile updated");
        t.Eq(result.Skipped, 0, "nothing skipped");
        var stored = profilesStore.FindByExe("Celeste.exe");
        t.Check(stored is not null && stored.ControllerSlot == 1 && stored.AutoStart, "profile replaced from backup");
        t.Eq(stored?.Id, profilesStore.Profiles[0].Id, "existing id kept");
        t.Eq(settingsStore.Settings.Theme, "light", "theme applied from backup");
        t.Eq(settingsStore.Settings.CloseToTray, false, "closeToTray applied from backup");
        t.Eq(settingsStore.Settings.Notifications, false, "notifications applied from backup");
        t.Eq(settingsStore.Settings.OnboardingCompleted, false, "non-whitelisted setting left untouched");
        t.Eq(settingsStore.Settings.DefaultFeatures.Get(FeatureNames.CursorGuard), false, "default features merged");
        t.Eq(settingsStore.Settings.GamepadTuning?["leftDeadzone"]?.GetValue<int>(), 12, "gamepad tuning applied");
        t.Eq(playtimeStore.Get("celeste.exe")?.TotalMs, 120_000, "playtime imported");

        // Invalid executable skipped, newer profile added.
        var invalidJson = backupJson
            .Replace("Celeste.exe", "run.bat")
            .Replace("\"profile-a\"", "\"new-profile\"")
            .Replace("Celeste", "Bad");
        var invalidDoc = BackupService.Parse(invalidJson);
        var failure = BackupService.ImportAsync(invalidDoc, profilesStore, playtimeStore, settingsStore, includeSettings: false).GetAwaiter().GetResult();
        t.Eq(failure.Skipped, 1, "invalid executable skipped");
        t.Eq(failure.Added, 0, "invalid profile not added");

        // Import into fresh stores adds profiles and playtime.
        var freshProfiles = new ProfilesStore(Path.Combine(dir, "fresh-profiles.json"));
        var freshPlaytime = new PlaytimeStore(Path.Combine(dir, "fresh-playtime.json"));
        var freshSettings = new SettingsStore(Path.Combine(dir, "fresh-settings.json"));
        freshSettings.Load();
        var fresh = BackupService.ImportAsync(parsed, freshProfiles, freshPlaytime, freshSettings, includeSettings: false).GetAwaiter().GetResult();
        t.Eq(fresh.Added, 1, "profile added to fresh store");
        t.Eq(freshPlaytime.Get("celeste.exe")?.Sessions, 2, "playtime added to fresh store");
        t.Eq(freshSettings.Settings.Theme, "dark", "settings untouched without the flag");

        // Parse rejects wrong format/version/malformed JSON.
        t.Throws<BackupFormatException>(() => BackupService.Parse("not json"), "malformed JSON rejected");
        t.Throws<BackupFormatException>(() => BackupService.Parse("{}"), "missing fields rejected");
        t.Throws<BackupFormatException>(() => BackupService.Parse(backupJson.Replace("inputsplit-backup", "other")), "wrong format rejected");
        t.Throws<BackupFormatException>(() => BackupService.Parse(backupJson.Replace("\"version\": 1", "\"version\": 2")), "wrong version rejected");
        t.Check(!BackupService.IsValidExecutable("game.exe", "game.exe"), "relative exe path rejected");
        t.Check(!BackupService.IsValidExecutable("game.exe", @"D:\Games\other.exe"), "mismatched exe name rejected");
        t.Check(BackupService.IsValidExecutable("game.exe", @"D:\Games\game.EXE"), "case-insensitive exe path accepted");
        return Task.CompletedTask;
    }

    private static void IssueReportBehavior(TestContext t)
    {
        var home = @"C:\Users\Tester";
        t.Eq(IssueReport.RedactText(@"Failed at C:\Users\Tester\Games\game.exe", home), "Failed at %USERPROFILE%\\Games\\game.exe", "home path redacted");
        t.Eq(IssueReport.RedactText("Game sound now plays on Speakers (Realtek)", home), "Game sound now plays on (device name hidden)", "audio endpoint redacted");
        t.Eq(IssueReport.RedactText("Game sound is back on Headphones", home), "Game sound is back on (device name hidden)", "audio endpoint redacted past tense");

        var snap = new SessionSnapshot(
            IsolationPhase.Running,
            SessionId: 7,
            new TargetRef(123, 456, "Secret Window Title", "Game.exe", @"C:\Games\Game.exe"),
            2,
            "DISPLAY1",
            DateTimeOffset.Parse("2026-12-24T00:00:00Z"),
            [new FeatureReport(FeatureNames.CursorGuard, "failed", "blocked")],
            [new Finding { Code = "warn1", Message = "Be careful" }],
            ["limitation"],
            null,
            null,
            null,
            null,
            new SessionCounters { XinputReads = 10 },
            ["XInput"],
            true,
            "Secret Audio Device");
        var backend = new BackendState(BackendStatus.Ready, null, "0.1.0", 26100, false, true, "Ctrl+Alt+Shift+Q", true);
        var log = new List<LogEntry>
        {
            new() { Time = DateTimeOffset.Parse("2026-12-24T00:00:00Z"), Level = "info", Source = "app", Message = @"Opened C:\Users\Tester\file.exe" },
            new() { Time = DateTimeOffset.Parse("2026-12-24T00:00:01Z"), Level = "warn", Source = "helper", Message = "Game sound now plays on Speakers" },
        };
        var settings = new JsonObject { ["theme"] = "dark", ["audioDevice"] = "Secret Audio Device" };
        var reportJson = IssueReport.Build("0.1.0", backend, [snap], settings, log, now: DateTimeOffset.Parse("2026-12-24T00:00:02Z"));
        using var doc = JsonDocument.Parse(reportJson);
        var root = doc.RootElement;
        t.Eq(root.GetProperty("app").GetProperty("version").GetString(), "0.1.0", "report app version");
        t.Eq(root.GetProperty("backend").GetProperty("helperVersion").GetString(), "0.1.0", "report helper version");
        var isolation = root.GetProperty("isolation")[0];
        t.Eq(isolation.GetProperty("target").GetProperty("exeName").GetString(), "Game.exe", "only exe name leaves the PC");
        t.Check(!isolation.TryGetProperty("audioDevice", out _), "audio device omitted");
        t.Check(!reportJson.Contains("Secret Window Title", StringComparison.Ordinal), "window title omitted");
        t.Check(!reportJson.Contains("C:\\Users\\Tester", StringComparison.Ordinal), "home path omitted from logs");
        t.Eq(isolation.GetProperty("features")[0].GetProperty("state").GetString(), "failed", "feature state included");

        var fileName = "inputsplit-report-2026-12-24-00-00-00.txt";
        var url = IssueReport.BuildIssueUrl("0.1.0", backend, [snap], fileName, "https://github.com/example/repo");
        t.Check(url.StartsWith("https://github.com/example/repo/issues/new?", StringComparison.Ordinal), "issue URL base");
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
        t.Eq(query["title"], "Problem with Game.exe", "issue title names game exe");
        var body = query["body"] ?? "";
        t.Check(body.Contains("Game.exe", StringComparison.Ordinal), "issue body mentions game");
        t.Check(body.Contains($"{ProductInfo.Name} 0.1.0", StringComparison.Ordinal), "issue body has system line");
        t.Check(body.Contains("Windows build 26100", StringComparison.Ordinal), "issue body has Windows build");
        t.Check(body.Contains("XInput", StringComparison.Ordinal), "issue body lists detected APIs");
        t.Check(body.Contains(fileName, StringComparison.Ordinal), "issue body names report file");
        t.Check(!body.Contains("Secret Audio Device", StringComparison.Ordinal), "issue body omits audio device");

        var folder = t.TempDir();
        var (firstPath, firstFile) = IssueReport.SaveReport("one", DateTimeOffset.Parse("2026-12-24T10:20:30Z"), folder);
        var (secondPath, secondFile) = IssueReport.SaveReport("two", DateTimeOffset.Parse("2026-12-24T10:20:30Z"), folder);
        t.Eq(firstFile, "inputsplit-report-2026-12-24-10-20-30.txt", "report file name");
        t.Eq(secondFile, "inputsplit-report-2026-12-24-10-20-30-1.txt", "second report never overwrites");
        t.Eq(File.ReadAllText(firstPath), "one", "first report content kept");
        t.Eq(File.ReadAllText(secondPath), "two", "second report content written");
    }

    private static void InputToolDetection(TestContext t)
    {
        t.Eq(InputTools.All.Count, 9, "nine known input tools");
        var found = InputTools.FromProcesses(["steam.exe", "DS4Windows.EXE", @"C:\Tools\reWASDEngine.exe", "notepad.exe"]);
        t.Eq(string.Join(",", found.Select(tool => tool.Id)), "steam,ds4windows,rewasd", "matched tools keep catalog order");
        t.Eq(InputTools.FromProcesses(["chrome.exe", "explorer.exe"]).Count, 0, "no match returns empty");
        t.Eq(InputTools.FromProcesses(["steam"]).Single().Id, "steam", "names without .exe accepted");
        t.Eq(InputTools.FromProcesses(["STEAM.EXE", "steam.exe"]).Count, 1, "duplicates collapse");
    }

    private static void InstallerHelpers(TestContext t)
    {
        var dir = t.TempDir();
        var sourceDir = Path.Combine(dir, "pkg");
        Directory.CreateDirectory(sourceDir);
        File.WriteAllText(Path.Combine(sourceDir, "payload.txt"), "hello");
        var zipPath = Path.Combine(dir, "pkg.zip");
        ZipFile.CreateFromDirectory(sourceDir, zipPath);
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zipPath))).ToLowerInvariant();
        t.Check(UpdateInstaller.VerifyDigest(zipPath, hash), "valid digest verified");
        t.Check(!UpdateInstaller.VerifyDigest(zipPath, new string('0', 64)), "wrong digest rejected");
        t.Check(!UpdateInstaller.VerifyDigest(Path.Combine(dir, "missing.zip"), hash), "missing file rejected");

        var staging = UpdateInstaller.Extract(zipPath, "0.2.0");
        t.Check(File.Exists(Path.Combine(staging, "payload.txt")), "zip extracted to staging");
        t.Eq(File.ReadAllText(Path.Combine(staging, "payload.txt")), "hello", "extracted content");

        var installDir = @"C:\Install's Dir";
        var installedExe = Path.Combine(installDir, ProductInfo.AppExeName);
        var scriptPath = UpdateInstaller.WriteApplyScript(staging, installDir, installedExe, 4321);
        var script = File.ReadAllText(scriptPath);
        t.Check(script.Contains("Wait-Process -Id 4321", StringComparison.Ordinal), "script waits for the app pid");
        t.Check(script.Contains("'C:\\Install''s Dir'", StringComparison.Ordinal), "single quotes escaped in paths");
        t.Check(script.Contains("robocopy", StringComparison.Ordinal), "script copies staged files");
        t.Check(script.Contains("/XF install.ps1 install.cmd", StringComparison.Ordinal), "update does not copy the installer scripts into the install folder");
        t.Check(script.Contains($"Start-Process -FilePath 'C:\\Install''s Dir\\{ProductInfo.AppExeName}'", StringComparison.Ordinal), "script starts the new version");
        try { Directory.Delete(staging, true); } catch (IOException) { }
        try { File.Delete(scriptPath); } catch (IOException) { }
    }
}

