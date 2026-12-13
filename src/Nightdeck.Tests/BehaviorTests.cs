using Nightdeck.Core;
using Nightdeck;

namespace Nightdeck.Tests;

static class BehaviorTests
{
    public static void Run()
    {
        Covers();
        Links();
        SearchBack();
        LibraryGate();
        Tray();
        Settings();
        FormatHold();
    }

    static void Covers()
    {
        var a = CoverRef.For("192.168.1.9", 11000, new PlayerStatus { Image = "", Service = "LocalMusic", SongId = "1", Title = "Alpha" });
        var b = CoverRef.For("192.168.1.9", 11000, new PlayerStatus { Image = "", Service = "LocalMusic", SongId = "2", Title = "Beta" });
        TestHarness.Check(a.CacheKey.Length > 0 && a.CacheKey != b.CacheKey, "fallback art is not one key for every track");
        TestHarness.Equal(a.FetchUrl, b.FetchUrl, "the player artwork url stays the service fallback");
        TestHarness.Check(a.CacheKey.StartsWith("http://192.168.1.9:11000/", StringComparison.Ordinal), "the cache key includes the player");

        var other = CoverRef.For("192.168.1.8", 11000, new PlayerStatus { Image = "/Artwork?service=LocalMusic&c=1" });
        var here = CoverRef.For("192.168.1.9", 11000, new PlayerStatus { Image = "/Artwork?service=LocalMusic&c=1" });
        TestHarness.Check(here.CacheKey != other.CacheKey, "two players do not share a cover key");
        TestHarness.Equal(here.FetchUrl, "/Artwork?service=LocalMusic&c=1", "a real image path is what gets fetched");

        var slot = new CoverSlot();
        var first = slot.Update(a, nowMs: 0);
        TestHarness.Check(first != null, "the first cover is fetched");
        var second = slot.Update(b, nowMs: 0);
        var firstReq = first.GetValueOrDefault();
        var secondReq = second.GetValueOrDefault();
        TestHarness.Check(second != null && secondReq.Gen != firstReq.Gen, "a new track replaces the in-flight cover");
        TestHarness.Check(!slot.TryPublish(firstReq.Gen, firstReq.Key, new byte[] { 1, 2, 3 }), "a late fetch does not publish");
        TestHarness.Check(slot.Bytes == null, "stale bytes are not paired with the new track");
        TestHarness.Check(slot.TryPublish(secondReq.Gen, secondReq.Key, new byte[] { 9 }), "the current fetch publishes");
        TestHarness.Equal(slot.Key, secondReq.Key, "the published key is the current track");
        TestHarness.Equal(slot.Bytes![0], (byte)9, "the published bytes belong to that key");

        var failed = new CoverSlot();
        var miss = failed.Update(a, nowMs: 1000);
        int missGen = miss.GetValueOrDefault().Gen;
        TestHarness.Check(failed.Fail(missGen, nowMs: 1000), "a failed fetch is recorded");
        TestHarness.Check(failed.Update(a, nowMs: 1000) == null, "a failed cover waits before retry");
        var later = failed.Update(a, nowMs: 1000 + CoverSlot.RetryDelayMs(1));
        TestHarness.Check(later != null, "a failed cover retries after the delay");
        TestHarness.Check(failed.Update(b, nowMs: 1000) != null, "a new track does not wait on the previous failure");
        TestHarness.Check(!failed.Fail(missGen, nowMs: 5000), "a failure for an old track is ignored");
    }

