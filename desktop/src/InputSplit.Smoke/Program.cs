// Headless smoke test for the desktop shell's plumbing: real helper handshake, request
// shapes, clean shutdown, and settings.json round-trip with unknown keys preserved.
using System.Text.Json;
using InputSplit.Core;

var failures = new List<string>();
void Check(bool condition, string message)
{
    if (condition)
    {
        Console.WriteLine($"  ok  {message}");
    }
    else
    {
        failures.Add(message);
        Console.WriteLine($"FAIL  {message}");
    }
}

// Keep the smoke bridge isolated from a running installed app/helper.
Environment.SetEnvironmentVariable("INPUTSPLIT_PAD_BRIDGE_NAME",
    $@"Local\InputSplit.PadBridge.Smoke.{Environment.ProcessId}");

var helperPath = NativePaths.FindHelperExecutable();
Console.WriteLine($"helper: {helperPath ?? "(not found)"}");
if (helperPath is null)
{
    failures.Add("helper executable not found");
    return Finish();
}

var client = new HelperClient(helperPath, new AppLog(null));
var ready = new TaskCompletionSource<BackendState>(TaskCreationOptions.RunContinuationsAsynchronously);
client.StateChanged += state =>
{
    Console.WriteLine($"  state: {state.Status} ({state.Reason ?? "-"})");
    if (state.Status == BackendStatus.Ready) ready.TrySetResult(state);
    if (state.Status == BackendStatus.Crashed)
        ready.TrySetException(new InvalidOperationException($"helper crashed: {state.Reason}"));
};

await client.StartAsync();
BackendState backend;
try
{
    backend = await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
}
catch (Exception ex)
{
    Console.WriteLine($"helper did not become ready: {ex.Message}");
    return Finish();
}

var hello = await client.RequestAsync<HelloResult>("hello");
Check(hello.ProtocolVersion == 1, $"hello protocolVersion == 1 (got {hello.ProtocolVersion})");
Check(hello.HelperVersion.Length > 0, $"hello helperVersion = {hello.HelperVersion}");
Check(hello.HookProtocolVersion > 0, $"hello hookProtocolVersion = {hello.HookProtocolVersion}");
Check(backend.HelperVersion == hello.HelperVersion, "backend state carries the helper version");
Check(hello.EmergencyHotkey.Length > 0, $"emergency hotkey = {hello.EmergencyHotkey}");

var ping = await client.RequestAsync<PingResult>("ping");
Check(ping.UptimeMs >= 0, $"ping answered ({ping.UptimeMs:F0} ms uptime)");

var windows = await client.RequestAsync<WindowList>("listWindows", new { excludePids = new[] { Environment.ProcessId } });
Check(windows.Windows.Count >= 0, $"listWindows answered ({windows.Windows.Count} window(s))");
Check(windows.Windows.All(w => w.Pid != Environment.ProcessId), "listWindows honours excludePids");
Check(windows.Windows.All(w => w.Rect.Width >= 0), "window entries deserialize");

var controllers = await client.RequestAsync<ControllerList>("listControllers");
Check(controllers.Controllers.Count == 4, $"listControllers returns 4 slots (got {controllers.Controllers.Count})");
Check(controllers.Controllers.All(c => c.Slot is >= 0 and <= 3), "controller slots are 0..3");

var displays = await client.RequestAsync<DisplayList>("listDisplays");
Check(displays.Displays.Count > 0, $"listDisplays found {displays.Displays.Count} display(s)");
Check(displays.Displays.All(d => d.Id.Length > 0 && d.Bounds.Width > 0), "display entries deserialize");

var bridgeOn = await client.RequestAsync<JsonElement>("setPadBridge", new { enabled = true });
Check(bridgeOn.TryGetProperty("enabled", out var bridgeEnabled) && bridgeEnabled.GetBoolean(), "setPadBridge enables the pad bridge");
await Task.Delay(150);

var created = await client.RequestAsync<VirtualPad>("createVirtualPad", new { name = "Smoke pad", connected = true });
var padSlot = created.Slot;
Check(padSlot is >= 0 and <= 3 && created.Virtual && created.Connected && created.Name == "Smoke pad",
    $"createVirtualPad returns the virtual pad (slot {padSlot})");
Check(created.OwnerPid == hello.Pid,
    $"stdio virtual pad defaults to the helper pid as owner (got {created.OwnerPid}, helper {hello.Pid})");
Check(created.VendorId == 0x045e && created.ProductId == 0x02ea, "virtual pad has Xbox vendor/product defaults");
Check(created.Touchpad == true && created.State?.Touchpad is { Click: false, Width: 1920, Height: 1080 },
    "virtual pad defaults to a supported 1920x1080 touchpad");
Check(created.State?.Touchpad is { Contacts.Count: 2 } createdTouch &&
      createdTouch.Contacts.All(c => !c.Active),
    "virtual pad touchpad starts with two inactive contacts");

