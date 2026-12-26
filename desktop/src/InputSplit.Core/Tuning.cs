// Controller tuning: dead zones, button remapping, player order and keyboard bindings.
// Stored under settings.json "gamepadTuning" in the same shape the Electron shell writes,
// and converted here to the payload the helper's setTuning request takes.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InputSplit.Core;

public sealed class GamepadTuningData
{
    public const int MaxDeadzonePercent = 60;

    public static readonly string[] Buttons =
    [
        "a", "b", "x", "y", "leftShoulder", "rightShoulder", "back", "start",
        "leftThumb", "rightThumb", "dpadUp", "dpadDown", "dpadLeft", "dpadRight",
    ];

    public static readonly string[] Bindings =
    [
        "a", "b", "x", "y", "leftShoulder", "rightShoulder", "back", "start",
        "leftThumb", "rightThumb", "dpadUp", "dpadDown", "dpadLeft", "dpadRight",
        "leftTrigger", "rightTrigger", "stickUp", "stickDown", "stickLeft", "stickRight",
    ];

    private static readonly Dictionary<string, int> ButtonBits = new(StringComparer.Ordinal)
    {
        ["a"] = 12,
        ["b"] = 13,
        ["x"] = 14,
        ["y"] = 15,
        ["leftShoulder"] = 8,
        ["rightShoulder"] = 9,
        ["back"] = 5,
        ["start"] = 4,
        ["leftThumb"] = 6,
        ["rightThumb"] = 7,
        ["dpadUp"] = 0,
        ["dpadDown"] = 1,
        ["dpadLeft"] = 2,
        ["dpadRight"] = 3,
    };

    private static readonly Dictionary<string, int> KeySlots = new(StringComparer.Ordinal)
    {
        ["leftTrigger"] = 16,
        ["rightTrigger"] = 17,
        ["stickUp"] = 18,
        ["stickDown"] = 19,
        ["stickLeft"] = 20,
        ["stickRight"] = 21,
    };

    public int LeftDeadzone { get; set; }
    public int RightDeadzone { get; set; }
    public int TriggerDeadzone { get; set; }
    public Dictionary<string, string> Remap { get; set; } = new(StringComparer.Ordinal);
    public int[] PlayerOrder { get; set; } = [0, 1, 2, 3];
    public Dictionary<string, int> Keys { get; set; } = new(StringComparer.Ordinal);

    public static GamepadTuningData Defaults() => new();

    public static GamepadTuningData FromJson(JsonNode? node)
    {
        var result = Defaults();
        if (node is not JsonObject obj) return result;

        result.LeftDeadzone = ClampPercent(ReadInt(obj, "leftDeadzone"));
        result.RightDeadzone = ClampPercent(ReadInt(obj, "rightDeadzone"));
        result.TriggerDeadzone = ClampPercent(ReadInt(obj, "triggerDeadzone"));

        if (obj["remap"] is JsonObject remap)
        {
            foreach (var (from, value) in remap)
            {
                if (!ButtonBits.ContainsKey(from) || value is not JsonValue v || !v.TryGetValue<string>(out var to))
                    continue;
                if (to != "off" && !ButtonBits.ContainsKey(to)) continue;
                if (to == from) continue;
                result.Remap[from] = to;
            }
        }

        if (obj["playerOrder"] is JsonArray order && order.Count >= 4)
        {
            var parsed = new int[4];
            var seen = new HashSet<int>();
            var valid = true;
            for (var i = 0; i < 4; i++)
            {
                if (order[i] is JsonValue v && v.TryGetValue<int>(out var slot) && slot is >= 0 and <= 3 && seen.Add(slot))
                    parsed[i] = slot;
                else
                {
                    valid = false;
                    break;
                }
            }
            if (valid) result.PlayerOrder = parsed;
        }

        if (obj["keys"] is JsonObject keys)
        {
            foreach (var (binding, value) in keys)
            {
                if (!Bindings.Contains(binding) || value is not JsonValue v) continue;
                if (v.TryGetValue<int>(out var vk) && vk is > 0 and < 255)
                    result.Keys[binding] = vk;
            }
        }
        return result;
    }

    public JsonObject ToJson()
    {
        var remap = new JsonObject();
        foreach (var (from, to) in Remap)
        {
            if (ButtonBits.ContainsKey(from) && (to == "off" || ButtonBits.ContainsKey(to)) && to != from)
                remap[from] = to;
        }
        var keys = new JsonObject();
        foreach (var (binding, vk) in Keys)
        {
            if (Bindings.Contains(binding) && vk is > 0 and < 255)
                keys[binding] = vk;
        }
        return new JsonObject
        {
            ["leftDeadzone"] = LeftDeadzone,
            ["rightDeadzone"] = RightDeadzone,
            ["triggerDeadzone"] = TriggerDeadzone,
            ["remap"] = remap,
            ["playerOrder"] = new JsonArray(PlayerOrder.Select(s => (JsonNode?)s).ToArray()),
            ["keys"] = keys,
        };
    }

    public bool IsDefault =>
        LeftDeadzone == 0 && RightDeadzone == 0 && TriggerDeadzone == 0 &&
        Remap.All(pair => pair.Key == pair.Value) &&
        PlayerOrder.SequenceEqual([0, 1, 2, 3]) &&
        Keys.Count == 0;