    static void Links()
    {
        TestHarness.Equal(PlayerLink.Command("127.0.0.1", 11000, "http://evil.test:9/Add?file=a%20b"), "http://127.0.0.1:11000/Add?file=a%20b", "an absolute play URL is pinned to the player");
        TestHarness.Equal(PlayerLink.Command("127.0.0.1", 11000, "/ui/browse?nextLink=1"), "http://127.0.0.1:11000/ui/browse?nextLink=1", "a player path stays on the player");
        TestHarness.Equal(PlayerLink.Artwork("127.0.0.1", 11000, "http://cdn.example/Artwork?service=YTM"), "http://127.0.0.1:11000/Artwork?service=YTM", "http artwork is pinned to the player");
        TestHarness.Equal(PlayerLink.Artwork("127.0.0.1", 11000, "https://i.ytimg.com/vi/x/hqdefault.jpg"), "https://i.ytimg.com/vi/x/hqdefault.jpg", "https artwork is allowed");
        TestHarness.Check(PlayerLink.Command("127.0.0.1", 11000, "https://evil.test/Add?file=1") == null, "https commands are refused");
        TestHarness.Check(PlayerLink.Command("127.0.0.1", 11000, "file:///etc/passwd") == null, "file links are refused");
        TestHarness.Check(PlayerLink.Artwork("127.0.0.1", 11000, "https://user:pass@evil.test/a.jpg") == null, "artwork with userinfo is refused");
        TestHarness.Check(PlayerLink.Command("bad host", 11000, "/Pause") == null, "a host with a space is refused");
    }

    static void SearchBack()
    {
        var nav = new ServiceTrail();
        nav.Reset("YouTube Music");
        nav.Replace("/ui/browseMenuGroup?service=YTM");
        nav.Title = "YouTube Music";
        TestHarness.Check(!nav.CanBack, "home has no back");

        nav.ShowSearch("Search");
        TestHarness.Check(nav.Searching && nav.CanBack, "search can go back");
        nav.Open("/ui/browseContext?service=YTM&type=Album", "Search");
        TestHarness.Check(!nav.Searching && nav.CanBack && nav.Count == 1, "opening a result keeps a way back");
        TestHarness.Check(nav[0].Search, "the crumb remembers that it was a search");

        var back = nav.Back();
        TestHarness.Equal(back.Action, ServiceTrail.Action.Restore, "back restores the search");
        TestHarness.Check(nav.Searching, "the restored page is still a search");
        TestHarness.Check(nav.CanBack, "back from the search stays enabled");
        TestHarness.Equal(nav.Count, 0, "the search is the top of the stack");

        var leave = nav.Back();
        TestHarness.Equal(leave.Action, ServiceTrail.Action.LeaveSearch, "back leaves the search");
        TestHarness.Check(!nav.Searching && !nav.CanBack, "home again, back disabled");
        TestHarness.Equal(leave.Frame.Path, "/ui/browseMenuGroup?service=YTM", "back reloads the page under the search");

        nav.Replace("/ui/browseMenuGroup?service=YTM");
        nav.Title = "YouTube Music";
        nav.Open("/album", "YouTube Music");
        nav.Title = "Album";
        nav.ShowSearch("Search");
        nav.Open("/track", "Search");
        var toSearch = nav.Back();
        TestHarness.Check(toSearch.Action == ServiceTrail.Action.Restore && nav.Searching, "back from a drilled-in search returns to the search");
        TestHarness.Equal(nav.Count, 1, "the page under the search stays on the stack");
        var toAlbum = nav.Back();
        TestHarness.Equal(toAlbum.Action, ServiceTrail.Action.LeaveSearch, "back from that search reloads the album");
        TestHarness.Equal(toAlbum.Frame.Path, "/album", "the album path is kept");
        TestHarness.Check(nav.CanBack, "the album can still go back to home");
    }

