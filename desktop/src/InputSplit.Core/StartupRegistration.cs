// "Start with Windows" lives in HKCU Run, the same place the Electron build used.
using Microsoft.Win32;

namespace InputSplit.Core;

public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "InputSplit";

    public static void Apply(bool enabled, string executablePath, AppLog? log = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return;
            if (enabled)
                key.SetValue(ValueName, $"\"{executablePath}\" --hidden");
            else if (key.GetValue(ValueName) is not null)
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log?.Warn($"Could not update the login item: {ex.Message}");
        }
    }
}
