using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using InputSplit.Core;

namespace InputSplit.Tests;

internal static class TestSupport
{
    public static (string Exe, string Arguments) FakeHelperCommand(string extra = "")
    {
        var process = Environment.ProcessPath ?? throw new InvalidOperationException("Environment.ProcessPath is null");
        var name = Path.GetFileNameWithoutExtension(process);
        var assembly = typeof(Program).Assembly.Location;
        var args = string.IsNullOrWhiteSpace(extra) ? "--fake-helper" : $"--fake-helper {extra}";
        if (string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase))
            return (process, $"\"{assembly}\" {args}");
        return (process, args);
    }

    public static async Task<HelperClient> StartFakeHelperAsync(
        string extra = "",
        int restartBaseDelayMs = 30,
        int pingIntervalMs = 5000,
        int pingTimeoutMs = 1000)
    {
        var (exe, args) = FakeHelperCommand(extra);
        var client = new HelperClient(exe, new AppLog(null), args, restartBaseDelayMs, pingIntervalMs, pingTimeoutMs);
        await client.StartAsync();
        if (client.State.Status != BackendStatus.Ready)
            throw new InvalidOperationException($"fake helper not ready: {client.State.Status} ({client.State.Reason})");
        return client;
    }

    public static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException($"Timed out waiting for: {message}");
            await Task.Delay(15);
        }
    }

    public static FeatureFlags Only(params string[] enabled)
    {
        var flags = new FeatureFlags();
        foreach (var name in FeatureNames.All) flags.Set(name, enabled.Contains(name));
        return flags;
    }

    public static StartRequest Request(
        int pid,
        int? slot = 0,
        bool slotLock = true,
        bool xinputBackground = true,
        string exe = "game.exe",
        string? exePath = null,
        string? displayId = null,
        bool moveWindow = false,
        bool restoreOnExit = true,
        bool audioToDisplay = false,
        bool allowAntiCheat = false,
        FeatureFlags? flags = null,
        long hwnd = 100,
        string title = "Test Game")
    {
        var f = (flags ?? Only(FeatureNames.ActivationShield, FeatureNames.XInputBackground, FeatureNames.XInputSlotLock)).Clone();
        f.XInputSlotLock = slotLock;
        if (!xinputBackground) f.XInputBackground = false;
        return new StartRequest(
            new TargetRef(pid, hwnd, title, exe, exePath),
            slot,
            displayId,
            moveWindow,
            restoreOnExit,
            audioToDisplay,
            allowAntiCheat,
            f);
    }

    public static Task<bool> Accept(RiskInfo _) => Task.FromResult(true);

    public static Task<bool> Decline(RiskInfo _) => Task.FromResult(false);

    public static async Task<JsonElement> CallsAsync(HelperClient client) =>
        (await client.RequestAsync<JsonElement>("test:calls").ConfigureAwait(false)).GetProperty("calls");

    public static int CountCalls(JsonElement calls, string method)
    {
        var count = 0;
        foreach (var call in calls.EnumerateArray())
            if (call.GetProperty("method").GetString() == method) count++;
        return count;
    }

    public static JsonElement? LastCall(JsonElement calls, string method)
    {
        JsonElement? found = null;
        foreach (var call in calls.EnumerateArray())
            if (call.GetProperty("method").GetString() == method) found = call;
        return found;
    }
}
