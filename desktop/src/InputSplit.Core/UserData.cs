// Shared user data written by both desktop shells in %APPDATA%\inputsplit:
//   profiles.json         saved game setups (Profiles page)
//   playtime.json         how long each game was isolated
//   compat-history.json   how the last session with each game went
//
// Files are written atomically (temp file + move) so the Electron build and the native
// shell never see a half-written file when they alternate.
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InputSplit.Core;

public sealed class ProfileRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ExeName { get; set; } = "";
    public string? ExePath { get; set; }
    public int? ControllerSlot { get; set; }
    public string? DisplayId { get; set; }
    public string? DisplayName { get; set; }
    public bool MoveWindow { get; set; } = true;
    public bool RestoreOnExit { get; set; } = true;
    public FeatureFlags Features { get; set; } = new();
    public bool AutoStart { get; set; }
    public string? CreatedAt { get; set; }
    public string? UpdatedAt { get; set; }
    public string? LastUsedAt { get; set; }

    public ProfileRecord Clone() => new()
    {
        Id = Id,
        Name = Name,
        ExeName = ExeName,
        ExePath = ExePath,
        ControllerSlot = ControllerSlot,
        DisplayId = DisplayId,
        DisplayName = DisplayName,
        MoveWindow = MoveWindow,
        RestoreOnExit = RestoreOnExit,
        Features = Features.Clone(),
        AutoStart = AutoStart,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt,
        LastUsedAt = LastUsedAt,
    };
}

public sealed class ProfilesStore
{
    private readonly string _path;
    private readonly AppLog? _log;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private List<ProfileRecord> _profiles = [];

    public ProfilesStore(string path, AppLog? log = null)
    {
        _path = path;
        _log = log;
    }

    public IReadOnlyList<ProfileRecord> Profiles => _profiles;
    public event Action? Changed;

    public IReadOnlyList<ProfileRecord> Load()
    {
        var quarantine = false;
        try
        {
            if (File.Exists(_path))
            {
                var parsed = JsonNode.Parse(File.ReadAllText(_path, Encoding.UTF8));
                if (parsed is not JsonObject root)
                {
                    quarantine = true;
                    _profiles = [];
                }
                else if (root.TryGetPropertyValue("profiles", out var profilesNode) &&
                         profilesNode is not null and not JsonArray)
                {
                    quarantine = true;
                    _profiles = [];
                }
                else
                {
                    var raw = profilesNode as JsonArray;
                    _profiles = raw is null
                        ? []
                        : raw.OfType<JsonObject>()
                            .Select(ReadProfile)
                            .Where(p => p is not null)
                            .Select(p => p!)
                            .ToList();
                }
            }
            else
            {
                _profiles = [];
            }
        }
        catch (JsonException ex)
        {
            quarantine = true;
            _log?.Warn($"profiles.json is not valid JSON ({ex.Message}); starting with no profiles");
            _profiles = [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _log?.Warn($"profiles.json could not be read ({ex.Message}); starting with no profiles");
            _profiles = [];
        }
        if (quarantine) StoreFiles.Quarantine(_path);
        return _profiles;
    }

    public async Task<ProfileRecord> SaveAsync(ProfileRecord input)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        ProfileRecord saved;
        try
        {
            var now = IsoNow();
            var list = _profiles.Select(p => p.Clone()).ToList();
            var index = input.Id is { Length: > 0 } ? list.FindIndex(p => p.Id == input.Id) : -1;
            saved = input.Clone();
            saved.Name ??= "";
            saved.ExeName ??= "";
            if (index >= 0)
            {
                saved.Id = list[index].Id;
                saved.CreatedAt = list[index].CreatedAt ?? now;
                saved.LastUsedAt = list[index].LastUsedAt;
                saved.UpdatedAt = now;
                list[index] = saved;
            }
            else
            {
                saved.Id = Guid.NewGuid().ToString();
                saved.CreatedAt = now;
                saved.UpdatedAt = now;
                saved.LastUsedAt = null;
                list.Add(saved);
            }
            await PersistAsync(list).ConfigureAwait(false);
            _profiles = list;
        }
        finally
        {
            _lock.Release();
        }
        Changed?.Invoke();
        return saved;
    }

