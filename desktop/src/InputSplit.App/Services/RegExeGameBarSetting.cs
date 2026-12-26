// The registry side of GameBarGuard, using reg.exe exactly like src/main/services/game-bar-guard.ts.
using System.Diagnostics;
using System.Globalization;
using System.IO;
using InputSplit.Core;

namespace InputSplit.App.Services;

public sealed class RegExeGameBarSetting : IGameBarSetting
{
    private const string Key = @"HKCU\Software\Microsoft\GameBar";
    private const string Value = "UseNexusForGameBarEnabled";
    private readonly string _regExe;

    public RegExeGameBarSetting(string? regExe = null)
    {
        _regExe = regExe ?? Path.Combine(
            Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows", "System32", "reg.exe");
    }

    public async Task<int?> ReadAsync()
    {
        try
        {
            var output = await RunAsync(["query", Key, "/v", Value]).ConfigureAwait(false);
            return GameBarGuard.ParseRegDword(output);
        }
        catch (Exception ex) when (IsRegFailure(ex))
        {
            return null; // the value (or the key) does not exist
        }
    }

    public async Task WriteAsync(int? value)
    {
        if (value is null)
        {
            try
            {
                await RunAsync(["delete", Key, "/v", Value, "/f"]).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsRegFailure(ex))
            {
            }
            return;
        }
        await RunAsync(["add", Key, "/v", Value, "/t", "REG_DWORD", "/d",
            value.Value.ToString(CultureInfo.InvariantCulture), "/f"]).ConfigureAwait(false);
    }

    private async Task<string> RunAsync(string[] args)
    {
        var start = new ProcessStartInfo(_regExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("reg.exe did not start.");
        var stdout = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidOperationException($"reg.exe exited with {process.ExitCode}.");
        return stdout;
    }

    private static bool IsRegFailure(Exception ex) =>
        ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException;
}
