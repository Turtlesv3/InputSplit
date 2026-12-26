using InputSplit.Core;

namespace InputSplit.Tests;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Contains("--fake-helper")) return FakeHelper.Run(args);
        var runner = new TestRunner();
        StoreTests.Register(runner);
        ModelTests.Register(runner);
        SeatTests.Register(runner);
        SessionTests.Register(runner);
        ParityTests.Register(runner);
        DesktopFeatureTests.Register(runner);
        NewFeatureTests.Register(runner);
        return await runner.RunAsync();
    }
}
