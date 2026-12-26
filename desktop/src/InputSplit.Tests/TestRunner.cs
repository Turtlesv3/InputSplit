using System.Text.Json;

namespace InputSplit.Tests;

internal sealed class TestContext : IAsyncDisposable
{
    private readonly List<string> _tempDirs = [];

    public int Assertions { get; private set; }
    public List<string> Failures { get; } = [];
    public string CurrentTest { get; set; } = "";

    public void Check(bool condition, string message)
    {
        Assertions++;
        if (!condition)
        {
            Failures.Add($"{CurrentTest} :: {message}");
            Console.WriteLine($"  FAIL {message}");
        }
    }

    public void Eq<T>(T actual, T expected, string message)
    {
        var ok = EqualityComparer<T>.Default.Equals(actual, expected);
        Check(ok, ok ? message : $"{message} (expected: {Show(expected)}, got: {Show(actual)})");
    }

    public void Near(double actual, double expected, double tolerance, string message)
    {
        var ok = Math.Abs(actual - expected) <= tolerance;
        Check(ok, ok ? message : $"{message} (expected {expected} +/- {tolerance}, got {actual})");
    }

    public T? Throws<T>(Action action, string message) where T : Exception
    {
        try
        {
            action();
            Check(false, $"{message} (no exception thrown)");
            return null;
        }
        catch (T ex)
        {
            Assertions++;
            return ex;
        }
        catch (Exception ex)
        {
            Check(false, $"{message} (wrong exception {ex.GetType().Name}: {ex.Message})");
            return null;
        }
    }

    public async Task<T?> ThrowsAsync<T>(Func<Task> action, string message) where T : Exception
    {
        try
        {
            await action();
            Check(false, $"{message} (no exception thrown)");
            return null;
        }
        catch (T ex)
        {
            Assertions++;
            return ex;
        }
        catch (Exception ex)
        {
            Check(false, $"{message} (wrong exception {ex.GetType().Name}: {ex.Message})");
            return null;
        }
    }

    public string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "inputsplit-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var dir in _tempDirs)
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                    break;
                }
                catch (IOException)
                {
                    await Task.Delay(50);
                }
                catch (UnauthorizedAccessException)
                {
                    await Task.Delay(50);
                }
            }
        }
    }

    private static string Show<T>(T value) => value switch
    {
        null => "null",
        string s => $"\"{s}\"",
        _ => value.ToString() ?? "null",
    };
}

internal sealed class TestRunner
{
    private readonly List<(string Name, Func<TestContext, Task> Body)> _cases = [];

    public void Add(string name, Action<TestContext> body) => _cases.Add((name, ctx =>
    {
        body(ctx);
        return Task.CompletedTask;
    }));

    public void AddAsync(string name, Func<TestContext, Task> body) => _cases.Add((name, body));

    public async Task<int> RunAsync()
    {
        await using var ctx = new TestContext();
        var passedCases = 0;
        var failedCases = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var (name, body) in _cases)
        {
            ctx.CurrentTest = name;
            var failuresBefore = ctx.Failures.Count;
            try
            {
                await body(ctx);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ctx.Check(false, $"unhandled {ex.GetType().Name}: {ex.Message}");
                Console.WriteLine(ex.StackTrace);
            }
            if (ctx.Failures.Count == failuresBefore)
            {
                passedCases++;
            }
            else
            {
                failedCases++;
                Console.WriteLine($"CASE FAIL {name}");
            }
        }
        sw.Stop();
        var failed = ctx.Failures.Count;
        var passed = ctx.Assertions - failed;
        Console.WriteLine();
        if (failed > 0)
        {
            Console.WriteLine("failures:");
            foreach (var failure in ctx.Failures) Console.WriteLine($"  - {failure}");
        }
        Console.WriteLine($"cases: {passedCases} passed, {failedCases} failed ({_cases.Count} total) in {sw.ElapsedMilliseconds} ms");
        Console.WriteLine($"pass: {passed}");
        Console.WriteLine($"fail: {failed}");
        Console.WriteLine(failed == 0 ? "tests: PASS" : "tests: FAIL");
        return failed == 0 ? 0 : 1;
    }
}
