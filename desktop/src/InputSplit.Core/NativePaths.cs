// Well-known locations, shared by the app and the smoke harness.
using System.Reflection;

namespace InputSplit.Core;

public static class NativePaths
{
    public const string AppId = "inputsplit";

    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppId);

    public static string LogsDirectory => Path.Combine(AppDataDirectory, "logs");

    public static string SettingsPath => Path.Combine(AppDataDirectory, "settings.json");
    public static string ProfilesPath => Path.Combine(AppDataDirectory, "profiles.json");
    public static string PlaytimePath => Path.Combine(AppDataDirectory, "playtime.json");
    public static string CompatHistoryPath => Path.Combine(AppDataDirectory, "compat-history.json");

    public static string AppVersion
    {
        get
        {
            var assembly = typeof(NativePaths).Assembly;
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return string.IsNullOrEmpty(informational) ? "0.1.0" : informational.Split('+')[0];
        }
    }

    /// <summary>Path to inputsplit-helper.exe, or null when it was not shipped next to the app.</summary>
    public static string? FindHelperExecutable()
    {
        var overridePath = Environment.GetEnvironmentVariable("INPUTSPLIT_HELPER_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)) return overridePath;

        var direct = Path.Combine(AppContext.BaseDirectory, "native", "inputsplit-helper.exe");
        if (File.Exists(direct)) return direct;

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 7 && directory is not null; depth++, directory = directory.Parent)
        {
            var candidates = new[]
            {
                Path.Combine(directory.FullName, "resources", "native", "inputsplit-helper.exe"),
                Path.Combine(directory.FullName, "native", "build", "bin", "inputsplit-helper.exe"),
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
