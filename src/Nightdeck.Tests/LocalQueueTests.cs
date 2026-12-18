using System.IO;
using Nightdeck.Core;

namespace Nightdeck.Tests;

static class LocalQueueTests
{
    public static void Run()
    {
        TestExpandAndAdd();
        TestAdvanceWhenPlayerMovesToOwnQueue();
        TestStopWhenLastLocalTrackEndsAndPlayerMovesOn();
        TestStopEarlyAndExternalTakeoverDeactivate();
        TestSessionTitleSeekAndDeactivation();
        TestRepeatRestartsLocalTrack();
    }

    static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "nightdeck-queuetest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void TestExpandAndAdd()
    {
        string dir = TempDir();
        try
        {
            string sub = Path.Combine(dir, "album");
            Directory.CreateDirectory(sub);
            string a = Path.Combine(sub, "01-intro.wav");
            string b = Path.Combine(sub, "02-main.flac");
            string txt = Path.Combine(sub, "notes.txt");
            File.WriteAllBytes(a, [1]);
            File.WriteAllBytes(b, [2]);
            File.WriteAllText(txt, "ignore");

            var q = new LocalQueue();
            Guid? first = q.Add([dir]);
            TestHarness.Equal(q.Items.Count, 2, "expand picks only audio files");
            TestHarness.Equal(q.Items[0].DisplayName, "01-intro", "first item sorted");
            TestHarness.Equal(q.Items[1].DisplayName, "02-main", "second item sorted");
            TestHarness.Equal(first, q.Items[0].Id, "add returns first item when idle");

            q.Start(first!.Value);
            TestHarness.Equal(q.Highlighted, first, "highlighted while starting");
            TestHarness.Equal(q.HighlightedTitle, "01-intro", "highlightedTitle matches file name");
            q.Started("tok1");
            TestHarness.Check(q.IsActive, "active after started");
            TestHarness.Equal(q.Neighbor(1), q.Items[1].Id, "neighbor +1");
            TestHarness.Equal(q.Neighbor(-1), (Guid?)null, "neighbor -1 at start is null");

            // Adding while active does not return a row to start
            Guid? secondAdd = q.Add([a]);
            TestHarness.Equal(secondAdd, (Guid?)null, "add while active returns null");
            TestHarness.Equal(q.Items.Count, 3, "add while active appends");

            TestHarness.Check(q.Move(2, 0), "move reorders items");
            q.Remove([q.Items[0].Id]);
            TestHarness.Equal(q.Items.Count, 2, "remove drops item");
            q.Clear();
            TestHarness.Equal(q.Items.Count, 0, "clear empties queue");
            TestHarness.Equal(q.Highlighted, (Guid?)null, "clear removes highlight");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static void TestAdvanceWhenPlayerMovesToOwnQueue()
    {
        string dir = TempDir();
        try
        {
            string a = Path.Combine(dir, "one.wav");
            string b = Path.Combine(dir, "two.wav");
            File.WriteAllBytes(a, [1]);
            File.WriteAllBytes(b, [2]);

            var q = new LocalQueue();
            Guid first = q.Add([a, b])!.Value;
            Guid second = q.Items[1].Id;
            q.Start(first);
            q.Started("tokA");

            DateTime t0 = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
            // Status before player switches to our stream is ignored
            TestHarness.Equal(q.Update("http://other/yt", 3, "9", "play", 10, 200, t0), (LocalQueueStep?)null, "ignores pre-stream status");
            // Player reports our stream playing near the end
            TestHarness.Equal(q.Update("http://127.0.0.1:9999/tokA/one.wav", 3, "9", "play", 117, 120, t0), (LocalQueueStep?)null, "tracks our stream");
            // Player finishes our track and jumps to its own YouTube queue 3 seconds later
            var step = q.Update("http://other/yt-next", 4, "9", "play", 0, 240, t0.AddSeconds(3));
            TestHarness.Check(step.HasValue && !step.Value.IsStop && step.Value.NextId == second, "advances to next local track instead of player queue");
            TestHarness.Equal(q.Highlighted, second, "highlights next local track");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static void TestStopWhenLastLocalTrackEndsAndPlayerMovesOn()
    {
        string dir = TempDir();
        try
        {
            string a = Path.Combine(dir, "only.wav");
            File.WriteAllBytes(a, [1]);

            var q = new LocalQueue();
            Guid only = q.Add([a])!.Value;
            q.Start(only);
            q.Started("tokOnly");

            DateTime t0 = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
            q.Update("http://127.0.0.1:9999/tokOnly/only.wav", 1, "5", "play", 98, 100, t0);
            var step = q.Update("http://other/yt-next", 2, "5", "play", 0, 180, t0.AddSeconds(2));
            TestHarness.Check(step.HasValue && step.Value.IsStop, "stops player when last local track finishes and player moves on");
            TestHarness.Check(!q.IsActive, "deactivates after last local track");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static void TestStopEarlyAndExternalTakeoverDeactivate()
    {
        string dir = TempDir();
        try
        {
            string a = Path.Combine(dir, "a.wav");
            string b = Path.Combine(dir, "b.wav");
            File.WriteAllBytes(a, [1]);
            File.WriteAllBytes(b, [2]);

            var q = new LocalQueue();
            Guid first = q.Add([a, b])!.Value;
            q.Start(first);
            q.Started("tok1");
            DateTime t0 = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
            q.Update("http://127.0.0.1:9999/tok1/a.wav", 0, "1", "play", 20, 200, t0);

            // Early stop (user pressed stop)
            TestHarness.Equal(q.Update("http://127.0.0.1:9999/tok1/a.wav", 0, "1", "stop", 20, 200, t0.AddSeconds(1)), (LocalQueueStep?)null, "early stop does not advance");
            TestHarness.Check(!q.IsActive, "early stop deactivates");

            // External source takeover mid-track
            q.Start(first);
            q.Started("tok2");
            q.Update("http://127.0.0.1:9999/tok2/a.wav", 0, "1", "play", 20, 200, t0);
            TestHarness.Equal(q.Update("http://other/stream", 1, "1", "play", 0, 200, t0.AddSeconds(2)), (LocalQueueStep?)null, "external takeover does not advance");
            TestHarness.Check(!q.IsActive, "external takeover deactivates");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static void TestSessionTitleSeekAndDeactivation()
    {
        string dir = TempDir();
        try
        {
            string a = Path.Combine(dir, "My Local Song.wav");
            File.WriteAllBytes(a, [1, 2, 3]);

            var status = new PlayerStatus { Ok = true, State = "play", Title = "", TotalSeconds = 180, Secs = 10 };
            var client = new FakeClient
            {
                Host = "127.0.0.1",
                Status = _ => Task.FromResult(status),
                Poll = async (_, _, ct) => { await Task.Delay(5000, ct); return status; },
            };
            using var session = new PlayerSession(client, new AppSettings { Host = "127.0.0.1" });
            session.Start();
            // Wait briefly for initial GetStatusAsync to connect
            for (int i = 0; i < 40 && !session.Connected; i++) Thread.Sleep(25);
            TestHarness.Check(session.Connected, "session connected to FakeClient");

            // Normal track is seekable
            TestHarness.Check(session.CanSeek, "normal track with duration is seekable");

            // Start local track: no title from player -> falls back to file name, and seek is disabled
            Guid id = session.LocalQueue.Add([a])!.Value;
            session.LocalQueue.Start(id);
            TestHarness.Equal(session.ShownTitle, "My Local Song", "ShownTitle falls back to local file name when player title is empty");
            TestHarness.Check(!session.CanSeek, "CanSeek is false while local file is highlighted");

            // If player returns metadata title (e.g. ID3), ShownTitle keeps metadata title
            status = status with { Title = "Tagged Track Title", Album = "Tagged Album" };
            session.LocalQueue.Deactivate();
            TestHarness.Check(session.CanSeek, "CanSeek returns true after local queue deactivates");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
    static void TestRepeatRestartsLocalTrack()
    {
        string dir = TempDir();
        try
        {
            string a = Path.Combine(dir, "only.wav");
            string b = Path.Combine(dir, "second.wav");
            File.WriteAllBytes(a, [1]);
            File.WriteAllBytes(b, [2]);
            DateTime t0 = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

            foreach (int repeat in new[] { BluOs.RepeatTrack, BluOs.RepeatQueue })
            {
                var q = new LocalQueue();
                Guid only = q.Add([a])!.Value;
                q.Start(only);
                q.Started("tokOnly");
                q.Update("http://127.0.0.1:9999/tokOnly/only.wav", 1, "5", "play", 98, 100, t0, repeat);
                var step = q.Update("http://other/yt-next", 2, "5", "play", 0, 180, t0.AddSeconds(2), repeat);
                TestHarness.Check(step.HasValue && !step.Value.IsStop && step.Value.NextId == only, "repeat " + repeat + " restarts the only local track instead of YouTube");
                TestHarness.Equal(q.Highlighted, only, "repeat " + repeat + " keeps the local track highlighted");
            }

            // Repeat track replays the current track even when another local track follows.
            {
                var q = new LocalQueue();
                Guid first = q.Add([a, b])!.Value;
                q.Start(first);
                q.Started("tokA");
                q.Update("http://127.0.0.1:9999/tokA/only.wav", 1, "5", "play", 98, 100, t0, BluOs.RepeatTrack);
                var step = q.Update("http://other/yt-next", 2, "5", "play", 0, 180, t0.AddSeconds(2), BluOs.RepeatTrack);
                TestHarness.Check(step.HasValue && !step.Value.IsStop && step.Value.NextId == first, "repeat track replays the current local track");
            }

            // Repeat queue goes to the next local track, and from the last track back to the first.
            {
                var q = new LocalQueue();
                Guid first = q.Add([a, b])!.Value;
                Guid second = q.Items[1].Id;
                q.Start(first);
                q.Started("tokA");
                q.Update("http://127.0.0.1:9999/tokA/only.wav", 1, "5", "play", 98, 100, t0, BluOs.RepeatQueue);
                var step = q.Update("http://other/yt-next", 2, "5", "play", 0, 180, t0.AddSeconds(2), BluOs.RepeatQueue);
                TestHarness.Check(step.HasValue && !step.Value.IsStop && step.Value.NextId == second, "repeat queue advances to next local track");

                q.Started("tokB");
                q.Update("http://127.0.0.1:9999/tokB/second.wav", 1, "5", "play", 98, 100, t0.AddSeconds(3), BluOs.RepeatQueue);
                step = q.Update("http://other/yt-next", 2, "5", "play", 0, 180, t0.AddSeconds(5), BluOs.RepeatQueue);
                TestHarness.Check(step.HasValue && !step.Value.IsStop && step.Value.NextId == first, "repeat queue returns to first local track after the last");
            }

            // Repeat off still stops after the last local track.
            {
                var q = new LocalQueue();
                Guid only = q.Add([a])!.Value;
                q.Start(only);
                q.Started("tokOnly");
                q.Update("http://127.0.0.1:9999/tokOnly/only.wav", 1, "5", "play", 98, 100, t0, BluOs.RepeatOff);
                var step = q.Update("http://other/yt-next", 2, "5", "play", 0, 180, t0.AddSeconds(2), BluOs.RepeatOff);
                TestHarness.Check(step.HasValue && step.Value.IsStop, "repeat off stops after the last local track");
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