var updated = await client.RequestAsync<VirtualPad>("updateVirtualPad", new
{
    slot = padSlot,
    buttons = 0x1000,
    leftTrigger = 200,
    rightTrigger = 17,
    thumbLX = 12345,
    thumbLY = -2345,
    thumbRX = -32768,
    thumbRY = 32767,
    connected = true,
});
Check(updated.State is { Buttons: 0x1000, LeftTrigger: 200, RightTrigger: 17, ThumbLX: 12345, ThumbLY: -2345, ThumbRX: -32768, ThumbRY: 32767 },
    "updateVirtualPad applies buttons, triggers and sticks");
Check(updated.State is { Packet: > 0 }, $"updateVirtualPad advances the packet number ({updated.State?.Packet})");
var beforeTouch = updated.State?.Packet ?? 0;

var touched = await client.RequestAsync<VirtualPad>("updateVirtualPad", new
{
    slot = padSlot,
    touchpad = new
    {
        click = true,
        contacts = new[]
        {
            new { id = 2, active = true, x = 960, y = 540 },
            new { id = 5, active = false, x = 0, y = 0 },
        },
    },
});
var touch = touched.State?.Touchpad;
Check(touched.State is { Buttons: 0x1000, LeftTrigger: 200 } && touched.State.Packet > beforeTouch,
    "touchpad-only update keeps pad state and advances the packet number");
Check(touch is
    {
        Click: true,
        Width: 1920,
        Height: 1080,
        Contacts:
        [
            { Id: 2, Active: true, X: 960, Y: 540 },
            { Id: 5, Active: false, X: 0, Y: 0 },
        ],
    },
    "updateVirtualPad applies touchpad click and contacts");
var touchedPacket = touched.State?.Packet ?? 0;
var touchUnchanged = await client.RequestAsync<VirtualPad>("updateVirtualPad", new { slot = padSlot, touchpad = new { click = true } });
Check(touchUnchanged.State?.Packet == touchedPacket && touchUnchanged.State?.Touchpad?.Contacts[0].X == 960,
    "touchpad partial update that changes nothing keeps the packet number and contacts");

// The live-test stream must carry the touchpad state and react to touch-only updates.
var stateEvents = new System.Collections.Concurrent.ConcurrentQueue<ControllerState>();
client.EventReceived += helperEvent =>
{
    if (helperEvent.Name != "controllerState") return;
    try
    {
        var live = helperEvent.Data.Deserialize<ControllerState>(JsonDefaults.Options);
        if (live is not null) stateEvents.Enqueue(live);
    }
    catch (JsonException)
    {
    }
};
await client.RequestAsync<JsonElement>("startControllerTest", new { slot = padSlot });
ControllerState? liveState = null;
for (var attempt = 0; attempt < 100 && liveState is null; attempt++)
{
    await Task.Delay(20);
    foreach (var candidate in stateEvents)
    {
        if (candidate.Slot == padSlot && candidate.Connected && candidate.Touchpad is not null)
        {
            liveState = candidate;
            break;
        }
    }
}
Check(liveState is
    {
        Touchpad:
        {
            Click: true,
            Width: 1920,
            Height: 1080,
            Contacts:
            [
                { Id: 2, Active: true, X: 960, Y: 540 },
                { Id: 5, Active: false, X: 0, Y: 0 },
            ],
        },
    },
    "controllerState test stream carries the touchpad");
var streamedPacket = liveState?.Packet ?? 0;
var moved = await client.RequestAsync<VirtualPad>("updateVirtualPad", new
{
    slot = padSlot,
    touchpad = new
    {
        click = false,
        contacts = new[] { new { id = 7, active = true, x = 1200, y = 600 } },
    },
});
Check(moved.State?.Packet > streamedPacket && moved.State?.Buttons == 0x1000,
    "touch-only update advances the streamed packet number");
ControllerState? movedState = null;
for (var attempt = 0; attempt < 100 && movedState is null; attempt++)
{
    await Task.Delay(20);
    foreach (var candidate in stateEvents)
    {
        if (candidate.Slot == padSlot && candidate.Packet > streamedPacket &&
            candidate.Touchpad?.Contacts is [{ Active: true, X: 1200, Y: 600 }, _])
        {
            movedState = candidate;
            break;
        }
    }
}
Check(movedState is { Touchpad: { Click: false }, Buttons: 0x1000 },
    "controllerState stream updates on touch-only changes");
await client.RequestAsync<JsonElement>("stopControllerTest", new { });

var merged = await client.RequestAsync<ControllerList>("listControllers");
var slotInfo = merged.Controllers.FirstOrDefault(c => c.Slot == padSlot);
Check(slotInfo is { Connected: true, Bridged: true, Virtual: true, Name: "Smoke pad" },
    "listControllers merges the virtual pad into its slot");
Check(slotInfo?.OwnerPid == hello.Pid && slotInfo?.Kind == "gamepad", "merged slot carries owner pid and gamepad kind");
Check((merged.Bridged ?? []).Any(b => b.Slot == padSlot && b.Virtual == true && b.Name == "Smoke pad"),
    "listControllers includes the virtual pad in bridged");