    static void LibraryGate()
    {
        var none = LibraryStart.OnOpen(hasHost: false, connected: false);
        TestHarness.Check(!none.Load && none.Waiting && none.Status == "No player", "library waits when there is no player");
        var waiting = LibraryStart.OnOpen(hasHost: true, connected: false);
        TestHarness.Check(!waiting.Load && waiting.Waiting, "library does not crawl before the player connects");
        TestHarness.Equal(waiting.Status, "Waiting for player…", "the waiting status");
        var go = LibraryStart.OnOpen(hasHost: true, connected: true);
        TestHarness.Check(go.Load && !go.Waiting, "library loads once the player is connected");
        TestHarness.Check(LibraryStart.Retry(waiting: true, connected: true), "a waiting library retries when the player connects");
        TestHarness.Check(!LibraryStart.Retry(waiting: false, connected: true), "a loaded library does not restart on every status");
        TestHarness.Check(LibraryStart.WaitAfterError(connected: false), "a failure while disconnected is tried again");
        TestHarness.Check(!LibraryStart.WaitAfterError(connected: true), "a failure while connected is not retried forever");
        TestHarness.Check(!LibraryList.CanRestore(false), "a partial list is not restored as complete");
        TestHarness.Check(LibraryList.CanRestore(true), "a finished list can be restored");
    }

    static void Tray()
    {
        TestHarness.Check(TrayMessages.CancelCloseToTray(trayEnabled: true, quitRequested: false, sessionEnding: false), "close hides to the tray");
        TestHarness.Check(!TrayMessages.CancelCloseToTray(trayEnabled: true, quitRequested: true, sessionEnding: false), "Exit closes the app");
        TestHarness.Check(!TrayMessages.CancelCloseToTray(trayEnabled: true, quitRequested: false, sessionEnding: true), "Windows shutdown is not cancelled");
        TestHarness.Check(!TrayMessages.CancelCloseToTray(trayEnabled: false, quitRequested: false, sessionEnding: false), "without a tray the window closes");
        TestHarness.Check(TrayMessages.IsSessionEnd(TrayMessages.QueryEndSession), "query-end-session is shutdown");
        TestHarness.Check(TrayMessages.IsSessionEnd(TrayMessages.EndSession), "end-session is shutdown");
        TestHarness.Check(!TrayMessages.IsSessionEnd(0x0010), "a different message is not shutdown");
        TestHarness.Check(TrayMessages.IsTaskbarCreated(0xC000, 0xC000), "the taskbar-created message matches");
        TestHarness.Check(!TrayMessages.IsTaskbarCreated(0x8001, 0xC000), "the tray callback is not taskbar-created");
        TestHarness.Check(!TrayMessages.IsTaskbarCreated(0, 0), "an unregistered message is ignored");
    }

