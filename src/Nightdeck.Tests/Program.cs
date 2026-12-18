namespace Nightdeck.Tests;

static class TestHarness
{
    public static int Failed;

    public static void Check(bool ok, string name)
    {
        if (ok) Console.WriteLine("ok   " + name);
        else
        {
            Console.WriteLine("FAIL " + name);
            Failed++;
        }
    }

    public static void Equal<T>(T actual, T expected, string name)
        => Check(EqualityComparer<T>.Default.Equals(actual, expected), name + " (got " + actual + ", expected " + expected + ")");
}

static class Program
{
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--serve-mock") return ServeMock(args.Length > 1 && args[1] == "--live");
        ParserTests.Run();
        ClientTests.Run();
        IntegrationTests.Run();
        LibraryTests.Run();
        CommandTests.Run();
        SleepTests.Run();
        DiscoveryTests.Run();
        GroupTests.Run();
        NetworkShareTests.Run();
        YtmTests.Run();
        ServiceTests.Run();
        CacheTests.Run();
        BehaviorTests.Run();
        SessionTests.Run();
        LocalFileTests.Run();
        LocalQueueTests.Run();
        if (TestHarness.Failed != 0)
        {
            Console.WriteLine(TestHarness.Failed + " failed");
            return 1;
        }
        Console.WriteLine("All tests passed.");
        return 0;
    }

    /// <summary>Loopback player for screenshots. Prints host:port, then waits until killed.</summary>
    static int ServeMock(bool live)
    {
        using var mock = new Nightdeck.Mock.MockPlayer { YoutubeMusic = true, LiveHome = live };
        mock.Start();
        Console.WriteLine("127.0.0.1:" + mock.Port);
        Console.Out.Flush();
        new ManualResetEvent(false).WaitOne();
        return 0;
    }
}