    public async Task<bool> DeleteAsync(string id)
    {
        bool removed;
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var list = _profiles.Where(p => p.Id != id).Select(p => p.Clone()).ToList();
            removed = list.Count != _profiles.Count;
            if (!removed) return false;
            await PersistAsync(list).ConfigureAwait(false);
            _profiles = list;
        }
        finally
        {
            _lock.Release();
        }
        Changed?.Invoke();
        return true;
    }

    public async Task MarkUsedAsync(string id)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var list = _profiles.Select(p => p.Clone()).ToList();
            var profile = list.FirstOrDefault(p => p.Id == id);
            if (profile is null) return;
            profile.LastUsedAt = IsoNow();
            await PersistAsync(list).ConfigureAwait(false);
            _profiles = list;
        }
        finally
        {
            _lock.Release();
        }
        Changed?.Invoke();
    }

    /// <summary>Adds new profiles and replaces same-named ones; invalid game files are skipped.</summary>
    public async Task<BackupImportResult> ImportManyAsync(IReadOnlyList<ProfileRecord> incoming, AppLog? log = null)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        var counts = new BackupImportResult(0, 0, 0);
        try
        {
            var now = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            var next = _profiles.Select(p => p.Clone()).ToList();
            int added = 0, updated = 0, skipped = 0;
            foreach (var profile in incoming)
            {
                if (!BackupService.IsValidExecutable(profile.ExeName, profile.ExePath))
                {
                    skipped++;
                    continue;
                }
                var index = next.FindIndex(p => string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    var existing = next[index];
                    var replacement = profile.Clone();
                    replacement.Id = existing.Id;
                    replacement.CreatedAt = existing.CreatedAt ?? now;
                    replacement.UpdatedAt = now;
                    replacement.LastUsedAt = string.CompareOrdinal(existing.LastUsedAt ?? "", profile.LastUsedAt ?? "") > 0
                        ? existing.LastUsedAt
                        : profile.LastUsedAt;
                    next[index] = replacement;
                    updated++;
                }
                else
                {
                    var copy = profile.Clone();
                    if (copy.Id.Length == 0 || next.Any(p => p.Id == copy.Id))
                        copy.Id = Guid.NewGuid().ToString();
                    copy.UpdatedAt = now;
                    if (copy.CreatedAt is null) copy.CreatedAt = now;
                    next.Add(copy);
                    added++;
                }
            }
            if (added + updated > 0)
            {
                await PersistAsync(next).ConfigureAwait(false);
                _profiles = next;
            }
            counts = new BackupImportResult(added, updated, skipped);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Warn($"profiles.json could not be saved ({ex.Message})");
            counts = new BackupImportResult(0, 0, incoming.Count);
        }
        finally
        {
            _lock.Release();
        }
        if (counts.Added + counts.Updated > 0) Changed?.Invoke();
        return counts;
    }

    public ProfileRecord? FindByExe(string exeName) =>
        _profiles.FirstOrDefault(p => string.Equals(p.ExeName, exeName, StringComparison.OrdinalIgnoreCase));

    private static ProfileRecord? ReadProfile(JsonObject raw)
    {
        try
        {
            var profile = raw.Deserialize<ProfileRecord>(JsonDefaults.Options);
            if (profile is null) return null;
            var id = profile.Id;
            var exe = profile.ExeName;
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(exe)) return null;
            profile.Id = id;
            profile.ExeName = exe;
            profile.Name ??= "";
            profile.Features ??= new FeatureFlags();
            return profile;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public ProfileRecord? Find(string id) => _profiles.FirstOrDefault(p => p.Id == id);

    private async Task PersistAsync(List<ProfileRecord> list)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var payload = new Dictionary<string, object?> { ["version"] = 1, ["profiles"] = list };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true });
        await StoreFiles.WriteAtomicAsync(_path, json).ConfigureAwait(false);
    }

    private static string IsoNow() =>
        DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}

public sealed class PlaytimeRecord
{
    public long TotalMs { get; set; }
    public int Sessions { get; set; }
    public string? LastPlayedAt { get; set; }
}

