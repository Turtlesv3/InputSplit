// Ported from src/main/services/game-bar-guard.ts: while a game is isolated the Xbox
// button must not open Game Bar over the other person's screen. The previous registry value
// is written to a restore file first, so a crash or power cut is put back on the next start.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace InputSplit.Core;

/// <summary>The HKCU\Software\Microsoft\GameBar UseNexusForGameBarEnabled value.</summary>
public interface IGameBarSetting
{
    /// <summary>The DWORD value, or null when the value (or key) does not exist.</summary>
    Task<int?> ReadAsync();

    /// <summary>Writes the DWORD, or removes the value when <paramref name="value"/> is null.</summary>
    Task WriteAsync(int? value);
}

public sealed class GameBarGuard
{
    private static readonly Regex DwordPattern =
        new(@"REG_DWORD\s+0x([0-9a-f]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private readonly IGameBarSetting _setting;
    private readonly string _restoreFile;
    private readonly Action<string> _warn;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _applied;

    /// <summary>Parses <c>reg query</c> output; null when the value is missing.</summary>
    public static int? ParseRegDword(string output)
    {
        var match = DwordPattern.Match(output);
        if (!match.Success) return null;
        return int.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    public GameBarGuard(IGameBarSetting setting, string restoreFile, Action<string>? warn = null)
    {
        _setting = setting;
        _restoreFile = restoreFile;
        _warn = warn ?? (_ => { });
    }

    /// <summary>True while this guard is holding the value off.</summary>
    public bool IsApplied => _applied;

    /// <summary>Puts back a value left over from a run that did not finish.</summary>
    public async Task RecoverAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var saved = await ReadSavedAsync().ConfigureAwait(false);
            if (!saved.Defined) return;
            await _setting.WriteAsync(saved.Value).ConfigureAwait(false);
            TryDeleteRestoreFile();
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            _warn($"Game Bar setting: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Turns the Xbox button's Game Bar shortcut off while <paramref name="blocked"/>, and back afterwards.</summary>
    public async Task SetAsync(bool blocked)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (blocked && !_applied)
            {
                var previous = await _setting.ReadAsync().ConfigureAwait(false);
                if (previous == 0) return; // already off: nothing to undo later
                var directory = Path.GetDirectoryName(_restoreFile);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                var json = previous is int value
                    ? JsonSerializer.Serialize(new RestoreRecord { Previous = value })
                    : JsonSerializer.Serialize(new RestoreRecord { Previous = null });
                await File.WriteAllTextAsync(_restoreFile, json).ConfigureAwait(false);
                await _setting.WriteAsync(0).ConfigureAwait(false);
                _applied = true;
            }
            else if (!blocked && _applied)
            {
                var saved = await ReadSavedAsync().ConfigureAwait(false);
                await _setting.WriteAsync(saved.Defined ? saved.Value : null).ConfigureAwait(false);
                TryDeleteRestoreFile();
                _applied = false;
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            _warn($"Game Bar setting: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<(bool Defined, int? Value)> ReadSavedAsync()
    {
        try
        {
            var text = await File.ReadAllTextAsync(_restoreFile).ConfigureAwait(false);
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("previous", out var previous))
            {
                return (true, null);
            }
            if (previous.ValueKind == JsonValueKind.Number && previous.TryGetInt32(out var value))
                return (true, value);
            return (true, null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (false, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (false, null);
        }
    }

    private void TryDeleteRestoreFile()
    {
        try
        {
            File.Delete(_restoreFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or
            System.ComponentModel.Win32Exception or InvalidOperationException;

    private sealed class RestoreRecord
    {
        [JsonPropertyName("previous")]
        public int? Previous { get; set; }
    }
}