    public int[] BuildButtonMap()
    {
        var map = new int[16];
        for (var i = 0; i < map.Length; i++) map[i] = i;
        foreach (var (from, to) in Remap)
        {
            if (!ButtonBits.TryGetValue(from, out var bit)) continue;
            if (to == "off") map[bit] = 255;
            else if (ButtonBits.TryGetValue(to, out var target)) map[bit] = target;
        }
        return map;
    }

    public int[] BuildKeyMap()
    {
        var map = new int[22];
        foreach (var (binding, vk) in Keys)
        {
            if (vk is <= 0 or >= 255) continue;
            if (ButtonBits.TryGetValue(binding, out var bit)) map[bit] = vk;
            else if (KeySlots.TryGetValue(binding, out var slot)) map[slot] = vk;
        }
        return map;
    }

    /// <summary>Params for the helper's setTuning request (see TuningMessage in hook_protocol.h).</summary>
    public Dictionary<string, object?> ToHelperPayload(long sessionId) => new()
    {
        ["sessionId"] = sessionId,
        ["leftDeadzone"] = RoundJs(LeftDeadzone / 100.0 * 32767),
        ["rightDeadzone"] = RoundJs(RightDeadzone / 100.0 * 32767),
        ["triggerDeadzone"] = RoundJs(TriggerDeadzone / 100.0 * 255),
        ["buttonMap"] = BuildButtonMap(),
        ["playerSlots"] = PlayerOrder.ToArray(),
        ["keyMap"] = BuildKeyMap(),
    };

    public static int[] WithPlayerSlot(IReadOnlyList<int> order, int player, int slot)
    {
        var next = order.ToArray();
        if (player is < 0 or > 3 || slot is < 0 or > 3) return next;
        var other = Array.IndexOf(next, slot);
        if (other != -1) next[other] = next[player];
        next[player] = slot;
        return next;
    }

    public static int StickPercent(int x, int y) =>
        Math.Min(100, RoundJs(Math.Sqrt((double)x * x + (double)y * y) / 32767.0 * 100));

    // JavaScript Math.round (halves go up) to match the Electron tuning payload byte for byte.
    private static int RoundJs(double value) => (int)Math.Floor(value + 0.5);

    public static Dictionary<string, int> WasdPreset() => new(StringComparer.Ordinal)
    {
        ["stickUp"] = 0x57,
        ["stickLeft"] = 0x41,
        ["stickDown"] = 0x53,
        ["stickRight"] = 0x44,
        ["dpadUp"] = 0x26,
        ["dpadDown"] = 0x28,
        ["dpadLeft"] = 0x25,
        ["dpadRight"] = 0x27,
        ["a"] = 0x20,
        ["b"] = 0x1b,
        ["x"] = 0x45,
        ["y"] = 0x51,
        ["leftShoulder"] = 0x10,
        ["rightShoulder"] = 0x11,
        ["start"] = 0x0d,
        ["back"] = 0x09,
    };

    private static readonly Dictionary<int, string> KeyNames = new()
    {
        [0x08] = "Backspace",
        [0x09] = "Tab",
        [0x0d] = "Enter",
        [0x10] = "Shift",
        [0x11] = "Ctrl",
        [0x12] = "Alt",
        [0x13] = "Pause",
        [0x14] = "Caps Lock",
        [0x1b] = "Esc",
        [0x20] = "Space",
        [0x21] = "Page Up",
        [0x22] = "Page Down",
        [0x23] = "End",
        [0x24] = "Home",
        [0x25] = "\u2190",
        [0x26] = "\u2191",
        [0x27] = "\u2192",
        [0x28] = "\u2193",
        [0x2d] = "Insert",
        [0x2e] = "Delete",
        [0x6a] = "Num *",
        [0x6b] = "Num +",
        [0x6d] = "Num -",
        [0x6e] = "Num .",
        [0x6f] = "Num /",
        [0xba] = ";",
        [0xbb] = "=",
        [0xbc] = ",",
        [0xbd] = "-",
        [0xbe] = ".",
        [0xbf] = "/",
        [0xc0] = "`",
        [0xdb] = "[",
        [0xdc] = "\\",
        [0xdd] = "]",
        [0xde] = "'",
    };

    public static string KeyName(int vk)
    {
        if ((vk is >= 0x30 and <= 0x39) || (vk is >= 0x41 and <= 0x5a)) return ((char)vk).ToString();
        if (vk is >= 0x60 and <= 0x69) return "Num " + (vk - 0x60).ToString(CultureInfo.InvariantCulture);
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x6f).ToString(CultureInfo.InvariantCulture);
        return KeyNames.TryGetValue(vk, out var name) ? name : "0x" + vk.ToString("X", CultureInfo.InvariantCulture);
    }

    private static int ReadInt(JsonObject obj, string key)
    {
        if (obj[key] is not JsonValue value) return 0;
        if (value.TryGetValue<int>(out var i)) return i;
        if (value.TryGetValue<double>(out var d)) return (int)Math.Round(d);
        return 0;
    }

    private static int ClampPercent(int value) => Math.Clamp(value, 0, MaxDeadzonePercent);
}
