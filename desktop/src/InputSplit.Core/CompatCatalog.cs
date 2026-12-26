// Built-in compatibility knowledge, keyed by executable name (mirrors shared/compatibility.ts).
//   launcher - a store or launcher window; isolating it does nothing for the game.
//   online   - an online game; InputSplit is meant for single-player and offline play.
//   blocked  - refused before anything is injected (anti-cheat the helper cannot see on disk).
namespace InputSplit.Core;

public sealed record CompatEntry(string Kind, string? AntiCheat);

public static class CompatCatalog
{
    private static readonly string[] Launchers =
    [
        "steam.exe", "steamwebhelper.exe", "epicgameslauncher.exe", "battle.net.exe",
        "eadesktop.exe", "origin.exe", "upc.exe", "ubisoftconnect.exe", "galaxyclient.exe",
        "riotclientservices.exe", "riotclientux.exe", "xboxpcapp.exe", "minecraftlauncher.exe",
        "playnite.desktopapp.exe", "playnite.fullscreenapp.exe", "heroic.exe", "itch.exe",
    ];

    private static readonly string[] Online =
    [
        "among us.exe", "left4dead2.exe", "warframe.x64.exe", "pathofexile_x64.exe",
        "pathofexilesteam.exe", "pathofexile_x64steam.exe", "wow.exe", "overwatch.exe",
        "ffxiv_dx11.exe", "gw2-64.exe",
    ];

    private static readonly string[] Vac =
    [
        "cs2.exe", "csgo.exe", "dota2.exe", "tf_win64.exe", "deadlock.exe", "project8.exe",
    ];

    private static readonly Dictionary<string, CompatEntry> Entries = Build();

    private static Dictionary<string, CompatEntry> Build()
    {
        var map = new Dictionary<string, CompatEntry>(StringComparer.OrdinalIgnoreCase)
        {
            ["robloxplayerbeta.exe"] = new("blocked", "Hyperion"),
        };
        foreach (var exe in Launchers) map[exe] = new("launcher", null);
        foreach (var exe in Online) map[exe] = new("online", null);
        foreach (var exe in Vac) map[exe] = new("blocked", "Valve Anti-Cheat (VAC)");
        return map;
    }

    public static CompatEntry? Lookup(string? exeName) =>
        string.IsNullOrEmpty(exeName) ? null : Entries.GetValueOrDefault(exeName);

    public static string BadgeText(string? kind) => kind switch
    {
        "launcher" => "Launcher",
        "online" => "Online",
        "blocked" => "Protected",
        _ => "",
    };

    public static string BadgeTone(string? kind) => kind switch
    {
        "blocked" => "danger",
        "online" => "warning",
        "launcher" => "warning",
        _ => "neutral",
    };

    public static string HistoryBadgeText(string? outcome) => outcome switch
    {
        "works" => "Worked before",
        "limited" => "Limited before",
        "failed" => "Failed before",
        _ => "",
    };

    public static string HistoryBadgeTone(string? outcome) => outcome switch
    {
        "works" => "success",
        "limited" => "info",
        "failed" => "warning",
        _ => "neutral",
    };
}
