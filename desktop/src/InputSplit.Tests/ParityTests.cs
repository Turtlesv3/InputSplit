using InputSplit.Core;

namespace InputSplit.Tests;

internal static class ParityTests
{
    public static void Register(TestRunner runner)
    {
        runner.Add("GameBarGuard reg output parsing", ParseRegOutput);
        runner.AddAsync("GameBarGuard blocks, restores and recovers", GameBarGuardBehavior);
        runner.Add("ControllerAlertRules disconnect, reconnect and battery alerts", ControllerAlerts);
    }

    private static void ParseRegOutput(TestContext t)
    {
        const string on = "\r\nHKEY_CURRENT_USER\\Software\\Microsoft\\GameBar\r\n    UseNexusForGameBarEnabled    REG_DWORD    0x1\r\n";
        const string off = "\r\nHKEY_CURRENT_USER\\Software\\Microsoft\\GameBar\r\n    UseNexusForGameBarEnabled    REG_DWORD    0x0\r\n";
        t.Eq(GameBarGuard.ParseRegDword(on), 1, "reads 0x1");
        t.Eq(GameBarGuard.ParseRegDword(off), 0, "reads 0x0");
        t.Eq(GameBarGuard.ParseRegDword("ERROR: The system was unable to find the specified registry key or value."), (int?)null,
            "missing value is null");
    }

    private sealed class FakeSetting : IGameBarSetting
    {
        public int? Value { get; set; }
        public int Writes { get; private set; }

        public Task<int?> ReadAsync() => Task.FromResult(Value);

        public Task WriteAsync(int? value)
        {
            Value = value;
            Writes++;
            return Task.CompletedTask;
        }
    }

    private static async Task GameBarGuardBehavior(TestContext t)
    {
        var dir = t.TempDir();
        var file = Path.Combine(dir, "gamebar-restore.json");

        // On -> off while blocked, back to the old value afterwards.
        var on = new FakeSetting { Value = 1 };
        var guard = new GameBarGuard(on, file);
        await guard.SetAsync(true);
        t.Check(guard.IsApplied, "guard is applied");
        t.Eq(on.Value, 0, "Game Bar value turned off");
        t.Check(File.Exists(file), "old value saved to restore file");
        t.Check((await File.ReadAllTextAsync(file)).Contains("1"), "restore file holds the previous value");
        await guard.SetAsync(false);
        t.Check(!guard.IsApplied, "guard released");
        t.Eq(on.Value, 1, "old value restored");
        t.Check(!File.Exists(file), "restore file removed");

        // Already off: nothing to remember or restore.
        var zero = new FakeSetting { Value = 0 };
        var zeroGuard = new GameBarGuard(zero, file);
        await zeroGuard.SetAsync(true);
        t.Check(!zeroGuard.IsApplied, "already off needs no guard");
        t.Eq(zero.Writes, 0, "already off writes nothing");
        t.Check(!File.Exists(file), "already off writes no restore file");

        // Missing value: delete on restore.
        var missing = new FakeSetting { Value = null };
        var missingGuard = new GameBarGuard(missing, file);
        await missingGuard.SetAsync(true);
        t.Eq(missing.Value, 0, "missing value becomes off");
        await missingGuard.SetAsync(false);
        t.Eq(missing.Value, (int?)null, "missing value removed again");

        // Left over from a crashed run: restore on next start.
        await File.WriteAllTextAsync(file, "{\"previous\":1}");
        var crashed = new FakeSetting { Value = 0 };
        var recover = new GameBarGuard(crashed, file);
        await recover.RecoverAsync();
        t.Eq(crashed.Value, 1, "leftover value restored");
        t.Check(!File.Exists(file), "restore file cleaned after recovery");

        // No leftover file: recovery touches nothing.
        var untouched = new FakeSetting { Value = 1 };
        await new GameBarGuard(untouched, file).RecoverAsync();
        t.Eq(untouched.Writes, 0, "recovery without a file writes nothing");
    }

    private static ControllerInfo Pad(int slot, bool connected = true, string? level = null, string type = "battery") => new()
    {
        Slot = slot,
        Connected = connected,
        Wireless = connected,
        Battery = level is null ? null : new BatteryInfo { Level = level, Type = type },
    };

    private static void ControllerAlerts(TestContext t)
    {
        var watched = new HashSet<int> { 0 };

        var disconnect = ControllerAlertRules.Compute([Pad(0)], [Pad(0, connected: false)], watched);
        t.Eq(disconnect.Count, 1, "disconnect produces one alert");
        t.Eq(disconnect[0].Kind, ControllerAlertRules.Disconnected, "disconnect kind");
        t.Eq(disconnect[0].Slot, 0, "disconnect slot");

        var reconnect = ControllerAlertRules.Compute([Pad(0, connected: false)], [Pad(0)], watched);
        t.Eq(reconnect.Count, 1, "reconnect produces one alert");
        t.Eq(reconnect[0].Kind, ControllerAlertRules.Reconnected, "reconnect kind");

        // A slot never seen before does not count as reconnected.
        t.Eq(ControllerAlertRules.Compute([], [Pad(0)], watched).Count, 0, "first sight is not reconnected");

        var low = ControllerAlertRules.Compute([Pad(0, level: "medium")], [Pad(0, level: "low")], watched);
        t.Eq(low.Count, 1, "battery dropping to low alerts");
        t.Eq(low[0].Kind, ControllerAlertRules.LowBattery, "low battery kind");
        t.Eq(ControllerAlertRules.Compute([Pad(0, level: "low")], [Pad(0, level: "low")], watched).Count, 0,
            "staying low does not repeat");
        t.Eq(ControllerAlertRules.Compute([Pad(0, level: "low")], [Pad(0, level: "empty")], watched).Count, 0,
            "low to empty does not repeat");
        t.Eq(ControllerAlertRules.Compute([Pad(0, level: "medium")], [Pad(0, level: "empty")], watched).Count, 1,
            "medium to empty alerts");
        t.Eq(ControllerAlertRules.Compute([Pad(0, level: "medium", type: "wired")], [Pad(0, level: "low", type: "wired")], watched).Count, 0,
            "wired battery is ignored");
        t.Eq(ControllerAlertRules.Compute([], [], new HashSet<int> { 0 }).Count, 0, "empty lists produce nothing");
        t.Eq(ControllerAlertRules.Compute([Pad(1)], [Pad(1, connected: false)], watched).Count, 0,
            "unwatched slots are ignored");
    }
}
