// Supervises inputsplit-helper.exe and speaks its NDJSON protocol.
//
// Supervision follows the same rules as the Electron build (docs/ARCHITECTURE.md):
// ping every 5 s, two missed pings kill the helper; an unexpected exit restarts it with
// 1/2/4 s back-off; three restarts in a minute stop the loop and surface "crashed".
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace InputSplit.Core;

public sealed class HelperClient : IAsyncDisposable
{
    private const int RestartWindowMs = 60_000;
    private const int MaxRestarts = 3;
    private static readonly JsonElement EmptyObject = JsonDocument.Parse("{}").RootElement.Clone();

    private readonly string? _executablePath;
    private readonly AppLog? _log;
    private readonly string? _arguments;
    private readonly int _restartBaseDelayMs;
    private readonly int _pingIntervalMs;
    private readonly int _pingTimeoutMs;
    private readonly object _stateLock = new();
    private readonly object _ctxLock = new();
    private readonly object _pendingLock = new();
    private readonly Dictionary<long, PendingRequest> _pending = [];
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly List<long> _restartTimes = [];
    private BackendState _state = BackendState.Initial;
    private LaunchContext? _ctx;
    private CancellationTokenSource? _superviseCts;
    private long _nextId;
    private int _missedPings;
    private bool _stopping;
    private bool _disposed;

    public HelperClient(string? executablePath, AppLog? log = null)
        : this(executablePath, log, null, 1000, 5000, 4000)
    {
    }

    /// <summary>Test seam: extra command-line arguments and shorter supervision timings.</summary>
    internal HelperClient(
        string? executablePath,
        AppLog? log,
        string? arguments,
        int restartBaseDelayMs = 1000,
        int pingIntervalMs = 5000,
        int pingTimeoutMs = 4000)
    {
        _executablePath = executablePath;
        _log = log;
        _arguments = arguments;
        _restartBaseDelayMs = Math.Max(1, restartBaseDelayMs);
        _pingIntervalMs = Math.Max(1, pingIntervalMs);
        _pingTimeoutMs = Math.Max(1, pingTimeoutMs);
    }

    public string? ExecutablePath => _executablePath;

    public BackendState State
    {
        get
        {
            lock (_stateLock) return _state;
        }
    }

    public event Action<BackendState>? StateChanged;
    public event Action<HelperEvent>? EventReceived;
    public event Action<string>? StandardError;

