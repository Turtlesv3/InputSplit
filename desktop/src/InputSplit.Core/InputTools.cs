// Programs that sit between a controller and games: they add a virtual controller (and so
// can make a game see one pad twice) or turn buttons into keys.
using System.Diagnostics;

namespace InputSplit.Core;

public sealed record InputTool(string Id, string Name, IReadOnlyList<string> ProcessNames);

public static class InputTools
{
    public static readonly IReadOnlyList<InputTool> All =
    [
        new("steam", "Steam Input", ["steam.exe"]),
        new("ds4windows", "DS4Windows", ["ds4windows.exe"]),
        new("rewasd", "reWASD", ["rewasd.exe", "rewasdengine.exe"]),
        new("x360ce", "x360ce", ["x360ce.exe", "x360ce_x64.exe"]),
        new("dsx", "DSX (DualSenseX)", ["dsx.exe", "dualsensex.exe"]),
        new("betterjoy", "BetterJoy", ["betterjoy.exe", "betterjoyforcemu.exe"]),
        new("inputmapper", "InputMapper", ["inputmapper.exe"]),
        new("joytokey", "JoyToKey", ["joytokey.exe"]),
        new("antimicrox", "AntiMicroX", ["antimicrox.exe"]),
    ];

    /// <summary>The tools behind a list of running process names, in <see cref="All"/> order.</summary>
    public static IReadOnlyList<InputTool> FromProcesses(IEnumerable<string> running)
    {
        var names = new HashSet<string>(running.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        return All.Where(tool => tool.ProcessNames.Any(names.Contains)).ToList();
    }

    /// <summary>Tools with at least one process running now. Never throws.</summary>
    public static IReadOnlyList<InputTool> DetectRunning()
    {
        try
        {
            var names = Process.GetProcesses().Select(process =>
            {
                try
                {
                    var name = process.ProcessName.ToLowerInvariant();
                    return name.EndsWith(".exe", StringComparison.Ordinal) ? name : name + ".exe";
                }
                catch (InvalidOperationException)
                {
                    return "";
                }
                finally
                {
                    process.Dispose();
                }
            });
            return FromProcesses(names);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return [];
        }
    }

    private static string Normalize(string name)
    {
        var lower = name.Trim().ToLowerInvariant();
        var slash = lower.LastIndexOfAny(['\\', '/']);
        if (slash >= 0) lower = lower[(slash + 1)..];
        return lower.EndsWith(".exe", StringComparison.Ordinal) ? lower : lower + ".exe";
    }
}