public sealed class PlaytimeStore
{
    private const long MinSessionMs = 10_000;
    private const int MaxGames = 1000;
    private readonly string _path;
    private readonly AppLog? _log;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private Dictionary<string, PlaytimeRecord> _games = new(StringComparer.OrdinalIgnoreCase);

    public PlaytimeStore(string path, AppLog? log = null)
    {
        _path = path;
        _log = log;
    }

    public event Action? Changed;

    public IReadOnlyDictionary<string, PlaytimeRecord> Games => _games;

    public void Load()
    {
        var quarantine = false;
        try
        {
            if (!File.Exists(_path))
            {
                _games = new(StringComparer.OrdinalIgnoreCase);
                return;
            }
            var data = JsonSerializer.Deserialize<PlaytimeFile>(File.ReadAllText(_path, Encoding.UTF8), JsonDefaults.Options);
            if (data is null)
            {
                quarantine = true;
                _games = new(StringComparer.OrdinalIgnoreCase);
                return;
            }
            _games = new Dictionary<string, PlaytimeRecord>(StringComparer.OrdinalIgnoreCase);
            if (data.Games is null) return;
            foreach (var (exe, record) in data.Games)
                if (record is not null) _games[exe.ToLowerInvariant()] = record;
        }
        catch (JsonException ex)
        {
            quarantine = true;
            _log?.Warn($"playtime.json is not valid JSON ({ex.Message}); starting fresh");
            _games = new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _log?.Warn($"playtime.json could not be read ({ex.Message}); starting fresh");
            _games = new(StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            if (quarantine) StoreFiles.Quarantine(_path);
        }
    }

    public PlaytimeRecord? Get(string exeName) =>
        _games.TryGetValue(exeName.ToLowerInvariant(), out var record) ? record : null;

    public async Task RecordSessionAsync(string exeName, long durationMs)
    {
        if (string.IsNullOrWhiteSpace(exeName) || durationMs < MinSessionMs) return;
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var games = _games.ToDictionary(
                pair => pair.Key,
                pair => new PlaytimeRecord
                {
                    TotalMs = pair.Value.TotalMs,
                    Sessions = pair.Value.Sessions,
                    LastPlayedAt = pair.Value.LastPlayedAt,
                },
                StringComparer.OrdinalIgnoreCase);
            var key = exeName.ToLowerInvariant();
            if (!games.TryGetValue(key, out var record))
            {
                record = new PlaytimeRecord();
                games[key] = record;
            }
            record.TotalMs += durationMs;
            record.Sessions = checked(record.Sessions + 1);
            record.LastPlayedAt = IsoNow();
            if (games.Count > MaxGames)
            {
                games = games
                    .OrderByDescending(pair => pair.Value.LastPlayedAt ?? "", StringComparer.Ordinal)
                    .Take(MaxGames)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            }
            await PersistAsync(games).ConfigureAwait(false);
            _games = games;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Warn($"playtime.json could not be saved ({ex.Message})");
            return;
        }
        finally
        {
            _lock.Release();
        }
        Changed?.Invoke();
    }

