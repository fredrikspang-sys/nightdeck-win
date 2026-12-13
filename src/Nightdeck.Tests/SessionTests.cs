using Nightdeck.Core;
using Nightdeck;

namespace Nightdeck.Tests;

static class SessionTests
{
    public static void Run() => RunAsync().GetAwaiter().GetResult();

    static async Task RunAsync()
    {
        var client = new FakeClient { Host = "127.0.0.1", Port = 11000 };
        var first = new PlayerStatus { Ok = true, State = "play", Title = "One", Etag = "a", Volume = 20, Song = 1 };
        var second = new PlayerStatus { Ok = true, State = "play", Title = "Two", Etag = "b", Volume = 20, Song = 1 };
        var releasePoll = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseAdd = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var addEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int pauses = 0;
        int volumes = 0;
        client.Status = _ => Task.FromResult(first);
        client.Poll = async (_, _, ct) =>
        {
            await releasePoll.Task.WaitAsync(ct);
            return second;
        };
        client.Add = async (_, _, ct) =>
        {
            addEntered.TrySetResult(true);
            await releaseAdd.Task.WaitAsync(ct);
            return 4;
        };
        client.PauseToggle = _ =>
        {
            Interlocked.Increment(ref pauses);
            return Task.CompletedTask;
        };
        client.Volume = (_, _) =>
        {
            Interlocked.Increment(ref volumes);
            return Task.CompletedTask;
        };

        var session = new PlayerSession(client, new AppSettings());
        try
        {
            session.Start();
            TestHarness.Check(await Until(() => session.Connected && session.Status.Title == "One"), "the first status is applied");

            var add = session.AddBrowseItemAsync(new BrowseItem { Text = "Album", PlayUrl = "/Add?album=1" }, playNow: false);
            TestHarness.Check(await Until(() => addEntered.Task.IsCompleted), "the add reached the player");

            releasePoll.TrySetResult(true);
            TestHarness.Check(await Until(() => session.Status.Title == "Two"), "status updates while a large add is still running");

            var pause = session.PlayPauseAsync();
            var volume = session.SetVolumeAsync(30);
            var both = await Task.WhenAny(Task.WhenAll(pause, volume), Task.Delay(3000));
            TestHarness.Check(pause.IsCompleted && volume.IsCompleted && both.IsCompleted, "pause and volume finish during the add");
            TestHarness.Check(!add.IsCompleted, "the add was still in progress");
            TestHarness.Equal(Volatile.Read(ref pauses), 1, "pause was sent");
            TestHarness.Equal(Volatile.Read(ref volumes), 1, "volume was sent");

            releaseAdd.TrySetResult(true);
            await add;
            TestHarness.Equal(session.Message, "Added to queue", "the add still reports when it finishes");
        }
        finally
        {
            releasePoll.TrySetResult(true);
            releaseAdd.TrySetResult(true);
            session.Dispose();
        }
    }

    static async Task<bool> Until(Func<bool> done)
    {
        var end = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < end)
        {
            if (done()) return true;
            await Task.Delay(15);
        }
        return done();
    }
}
