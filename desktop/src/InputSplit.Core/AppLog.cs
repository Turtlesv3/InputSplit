// Application log: in-memory ring buffer for the Logs page plus %APPDATA%\inputsplit\logs\inputsplit.log.
// Same privacy rule as the Electron build: process names, PIDs, feature names and codes,
// never window titles or typed text.
using System.Text;

namespace InputSplit.Core;

public sealed class LogEntry
{
    public DateTimeOffset Time { get; init; }
    public string Level { get; init; } = "info";
    public string Source { get; init; } = "app";
    public string Message { get; init; } = "";
}

public sealed class AppLog
{
    private const int MaxEntries = 1000;
    private const long MaxFileBytes = 2 * 1024 * 1024;

    private readonly object _gate = new();
    private readonly List<LogEntry> _entries = [];
    private StreamWriter? _writer;
    private bool _verbose;

    public AppLog(string? directory)
    {
        if (directory is null) return;
        try
        {
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, NativePaths.LogFileName);
            var info = new FileInfo(file);
            if (info.Exists && info.Length > MaxFileBytes)
            {
                var previous = Path.Combine(directory, NativePaths.LogPreviousFileName);
                File.Move(file, previous, overwrite: true);
            }
            var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        }
        catch (Exception)
        {
            // Logging must never prevent the app from starting.
            _writer = null;
        }
    }

    public bool Verbose
    {
        get
        {
            lock (_gate) return _verbose;
        }
        set
        {
            lock (_gate) _verbose = value;
        }
    }

    public event Action<LogEntry>? EntryAdded;

    public void Debug(string message) => Log("debug", "app", message);
    public void Info(string message) => Log("info", "app", message);
    public void Warn(string message) => Log("warn", "app", message);
    public void Error(string message) => Log("error", "app", message);

    public void Log(string level, string source, string message)
    {
        var normalizedLevel = level.ToLowerInvariant() switch
        {
            "debug" => "debug",
            "warn" or "warning" => "warn",
            "error" => "error",
            _ => "info",
        };
        var normalizedSource = source is "helper" or "hook" ? source : "app";

        LogEntry entry;
        lock (_gate)
        {
            if (normalizedLevel == "debug" && !_verbose) return;
            entry = new LogEntry
            {
                Time = DateTimeOffset.UtcNow,
                Level = normalizedLevel,
                Source = normalizedSource,
                Message = message,
            };
            _entries.Add(entry);
            if (_entries.Count > MaxEntries) _entries.RemoveAt(0);
            if (_writer is not null)
            {
                try
                {
                    _writer.WriteLine(
                        $"{entry.Time:O} {normalizedLevel.ToUpperInvariant()} [{normalizedSource}] {message}");
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    // Stop writing to a failed/disposed file; the in-memory ring keeps working.
                    try { _writer.Dispose(); }
                    catch (Exception disposeEx) when (disposeEx is IOException or ObjectDisposedException) { }
                    _writer = null;
                }
            }
        }

        try
        {
            EntryAdded?.Invoke(entry);
        }
        catch (Exception)
        {
        }
    }

    public IReadOnlyList<LogEntry> All()
    {
        lock (_gate) return [.. _entries];
    }

    public void Close()
    {
        lock (_gate)
        {
            if (_writer is null) return;
            try
            {
                _writer.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
            _writer = null;
        }
    }
}
