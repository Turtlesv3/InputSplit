// Updates from GitHub Releases: the release workflow publishes every version as
// InputSplit-Desktop-<version>-win-x64.zip with its .sha256.
//
// In an installed app a check that finds a newer version downloads the zip in the background
// and verifies its SHA-256 checksum; the state is then Ready. Nothing is installed until
// InputSplit restarts: "Restart and update" quits, applies the staged update and starts the
// new version, and a plain quit applies it on the way out.
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace InputSplit.Core;

public enum UpdateStatus
{
    Idle,
    Checking,
    Available,
    Downloading,
    Ready,
    Installing,
    UpToDate,
    Error,
}

public sealed record UpdateState(
    UpdateStatus Status,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    int? Progress,
    bool CanInstall,
    DateTimeOffset? CheckedAt,
    string? ErrorReason)
{
    public static UpdateState Initial(string currentVersion, bool canInstall) =>
        new(UpdateStatus.Idle, currentVersion, null, null, null, canInstall, null, null);
}

public sealed record UpdateFound(string Version, bool Ready);

public sealed class UpdateService : IDisposable
{
    public const int CheckIntervalMs = 6 * 60 * 60 * 1000;
    public const int FirstCheckDelayMs = 15_000;
    public const int DownloadTimeoutMs = 30_000;

    private sealed record ReleaseAsset(string Name, string Url, long Size);
    private sealed record ReleaseInfo(string Tag, string Url, bool Draft, bool Prerelease, List<ReleaseAsset> Assets);

    private readonly string _currentVersion;
    private readonly bool _canInstall;
    private readonly AppLog? _log;
    private readonly HttpClient _http;
    private readonly string _downloadDir;
    private readonly int _timeoutMs;
    private readonly Func<string, string, Task>? _applyUpdate;
    private readonly object _gate = new();
    private Timer? _timer;
    private bool _automatic;
    private int _automaticRun;
    private UpdateState _state;
    private ReleaseAsset? _asset;
    private ReleaseAsset? _checksumAsset;
    private (string Path, string Version, string Sha256)? _downloaded;
    private string? _announced;

    public UpdateService(
        string currentVersion,
        bool canInstall,
        AppLog? log = null,
        HttpClient? http = null,
        string? downloadDir = null,
        int timeoutMs = DownloadTimeoutMs,
        Func<string, string, Task>? applyUpdate = null)
    {
        _currentVersion = currentVersion;
        _canInstall = canInstall;
        _log = log;
        _http = http ?? new HttpClient();
        _downloadDir = downloadDir ?? NativePaths.UpdateCacheDirectory;
        _timeoutMs = timeoutMs;
        _applyUpdate = applyUpdate;
        _state = UpdateState.Initial(currentVersion, canInstall);
    }

    public UpdateState State
    {
        get
        {
            lock (_gate) return _state;
        }
    }

    public string? ReadyInstallerPath
    {
        get
        {
            lock (_gate) return _state.Status == UpdateStatus.Ready ? _downloaded?.Path : null;
        }
    }

    public string? ReadyInstallerDigest
    {
        get
        {
            lock (_gate) return _downloaded?.Sha256;
        }
    }

    public event Action<UpdateState>? StateChanged;
    public event Action<UpdateFound>? Found;

