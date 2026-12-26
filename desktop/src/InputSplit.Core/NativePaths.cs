// Well-known locations, shared by the app, smoke harness and tests.
using System.Reflection;

namespace InputSplit.Core;

public static class NativePaths
{
    public static string HelperExeName => ProductInfo.HelperExeName;
    public static string PadExeName => ProductInfo.PadExeName;
    public static string HookDll64Name => ProductInfo.HookDll64Name;
    public static string HookDll32Name => ProductInfo.HookDll32Name;
    public const string LogFileName = "inputsplit.log";
    public const string LogPreviousFileName = "inputsplit.previous.log";
    public const string SettingsFileName = "settings.json";
    public const string ProfilesFileName = "profiles.json";
    public const string PlaytimeFileName = "playtime.json";
    public const string CompatHistoryFileName = "compat-history.json";
    public const string GameBarRestoreFileName = "gamebar-restore.json";
    public const string HelperPathEnv = "INPUTSPLIT_HELPER_PATH";

    public static string AppId => ProductInfo.Id;

    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppId);

    public static string LogsDirectory => Path.Combine(AppDataDirectory, "logs");

    public static string SettingsPath => Path.Combine(AppDataDirectory, SettingsFileName);
    public static string ProfilesPath => Path.Combine(AppDataDirectory, ProfilesFileName);
    public static string PlaytimePath => Path.Combine(AppDataDirectory, PlaytimeFileName);
    public static string CompatHistoryPath => Path.Combine(AppDataDirectory, CompatHistoryFileName);

    public static string UpdateCacheDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductInfo.Name, "updates");

    public static string AppVersion
    {
        get
        {
            var assembly = typeof(NativePaths).Assembly;
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrEmpty(informational)) return informational.Split('+')[0];
            var version = assembly.GetName().Version;
            return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }
    }

    /// <summary>Path to the helper executable, or null when it was not shipped next to the app.</summary>
    public static string? FindHelperExecutable()
    {
        var overridePath = Environment.GetEnvironmentVariable(HelperPathEnv);
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)) return overridePath;

        var direct = Path.Combine(AppContext.BaseDirectory, "native", HelperExeName);
        if (File.Exists(direct)) return direct;

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 7 && directory is not null; depth++, directory = directory.Parent)
        {
            var candidates = new[]
            {
                Path.Combine(directory.FullName, "resources", "native", HelperExeName),
                Path.Combine(directory.FullName, "native", "build", "bin", HelperExeName),
            };
            foreach (var candidate in candidates)
                if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static string? FindIcon(string name)
    {
        var local = Path.Combine(AppContext.BaseDirectory, "Assets", name);
        if (File.Exists(local)) return local;

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 7 && directory is not null; depth++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "resources", "icons", name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
