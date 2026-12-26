// Installed-games library for the "Add from library" dialog: Steam, Epic Games and GOG.
// Read-only and best-effort: stores that are not installed simply contribute nothing.
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace InputSplit.Core;

public sealed class LibraryGame
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string ExeName { get; init; } = "";
    public string ExePath { get; init; } = "";
    public string Store { get; init; } = "";
}

public static partial class LibraryScanner
{
    private static readonly HashSet<string> IgnoredExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "unins000.exe", "unins001.exe", "uninstall.exe", "setup.exe", "install.exe",
        "vcredist_x64.exe", "vcredist_x86.exe", "dxsetup.exe", "dxwebsetup.exe",
        "dotnetfx35setup.exe", "ue4prereqsetup_x64.exe", "ueprereqsetup_x64.exe",
        "easyanticheat_setup.exe", "easyanticheat_eos_setup.exe", "unitycrashhandler64.exe",
        "unitycrashhandler32.exe", "crashreportclient.exe", "crashpad_handler.exe",
        "steamerrorreporter.exe", "steamerrorreporter64.exe", "nacl64.exe",
        "notification_helper.exe", "oalinst.exe", "physxsystemsoftware.msi",
    };

    // Steamworks redistributables, Proton, runtimes: installed "apps" that are not games.
    private static readonly HashSet<string> NonGameSteamAppIds = new(StringComparer.Ordinal)
    {
        "228980", "1070560", "1391110", "1628350", "250820",
    };

    public static IReadOnlyList<LibraryGame> Scan() => ScanWith(null, null, scanGog: true);

    /// <summary>Test seam: fixed roots instead of the registry/env discovery.</summary>
    internal static IReadOnlyList<LibraryGame> ScanWith(string[]? steamRoots, string[]? epicManifestDirectories, bool scanGog)
    {
        var games = new List<LibraryGame>();
        try { ScanSteam(games, steamRoots); } catch (Exception) { }
        try { ScanEpic(games, epicManifestDirectories); } catch (Exception) { }
        if (scanGog)
        {
            try { ScanGog(games); } catch (Exception) { }
        }
        return games
            .Where(g => g.Name.Length > 0 && g.ExeName.Length > 0 && !string.IsNullOrEmpty(g.ExePath) && File.Exists(g.ExePath))
            .GroupBy(g => g.ExePath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ----- Steam ------------------------------------------------------------------------

    private static void ScanSteam(List<LibraryGame> games, string[]? rootsOverride)
    {
        var roots = new List<string>();
        if (rootsOverride is not null)
        {
            foreach (var root in rootsOverride)
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
                if (!roots.Contains(root, StringComparer.OrdinalIgnoreCase)) roots.Add(root);
                TryAddSteamLibraryPaths(Path.Combine(root, "steamapps", "libraryfolders.vdf"), roots);
            }
        }
        else
        {
            var steamPath = ReadRegistryString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath")
                            ?? ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")
                            ?? ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
            if (!string.IsNullOrWhiteSpace(steamPath))
            {
                steamPath = steamPath.Replace('/', '\\');
                if (Directory.Exists(steamPath)) roots.Add(steamPath);
                TryAddSteamLibraryPaths(Path.Combine(steamPath, "steamapps", "libraryfolders.vdf"), roots);
            }
            foreach (var fallback in new[]
                     {
                         @"C:\Program Files (x86)\Steam",
                         @"C:\Program Files\Steam",
                         @"D:\SteamLibrary", @"E:\SteamLibrary",
                     })
            {
                if (Directory.Exists(fallback) && !roots.Contains(fallback, StringComparer.OrdinalIgnoreCase))
                    roots.Add(fallback);
            }
        }

        foreach (var root in roots)
        {
            var steamApps = Path.Combine(root, "steamapps");
            if (!Directory.Exists(steamApps)) continue;
            IEnumerable<string> manifests;
            try { manifests = Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"); }
            catch (Exception) { continue; }
            foreach (var manifest in manifests)
            {
                try
                {
                    var text = File.ReadAllText(manifest);
                    var name = MatchValue(text, NamePattern());
                    var installDir = MatchValue(text, InstallDirPattern());
                    if (name.Length == 0 || installDir.Length == 0) continue;
                    var fileId = Path.GetFileNameWithoutExtension(manifest);
                    var appId = fileId.StartsWith("appmanifest_", StringComparison.OrdinalIgnoreCase)
                        ? fileId["appmanifest_".Length..]
                        : fileId;
                    if (NonGameSteamAppIds.Contains(appId) || NonGameSteamNamePattern().IsMatch(name)) continue;
                    // Bit 4 = fully installed (an update in progress keeps it set); absent means complete.
                    var stateFlags = MatchValue(text, StateFlagsPattern());
                    if (stateFlags.Length > 0 &&
                        long.TryParse(stateFlags, NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags) &&
                        (flags & 4) == 0)
                        continue;
                    var folder = Path.Combine(steamApps, "common", installDir);
                    if (!Directory.Exists(folder)) continue;
                    var exe = PickExecutable(folder, name);
                    if (exe is null) continue;
                    games.Add(new LibraryGame
                    {
                        Id = "steam:" + Path.GetFileNameWithoutExtension(manifest),
                        Name = name,
                        ExeName = Path.GetFileName(exe),
                        ExePath = exe,
                        Store = "steam",
                    });
                }
                catch (Exception)
                {
                }
            }
        }
    }

    private static void TryAddSteamLibraryPaths(string vdfPath, List<string> roots)
    {
        if (!File.Exists(vdfPath)) return;
        string text;
        try { text = File.ReadAllText(vdfPath); }
        catch (Exception) { return; }
        foreach (Match match in PathPattern().Matches(text))
        {
            var path = match.Groups[1].Value.Replace("\\\\", "\\");
            if (Directory.Exists(path) && !roots.Contains(path, StringComparer.OrdinalIgnoreCase)) roots.Add(path);
        }
    }

    // ----- Epic Games -------------------------------------------------------------------

    private static void ScanEpic(List<LibraryGame> games, string[]? manifestsOverride)
    {
        var directories = manifestsOverride ?? new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Epic\EpicGamesLauncher\Data\Manifests"),
        };
        foreach (var manifests in directories) ScanEpicDirectory(games, manifests);
    }

    private static void ScanEpicDirectory(List<LibraryGame> games, string manifests)
    {
        if (!Directory.Exists(manifests)) return;
        foreach (var file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                if (root.TryGetProperty("bIsIncompleteInstall", out var incomplete) &&
                    incomplete.ValueKind == JsonValueKind.True)
                    continue;
                if (root.TryGetProperty("AppCategories", out var categories) &&
                    categories.ValueKind == JsonValueKind.Array &&
                    categories.GetArrayLength() > 0)
                {
                    var isGame = false;
                    foreach (var category in categories.EnumerateArray())
                    {
                        if (category.ValueKind == JsonValueKind.String &&
                            string.Equals(category.GetString(), "games", StringComparison.Ordinal))
                        {
                            isGame = true;
                            break;
                        }
                    }
                    if (!isGame) continue;
                }
                if (!TryGetString(root, "DisplayName", out var name) || name.Length == 0) continue;
                if (!TryGetString(root, "InstallLocation", out var location) || !Directory.Exists(location)) continue;
                string? launchPath = null;
                if (TryGetString(root, "LaunchExecutable", out var launch) && launch.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    var candidate = Path.Combine(location, launch.Replace('/', '\\').TrimStart('\\'));
                    if (File.Exists(candidate)) launchPath = candidate;
                }
                var picked = PickExecutable(location, name);
                // An Unreal launch stub only starts the real -Win64-Shipping executable.
                var exe = picked;
                if (launchPath is not null &&
                    (exe is null || !ShippingExePattern().IsMatch(Path.GetFileNameWithoutExtension(exe))))
                    exe = launchPath;
                if (exe is null) continue;
                games.Add(new LibraryGame
                {
                    Id = "epic:" + Path.GetFileNameWithoutExtension(file),
                    Name = name,
                    ExeName = Path.GetFileName(exe),
                    ExePath = exe,
                    Store = "epic",
                });
            }
            catch (Exception)
            {
            }
        }
    }

    // ----- GOG --------------------------------------------------------------------------

    private static void ScanGog(List<LibraryGame> games)
    {
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        foreach (var keyPath in new[] { @"SOFTWARE\WOW6432Node\GOG.com\Games", @"SOFTWARE\GOG.com\Games" })
        {
            try
            {
                using var root = hive.OpenSubKey(keyPath);
                if (root is null) continue;
                foreach (var name in root.GetSubKeyNames())
                {
                    using var gameKey = root.OpenSubKey(name);
                    var gameName = gameKey?.GetValue("gameName") as string;
                    var path = gameKey?.GetValue("path") as string;
                    var relativeExe = gameKey?.GetValue("exe") as string;
                    var dependsOn = gameKey?.GetValue("dependsOn") as string;
                    if (!string.IsNullOrEmpty(dependsOn)) continue;
                    if (string.IsNullOrWhiteSpace(gameName) || string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) continue;
                    var exe = "";
                    if (!string.IsNullOrWhiteSpace(relativeExe))
                    {
                        var candidate = Path.Combine(path, relativeExe.Replace('/', '\\').TrimStart('\\'));
                        if (File.Exists(candidate)) exe = candidate;
                    }
                    if (exe.Length == 0) exe = PickExecutable(path, gameName) ?? "";
                    if (exe.Length == 0) continue;
                    games.Add(new LibraryGame
                    {
                        Id = "gog:" + name,
                        Name = gameName,
                        ExeName = Path.GetFileName(exe),
                        ExePath = exe,
                        Store = "gog",
                    });
                }
            }
            catch (Exception)
            {
            }
        }
    }

    // ----- helpers ----------------------------------------------------------------------

    private static string ReadRegistryString(RegistryKey hive, string keyPath, string valueName)
    {
        try
        {
            using var key = hive.OpenSubKey(keyPath);
            return key?.GetValue(valueName) as string ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static string MatchValue(string text, Regex pattern)
    {
        var match = pattern.Match(text);
        return match.Success ? match.Groups[1].Value : "";
    }

    private static bool TryGetString(JsonElement root, string name, out string value)
    {
        value = "";
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var property)) return false;
        if (property.ValueKind != JsonValueKind.String) return false;
        value = property.GetString() ?? "";
        return true;
    }

    internal static string? PickExecutable(string folder, string gameName)
    {
        var candidates = new List<(string Path, int Score)>();
        var visited = 0;
        WalkExecutables(folder, 0, 3, gameName, folder, candidates, ref visited);
        return candidates
            .OrderByDescending(c => c.Score)
            .Select(c => c.Path)
            .FirstOrDefault();
    }

    private static void WalkExecutables(string directory, int depth, int maxDepth, string gameName, string root,
        List<(string Path, int Score)> candidates, ref int visited)
    {
        string[] files;
        try { files = Directory.GetFiles(directory, "*.exe", SearchOption.TopDirectoryOnly); }
        catch (Exception) { files = []; }
        foreach (var file in files)
        {
            if (++visited > 4000 || candidates.Count >= 200) return;
            AddCandidate(candidates, file, depth, gameName, root);
        }
        if (depth >= maxDepth) return;
        string[] directories;
        try { directories = Directory.GetDirectories(directory); }
        catch (Exception) { return; }
        foreach (var sub in directories)
        {
            if (visited > 4000 || candidates.Count >= 200) return;
            DirectoryInfo info;
            try
            {
                info = new DirectoryInfo(sub);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            }
            catch (Exception) { continue; }
            if (SkippedFolderPattern().IsMatch(info.Name)) continue;
            WalkExecutables(sub, depth + 1, maxDepth, gameName, root, candidates, ref visited);
        }
    }

    private static void AddCandidate(List<(string Path, int Score)> candidates, string file, int depth, string gameName, string folder)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        if (IgnoredExeNames.Contains(name) || IgnoredExeNames.Contains(Path.GetFileName(file))) return;
        var lower = name.ToLowerInvariant();
        if (lower.Contains("crash") || lower.Contains("setup") || lower.Contains("unins") || lower.Contains("helper") ||
            lower.Contains("report") || lower.StartsWith("vcredist") || lower.Contains("prereq") ||
            lower.Contains("update") || lower.Contains("bootstrap") || lower.Contains("installer"))
            return;
        var score = 100 - depth * 30;
        // Unreal games: the real exe is Binaries\Win64\<Game>-Win64-Shipping.exe; a top-level
        // stub only starts it, so rank the shipping executable above the stub.
        if (ShippingExePattern().IsMatch(name)) score += 50;
        var normalizedGame = Normalize(gameName);
        var normalizedFolder = Normalize(Path.GetFileName(folder));
        var normalizedExe = Normalize(name);
        if (normalizedGame.Length > 0)
        {
            if (normalizedExe == normalizedGame) score += 100;
            else if (normalizedExe.StartsWith(normalizedGame, StringComparison.Ordinal) ||
                     normalizedGame.StartsWith(normalizedExe, StringComparison.Ordinal))
                score += 60;
            else if (normalizedExe.Contains(normalizedGame, StringComparison.Ordinal) ||
                     normalizedGame.Contains(normalizedExe, StringComparison.Ordinal))
                score += 30;
        }
        if (normalizedFolder.Length > 0 && normalizedExe.Length >= 3 &&
            (normalizedExe == normalizedFolder ||
             normalizedExe.StartsWith(normalizedFolder, StringComparison.Ordinal) ||
             normalizedFolder.StartsWith(normalizedExe, StringComparison.Ordinal)))
            score += 20;
        if (lower.Contains("launcher")) score -= 20;
        var relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
        var folders = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
        if (X64FolderPattern().IsMatch(folders)) score += 5;
        if (X86FolderPattern().IsMatch(folders)) score -= 5;
        try { score += (int)Math.Min(20, Math.Max(0, Math.Log2(new FileInfo(file).Length / 100_000.0) * 2)); }
        catch (Exception) { }
        candidates.Add((file, score));
    }

    private static string Normalize(string text)
    {
        Span<char> buffer = stackalloc char[text.Length];
        var length = 0;
        foreach (var ch in text)
        {
            if (!char.IsLetterOrDigit(ch)) continue;
            buffer[length++] = char.ToLowerInvariant(ch);
        }
        return new string(buffer[..length]);
    }

    [GeneratedRegex("redistributable|steamvr|steam linux runtime|proton|dedicated server", RegexOptions.IgnoreCase)]
    private static partial Regex NonGameSteamNamePattern();

    [GeneratedRegex("\"stateflags\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex StateFlagsPattern();

    [GeneratedRegex("-win(64|gdk)-shipping$", RegexOptions.IgnoreCase)]
    private static partial Regex ShippingExePattern();

    [GeneratedRegex("^(_?commonredist|redist|redistributables?|__installer|_?installer|directx|dotnet|vcredist|prereqs?|prerequisites|_?support|crashreport\\w*|easyanticheat|battleye|thirdparty|engine|tools?|sdk|mods?|logs?|__overlay|\\..*)$", RegexOptions.IgnoreCase)]
    private static partial Regex SkippedFolderPattern();

    [GeneratedRegex("(^|/)(win64|x64|bin64|binaries/win64)(/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex X64FolderPattern();

    [GeneratedRegex("(^|/)(win32|x86|bin32)(/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex X86FolderPattern();

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex PathPattern();

    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex NamePattern();

    [GeneratedRegex("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex InstallDirPattern();
}