var vpads = await client.RequestAsync<VirtualPadList>("listVirtualPads");
var vpad = vpads.VirtualPads.FirstOrDefault(p => p.Slot == padSlot);
Check(vpad is { Virtual: true, Connected: true, Name: "Smoke pad" } && vpad.State?.Buttons == 0x1000,
    "listVirtualPads lists the virtual pad state");

var packet = moved.State?.Packet ?? 0;
var unchanged = await client.RequestAsync<VirtualPad>("updateVirtualPad", new { slot = padSlot, buttons = 0x1000 });
Check(unchanged.State?.Packet == packet && unchanged.State?.LeftTrigger == 200 &&
      unchanged.State?.Touchpad?.Contacts[0].X == 1200,
    "unchanged update keeps state and packet number");

var wrongOwner = false;
try
{
    await client.RequestAsync<VirtualPad>("updateVirtualPad", new { slot = padSlot, buttons = 0x2000, ownerPid = Environment.ProcessId });
}
catch (HelperException ex) when (ex.Code == "notOwner")
{
    wrongOwner = true;
}
Check(wrongOwner, "updateVirtualPad refuses a different ownerPid");

var destroyed = await client.RequestAsync<DestroyVirtualPadResult>("destroyVirtualPad", new { slot = padSlot });
Check(destroyed.Destroyed && destroyed.Slot == padSlot, "destroyVirtualPad removes the virtual pad");
var afterDestroy = await client.RequestAsync<VirtualPadList>("listVirtualPads");
Check(afterDestroy.VirtualPads.All(p => p.Slot != padSlot), "listVirtualPads no longer lists the destroyed pad");

var keep = await client.RequestAsync<VirtualPad>("createVirtualPad", new { slot = padSlot, name = "Release me" });
Check(keep.Slot == padSlot, "createVirtualPad recreates a pad before disabling the bridge");

var bridge = await client.RequestAsync<JsonElement>("setPadBridge", new { enabled = false });
Check(bridge.TryGetProperty("enabled", out var bridgeDisabled) && !bridgeDisabled.GetBoolean(), "setPadBridge disables and reports enabled=false");
var cleared = await client.RequestAsync<VirtualPadList>("listVirtualPads");
Check(cleared.VirtualPads.Count == 0, "disabling the bridge releases virtual pads");
var refusedDisabled = false;
try
{
    await client.RequestAsync<VirtualPad>("createVirtualPad", new { slot = 0 });
}
catch (HelperException ex) when (ex.Code == "padBridgeDisabled")
{
    refusedDisabled = true;
}
Check(refusedDisabled, "createVirtualPad fails with padBridgeDisabled while the bridge is off");

await client.StopAsync();
Check(client.State.Status == BackendStatus.Unavailable, $"stop leaves backend unavailable (got {client.State.Status})");

Console.WriteLine("settings.json round-trip:");
var temp = Path.Combine(Path.GetTempPath(), "inputsplit-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    var settingsPath = Path.Combine(temp, "settings.json");
    await File.WriteAllTextAsync(settingsPath,
        """
        {
          "version": 1,
          "closeToTray": false,
          "theme": "light",
          "padBridge": true,
          "unknownKey": { "a": 1 },
          "gamepadTuning": { "leftDeadzone": 7 }
        }
        """);
    var store = new SettingsStore(settingsPath);
    var loaded = store.Load();
    Check(!loaded.CloseToTray, "loads closeToTray=false");
    Check(loaded.Theme == "light", "loads theme=light");
    Check(loaded.PadBridge, "loads padBridge=true");
    loaded.CloseToTray = true;
    loaded.Theme = "system";
    loaded.PadBridge = false;
    loaded.DefaultFeatures.BlockMouse = false;
    loaded.LastControllerSlot = 2;
    loaded.LastDisplayId = "DISPLAY2";
    await store.SaveAsync();
    var reread = new SettingsStore(settingsPath).Load();
    Check(reread.CloseToTray && reread.Theme == "system" && !reread.PadBridge, "typed fields persist");
    Check(!reread.DefaultFeatures.BlockMouse && reread.DefaultFeatures.BlockKeyboard, "defaultFeatures persist");
    Check(reread.LastControllerSlot == 2 && reread.LastDisplayId == "DISPLAY2", "last selections persist");
    var raw = await File.ReadAllTextAsync(settingsPath);
    Check(raw.Contains("unknownKey") && raw.Contains("\"a\": 1"), "unknown keys survive a save");
    Check(raw.Contains("\"leftDeadzone\": 7"), "gamepadTuning survives a save");
}
finally
{
    try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
}

return Finish();

int Finish()
{
    Console.WriteLine(failures.Count == 0 ? "smoke: PASS" : $"smoke: FAIL ({failures.Count})");
    return failures.Count == 0 ? 0 : 1;
}