    public async Task StartAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        // Never leave a previous helper process orphaned when Start is called again.
        if (CurrentContext is not null) await StopAsync().ConfigureAwait(false);
        _stopping = false;
        _restartTimes.Clear();
        _missedPings = 0;
        _superviseCts?.Cancel();
        _superviseCts = new CancellationTokenSource();
        if (string.IsNullOrEmpty(_executablePath) || !File.Exists(_executablePath))
        {
            _log?.Error($"Helper not found at {_executablePath ?? "(no path)"}");
            MutateState(s => s with { Status = BackendStatus.Unavailable, Reason = "helperMissing" });
            return;
        }
        await LaunchAsync(_executablePath).ConfigureAwait(false);
    }

    public async Task RestartAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _restartTimes.Clear();
        await StopAsync().ConfigureAwait(false);
        _stopping = false;
        _missedPings = 0;
        _superviseCts?.Cancel();
        _superviseCts = new CancellationTokenSource();
        if (!string.IsNullOrEmpty(_executablePath))
            await LaunchAsync(_executablePath).ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        _stopping = true;
        _superviseCts?.Cancel();
        _missedPings = 0;
        var ctx = CurrentContext;
        if (ctx is null)
        {
            MutateState(s => s with { Status = BackendStatus.Unavailable, Reason = "stopped" });
            return;
        }

        try
        {
            await WriteLineAsync(ctx, new HelperRequest { Id = 0, Method = "shutdown", Params = new { } }, CancellationToken.None)
                .ConfigureAwait(false);
            ctx.Process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException or HelperException)
        {
            // The helper is already gone; the wait below settles the process.
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await ctx.Process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(ctx);
        }

        bool current;
        lock (_ctxLock) current = _ctx is null || ReferenceEquals(_ctx, ctx);
        if (current)
            MutateState(s => s with { Status = BackendStatus.Unavailable, Reason = "stopped" });
    }

    public async Task<HelloResult> HelloAsync(CancellationToken cancellationToken = default) =>
        await RequestAsync<HelloResult>("hello", null, TimeSpan.FromSeconds(10), cancellationToken)
            .ConfigureAwait(false);

    public async Task<T> RequestAsync<T>(
        string method,
        object? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var raw = await RequestRawAsync(method, parameters, timeout, cancellationToken).ConfigureAwait(false);
        if (typeof(T) == typeof(JsonElement)) return (T)(object)raw;
        try
        {
            var value = raw.Deserialize<T>(JsonDefaults.Options);
            if (value is null) throw new JsonException("null result");
            return value;
        }
        catch (JsonException ex)
        {
            throw new HelperException("protocolMismatch", $"Unexpected answer to \"{method}\": {ex.Message}");
        }
    }

    public async Task<JsonElement> RequestRawAsync(
        string method,
        object? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (_disposed) throw new HelperException("backendUnavailable", "The native helper is not running.");
        var ctx = CurrentContext;
        if (ctx is null || (State.Status != BackendStatus.Ready && method != "hello"))
            throw new HelperException("backendUnavailable", "The native helper is not running.");

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pendingLock) _pending[id] = new PendingRequest(ctx, tcs);

        try
        {
            var request = new HelperRequest { Id = id, Method = method, Params = parameters ?? new { } };
            await WriteLineAsync(ctx, request, cancellationToken).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(15), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new HelperException("helperTimeout", $"The helper did not answer \"{method}\" in time.");
        }
        finally
        {
            lock (_pendingLock) _pending.Remove(id);
        }
    }

    public async Task<bool> SetEmergencyHotkeyAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync<EmergencyHotkeyResult>(
            "setEmergencyHotkey", new { enabled }, cancellationToken: cancellationToken).ConfigureAwait(false);
        MutateState(s => s with
        {
            EmergencyHotkeyRegistered = result.Registered,
            EmergencyHotkey = result.Accelerator,
        });
        return result.Registered;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _superviseCts?.Cancel();
        _superviseCts?.Dispose();
        _superviseCts = null;
        _writeLock.Dispose();
    }

    // -----------------------------------------------------------------------------------

    private LaunchContext? CurrentContext
    {
        get
        {
            lock (_ctxLock) return _ctx;
        }
    }

    private async Task LaunchAsync(string path)
    {
        if (_stopping) return;
        MutateState(s => s with
        {
            Status = _restartTimes.Count > 0 ? BackendStatus.Restarting : BackendStatus.Starting,
            Reason = null,
        });
        _missedPings = 0;

        Process process;
        try
        {
            process = StartProcess(path);
        }
        catch (Exception ex)
        {
            _log?.Error($"Could not start the helper: {ex.Message}");
            MutateState(s => s with { Status = BackendStatus.Crashed, Reason = "helperStartFailed" });
            return;
        }

        var ctx = new LaunchContext(process);
        lock (_ctxLock) _ctx = ctx;
        process.Exited += (_, _) => HandleExit(ctx);
        _ = ReadLoopAsync(ctx);
        _ = ReadErrorLoopAsync(ctx);

        try
        {
            var hello = await RequestAsync<HelloResult>("hello", null, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            if (ctx.ExitHandled || !ReferenceEquals(CurrentContext, ctx)) return;
            if (hello.ProtocolVersion != 1)
            {
                _log?.Error($"Helper protocol {hello.ProtocolVersion} is not supported");
                Kill(ctx);
                return;
            }

            _log?.Info(
                $"Helper {hello.HelperVersion} ready (Windows build {hello.WindowsBuild}, elevated: {hello.IsElevated})");
            MutateState(s => new BackendState(
                BackendStatus.Ready,
                hello.HookDllFound ? null : "hookMissing",
                hello.HelperVersion,
                hello.WindowsBuild,
                hello.IsElevated,
                hello.HookDllFound,
                hello.EmergencyHotkey,
                false));
            _missedPings = 0;
            _ = PingLoopAsync(ctx, ctx.PingCts.Token);
        }
        catch (Exception ex) when (ex is HelperException or OperationCanceledException or IOException)
        {
            if (ctx.ExitHandled) return;
            _log?.Error($"Helper handshake failed: {ex.Message}");
            Kill(ctx);
            // If HandleExit has not run yet it will schedule the restart itself; otherwise
            // report the failed handshake directly.
            bool handledNow;
            lock (ctx.Gate) handledNow = ctx.ExitHandled;
            if (!handledNow)
                MutateState(s => s with { Status = BackendStatus.Crashed, Reason = "helperStartFailed" });
        }
    }

    private Process StartProcess(string path)
    {
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(path) ?? Environment.CurrentDirectory,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (!string.IsNullOrEmpty(_arguments)) info.Arguments = _arguments;
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        if (!process.Start()) throw new InvalidOperationException("Process.Start returned false");
        return process;
    }

    private async Task ReadLoopAsync(LaunchContext ctx)
    {
        try
        {
            while (true)
            {
                var line = await ctx.Process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                HandleLine(line);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // The process died; HandleExit reports it.
        }
        finally
        {
            HandleExit(ctx);
        }
    }

    private async Task ReadErrorLoopAsync(LaunchContext ctx)
    {
        try
        {
            while (true)
            {
                var line = await ctx.Process.StandardError.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                if (line.Length == 0) continue;
                _log?.Warn($"helper: {line}");
                RaiseEach(StandardError, line, "Standard error handler");
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    private void HandleLine(string line)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            _log?.Warn($"helper: unreadable output {Truncate(line, 200)}");
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            if (root.TryGetProperty("event", out var eventName) && eventName.ValueKind == JsonValueKind.String)
            {
                var name = eventName.GetString() ?? "";
                var data = root.TryGetProperty("data", out var payload) ? payload.Clone() : EmptyObject;
                RaiseEach(EventReceived, new HelperEvent(name, data), $"Event handler for \"{name}\"");
                return;
            }

            if (!root.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.Number)
                return;
            if (!idElement.TryGetInt64(out var id)) return;

            PendingRequest? pending;
            lock (_pendingLock)
            {
                if (!_pending.Remove(id, out pending)) return;
            }
            var tcs = pending.Tcs;

            if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                var code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String
                    ? c.GetString() ?? "helperError"
                    : "helperError";
                var message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                    ? m.GetString() ?? code
                    : code;
                tcs.TrySetException(new HelperException(code, message));
                return;
            }

            var result = root.TryGetProperty("result", out var value) ? value.Clone() : EmptyObject;
            tcs.TrySetResult(result);
        }
    }

    private void HandleExit(LaunchContext ctx)
    {
        lock (ctx.Gate)
        {
            if (ctx.ExitHandled) return;
            ctx.ExitHandled = true;
        }
        ctx.PingCts.Cancel();
        // Only this helper's own calls fail; a replacement helper may already be serving new requests.
        FailPending(ctx, "helperExited", "The native helper exited.");
        bool current;
        lock (_ctxLock)
        {
            current = ReferenceEquals(_ctx, ctx);
            if (current) _ctx = null;
        }
        if (!current) return;

        if (_stopping)
        {
            MutateState(s => s with { Status = BackendStatus.Unavailable, Reason = "stopped" });
            return;
        }

        // stdout can close before the process does; do not leave it running beside the replacement.
        Kill(ctx);
        _log?.Error($"Helper exited unexpectedly (code {SafeExitCode(ctx.Process)})");
        var now = Environment.TickCount64;
        _restartTimes.RemoveAll(t => now - t >= RestartWindowMs);
        if (_restartTimes.Count >= MaxRestarts)
        {
            MutateState(s => s with { Status = BackendStatus.Crashed, Reason = "helperCrashLoop" });
            return;
        }
        _restartTimes.Add(now);
        var delayMs = _restartBaseDelayMs * (1 << (_restartTimes.Count - 1));
        MutateState(s => s with { Status = BackendStatus.Restarting, Reason = "helperExited" });
        _ = RestartAfterDelayAsync(delayMs);
    }

    private async Task RestartAfterDelayAsync(int delayMs)
    {
        try
        {
            CancellationToken token;
            try
            {
                token = _superviseCts?.Token ?? CancellationToken.None;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            await Task.Delay(delayMs, token).ConfigureAwait(false);
            if (_stopping || _disposed || string.IsNullOrEmpty(_executablePath)) return;
            await LaunchAsync(_executablePath).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _log?.Error($"Helper restart failed: {ex.Message}");
            MutateState(s => s with { Status = BackendStatus.Crashed, Reason = "helperStartFailed" });
        }
    }

    private async Task PingLoopAsync(LaunchContext ctx, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(_pingIntervalMs, cancellationToken).ConfigureAwait(false);
                if (State.Status != BackendStatus.Ready) continue;
                if (!ReferenceEquals(CurrentContext, ctx)) return;
                try
                {
                    await RequestAsync<PingResult>("ping", null, TimeSpan.FromMilliseconds(_pingTimeoutMs), cancellationToken)
                        .ConfigureAwait(false);
                    _missedPings = 0;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    _missedPings++;
                    if (_missedPings >= 2)
                    {
                        _log?.Error("Helper is not responding; restarting it");
                        Kill(ctx);
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task WriteLineAsync(LaunchContext ctx, HelperRequest request, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(request, JsonDefaults.Options);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ctx.Process.StandardInput.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
            await ctx.Process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            throw new HelperException("helperExited", "The native helper is not accepting input.");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void FailPending(LaunchContext ctx, string code, string message)
    {
        List<TaskCompletionSource<JsonElement>> pending = [];
        lock (_pendingLock)
        {
            foreach (var (id, item) in _pending.ToArray())
            {
                if (!ReferenceEquals(item.Ctx, ctx)) continue;
                _pending.Remove(id);
                pending.Add(item.Tcs);
            }
        }
        foreach (var tcs in pending) tcs.TrySetException(new HelperException(code, message));
    }

    private static void Kill(LaunchContext ctx)
    {
        try
        {
            if (!ctx.Process.HasExited) ctx.Process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }
    }

    private static string SafeExitCode(Process process)
    {
        try
        {
            if (process.WaitForExit(1000)) return process.ExitCode.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }
        return "unknown";
    }

    private BackendState MutateState(Func<BackendState, BackendState> change)
    {
        BackendState next;
        lock (_stateLock)
        {
            next = change(_state);
            _state = next;
        }
        RaiseStateChanged(next);
        return next;
    }

    private void RaiseStateChanged(BackendState state) => RaiseEach(StateChanged, state, "Backend state handler");

    // One subscriber throwing must not stop the others or the read loop.
    private void RaiseEach<T>(Action<T>? handlers, T argument, string label)
    {
        if (handlers is null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action<T>>())
        {
            try
            {
                handler(argument);
            }
            catch (Exception ex)
            {
                _log?.Error($"{label} failed: {ex.Message}");
            }
        }
    }

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..length];

    private sealed class LaunchContext(Process process)
    {
        public Process Process { get; } = process;
        public CancellationTokenSource PingCts { get; } = new();
        public object Gate { get; } = new();
        public bool ExitHandled { get; set; }
    }

    private sealed class PendingRequest(LaunchContext ctx, TaskCompletionSource<JsonElement> tcs)
    {
        public LaunchContext Ctx { get; } = ctx;
        public TaskCompletionSource<JsonElement> Tcs { get; } = tcs;
    }
}

public sealed class EmergencyHotkeyResult
{
    public bool Registered { get; set; }
    public string Accelerator { get; set; } = "";
}
