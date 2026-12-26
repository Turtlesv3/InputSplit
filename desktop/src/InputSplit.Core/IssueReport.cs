// The diagnostics report and "Report a problem", which saves the report and opens a
// pre-filled GitHub issue for it. Window titles are personal data: only executable names
// leave this PC.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace InputSplit.Core;

public static class IssueReport
{
    private static readonly Regex AudioDevice = new(
        @"(Game sound (?:now plays|is back) on) [^\r\n]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Strips the user's profile path and audio endpoint names from exported text.</summary>
    public static string RedactText(string text, string? home = null)
    {
        var profile = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var output = string.IsNullOrEmpty(profile) ? text : text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        output = AudioDevice.Replace(output, "$1 (device name hidden)");
        return output;
    }

    public static string Build(
        string appVersion,
        BackendState backend,
        IReadOnlyList<SessionSnapshot> seats,
        JsonNode? settings,
        IReadOnlyList<LogEntry> logs,
        int maxLogs = 400,
        DateTimeOffset? now = null)
    {
        var isolation = new JsonArray();
        for (var seat = 0; seat < seats.Count; seat++)
        {
            var snap = seats[seat];
            var features = new JsonArray();
            foreach (var feature in snap.Features)
                features.Add(new JsonObject { ["name"] = feature.Name, ["state"] = feature.State, ["reason"] = feature.Reason });
            var warnings = new JsonArray();
            foreach (var warning in snap.Warnings)
                warnings.Add(new JsonObject { ["code"] = warning.Code, ["message"] = warning.Message });
            var item = new JsonObject
            {
                ["seat"] = seat,
                ["phase"] = PhaseText(snap.Phase),
                ["sessionId"] = snap.SessionId,
                ["target"] = snap.Target is null ? null : new JsonObject { ["exeName"] = snap.Target.ExeName },
                ["controllerSlot"] = snap.ControllerSlot,
                ["displayId"] = snap.DisplayId,
                ["startedAt"] = snap.StartedAt?.ToString("O"),
                ["features"] = features,
                ["warnings"] = warnings,
                ["limitations"] = new JsonArray(snap.Limitations.Select(text => (JsonNode?)JsonValue.Create(text)).ToArray()),
                ["errorCode"] = snap.ErrorCode,
                ["errorMessage"] = snap.ErrorMessage,
                ["endedReason"] = snap.EndedReason,
                ["counters"] = snap.Counters is null ? null : JsonSerializer.SerializeToNode(snap.Counters, JsonDefaults.Options),
                ["detectedApis"] = new JsonArray(snap.DetectedApis.Select(api => (JsonNode?)JsonValue.Create(api)).ToArray()),
                ["windowMoved"] = snap.WindowMoved,
            };
            isolation.Add(item);
        }

        var logArray = new JsonArray();
        foreach (var entry in logs.TakeLast(maxLogs))
            logArray.Add(RedactText($"{entry.Time:O} {entry.Level} [{entry.Source}] {entry.Message}"));

        var report = new JsonObject
        {
            ["generatedAt"] = (now ?? DateTimeOffset.UtcNow).ToString("O"),
            ["app"] = new JsonObject
            {
                ["version"] = appVersion,
                ["runtime"] = $".NET {Environment.Version}",
                ["platform"] = OperatingSystem.IsWindows() ? "win32" : Environment.OSVersion.Platform.ToString().ToLowerInvariant(),
            },
            ["backend"] = new JsonObject
            {
                ["status"] = backend.Status,
                ["reason"] = backend.Reason,
                ["helperVersion"] = backend.HelperVersion,
                ["windowsBuild"] = backend.WindowsBuild,
                ["isElevated"] = backend.IsElevated,
                ["hookDllFound"] = backend.HookDllFound,
                ["emergencyHotkey"] = backend.EmergencyHotkey,
                ["emergencyHotkeyRegistered"] = backend.EmergencyHotkeyRegistered,
            },
            ["isolation"] = isolation,
            ["settings"] = settings?.DeepClone(),
            ["logs"] = logArray,
        };
        return report.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static string BuildIssueUrl(
        string appVersion,
        BackendState backend,
        IReadOnlyList<SessionSnapshot> seats,
        string reportFileName,
        string repositoryUrl = "",
        string whatHappened = "What happened?",
        string expected = "What did you expect to happen?",
        string attach = "Please attach the report: drag {file} from the folder that just opened into this box.")
    {
        var repo = string.IsNullOrEmpty(repositoryUrl) ? ProductInfo.RepositoryUrl : repositoryUrl.TrimEnd('/');
        var sessions = seats.Select(SessionLine).Where(line => line is not null).Select(line => line!).ToList();
        var game = seats.Select(s => s.Target?.ExeName).FirstOrDefault(name => !string.IsNullOrEmpty(name));
        var system = new List<string> { $"InputSplit {appVersion}" };
        if (backend.WindowsBuild is int build) system.Add($"Windows build {build}");
        system.Add(string.IsNullOrEmpty(backend.HelperVersion) ? $"helper: {backend.Status}" : $"helper {backend.HelperVersion}");
        if (backend.IsElevated) system.Add("running as administrator");

        var lines = new List<string>
        {
            $"### {whatHappened}",
            "",
            "",
            $"### {expected}",
            "",
            "",
            "### Details",
            "",
            "- " + string.Join(" \u00b7 ", system),
        };
        lines.AddRange(sessions.Select(line => "- " + line));
        lines.Add("");
        lines.Add("> " + attach.Replace("{file}", $"`{reportFileName}`", StringComparison.Ordinal));
        var body = string.Join("\n", lines);
        if (body.Length > 6000) body = body[..6000];
        var title = game is null ? "Problem report" : $"Problem with {game}";
        return $"{repo}/issues/new?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
    }

    /// <summary>Saves a report in Downloads, never overwriting an earlier one; returns the path and file name.</summary>
    public static (string Path, string FileName) SaveReport(string report, DateTimeOffset? now = null, string? folder = null)
    {
        if (folder is null)
        {
            var downloads = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            try
            {
                if (!Directory.Exists(downloads)) Directory.CreateDirectory(downloads);
                folder = downloads;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                folder = System.IO.Path.GetTempPath();
            }
        }
        else
        {
            Directory.CreateDirectory(folder);
        }
        var stamp = (now ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd-HH-mm-ss");
        var fileName = $"inputsplit-report-{stamp}.txt";
        var path = System.IO.Path.Combine(folder, fileName);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var bytes = new UTF8Encoding(false).GetBytes(report);
                stream.Write(bytes, 0, bytes.Length);
                return (path, fileName);
            }
            catch (IOException) when (attempt < 20 && File.Exists(path))
            {
                fileName = $"inputsplit-report-{stamp}-{attempt}.txt";
                path = System.IO.Path.Combine(folder, fileName);
            }
        }
    }

    private static string? SessionLine(SessionSnapshot snap)
    {
        if (snap.Target is null) return null;
        var parts = new List<string> { $"`{snap.Target.ExeName}`", PhaseText(snap.Phase) };
        if (!string.IsNullOrEmpty(snap.EndedReason)) parts.Add($"ended: {snap.EndedReason}");
        if (!string.IsNullOrEmpty(snap.ErrorCode)) parts.Add($"error: {snap.ErrorCode}");
        var problems = snap.Features
            .Where(f => f.State is "failed" or "unsupported")
            .Select(f => $"{f.Name} {f.State}")
            .ToList();
        if (problems.Count > 0) parts.Add(string.Join(", ", problems));
        if (snap.DetectedApis.Count > 0) parts.Add($"APIs: {string.Join(", ", snap.DetectedApis)}");
        if (snap.Limitations.Count > 0) parts.Add($"limits: {string.Join(", ", snap.Limitations)}");
        return string.Join(" \u00b7 ", parts);
    }

    private static string PhaseText(IsolationPhase phase) => phase.ToString().ToLowerInvariant();
}
