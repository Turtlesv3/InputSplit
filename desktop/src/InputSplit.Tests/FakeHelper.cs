using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InputSplit.Core;

namespace InputSplit.Tests;

/// <summary>
/// In-process stand-in for inputsplit-helper.exe. The test executable re-launches itself with
/// --fake-helper so HelperClient's real process spawning, pipes and NDJSON framing are exercised.
/// </summary>
internal static class FakeHelper
{
    public static int Run(string[] args)
    {
        Console.InputEncoding = new UTF8Encoding(false);
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        var protocolVersion = ArgInt(args, "--protocol=", 1);
        var hookFound = !args.Contains("--hook-missing");
        if (args.Contains("--crash")) return 7;

        var started = Environment.TickCount64;
        var sessions = new Dictionary<long, SessionStatus>();
        var calls = new JsonArray();
        long nextSession = 0;
        var hangPing = false;
        var stopWithoutEnded = false;
        string? failStartCode = null;
        string? failStartMessage = null;
        string? checkExePath = null;
        string? checkAntiCheat = null;
        var checkBlockers = new List<Finding>();
        var checkWarnings = new List<Finding>();

        void Send(object payload) => stdout.WriteLine(JsonSerializer.Serialize(payload, JsonDefaults.Options));

        while (true)
        {
            var line = Console.In.ReadLine();
            if (line is null) return 0;
            if (line.Length == 0) continue;

            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number ? idEl.GetInt64() : 0;
            var method = root.TryGetProperty("method", out var mEl) ? mEl.GetString() ?? "" : "";
            var p = root.TryGetProperty("params", out var paramsEl) && paramsEl.ValueKind == JsonValueKind.Object
                ? paramsEl
                : default;

            void Ok(object? result = null) => Send(new { id, result = result ?? new { } });
            void Err(string code, string message) => Send(new { id, error = new { code, message } });
            void Emit(string name, object? data = null) => Send(new { @event = name, data = data ?? new { } });

            if (!method.StartsWith("test:", StringComparison.Ordinal) && method is not ("hello" or "ping" or "shutdown"))
            {
                var entry = new JsonObject { ["method"] = method };
                if (p.ValueKind == JsonValueKind.Object) entry["params"] = JsonNode.Parse(p.GetRawText());
                calls.Add(entry);
            }

            switch (method)
            {
                case "hello":
                    Ok(new HelloResult
                    {
                        HelperVersion = "9.9.9-test",
                        ProtocolVersion = protocolVersion,
                        HookProtocolVersion = 1,
                        Architecture = "x64",
                        WindowsBuild = 22631,
                        IsElevated = false,
                        Pid = Environment.ProcessId,
                        HookDllFound = hookFound,
                        EmergencyHotkey = "Ctrl+Alt+F12",
                    });
                    break;

                case "ping":
                    if (!hangPing)
                        Ok(new { uptimeMs = (double)(Environment.TickCount64 - started) });
                    break;

                case "checkTarget":
                    Ok(new TargetCheck
                    {
                        Pid = GetInt(p, "pid", 0),
                        ExePath = checkExePath,
                        Architecture = "x64",
                        Blockers = checkBlockers.Select(f => new Finding { Code = f.Code, Message = f.Message }).ToList(),
                        Warnings = checkWarnings.Select(f => new Finding { Code = f.Code, Message = f.Message }).ToList(),
                        AntiCheat = checkAntiCheat,
                    });
                    break;

                case "startIsolation":
                    if (failStartCode is not null)
                    {
                        Err(failStartCode, failStartMessage ?? failStartCode);
                        break;
                    }
                    var requested = new List<string>();
                    if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("features", out var features) &&
                        features.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var name in FeatureNames.All)
                        {
                            if (features.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True)
                                requested.Add(name);
                        }
                    }
                    int? slot = null;
                    if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("xinputSlot", out var slotEl) &&
                        slotEl.ValueKind == JsonValueKind.Number)
                        slot = slotEl.GetInt32();
                    long hwnd = 0;
                    if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("hwnd", out var hwndEl) &&
                        hwndEl.ValueKind == JsonValueKind.Number)
                        hwnd = hwndEl.GetInt64();
                    var newSessionId = ++nextSession;
                    var newStatus = new SessionStatus
                    {
                        SessionId = newSessionId,
                        Pid = GetInt(p, "pid", 0),
                        ArchitectureBits = 64,
                        Requested = requested,
                        Active = [.. requested],
                        Failed = [],
                        DetectedApis = [],
                        GameWindow = hwnd,
                        SubclassedWindows = 1,
                        XinputSlot = slot,
                        Counters = new SessionCounters(),
                        FrameStats = null,
                        UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    };
                    sessions[newSessionId] = newStatus;
                    Ok(newStatus);
                    break;

                case "stopIsolation":
                {
                    var stoppedId = GetLong(p, "sessionId", 0);
                    if (!sessions.Remove(stoppedId, out var stopped))
                    {
                        Err("sessionNotFound", "No such session.");
                        break;
                    }
                    if (!stopWithoutEnded)
                        Emit("sessionEnded", new SessionEnded { SessionId = stoppedId, Pid = stopped.Pid, Reason = SessionEndReasons.Stopped });
                    Ok(new { });
                    break;
                }

                case "moveWindow":
                    Ok(new MoveWindowResult
                    {
                        Previous = new PixelRect { X = 10, Y = 20, Width = 800, Height = 600 },
                        Current = new PixelRect { X = 1920, Y = 0, Width = 800, Height = 600 },
                    });
                    break;

                case "routeAudio":
                    Ok(new AudioRouteResult { Routed = true, Device = "Test Speakers" });
                    break;

                case "restoreWindowRect":
                    Ok(new { restored = true });
                    break;

                case "shutdown":
                    Ok(new { });
                    return 0;

                case "test:updateSession":
                {
                    var updateId = GetLong(p, "sessionId", 0);
                    if (!sessions.TryGetValue(updateId, out var updatedStatus))
                    {
                        Err("sessionNotFound", "No such session.");
                        break;
                    }
                    if (p.ValueKind == JsonValueKind.Object)
                    {
                        if (p.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.Array)
                            updatedStatus.Active = ReadStrings(active);
                        if (p.TryGetProperty("failed", out var failed) && failed.ValueKind == JsonValueKind.Array)
                            updatedStatus.Failed = ReadStrings(failed);
                        if (p.TryGetProperty("requested", out var req) && req.ValueKind == JsonValueKind.Array)
                            updatedStatus.Requested = ReadStrings(req);
                        if (p.TryGetProperty("detectedApis", out var apis) && apis.ValueKind == JsonValueKind.Array)
                            updatedStatus.DetectedApis = ReadStrings(apis);
                        if (p.TryGetProperty("subclassedWindows", out var sub) && sub.ValueKind == JsonValueKind.Number)
                            updatedStatus.SubclassedWindows = sub.GetInt32();
                        if (p.TryGetProperty("counters", out var counters) && counters.ValueKind == JsonValueKind.Object)
                            updatedStatus.Counters = counters.Deserialize<SessionCounters>(JsonDefaults.Options) ?? new SessionCounters();
                    }
                    updatedStatus.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    Emit("sessionStatus", updatedStatus);
                    Ok(new { });
                    break;
                }

                case "test:emit":
                {
                    var name = GetString(p, "name", "");
                    if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("data", out var data))
                        Send(new { @event = name, data });
                    else
                        Emit(name, new { });
                    Ok(new { });
                    break;
                }

                case "test:exit":
                    Ok(new { });
                    return 3;

                case "test:hang":
                    // Never answers.
                    break;

                case "test:hangPing":
                    hangPing = GetBool(p, "enabled", true);
                    Ok(new { });
                    break;

                case "test:setCheck":
                    checkExePath = null;
                    checkAntiCheat = null;
                    checkBlockers.Clear();
                    checkWarnings.Clear();
                    if (p.ValueKind == JsonValueKind.Object)
                    {
                        if (p.TryGetProperty("exePath", out var exe) && exe.ValueKind == JsonValueKind.String)
                            checkExePath = exe.GetString();
                        if (p.TryGetProperty("antiCheat", out var ac) && ac.ValueKind == JsonValueKind.String)
                            checkAntiCheat = ac.GetString();
                        if (p.TryGetProperty("blockers", out var blockers) && blockers.ValueKind == JsonValueKind.Array)
                            checkBlockers.AddRange(blockers.Deserialize<List<Finding>>(JsonDefaults.Options) ?? []);
                        if (p.TryGetProperty("warnings", out var warnings) && warnings.ValueKind == JsonValueKind.Array)
                            checkWarnings.AddRange(warnings.Deserialize<List<Finding>>(JsonDefaults.Options) ?? []);
                    }
                    Ok(new { });
                    break;

                case "test:failStart":
                    failStartCode = GetString(p, "code", "startFailed");
                    failStartMessage = GetString(p, "message", failStartCode);
                    Ok(new { });
                    break;

                case "test:clearFailStart":
                    failStartCode = null;
                    failStartMessage = null;
                    Ok(new { });
                    break;

                case "test:stopWithoutEnded":
                    stopWithoutEnded = GetBool(p, "enabled", true);
                    Ok(new { });
                    break;

                case "test:error":
                    Err(GetString(p, "code", "testError"), GetString(p, "message", "Test error"));
                    break;

                case "test:calls":
                    Ok(new { calls });
                    break;

                case "test:clearCalls":
                    calls.Clear();
                    Ok(new { });
                    break;

                default:
                    Err("unknownMethod", $"Unknown method {method}.");
                    break;
            }
        }
    }

    private static int ArgInt(string[] args, string prefix, int fallback)
    {
        foreach (var arg in args)
        {
            if (!arg.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (int.TryParse(arg[prefix.Length..], out var value)) return value;
        }
        return fallback;
    }

    private static string GetString(JsonElement p, string name, string fallback) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? fallback
            : fallback;

    private static int GetInt(JsonElement p, string name, int fallback) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number &&
        el.TryGetInt32(out var value)
            ? value
            : fallback;

    private static long GetLong(JsonElement p, string name, long fallback) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number &&
        el.TryGetInt64(out var value)
            ? value
            : fallback;

    private static bool GetBool(JsonElement p, string name, bool fallback) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out var el) &&
        el.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? el.GetBoolean()
            : fallback;

    private static List<string> ReadStrings(JsonElement array)
    {
        var list = new List<string>();
        foreach (var item in array.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String) list.Add(item.GetString() ?? "");
        return list;
    }
}