    /// <summary>Automatic checks: shortly after start, then every few hours.</summary>
    public void SetAutomatic(bool enabled)
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            _automatic = enabled;
            var generation = ++_automaticRun;
            if (!enabled) return;
            ScheduleLocked(FirstCheckDelayMs, generation);
        }
    }

    private void ScheduleLocked(int delayMs, int generation)
    {
        _timer = new Timer(_ =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await CheckAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log?.Warn($"Update check failed: {ex.Message}");
                }
                lock (_gate)
                {
                    if (_automatic && generation == _automaticRun)
                    {
                        _timer?.Dispose();
                        ScheduleLocked(CheckIntervalMs, generation);
                    }
                }
            });
        }, null, delayMs, Timeout.Infinite);
    }

    /// <summary>Looks for a newer release and, in the installed app, downloads it right away.</summary>
    public async Task<UpdateState> CheckAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_state.Status is UpdateStatus.Checking or UpdateStatus.Downloading or UpdateStatus.Installing)
                return _state;
            SetLocked(_state with { Status = UpdateStatus.Checking });
        }

        try
        {
            var release = await FetchReleaseAsync(cancellationToken).ConfigureAwait(false);
            var latest = release.Tag.StartsWith('v') || release.Tag.StartsWith('V') ? release.Tag[1..] : release.Tag;
            var newer = !release.Draft && !release.Prerelease && CompareVersions(latest, _currentVersion) > 0;

            var assetName = ProductInfo.UpdateAssetName(latest);
            var checksumName = ProductInfo.UpdateChecksumName(latest);
            var asset = release.Assets.FirstOrDefault(a => string.Equals(a.Name, assetName, StringComparison.OrdinalIgnoreCase));
            var checksum = release.Assets.FirstOrDefault(a => string.Equals(a.Name, checksumName, StringComparison.OrdinalIgnoreCase));

            bool alreadyReady;
            lock (_gate)
            {
                _asset = asset;
                _checksumAsset = checksum;
                alreadyReady = newer && _downloaded is not null && _downloaded.Value.Version == latest;
                SetLocked(_state with
                {
                    Status = alreadyReady ? UpdateStatus.Ready : newer ? UpdateStatus.Available : UpdateStatus.UpToDate,
                    LatestVersion = latest,
                    ReleaseUrl = release.Url,
                    CheckedAt = DateTimeOffset.UtcNow,
                    ErrorReason = null,
                });
                if (!newer && _canInstall)
                {
                    _downloaded = null;
                    TryDeleteDirectory(_downloadDir);
                }
            }

            if (newer && !alreadyReady)
            {
                _log?.Info($"Update available: {latest}");
                if (_canInstall && asset is not null)
                {
                    try
                    {
                        await DownloadAsync(latest, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        _log?.Warn($"Update download failed: {ex.Message}");
                    }
                }
                Announce(latest);
            }
        }
        catch (UpdateCheckException ex)
        {
            _log?.Warn($"Update check failed: {ex.Message}");
            lock (_gate)
            {
                var status = _downloaded is not null ? UpdateStatus.Ready : UpdateStatus.Error;
                SetLocked(_state with { Status = status, CheckedAt = DateTimeOffset.UtcNow, ErrorReason = ex.Reason });
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.Warn($"Update check failed: {ex.Message}");
            lock (_gate)
            {
                var status = _downloaded is not null ? UpdateStatus.Ready : UpdateStatus.Error;
                SetLocked(_state with { Status = status, CheckedAt = DateTimeOffset.UtcNow, ErrorReason = "network" });
            }
        }
        return State;
    }

    /// <summary>"Restart and update": runs the downloaded update and restarts into the new version.</summary>
    public async Task InstallAsync(CancellationToken cancellationToken = default)
    {
        if (!_canInstall) throw new InvalidOperationException("Updates install only in the installed app.");
        string? path;
        string? version;
        lock (_gate)
        {
            path = _state.Status == UpdateStatus.Ready ? _downloaded?.Path : null;
            version = _state.LatestVersion;
        }
        if (_state.Status == UpdateStatus.Available && _asset is not null)
        {
            try
            {
                await DownloadAsync(_state.LatestVersion ?? "", cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new InvalidOperationException($"Update download failed: {ex.Message}", ex);
            }
            lock (_gate)
            {
                path = _downloaded?.Path;
                version = _state.LatestVersion;
            }
        }
        if (path is null || version is null) throw new InvalidOperationException("No update is ready to install.");
        if (_applyUpdate is null) throw new InvalidOperationException("No update installer is configured.");
        lock (_gate) SetLocked(_state with { Status = UpdateStatus.Installing, Progress = null });
        try
        {
            _log?.Info($"Restarting to install {version}");
            await _applyUpdate(path, version).ConfigureAwait(false);
        }
        catch
        {
            lock (_gate) SetLocked(_state with { Status = UpdateStatus.Ready });
            throw;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _automatic = false;
            _automaticRun++;
            _timer?.Dispose();
            _timer = null;
        }
        _http.Dispose();
    }

    private void Announce(string version)
    {
        lock (_gate)
        {
            if (_announced == version) return;
            var ready = _state.Status == UpdateStatus.Ready;
            // Installed builds speak up once the update is downloaded; dev builds stay quiet.
            if (!ready && _canInstall) return;
            _announced = version;
        }
        Found?.Invoke(new UpdateFound(version, _state.Status == UpdateStatus.Ready));
    }

    private async Task<ReleaseInfo> FetchReleaseAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeoutMs);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ProductInfo.ReleasesApiUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.UserAgent.ParseAdd(ProductInfo.Name);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var reason = response.StatusCode == HttpStatusCode.NotFound
                    ? "unreachable"
                    : response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or (HttpStatusCode)429
                        ? "rateLimited"
                        : "network";
                throw new UpdateCheckException(reason, $"GitHub answered {(int)response.StatusCode}");
            }
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return ParseRelease(body);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateCheckException("network", "The update check timed out");
        }
    }

    private static ReleaseInfo ParseRelease(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() ?? "" : "";
        var url = root.TryGetProperty("html_url", out var urlElement) ? urlElement.GetString() ?? "" : "";
        if (tag.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out _))
            throw new InvalidOperationException("GitHub returned an unexpected release payload");
        var draft = root.TryGetProperty("draft", out var draftElement) && draftElement.ValueKind == JsonValueKind.True;
        var prerelease = root.TryGetProperty("prerelease", out var preElement) && preElement.ValueKind == JsonValueKind.True;
        var assets = new List<ReleaseAsset>();
        if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in assetsElement.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var downloadUrl = item.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                long size = item.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
                if (name.Length > 0 && Uri.TryCreate(downloadUrl, UriKind.Absolute, out _))
                    assets.Add(new ReleaseAsset(name, downloadUrl, size));
            }
        }
        return new ReleaseInfo(tag, url, draft, prerelease, assets);
    }

    private async Task DownloadAsync(string version, CancellationToken cancellationToken)
    {
        ReleaseAsset? asset;
        ReleaseAsset? checksumAsset;
        lock (_gate)
        {
            asset = _asset;
            checksumAsset = _checksumAsset;
        }
        if (asset is null) throw new InvalidOperationException("The release has no desktop package");
        if (checksumAsset is null) throw new InvalidOperationException("The release has no package checksum");

        lock (_gate) SetLocked(_state with { Status = UpdateStatus.Downloading, Progress = 0 });
        var staging = $"{_downloadDir}.staging-{Environment.ProcessId}-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        try
        {
            Directory.CreateDirectory(staging);
            var stagedPath = Path.Combine(staging, asset.Name);
            var hash = await DownloadToFileAsync(asset, stagedPath, cancellationToken).ConfigureAwait(false);

            string expected;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(_timeoutMs);
                using var response = await _http.GetAsync(checksumAsset.Url, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Checksum download failed ({(int)response.StatusCode})");
                var text = (await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false)).Trim();
                expected = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant() ?? "";
            }
            if (expected.Length != 64 || !expected.All(Uri.IsHexDigit))
                throw new InvalidOperationException("The update checksum is malformed");
            if (!string.Equals(expected, hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The update checksum does not match");

            TryDeleteDirectory(_downloadDir);
            Directory.CreateDirectory(_downloadDir);
            var path = Path.Combine(_downloadDir, asset.Name);
            File.Move(stagedPath, path, overwrite: true);
            TryDeleteDirectory(staging);
            lock (_gate)
            {
                _downloaded = (path, version, hash);
                SetLocked(_state with { Status = UpdateStatus.Ready, Progress = null });
            }
            _log?.Info($"Update {version} downloaded and verified");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryDeleteDirectory(staging);
            RestoreAvailableAfterDownloadFailure(version);
            throw new InvalidOperationException("The update download timed out");
        }
        catch
        {
            TryDeleteDirectory(staging);
            RestoreAvailableAfterDownloadFailure(version);
            throw;
        }
    }

    private void RestoreAvailableAfterDownloadFailure(string version)
    {
        lock (_gate)
        {
            var stillReady = _downloaded is not null && _state.LatestVersion != version;
            SetLocked(_state with
            {
                Status = stillReady ? UpdateStatus.Ready : UpdateStatus.Available,
                Progress = null,
            });
        }
    }

    private async Task<string> DownloadToFileAsync(ReleaseAsset asset, string path, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeoutMs);
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
        request.Headers.UserAgent.ParseAdd(ProductInfo.Name);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Download failed ({(int)response.StatusCode})");

        var total = response.Content.Headers.ContentLength ?? asset.Size;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
        await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long received = 0;
            var lastPercent = -1;
            while (true)
            {
                timeout.CancelAfter(_timeoutMs);
                var read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                if (read == 0) break;
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                received += read;
                if (total > 0)
                {
                    var percent = (int)Math.Min(99, received * 100 / total);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        lock (_gate) SetLocked(_state with { Progress = percent });
                    }
                }
            }
            if (asset.Size > 0 && received != asset.Size)
                throw new InvalidOperationException($"Downloaded {received} bytes, expected {asset.Size}");
        }
        var digest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        return digest;
    }

    private void SetLocked(UpdateState state)
    {
        _state = state;
        try
        {
            StateChanged?.Invoke(state);
        }
        catch (Exception ex)
        {
            _log?.Warn($"Update state handler failed: {ex.Message}");
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Compares dotted versions numerically ("0.10.0" > "0.9.3"); pre-release tags rank lower.</summary>
    public static int CompareVersions(string a, string b)
    {
        var (aParts, aPre) = ParseVersion(a);
        var (bParts, bPre) = ParseVersion(b);
        for (var i = 0; i < Math.Max(aParts.Length, bParts.Length); i++)
        {
            var diff = (i < aParts.Length ? aParts[i] : 0) - (i < bParts.Length ? bParts[i] : 0);
            if (diff != 0) return Math.Sign(diff);
        }
        if (aPre == bPre) return 0;
        if (aPre is null) return 1;
        if (bPre is null) return -1;
        return ComparePrerelease(aPre, bPre);
    }

    private static (int[] Parts, string? Pre) ParseVersion(string version)
    {
        var raw = version.TrimStart('v', 'V');
        var dash = raw.IndexOf('-');
        var core = dash < 0 ? raw : raw[..dash];
        var pre = dash < 0 ? null : raw[(dash + 1)..];
        var parts = core.Split('.').Select(part => int.TryParse(part, out var n) ? n : 0).ToArray();
        return (parts, pre);
    }

    private static int ComparePrerelease(string a, string b)
    {
        var xs = a.Split('.');
        var ys = b.Split('.');
        for (var i = 0; i < Math.Max(xs.Length, ys.Length); i++)
        {
            if (i >= xs.Length) return -1;
            if (i >= ys.Length) return 1;
            var x = xs[i];
            var y = ys[i];
            var xNumeric = x.Length > 0 && x.All(char.IsDigit);
            var yNumeric = y.Length > 0 && y.All(char.IsDigit);
            if (xNumeric && yNumeric)
            {
                var diff = long.Parse(x) - long.Parse(y);
                if (diff != 0) return Math.Sign(diff);
            }
            else if (xNumeric != yNumeric)
            {
                return xNumeric ? -1 : 1;
            }
            else
            {
                var order = string.Compare(x, y, StringComparison.Ordinal);
                if (order != 0) return Math.Sign(order);
            }
        }
        return 0;
    }

    private sealed class UpdateCheckException(string reason, string message) : Exception(message)
    {
        public string Reason { get; } = reason;
    }
}