    static void Settings()
    {
        string? previous = Environment.GetEnvironmentVariable("NIGHTDECK_CONFIG");
        string dir = Path.Combine(Path.GetTempPath(), "nightdeck-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "config");
        Environment.SetEnvironmentVariable("NIGHTDECK_CONFIG", path);
        try
        {
            var saved = new AppSettings { Host = "player.local", Port = 11000, ShowTray = false };
            saved.ManualPlayers.Add("other:11001");
            SettingsStore.Save(saved);
            TestHarness.Check(!File.Exists(path + ".tmp"), "a successful save removes the temporary file");
            var loaded = SettingsStore.Load();
            TestHarness.Equal(loaded.Host, "player.local", "host round-trips");
            TestHarness.Equal(loaded.Port, 11000, "port round-trips");
            TestHarness.Check(!loaded.ShowTray, "tray round-trips");
            TestHarness.Equal(loaded.ManualPlayers.Count, 1, "a manual player round-trips");
            TestHarness.Equal(loaded.ManualPlayers[0], "other:11001", "the manual player text is kept");

            var changed = new AppSettings { Host = "nope", Port = 11000 };
            bool wrote;
            if (OperatingSystem.IsWindows())
            {
                // An exclusive lock on the temp file makes the atomic replace fail with an IO error.
                using var lockTmp = new FileStream(path + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None);
                wrote = SettingsStore.TrySave(changed);
            }
            else
            {
                File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                wrote = SettingsStore.TrySave(changed);
                File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            if (OperatingSystem.IsWindows() && File.Exists(path + ".tmp"))
                File.Delete(path + ".tmp");
            TestHarness.Check(!wrote, "a settings IO error is reported instead of thrown");
            TestHarness.Equal(SettingsStore.Load().Host, "player.local", "a failed save leaves the previous settings");
        }
        finally
        {
            Environment.SetEnvironmentVariable("NIGHTDECK_CONFIG", previous);
            try
            {
                if (Directory.Exists(dir))
                {
                    if (!OperatingSystem.IsWindows())
                        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    if (File.Exists(path + ".tmp"))
                        File.Delete(path + ".tmp");
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch { /* the temp dir is best-effort */ }
        }
    }

    static void FormatHold()
    {
        var playing = new PlayerStatus
        {
            Ok = true,
            State = "stream",
            Title = "Night",
            Artist = "Ada",
            Song = 2,
            PlaylistId = "7",
            SongId = "YTM:tracks/abc",
            File = "YTM:tracks/abc",
            StreamUrl = "https://music.youtube/a",
            Format = "AAC 256 kb/s",
            Secs = 10,
            Volume = 20,
        };

        var seek = playing with { Format = "", Secs = 48, Volume = 11, Artist = "Ada Z" };
        var kept = PlayerStatus.KeepFormat(playing, seek);
        TestHarness.Equal(kept.Format, "AAC 256 kb/s", "same-track seek keeps the format");
        TestHarness.Equal(kept.Secs, 48, "seek position still updates");
        TestHarness.Equal(kept.Volume, 11, "volume still updates");
        TestHarness.Equal(kept.Artist, "Ada Z", "the incoming status is kept");
        TestHarness.Equal(PlayerStatus.KeepFormat(playing, playing with { State = "pause", Format = "" }).Format, "AAC 256 kb/s", "pause on the same track keeps the format");

        TestHarness.Equal(PlayerStatus.KeepFormat(playing, playing with { Format = "FLAC 16/44.1" }).Format, "FLAC 16/44.1", "a new format replaces the old one");
        TestHarness.Equal(PlayerStatus.KeepFormat(playing, playing with { Song = 3, Format = "MP3 320" }).Format, "MP3 320", "a new track takes its own format");

        TestHarness.Equal(PlayerStatus.KeepFormat(playing, playing with { Song = 3, Format = "" }).Format, "", "a different song does not keep the format");
        TestHarness.Equal(PlayerStatus.KeepFormat(playing, playing with { Title = "Day", Format = "" }).Format, "", "a different title does not keep the format");
        TestHarness.Equal(PlayerStatus.KeepFormat(playing, playing with { PlaylistId = "8", Format = "" }).Format, "", "a different playlist does not keep the format");
        TestHarness.Equal(PlayerStatus.KeepFormat(playing, playing with { SongId = "YTM:tracks/xyz", Format = "" }).Format, "", "a different song id does not keep the format");
        TestHarness.Equal(PlayerStatus.KeepFormat(playing, playing with { File = "YTM:tracks/xyz", Format = "" }).Format, "", "a different file does not keep the format");
        TestHarness.Equal(PlayerStatus.KeepFormat(playing, playing with { StreamUrl = "https://music.youtube/b", Format = "" }).Format, "", "a different stream does not keep the format");
        TestHarness.Equal(PlayerStatus.KeepFormat(playing, playing with { State = "stop", Format = "" }).Format, "", "stop does not keep the format");
        TestHarness.Equal(PlayerStatus.KeepFormat(playing, playing with { State = "", Format = "" }).Format, "", "an empty state does not keep the format");
        TestHarness.Equal(PlayerStatus.KeepFormat(playing, new PlayerStatus { Ok = false, Song = -1 }).Format, "", "an empty status does not keep the format");
        TestHarness.Equal(PlayerStatus.KeepFormat(playing with { State = "stop" }, playing with { State = "play", Format = "" }).Format, "", "play after stop does not keep the old format");

        var blank = playing with { Format = "" };
        TestHarness.Equal(PlayerStatus.KeepFormat(blank, blank with { Secs = 3 }).Format, "", "an empty format stays empty when there was nothing to keep");
    }
}
