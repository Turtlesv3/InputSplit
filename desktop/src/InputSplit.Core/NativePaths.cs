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
    private const string NativeResourcePrefix = "InputSplit.Core.Native.";

    public static string AppId => ProductInfo.Id;

    /// <summary>Native files shipped in the app: helper, pad CLI and both hook DLLs.</summary>
    public static IReadOnlyList<string> NativeFileNames { get; } =
        [HelperExeName, PadExeName, HookDll64Name, HookDll32Name];

    /// <summary>
    /// Per-version per-user cache where native files embedded in a single-file build are
    /// extracted. Helpers must run from disk, so the exe carries them as resources and
    /// materialises them on first launch.
    /// </summary>
    public static string NativeCacheDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ProductInfo.Name, "native", AppVersion);

    public static bool HasEmbeddedNative()
    {
        var assembly = typeof(NativePaths).Assembly;
        return NativeFileNames.All(name => assembly.GetManifestResourceInfo(NativeResourcePrefix + name) is not null);
    }

    /// <summary>
    /// Writes the embedded helper, pad CLI and hook DLLs to <paramref name="directory"/>
    /// (the version cache by default) when missing or replaced. Returns the directory, or
    /// null when this build has no embedded native files.
    /// </summary>
    public static string? ExtractEmbeddedNative(string? directory = null)
    {
        var assembly = typeof(NativePaths).Assembly;
        if (!HasEmbeddedNative()) return null;
        var target = directory ?? NativeCacheDirectory;
        Directory.CreateDirectory(target);
        foreach (var name in NativeFileNames)
        {
            using var resource = assembly.GetManifestResourceStream(NativeResourcePrefix + name)
                ?? throw new InvalidOperationException($"Embedded native resource {name} is missing.");
            var path = Path.Combine(target, name);
            var info = new FileInfo(path);
            if (info.Exists && info.Length == resource.Length) continue;
            var temp = Path.Combine(target, $"{name}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    resource.CopyTo(output);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        return target;
    }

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

    private static string? TryExtractEmbeddedNative()
    {
        try
        {
            var directory = ExtractEmbeddedNative();
            return directory is null ? null : Path.Combine(directory, HelperExeName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Path to the helper executable, or null when it was not shipped with the app.</summary>
    public static string? FindHelperExecutable()
    {
        var overridePath = Environment.GetEnvironmentVariable(HelperPathEnv);
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath)) return overridePath;

        // Single-file builds carry their own native files; prefer them over any leftover
        // native folder from an older installed version.
        var embedded = TryExtractEmbeddedNative();
        if (embedded is not null && File.Exists(embedded)) return embedded;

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