    /// <summary>Keeps the longer total when the same game exists in both, and the later date.</summary>
    public async Task MergeAsync(IReadOnlyDictionary<string, PlaytimeRecord> incoming, AppLog? log = null)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var games = _games.ToDictionary(
                pair => pair.Key,
                pair => new PlaytimeRecord
                {
                    TotalMs = pair.Value.TotalMs,
                    Sessions = pair.Value.Sessions,
                    LastPlayedAt = pair.Value.LastPlayedAt,
                },
                StringComparer.OrdinalIgnoreCase);
            foreach (var (exe, record) in incoming)
            {
                var key = exe.ToLowerInvariant();
                if (!games.TryGetValue(key, out var current) || record.TotalMs > current.TotalMs)
                {
                    games[key] = new PlaytimeRecord
                    {
                        TotalMs = record.TotalMs,
                        Sessions = record.Sessions,
                        LastPlayedAt = current is not null &&
                            string.CompareOrdinal(current.LastPlayedAt ?? "", record.LastPlayedAt ?? "") > 0
                            ? current.LastPlayedAt
                            : record.LastPlayedAt,
                    };
                }
            }
            if (games.Count > MaxGames)
            {
                games = games
                    .OrderByDescending(pair => pair.Value.LastPlayedAt ?? "", StringComparer.Ordinal)
                    .Take(MaxGames)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            }
            await PersistAsync(games).ConfigureAwait(false);
            _games = games;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Warn($"playtime.json could not be saved ({ex.Message})");
            return;
        }
        finally
        {
            _lock.Release();
        }
        Changed?.Invoke();
    }

    private async Task PersistAsync(Dictionary<string, PlaytimeRecord> games)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var payload = new PlaytimeFile { Version = 1, Games = games };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true });
        await StoreFiles.WriteAtomicAsync(_path, json).ConfigureAwait(false);
    }

    private static string IsoNow() =>
        DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private sealed class PlaytimeFile
    {
        public int Version { get; set; } = 1;
        public Dictionary<string, PlaytimeRecord>? Games { get; set; }
    }
}

public sealed class CompatRecord
{
    public string Outcome { get; set; } = "works";
    public string? At { get; set; }
}

public sealed class CompatHistoryStore
{
    private readonly string _path;
    private readonly AppLog? _log;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private Dictionary<string, CompatRecord> _games = new(StringComparer.OrdinalIgnoreCase);

    public CompatHistoryStore(string path, AppLog? log = null)
    {
        _path = path;
        _log = log;
    }

    public event Action? Changed;

    public IReadOnlyDictionary<string, CompatRecord> Games => _games;

    public void Load()
    {
        var quarantine = false;
        try
        {
            if (!File.Exists(_path))
            {
                _games = new(StringComparer.OrdinalIgnoreCase);
                return;
            }
            var data = JsonSerializer.Deserialize<CompatFile>(File.ReadAllText(_path, Encoding.UTF8), JsonDefaults.Options);
            if (data is null)
            {
                quarantine = true;
                _games = new(StringComparer.OrdinalIgnoreCase);
                return;
            }
            _games = new Dictionary<string, CompatRecord>(StringComparer.OrdinalIgnoreCase);
            if (data.Games is null) return;
            foreach (var (exe, record) in data.Games)
                if (record is not null) _games[exe.ToLowerInvariant()] = record;
        }
        catch (JsonException ex)
        {
            quarantine = true;
            _log?.Warn($"compat-history.json is not valid JSON ({ex.Message}); starting fresh");
            _games = new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _log?.Warn($"compat-history.json could not be read ({ex.Message}); starting fresh");
            _games = new(StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            if (quarantine) StoreFiles.Quarantine(_path);
        }
    }

    public CompatRecord? Get(string exeName) =>
        _games.TryGetValue(exeName.ToLowerInvariant(), out var record) ? record : null;

    public async Task RecordAsync(string exeName, string outcome)
    {
        if (string.IsNullOrWhiteSpace(exeName)) return;
        if (outcome is not ("works" or "limited" or "failed")) outcome = "works";
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            var games = _games.ToDictionary(
                pair => pair.Key,
                pair => new CompatRecord { Outcome = pair.Value.Outcome, At = pair.Value.At },
                StringComparer.OrdinalIgnoreCase);
            games[exeName.ToLowerInvariant()] = new CompatRecord
            {
                Outcome = outcome,
                At = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            };
            await PersistAsync(games).ConfigureAwait(false);
            _games = games;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log?.Warn($"compat-history.json could not be saved ({ex.Message})");
            return;
        }
        finally
        {
            _lock.Release();
        }
        Changed?.Invoke();
    }

    private async Task PersistAsync(Dictionary<string, CompatRecord> games)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var payload = new CompatFile { Version = 1, Games = games };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true });
        await StoreFiles.WriteAtomicAsync(_path, json).ConfigureAwait(false);
    }

    private sealed class CompatFile
    {
        public int Version { get; set; } = 1;
        public Dictionary<string, CompatRecord>? Games { get; set; }
    }
}
