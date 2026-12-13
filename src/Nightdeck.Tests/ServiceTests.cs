using Nightdeck.Core;
using Nightdeck.Mock;

namespace Nightdeck.Tests;

static class ServiceTests
{
    public static void Run()
    {
        Catalog();
        Layout();
        RichLayout();
        PlaybackNotes();
        Screens();
        SearchPaths();
        Login();
        Poll().GetAwaiter().GetResult();
        Client().GetAwaiter().GetResult();
        LiveHome().GetAwaiter().GetResult();
        UiSearch().GetAwaiter().GetResult();
        SlowAdd().GetAwaiter().GetResult();
    }

    static void Layout()
    {
        var ytm = new MusicService
        {
            Name = "YTM",
            Menus = [new ServiceMenu { Id = "YTM-Favourites", Context = "Favourites", DisplayName = "Library" }],
        };
        var library = BluOsXml.ParseYtmScreen("""
            <screen service="YTM" navigationTitle="YouTube Music">
              <list id="YTM-"><item title="Library"></item></list>
              <row id="first-0" title="Library"><action type="browse" URI="/ui/browseMenuGroup?service=YTM&amp;menuGroupId=YTM-Favourites" resultType="screen"/></row>
              <list title="Stations">
                <item title="For You"><action type="browse" URI="/ui/BrowseObjects?service=TuneIn"/></item>
                <item title="Local"><action type="browse" URI="/x"/></item>
              </list>
            </screen>
            """, ytm);
        var blocks = BrowseLayout.Blocks(library, home: true);
        TestHarness.Equal(blocks.Count, 3, "library item, library row, and stations");
        TestHarness.Equal(blocks[0].Kind, BrowseBlockKind.Links, "Library item is a shortcut");
        TestHarness.Equal(blocks[0].Title, "", "Library has no extra heading");
        TestHarness.Equal(blocks[0].Items[0].BrowseUri, "/ui/browseMenuGroup?service=YTM&menuGroupId=YTM-Favourites", "Library opens favourites");
        TestHarness.Equal(BrowseLayout.ShortcutGlyph(blocks[0].Items[0]), "\uE8F1", "library icon");
        TestHarness.Check(!BrowseLayout.IsCard(blocks[0].Items[0]), "Library is not a tile");
        TestHarness.Equal(blocks[1].Kind, BrowseBlockKind.Links, "a title-only browse row is a shortcut");
        TestHarness.Equal(blocks[1].Items[0].Title, "Library", "the row title is the shortcut");
        TestHarness.Equal(blocks[2].Kind, BrowseBlockKind.Links, "a category list is rows");
        TestHarness.Equal(blocks[2].Title, "Stations", "category heading");
        TestHarness.Equal(blocks[2].Items.Count, 2, "both categories");

        var mix = new YtmEntry { Title = "Example Mix", PlayUri = "/Play?url=RadioParadise:example-mix" };
        var station = BrowseLayout.Blocks(new YtmScreen { Rows = [new YtmRow { Title = "Main", Items = [mix] }] }, home: true);
        TestHarness.Equal(station[0].Kind, BrowseBlockKind.Links, "a station without art is a row");
        TestHarness.Equal(BrowseLayout.ShortcutGlyph(mix), "\uE768", "play glyph");
        TestHarness.Check(!BrowseLayout.IsCard(mix), "no artwork means no card");

        var albums = new YtmRow { Title = "Albums for you", ViewAllUri = "/all", ViewAllText = "View all", Items = Cards(15) };
        var more = new YtmRow { Title = "More", Items = Cards(13) };
        var screen = new YtmScreen { Rows = [albums, more] };
        var home = BrowseLayout.Blocks(screen, home: true);
        TestHarness.Equal(home[0].Kind, BrowseBlockKind.List, "large thumbnails on a plain row are list rows");
        TestHarness.Equal(home[0].Items.Count, 12, "home cards stop at 12 when view all exists");
        TestHarness.Check(home[0].Truncated, "the home section is marked truncated");
        TestHarness.Equal(home[0].ViewAllUri, "/all", "view all stays");
        TestHarness.Equal(home[1].Items.Count, 13, "home cards stay whole when there is no view all");
        TestHarness.Check(!home[1].Truncated, "a section without view all is not truncated");
        var sub = BrowseLayout.Blocks(screen, home: false);
        TestHarness.Equal(sub[0].Items.Count, 15, "a sub-page shows every card");
        TestHarness.Check(!sub[0].Truncated, "a sub-page is not truncated");
    }

    /// <summary>Mac 7562c1d: shelves scroll, plain rows keep thumbnails, artists are circles, nextLink adds a More page.</summary>
    static void RichLayout()
    {
        var screen = BluOsXml.ParseYtmScreen("""
            <screen service="YTM" navigationTitle="YouTube Music" navigationIcon="/Sources/images/YTMIcon.png">
              <row id="a" title="Speed dial">
                <list>
                  <item image="https://example.invalid/a.jpg" title="Example Track" duration="3:43"><action type="player-link" URI="/Add?playnow=1&amp;file=YTM:tracks/t1"/></item>
                  <nextLink>/ui/BrowseObjects?listContinuation=1&amp;service=YTM</nextLink>
                </list>
              </row>
              <row id="b" title="Artists" scrollable="true">
                <smallThumbnail icon="https://example.invalid/b.jpg" iconShape="circle" title="Example Artist" subTitle="Artist"><action type="browse" URI="/ui/browseContext?service=YTM&amp;type=Artist"/></smallThumbnail>
                <largeThumbnail image="https://example.invalid/c.jpg" title="Example Album"><action type="browse" URI="/x"/></largeThumbnail>
              </row>
            </screen>
            """);
        TestHarness.Equal(screen.Icon, "/Sources/images/YTMIcon.png", "the service logo is the screen icon");
        TestHarness.Equal(screen.Rows[0].NextUri, "/ui/BrowseObjects?listContinuation=1&service=YTM", "the row keeps its nextLink");
        TestHarness.Equal(screen.Rows[0].Items.Count, 1, "nextLink is not an item");
        var artist = screen.Rows[1].Items[0];
        TestHarness.Check(artist.Circle, "a circle thumbnail is round");
        TestHarness.Equal(artist.Image, "https://example.invalid/b.jpg", "a small thumbnail uses icon as its image");
        TestHarness.Check(!screen.Rows[1].Items[1].Circle, "an album is square");
        var blocks = BrowseLayout.Blocks(screen, home: true);
        TestHarness.Equal(blocks[0].Kind, BrowseBlockKind.List, "a plain row with artwork is a list with thumbnails");
        TestHarness.Equal(blocks[0].NextUri, "/ui/BrowseObjects?listContinuation=1&service=YTM", "the block carries More");
        TestHarness.Equal(blocks[1].Kind, BrowseBlockKind.Carousel, "a scrollable row is a shelf");
        var many = new YtmRow { Title = "Long", Scrollable = true, ViewAllUri = "/all", Items = Cards(BrowseLayout.CarouselLimit + 5) };
        var shelf = BrowseLayout.Blocks(new YtmScreen { Rows = [many] }, home: true)[0];
        TestHarness.Equal(shelf.Items.Count, BrowseLayout.CarouselLimit, "a shelf is capped");
        var more = BluOsXml.ParseYtmScreen("<list><item title=\"Late\" image=\"/a\"/><nextLink>/next</nextLink></list>");
        TestHarness.Equal(more.Rows[0].Items[0].Title, "Late", "a bare list is one row of items");
        TestHarness.Equal(more.Rows[0].NextUri, "/next", "and may chain");
    }

    /// <summary>
    /// A real player answers the YTM home as shelves only when the request carries the official /ui headers.
    /// Without them it is a flat list of section links. Fixtures are sanitised captures (Fixtures/*-live.xml).
    /// </summary>
    static async Task LiveHome()
    {
        using var mock = new MockPlayer { YoutubeMusic = true, LiveHome = true };
        mock.Start();
        await using var client = new BluOsClient("127.0.0.1", mock.Port);
        var ytm = (await client.GetServicesAsync()).Find("YTM");
        var screen = await client.GetYtmScreenAsync("/ui/browseMenuGroup?service=YTM", ytm);
        string headers = mock.LastUiHeaders("/ui/browseMenuGroup");
        TestHarness.Check(headers.StartsWith("schema=7;api=35;tz=", StringComparison.Ordinal), "the home request carries the x-sovi UI headers");
        TestHarness.Check(headers.EndsWith("ctx={\"v\":1,\"Ss\":\"YTM\"}", StringComparison.Ordinal), "and the service context");
        TestHarness.Check(mock.LastUiHeaders("/Services") == "", "plain endpoints get no UI headers");

        var blocks = BrowseLayout.Blocks(screen, home: true);
        var shelves = blocks.Where(b => b.Kind == BrowseBlockKind.Carousel).ToList();
        var lists = blocks.Where(b => b.Kind == BrowseBlockKind.List).ToList();
        TestHarness.Check(shelves.Count >= 5, "the live home has cover shelves (" + shelves.Count + ")");
        TestHarness.Check(shelves.All(b => b.Title.Length > 0 && b.ViewAllUri.Length > 0 && b.Items.Count > 1), "every shelf has a title, View All and covers");
        TestHarness.Check(lists.Count >= 2 && lists.All(b => b.Items.Count > 1), "song and album rows stay thumbnail lists");
        TestHarness.Equal(blocks[0].Kind, BrowseBlockKind.Links, "Library is the only shortcut");
        TestHarness.Check(blocks.Count(b => b.Kind == BrowseBlockKind.Links) == 1, "no section collapsed into a link row");

        string view = shelves[0].ViewAllUri;
        var section = await client.GetYtmScreenAsync(view, ytm);
        TestHarness.Check(section.Rows.Count == 1 && section.Rows[0].Items.Count >= 6, "View All is one flat list of items");
        TestHarness.Check(mock.LastUiHeaders("/ui/BrowseObjects").EndsWith("\"Ss\":\"YTM\"}", StringComparison.Ordinal), "View All carries the context too");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        string flat = await http.GetStringAsync("http://127.0.0.1:" + mock.Port + "/ui/browseMenuGroup?service=YTM");
        var plain = BrowseLayout.Blocks(BluOsXml.ParseYtmScreen(flat, ytm), home: true);
        TestHarness.Check(plain.All(b => b.Kind != BrowseBlockKind.Carousel), "without the headers the player gives no shelves");
    }

    static async Task UiSearch()
    {
        using var mock = new MockPlayer { YoutubeMusic = true };
        mock.Start();
        await using var client = new BluOsClient("127.0.0.1", mock.Port);
        var ytm = (await client.GetServicesAsync()).Find("YTM")!;

        var empty = await client.GetYtmScreenAsync("/ui/Search", ytm);
        TestHarness.Equal(empty.Title, "Search", "the empty search page uses screenTitle");
        TestHarness.Equal(empty.Filters.Count, 5, "Library, Qobuz, Radio, TuneIn and YouTube Music");
        TestHarness.Check(empty.Filters.Exists(f => f.Text == "YouTube Music" && f.Selected), "YTM is selected");
        TestHarness.Equal(empty.Rows.Count, 0, "an empty search has no shelves");

        var screen = await client.SearchServiceAsync(ytm, "ocean");
        TestHarness.Check(mock.LastQuery("/ui/Search").Contains("forService=YTM", StringComparison.Ordinal) && mock.LastQuery("/ui/Search").Contains("q=ocean", StringComparison.Ordinal), "YTM search is GET /ui/Search?forService=&q=");
        TestHarness.Check(mock.LastUiHeaders("/ui/Search").StartsWith("schema=7;api=35;", StringComparison.Ordinal), "search carries the x-sovi UI headers");
        TestHarness.Check(mock.LastAcceptEncoding.Contains("gzip", StringComparison.OrdinalIgnoreCase), "requests accept gzip");
        TestHarness.Check(mock.Count("/RadioBrowse") == 0, "a rich /ui/Search is not followed by /RadioBrowse");
        TestHarness.Check(mock.Count("/Browse") == 0, "and not by /Browse?key=Search");

        var blocks = BrowseLayout.Blocks(screen, home: false);
        var shelves = blocks.Where(b => b.Kind == BrowseBlockKind.Carousel).ToList();
        var lists = blocks.Where(b => b.Kind == BrowseBlockKind.List).ToList();
        TestHarness.Check(shelves.Any(b => b.Title == "Albums" && b.ViewAllUri.Length > 0 && b.Items.Count >= 3), "Albums is a View All shelf");
        TestHarness.Check(shelves.Any(b => b.Title == "Artists" && b.Items.Exists(i => i.Circle)), "artist results are circles");
        TestHarness.Check(shelves.Any(b => b.Title == "Playlists"), "Playlists is a shelf");
        TestHarness.Check(lists.Any(b => b.Title == "Songs" && b.ViewAllUri.Length > 0 && b.Items[0].Duration.Length > 0), "Songs stay thumbnail rows with duration");
        TestHarness.Check(lists.Any(b => b.Title == "Top Results"), "Top Results is a list");
        TestHarness.Equal(screen.Notice, "", "a successful search has no error panel");

        var canceled = BluOsXml.ParseYtmScreen("""
            <screen screenTitle="Search" service="YTM">
              <search value="x" prompt="Search" parameterName="q"/>
              <infoPanel text="Get &quot;https://example.invalid/search&quot;: context canceled"/>
            </screen>
            """);
        TestHarness.Check(BluOsXml.IsCanceledSearch(canceled), "an infoPanel with context canceled is detected");
        TestHarness.Check(canceled.Notice.Contains("context canceled", StringComparison.Ordinal), "the notice is the panel text");

        mock.SearchCancels = 1;
        var t0 = DateTime.UtcNow;
        var retried = await client.SearchServiceAsync(ytm, "ocean");
        var waited = DateTime.UtcNow - t0;
        TestHarness.Check(retried.Notice.Length == 0 && retried.Rows.Count > 0, "one canceled search is retried and then succeeds");
        TestHarness.Check(mock.Count("/ui/Search") >= 3, "the retry repeats /ui/Search");
        TestHarness.Check(waited >= TimeSpan.FromMilliseconds(250), "the retry waits about 300 ms (" + (int)waited.TotalMilliseconds + " ms)");

        mock.SearchCancels = 2;
        var failed = await client.SearchServiceAsync(ytm, "ocean");
        TestHarness.Check(BluOsXml.IsCanceledSearch(failed), "two cancellations are shown as the error");
        TestHarness.Check(failed.Rows.Count == 0, "the error screen has no shelves");
    }

    static List<YtmEntry> Cards(int n)
    {
        var list = new List<YtmEntry>(n);
        for (int i = 0; i < n; i++)
            list.Add(new YtmEntry { Title = "Album " + i, Image = "/art", Large = true });
        return list;
    }

    static void PlaybackNotes()
    {
        TestHarness.Check(BluOsXml.IsSlowPlayback("/Add?playnow=1&service=YTM&file=YTM:tracks/x"), "/Add is a slow playback command");
        TestHarness.Check(BluOsXml.IsSlowPlayback("/ui/prf?u=/Add?playnow=1"), "/ui/prf is a slow playback command");
        TestHarness.Check(BluOsXml.IsSlowPlayback("/Play?url=TuneIn:station1"), "/Play is a slow playback command");
        TestHarness.Check(BluOsXml.IsSlowPlayback("/Load?name=Mix"), "/Load is a slow playback command");
        TestHarness.Check(BluOsXml.IsSlowPlayback("http://127.0.0.1:11000/Add?file=a"), "an absolute /Add is a slow playback command");
        TestHarness.Check(!BluOsXml.IsSlowPlayback("/Pause"), "/Pause keeps the short deadline");
        TestHarness.Check(!BluOsXml.IsSlowPlayback("/Volume?level=10"), "/Volume keeps the short deadline");
        TestHarness.Check(!BluOsXml.IsSlowPlayback("/Action?service=YTM&love=x"), "/Action keeps the short deadline");
        TestHarness.Equal(BluOsXml.PlaybackDeadlineSeconds, 30, "playback deadline is 30 seconds");

        TestHarness.Equal(StatusBar.AfterStatus("timeout", playing: true), "", "playing clears a timeout");
        TestHarness.Equal(StatusBar.AfterStatus("timeout", playing: false), "timeout", "a stopped player keeps the timeout");
        TestHarness.Equal(StatusBar.AfterStatus(StatusBar.Starting, playing: true), "", "playing clears Starting");
        TestHarness.Equal(StatusBar.AfterStatus("Waiting for 127.0.0.1:11000 — timeout", playing: false), "", "a poll wait clears on the next status");
        TestHarness.Equal(StatusBar.AfterStatus("Sleep timer: 15 min", playing: true), "Sleep timer: 15 min", "playback does not clear a sleep note");
        TestHarness.Equal(StatusBar.AfterSuccess("timeout"), "", "a later success clears a timeout");
        TestHarness.Equal(StatusBar.AfterSuccess("could not play"), "", "a later success clears a command error");
        TestHarness.Equal(StatusBar.AfterSuccess("Group failed: nope"), "", "a later success clears a group error");
        TestHarness.Equal(StatusBar.AfterSuccess("Sleep timer: 15 min"), "Sleep timer: 15 min", "a later success keeps a sleep note");
        TestHarness.Equal(StatusBar.AfterSuccess("Sleep: paused"), "Sleep: paused", "a later success keeps a sleep result");
        TestHarness.Equal(StatusBar.AfterSuccess("Added to queue"), "Added to queue", "a later success keeps the add note");
        TestHarness.Equal(StatusBar.AfterSuccess(StatusBar.Starting), StatusBar.Starting, "a later success keeps Starting");
    }

    static async Task SlowAdd()
    {
        using var mock = new MockPlayer { AddDelay = TimeSpan.FromSeconds(12) };
        mock.Start();
        await using var client = new BluOsClient("127.0.0.1", mock.Port);
        var started = DateTime.UtcNow;
        string message = "";
        try { await client.SendPathAsync("/Add?playnow=1&file=YTM:tracks/abc12345678"); }
        catch (BluOsException ex) { message = ex.Message; }
        var elapsed = DateTime.UtcNow - started;
        TestHarness.Equal(message, "", "12s /Add does not produce timeout");
        TestHarness.Check(elapsed.TotalSeconds >= 11 && elapsed.TotalSeconds < 20, "12s /Add finished inside the playback deadline (" + elapsed.TotalSeconds.ToString("0.0") + "s)");
        TestHarness.Equal(mock.Count("/Add"), 1, "12s /Add reached the player");
    }

    static void Catalog()
    {
        var off = BluOsXml.ParseServices("""
            <services schemaVersion="36" url="/redirectToCp?href=%2Fservices%3Fnoheader%3D1%26schemaVersion%3D0">
              <service name="BluOS" displayname="BluOS" type="BluOSPlaylists"/>
              <service name="Capture" displayname="Capture" type="AudioInputs"/>
              <service name="Alarms" displayname="Alarms" type="Alarms"/>
              <service name="LocalMusic" displayname="Library" type="LocalMusic"/>
              <service name="TuneIn" displayname="TuneIn" type="RadioService"/>
              <service name="Qobuz" type="CloudService" displayname="Qobuz"/>
              <service name="Airable" displayname="Radio" type="RadioService"/>
              <service name="RadioParadise" displayname="Radio Paradise" type="RadioService"/>
              <service name="Deezer" type="CloudService"/>
              <service name="Spotify" type="CloudService" displayname="Spotify"/>
              <service name="Tidal" type="CloudService" displayname="TIDAL"/>
              <service name="Amazon" type="CloudService" displayname="Amazon Music"/>
            </services>
            """);
        TestHarness.Equal(off.ManagePath, "/redirectToCp?href=%2Fservices%3Fnoheader%3D1%26schemaVersion%3D0", "catalog keeps the services page path");
        TestHarness.Equal(ServiceSignIn.ServicesPath(off.ManagePath), "/services?noheader=1&schemaVersion=0", "redirectToCp unwraps to /services");
        TestHarness.Equal(ServiceSignIn.ServicesUrl("127.0.0.1", 9, off.ManagePath),
            "http://127.0.0.1:9/services?noheader=1&schemaVersion=0", "Music Services URL uses the given port");
        TestHarness.Equal(ServiceSignIn.ServicesPath(""), "/services?noheader=1&schemaVersion=36", "empty path falls back");
        TestHarness.Equal(ServiceSignIn.ServicesPath("/redirectToCp?href=sovi%3A%2F%2Fplayer/services"), "/services?noheader=1&schemaVersion=36", "sovi href is not opened");
        TestHarness.Equal(ServiceSignIn.ServicesPath("/credentials?service=YTM"), "/services?noheader=1&schemaVersion=36", "a non-services path is not opened");
        var nav = off.Navigation();
        TestHarness.Equal(nav.Count, 9, "every streaming service plus YouTube Music sign-in");
        TestHarness.Equal(nav[0].Name, "TuneIn", "TuneIn stays first");
        TestHarness.Equal(nav[0].Title, "TuneIn", "TuneIn display name");
        TestHarness.Equal(nav[0].Access, ServiceAccess.Browse, "radio is browsable");
        TestHarness.Equal(nav[0].Glyph, "\uE93E", "radio glyph");
        TestHarness.Equal(nav[1].Name, "Qobuz", "Qobuz follows TuneIn");
        TestHarness.Equal(nav[1].Access, ServiceAccess.Unverified, "Qobuz is not treated as signed in");
        TestHarness.Equal(nav[1].Hint, "Not verified", "Qobuz hint");
        TestHarness.Equal(nav[1].Glyph, "\uE8D6", "cloud glyph");
        TestHarness.Equal(nav[2].Title, "Radio", "Airable uses its display name");
        TestHarness.Equal(nav[3].Title, "Radio Paradise", "Radio Paradise display name");
        TestHarness.Equal(nav[4].Title, "Deezer", "missing display name falls back to the name");
        TestHarness.Equal(nav[4].Access, ServiceAccess.Unverified, "other cloud services stay unverified");
        TestHarness.Equal(nav[5].Name, "Spotify", "Spotify is listed when the player offers it");
        TestHarness.Equal(nav[5].Access, ServiceAccess.Connect, "Spotify is Connect-only");
        TestHarness.Equal(nav[5].Hint, "Play from the Spotify app", "Spotify hint");
        TestHarness.Equal(nav[6].Title, "TIDAL", "Tidal display name");
        TestHarness.Equal(nav[6].Access, ServiceAccess.Unverified, "Tidal is not treated as signed in");
        TestHarness.Equal(nav[7].Title, "Amazon Music", "Amazon display name");
        TestHarness.Equal(nav[8].Key, "signin:YTM", "signed-out YouTube Music entry");
        TestHarness.Equal(nav[8].Title, "Sign in to YouTube Music", "signed-out label");
        TestHarness.Check(nav.TrueForAll(e => e.Name is not ("LocalMusic" or "BluOS" or "Capture" or "Alarms")), "local, playlists, inputs, and alarms are skipped");

        var stream = off.Streaming();
        TestHarness.Equal(string.Join(",", stream.Select(e => e.Name)), "TuneIn,Qobuz,Airable,RadioParadise,Deezer,Spotify,Tidal,Amazon,YTM", "unverified and Connect services stay in the list");
        TestHarness.Equal(stream[^1].Access, ServiceAccess.SignIn, "sign-in stays last when YouTube Music is absent");
        TestHarness.Equal(stream[^1].Title, "Sign in to YouTube Music", "sign-in label");
        TestHarness.Equal(stream[1].Access, ServiceAccess.Unverified, "listing Qobuz does not mark it signed in");

        var on = BluOsXml.ParseServices("""
            <services>
              <service name="TuneIn" type="RadioService" displayname="TuneIn"/>
              <service name="YTM" type="CloudService" displayname="YouTube Music">
                <menu><search prompt="Search YouTube Music..." parameterName="expr"><browseRequest url="/RadioBrowse"/></search></menu>
              </service>
            </services>
            """);
        var signed = on.Navigation();
        TestHarness.Equal(signed.Count, 2, "signed-in catalog has no extra sign-in row");
        TestHarness.Equal(signed[1].Key, "svc:YTM", "YouTube Music key");
        TestHarness.Equal(signed[1].Title, "YouTube Music", "YouTube Music title");
        TestHarness.Equal(signed[1].Access, ServiceAccess.Browse, "present YouTube Music is browsable");
        TestHarness.Check(signed[1].HasSearch, "YouTube Music search is visible");
        TestHarness.Check(!on.Find("TuneIn")!.HasSearch, "a radio without search hides the box");
        var signedStream = on.Streaming();
        TestHarness.Equal(signedStream.Count, 2, "signed-in streaming list has no extra row");
        TestHarness.Check(signedStream.TrueForAll(e => e.Access != ServiceAccess.SignIn), "no sign-in row when YouTube Music is present");
        TestHarness.Equal(signedStream[^1].Name, "YTM", "YouTube Music is in the streaming list");
    }

    static void Screens()
    {
        var ytm = new MusicService
        {
            Name = "YTM",
            Menus = [new ServiceMenu { Id = "YTM-Favourites", Context = "Favourites", DisplayName = "Library" }],
        };
        var home = BluOsXml.ParseYtmScreen("""
            <screen service="YTM" navigationTitle="YouTube Music">
              <list id="YTM-"><item title="Library"></item><item title="Nope"></item></list>
              <list id="YTM-" title="Shelves">
                <item title="Speed dial"><action type="browse" URI="/ui/BrowseObjects?service=YTM"/></item>
              </list>
            </screen>
            """, ytm);
        TestHarness.Equal(home.Rows.Count, 2, "both lists with the same id render");
        TestHarness.Equal(home.Rows[0].Id, "YTM-", "first duplicate id is kept");
        TestHarness.Equal(home.Rows[1].Id, "YTM--1", "second duplicate id is made unique");
        TestHarness.Equal(home.Rows[0].Items[0].BrowseUri, "/ui/browseMenuGroup?service=YTM&menuGroupId=YTM-Favourites", "Library opens Favourites");
        TestHarness.Equal(home.Rows[0].Items[1].BrowseUri, "", "an empty item that is not Library stays put");
        TestHarness.Equal(home.Rows[1].Title, "Shelves", "list title is shown");

        var qobuz = new MusicService
        {
            Name = "Qobuz",
            Menus = [new ServiceMenu { Id = "Qobuz-Favourites", Context = "Favourites", DisplayName = "Favourites" }],
        };
        var cloud = BluOsXml.ParseYtmScreen("""
            <screen service="Qobuz"><list title="Library"><item title="Favourites"></item></list></screen>
            """, qobuz);
        TestHarness.Equal(cloud.Rows[0].Items[0].BrowseUri, "/ui/browseMenuGroup?service=Qobuz&menuGroupId=Qobuz-Favourites", "Favourites menu group");

        string album = "/Albums?service=Qobuz&albumid=album001";
        string built = BluOsXml.ContextBrowseUrl("Qobuz", "Example Album", "Album", album);
        TestHarness.Equal(built, "/ui/browseContext?service=Qobuz&title=Example+Album&type=Album&url=" + BluOsXml.QueryEncode(album), "context browse encodes the raw link");
        TestHarness.Equal(BluOsXml.ContextBrowseUrl("Qobuz", "Example Album", "Album", "/ui/browseContext?service=Qobuz"), "/ui/browseContext?service=Qobuz", "an /ui/ link is fetched as given");
        string play = "/Play?url=RadioParadise:example-mix";
        TestHarness.Equal(BluOsXml.PlaybackPath(play), play, "/Play is not rewritten");
        // Official app wire form, from the capture: the URI attribute decoded one level.
        TestHarness.Equal(BluOsXml.PlaybackPath("/ui/prf?t=1&u=%2FAdd%3Fplaynow%3D1%26file%3DYTM%253Atracks%252FTXUZwNRYJYo"), "/Add?playnow=1&file=YTM%3Atracks%2FTXUZwNRYJYo", "a /ui/prf link plays through its inner /Add, as before the /ui headers");
        TestHarness.Equal(BluOsXml.PlaybackPath("/ui/prf?a=playlistid%3DYTM%253Aradio%253Atracks%252FW-6hdEjNV4k%26playnow%3D1%26seedid%3DYTM%253Atracks%252FW-6hdEjNV4k%26service%3DYTM&t=1&u=%2FAdd%3Fplaynow%3D1%26file%3DYTM%253Atracks%252FW-6hdEjNV4k"), "/Add?playnow=1&file=YTM%3Atracks%2FW-6hdEjNV4k", "a quick-pick link with radio extras plays through its inner /Add");
        TestHarness.Equal(BluOsXml.PlaybackPath("/ui/prf?t=1"), "/ui/prf?t=1", "a /ui/prf link without u is left alone");
        TestHarness.Equal(BluOsXml.PlaybackPath("/Add?playnow=1&file=YTM%3Atracks%2Fabc"), "/Add?playnow=1&file=YTM%3Atracks%2Fabc", "only /ui/prf links are unwrapped");

        // TuneIn: sections, /Play with a title, a link opens BrowseObjects.
        var radio = BluOsXml.ParseYtmScreen("""
            <radiotime service="TuneIn">
              <item text="Stations">
                <item text="Example Station" type="audio" URL="TuneIn%3As1" subtext="Talk"/>
              </item>
              <item text="Shows">
                <item text="Example Show" type="link" URL="https%3A%2F%2Fexample.invalid%2Fshow"/>
              </item>
            </radiotime>
            """);
        TestHarness.Equal(radio.Rows.Count, 2, "radiotime groups are sections");
        TestHarness.Equal(radio.Rows[0].Title, "Stations", "section title");
        var station = radio.Rows[0].Items[0];
        TestHarness.Equal(station.PlayUri, "/Play?url=" + BluOsXml.QueryEncode("TuneIn:s1") + "&title1=Example+Station", "TuneIn audio plays with /Play");
        TestHarness.Equal(station.Line, "Talk", "radiotime subtext");
        var show = radio.Rows[1].Items[0];
        TestHarness.Equal(show.PlayUri, "", "a link does not play");
        TestHarness.Check(show.BrowseUri.StartsWith("/ui/BrowseObjects?type=BrowseMenu&service=TuneIn", StringComparison.Ordinal), "a link opens BrowseObjects");
        TestHarness.Check(show.BrowseUri.Contains("RadioBrowse", StringComparison.Ordinal), "the link wraps /RadioBrowse?url=");

        // YouTube Music: audio plays with /Add, album opens browseContext, artist and playlist too.
        var ytmFound = BluOsXml.ParseYtmScreen("""
            <radiotime service="ytmFound">
              <item text="Example Track" type="audio" filename="ytmFound:tracks/track001" subtext="Test Artist" duration="230"/>
              <item text="Example Album" type="album" albumid="album001" subtext="Test Artist"/>
              <item text="Example Artist" type="artist" artistid="artist001"/>
              <item text="Example List" type="playlist" playlistid="list001"/>
            </radiotime>
            """);
        TestHarness.Equal(ytmFound.Tracks.Count, 4, "radiotime loose items are a flat list");
        TestHarness.Equal(ytmFound.Tracks[0].PlayUri, "/Add?playnow=1&file=" + BluOsXml.QueryEncode("ytmFound:tracks/track001"), "YouTube Music audio plays with /Add");
        TestHarness.Equal(ytmFound.Tracks[0].Duration, "3:50", "duration is a clock");
        TestHarness.Equal(ytmFound.Tracks[0].MatchValue, "ytmFound:tracks/track001", "the track matches now playing");
        TestHarness.Equal(ytmFound.Tracks[1].PlayUri, "", "an album does not play from the list");
        TestHarness.Equal(ytmFound.Tracks[1].BrowseUri,
            BluOsXml.ContextBrowseUrl("ytmFound", "Example Album", "Album", "/Albums?service=ytmFound&albumid=album001"), "album opens browseContext");
        TestHarness.Check(ytmFound.Tracks[2].BrowseUri.Contains("type=Artist", StringComparison.Ordinal) && ytmFound.Tracks[2].BrowseUri.Contains("artistid", StringComparison.Ordinal), "artist opens browseContext");
        TestHarness.Check(ytmFound.Tracks[3].BrowseUri.Contains("type=Playlist", StringComparison.Ordinal) && ytmFound.Tracks[3].BrowseUri.Contains("playlistid", StringComparison.Ordinal), "playlist opens browseContext");

        // Empty results are an empty list, not an error.
        var none = BluOsXml.ParseYtmScreen("<radiotime service=\"ytmFound\"/>");
        TestHarness.Equal(none.Tracks.Count + none.Rows.Count, 0, "an empty radiotime is an empty list");
        // qobuzPage search stays a <browse> page.
        var qobuzPage = BluOsXml.ParseYtmScreen("<browse serviceName=\"qobuzPage\"><item text=\"Example Album\" text2=\"Test Artist\" type=\"album\" browseKey=\"ALB:1\"/></browse>");
        TestHarness.Equal(qobuzPage.Title, "qobuzPage", "browse root is still parsed");
        TestHarness.Equal(qobuzPage.Tracks[0].Title, "Example Album", "browse item");

        // Links Nightdeck may open in the browser.
        TestHarness.Check(ServiceSignIn.BrowserLinkAllowed("https://accounts.google.com/o/oauth2/auth"), "a Google sign-in page is allowed");
        TestHarness.Check(ServiceSignIn.BrowserLinkAllowed("https://accounts.youtube.com/o/oauth2/auth"), "a YouTube sign-in host is allowed");
        TestHarness.Check(!ServiceSignIn.BrowserLinkAllowed("https://evil.test/o/oauth2/auth"), "an arbitrary https host is refused");
        TestHarness.Check(!ServiceSignIn.BrowserLinkAllowed("https://accounts.google.com.evil.test/o/oauth2/auth"), "a lookalike host is refused");
        TestHarness.Check(!ServiceSignIn.BrowserLinkAllowed("https://user:pass@accounts.google.com/o/oauth2/auth"), "sign-in links with userinfo are refused");
        TestHarness.Check(ServiceSignIn.BrowserLinkAllowed("http://192.0.2.10:80/credentials?service=YTM"), "the player's credentials page is allowed");
        TestHarness.Check(ServiceSignIn.BrowserLinkAllowed("http://192.0.2.10:80/services?ref=1"), "the player's services page is allowed");
        TestHarness.Check(!ServiceSignIn.BrowserLinkAllowed("sovi://redirect?href=https%3A%2F%2Fexample.test"), "sovi is refused");
        TestHarness.Check(!ServiceSignIn.BrowserLinkAllowed("http://192.0.2.10/other?x=1"), "other http pages are refused");
        TestHarness.Check(!ServiceSignIn.BrowserLinkAllowed("http://evil.test/x/credentials?a=1"), "a nested credentials path is refused");
        TestHarness.Check(!ServiceSignIn.BrowserLinkAllowed("file:///C:/Windows/notepad.exe"), "file links are refused");
    }

    static void SearchPaths()
    {
        var ytm = new MusicService { Name = "YTM", HasSearch = true, SearchBrowseUrl = "/RadioBrowse", SearchParameter = "expr" };
        var attempts = BluOsXml.SearchAttempts(ytm, "a b");
        TestHarness.Equal(attempts.Count, 2, "YouTube Music tries /ui/Search then /RadioBrowse");
        TestHarness.Equal(attempts[0], "/ui/Search?forService=YTM&q=a+b", "the official search is first");
        TestHarness.Check(attempts[1].StartsWith("/RadioBrowse?", StringComparison.Ordinal) && attempts[1].Contains("c=topresults", StringComparison.Ordinal), "RadioBrowse is the fallback");
        TestHarness.Check(!attempts.Exists(p => p.StartsWith("/Browse?key=", StringComparison.Ordinal)), "the /Browse?key=Search chain is gone");

        var qobuz = new MusicService { Name = "Qobuz", HasSearch = true, SearchBrowseUrl = "/Search", Type = "CloudService" };
        var q = BluOsXml.SearchAttempts(qobuz, "hello");
        TestHarness.Equal(q[0], "/ui/Search?forService=Qobuz&q=hello", "Qobuz also starts at /ui/Search");
        TestHarness.Equal(q[1], "/Search?service=Qobuz&expr=hello", "catalog search is the first fallback");
        TestHarness.Equal(q[2], "/RadioBrowse?service=Qobuz&expr=hello", "radio browse is last");
        TestHarness.Equal(q.Count, 3, "no /Browse?key= fallback");

        var paradise = new MusicService { Name = "RadioParadise", HasSearch = false, Type = "RadioService" };
        TestHarness.Equal(BluOsXml.SearchAttempts(paradise, "x").Count, 0, "no search element means no attempts");

        var airable = new MusicService { Name = "Airable", HasSearch = true, SearchBrowseUrl = "", Type = "RadioService" };
        TestHarness.Equal(BluOsXml.SearchAttempts(airable, "jazz")[0], "/ui/Search?forService=Airable&q=jazz", "Airable starts at /ui/Search");
        TestHarness.Check(BluOsXml.SearchAttempts(airable, "jazz")[1].StartsWith("/Search?", StringComparison.Ordinal), "then the catalog /Search");
    }

    static void Login()
    {
        string? href = ServiceSignIn.HttpsHref("sovi://redirect?href=https%3A%2F%2Faccounts.google.com%2Fo%2Foauth2%2Fauth%3Fclient_id%3Dexample&external=1");
        TestHarness.Equal(href, "https://accounts.google.com/o/oauth2/auth?client_id=example", "one decode of the Google href");
        TestHarness.Check(href != null && !href.StartsWith("sovi:", StringComparison.OrdinalIgnoreCase), "the href is not a sovi URL");
        string? plus = ServiceSignIn.HttpsHref("sovi://redirect?href=https%3A%2F%2Faccounts.google.com%2Fa+b");
        TestHarness.Equal(plus, "https://accounts.google.com/a+b", "a plus in the href stays a plus");
        TestHarness.Check(ServiceSignIn.HttpsHref("sovi://redirect?href=" + Uri.EscapeDataString("https://evil.test/phish")) == null, "a non-Google https href is refused");
        TestHarness.Check(ServiceSignIn.HttpsHref("sovi://redirect?href=" + Uri.EscapeDataString("https://accounts.google.com.evil.test/")) == null, "a lookalike Google host is refused");
        TestHarness.Check(ServiceSignIn.HttpsHref("sovi://redirect?href=" + Uri.EscapeDataString("http://accounts.example.test/")) == null, "http href is refused");
        TestHarness.Check(ServiceSignIn.HttpsHref("sovi://redirect?href=" + Uri.EscapeDataString("sovi://player/credentials")) == null, "a sovi href is refused");
        TestHarness.Check(ServiceSignIn.HttpsHref("sovi://player/credentials") == null, "a bare sovi URL is refused");
        TestHarness.Check(ServiceSignIn.HttpsHref("https://accounts.example.test/") == null, "a direct https location is not the redirect form");
        bool badHost = false;
        try { ServiceSignIn.CredentialsUrl("user@player", 9, "YTM"); }
        catch (InvalidOperationException) { badHost = true; }
        TestHarness.Check(badHost, "a host with @ is refused");
        TestHarness.Equal(ServiceSignIn.CredentialsUrl("127.0.0.1", 9, "Qobuz"),
            "http://127.0.0.1:9/credentials?service=Qobuz&noheader=1&schemaVersion=36&playnum=1", "credentials URL uses the given port");
        TestHarness.Equal(ServiceSignIn.YoutubeForm, "noheader=1&schemaVersion=36&user=&password=&captchaguess=&captchaid=&hasroomname=&playnum=1&service=YTM&login=Login", "login form body");
    }

    static async Task Poll()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        int reads = 0;
        var appeared = await ServicePoll.UntilAsync(
            _ => Task.FromResult(CatalogFor(reads++ >= 2)),
            cat => cat.YoutubeMusic,
            TimeSpan.FromSeconds(3),
            TimeSpan.FromMinutes(5),
            (span, _) => { now += span; return Task.CompletedTask; },
            () => now,
            CancellationToken.None);
        TestHarness.Check(appeared is { YoutubeMusic: true }, "poll stops when YouTube Music appears");
        TestHarness.Equal(reads, 3, "poll reads until the service appears");
        TestHarness.Check(now < new DateTime(2026, 1, 1, 0, 0, 10, DateTimeKind.Utc), "the injected clock advances without sleeping");

        var cts = new CancellationTokenSource();
        bool cancelled = false;
        try
        {
            await ServicePoll.UntilAsync(
                _ => Task.FromResult(CatalogFor(false)),
                _ => false,
                TimeSpan.FromSeconds(3),
                TimeSpan.FromMinutes(5),
                (_, _) => { cts.Cancel(); return Task.CompletedTask; },
                () => now,
                cts.Token);
        }
        catch (OperationCanceledException) { cancelled = true; }
        TestHarness.Check(cancelled, "poll stops on cancel");

        var start = now;
        int spins = 0;
        var timed = await ServicePoll.UntilAsync(
            _ => { spins++; return Task.FromResult(CatalogFor(true)); },
            cat => !cat.YoutubeMusic,
            TimeSpan.FromSeconds(3),
            TimeSpan.FromMinutes(5),
            (span, _) => { now += span; return Task.CompletedTask; },
            () => now,
            CancellationToken.None);
        TestHarness.Check(timed == null, "poll stops at the deadline");
        TestHarness.Check(now - start >= TimeSpan.FromMinutes(5), "the deadline is five minutes on the injected clock");
        TestHarness.Check(spins > 1 && spins < 200, "the timeout loop stays bounded");
    }

    static ServiceCatalog CatalogFor(bool signedIn)
    {
        var services = new List<MusicService>();
        if (signedIn) services.Add(new MusicService { Name = "YTM", DisplayName = "YouTube Music", Type = "CloudService" });
        return new ServiceCatalog { Services = services };
    }

    static async Task Client()
    {
        using var mock = new MockPlayer();
        mock.Start();
        await using var client = new BluOsClient("127.0.0.1", mock.Port);

        var off = await client.GetServicesAsync();
        var names = off.Navigation().Select(e => e.Key).ToArray();
        TestHarness.Equal(string.Join(",", names), "svc:TuneIn,svc:Qobuz,svc:Airable,svc:RadioParadise,svc:Spotify,svc:Tidal,svc:Deezer,svc:Amazon,signin:YTM", "mock catalog order while signed out");
        TestHarness.Equal(off.Navigation().First(e => e.Name == "Spotify").Access, ServiceAccess.Connect, "mock Spotify is Connect-only");
        TestHarness.Equal(off.Find("Tidal")!.DisplayName, "TIDAL", "mock Tidal display name");
        TestHarness.Equal(off.Find("Amazon")!.DisplayName, "Amazon Music", "mock Amazon display name");
        TestHarness.Check(off.Find("RadioParadise") is { HasSearch: false }, "Radio Paradise has no search");
        TestHarness.Equal(off.Find("Airable")!.SearchBrowseUrl, "", "Airable search has no direct browseRequest");
        TestHarness.Equal(off.Find("Qobuz")!.SearchBrowseUrl, "/Search", "Qobuz search path");
        TestHarness.Equal(ServiceSignIn.ServicesPath(off.ManagePath), "/services?noheader=1&schemaVersion=0", "mock catalog unwraps to /services");
        using var page = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var html = await page.GetStringAsync(ServiceSignIn.ServicesUrl("127.0.0.1", mock.WebPort, off.ManagePath));
        TestHarness.Check(html.Contains("Configure Music Services", StringComparison.Ordinal), "mock Music Services page");
        TestHarness.Check(!html.Contains("sovi:", StringComparison.OrdinalIgnoreCase), "Music Services page has no sovi link");

        mock.YoutubeMusic = true;
        mock.TwoListHome = true;
        var on = await client.GetServicesAsync();
        var ytm = on.Find("YTM");
        TestHarness.Check(ytm != null, "signed-in mock lists YouTube Music");
        var two = await client.GetYtmScreenAsync("/ui/browseMenuGroup?service=YTM", ytm);
        TestHarness.Equal(two.Rows.Count, 2, "mock two-list home");
        TestHarness.Equal(two.Rows[0].Items[0].BrowseUri, "/ui/browseMenuGroup?service=YTM&menuGroupId=YTM-Favourites", "mock Library row");
        var fav = await client.GetYtmScreenAsync(two.Rows[0].Items[0].BrowseUri, ytm);
        TestHarness.Equal(fav.Tracks[0].Title, "Liked song", "Favourites screen");

        var qobuz = on.Find("Qobuz")!;
        var qhome = await client.GetYtmScreenAsync("/ui/browseMenuGroup?service=Qobuz", qobuz);
        string favUri = qhome.Rows[^1].Items[0].BrowseUri;
        TestHarness.Check(favUri.Contains("menuGroupId=Qobuz-Favourites", StringComparison.Ordinal), "Qobuz Favourites item");
        var saved = await client.GetYtmScreenAsync(favUri, qobuz);
        TestHarness.Equal(saved.Tracks[0].PlayUri, "/Add?playnow=1&service=Qobuz&albumid=album002", "saved album plays as given");

        string card = qhome.Rows[0].Items[0].BrowseUri;
        TestHarness.Check(card.StartsWith("/ui/browseContext?", StringComparison.Ordinal), "album card opens browse context");
        TestHarness.Check(card.Contains("type=Album", StringComparison.Ordinal), "album result type");
        TestHarness.Check(card.Contains("title=Example+Album", StringComparison.Ordinal), "album title is encoded");
        var album = await client.GetYtmScreenAsync(card);
        TestHarness.Equal(album.Header?.Buttons[0].Text, "Play all", "album play all");
        TestHarness.Equal(album.Header?.Buttons[1].Text, "Shuffle", "album shuffle");

        string playlist = BluOsXml.ContextBrowseUrl("Qobuz", "Example Mix", "Playlist", "/Playlists?service=Qobuz&playlistid=Qobuz:mix:list001");
        var mix = await client.GetYtmScreenAsync(playlist);
        TestHarness.Check(mix.Header?.Buttons[0].Uri.StartsWith("/Load?", StringComparison.Ordinal) == true, "playlist play all is /Load");
        TestHarness.Check(mix.Tracks[0].PlayUri.StartsWith("/Add?playnow=1&file=", StringComparison.Ordinal), "playlist track uses /Add");

        await client.SendPathAsync("/Play?url=TuneIn:station1");
        string played = mock.LastQuery("/Play");
        TestHarness.Check(played.Contains("url=", StringComparison.Ordinal), "/Play keeps url");
        TestHarness.Check(!played.Contains("where=", StringComparison.Ordinal), "/Play does not gain where");
        TestHarness.Check(!played.Contains("playnow", StringComparison.Ordinal), "/Play does not gain playnow");
        TestHarness.Check(!played.Contains("clear=", StringComparison.Ordinal), "/Play does not gain clear");

        var tune = await client.SearchServiceAsync(on.Find("TuneIn")!, "news");
        TestHarness.Equal(tune.Tracks[0].Title, "Stations", "TuneIn search link");
        TestHarness.Equal(tune.Tracks[1].Title, "News Desk", "TuneIn search audio");
        TestHarness.Check(mock.Count("/Search") == 0, "TuneIn does not start at /Search");

        var hit = await client.SearchServiceAsync(qobuz, "hello world");
        TestHarness.Equal(hit.Tracks.Count, 0, "Qobuz /ui/Search is unsupported, catalog and radio browse are empty");
        TestHarness.Check(mock.Count("/ui/Search") >= 1, "/ui/Search was tried first");
        TestHarness.Check(mock.LastQuery("/ui/Search").Contains("forService=Qobuz", StringComparison.Ordinal), "Qobuz uses forService");
        TestHarness.Check(mock.Count("/Search") >= 1, "catalog /Search was tried");
        TestHarness.Check(mock.LastQuery("/RadioBrowse").Contains("service=Qobuz", StringComparison.Ordinal), "empty radiotime was tried");
        TestHarness.Check(!mock.LastQuery("/Browse").Contains("Qobuz:Search", StringComparison.Ordinal) && !mock.LastQuery("/Browse").Contains("Qobuz%3ASearch", StringComparison.Ordinal), "the /Browse?key=Search chain is not used");

        bool missing = false;
        try { await client.GetYtmScreenAsync("/Search?service=Qobuz&expr=x"); }
        catch (BluOsException ex) { missing = ex.Message == "HTTP Error 404"; }
        TestHarness.Check(missing, "/Search answers 404");

        var blank = await client.SearchServiceAsync(qobuz, "");
        TestHarness.Equal(blank.Tracks.Count, 0, "an empty success is returned when every attempt is empty");

        int calls = 0;
        bool allFailed = false;
        try
        {
            await client.SearchServiceAsync(qobuz, "x", (_, _) =>
            {
                calls++;
                throw new BluOsException("HTTP Error 404");
            }, CancellationToken.None);
        }
        catch (BluOsException ex) { allFailed = ex.Message == "HTTP Error 404"; }
        TestHarness.Check(allFailed, "the last search error is shown");
        TestHarness.Equal(calls, 3, "three search attempts");

        string google = await ServiceSignIn.PostYoutubeLoginAsync("127.0.0.1", mock.WebPort);
        TestHarness.Check(google.StartsWith("https://accounts.google.com/", StringComparison.Ordinal), "login returns the Google page");
        TestHarness.Check(!google.Contains("sovi:", StringComparison.OrdinalIgnoreCase), "login never returns sovi");
        TestHarness.Check(mock.YoutubeLoginPosted, "login=Login was posted");
        TestHarness.Check(!google.Contains("password", StringComparison.OrdinalIgnoreCase), "the returned link has no password");

        mock.YoutubeMusic = false;
        using var http = new HttpClient();
        await http.GetStringAsync("http://127.0.0.1:" + mock.WebPort + "/oauth2Redirect/YTM?code=x");
        TestHarness.Check(mock.YoutubeMusic, "oauth redirect signs the mock in");
        var after = await client.GetServicesAsync();
        TestHarness.Check(after.YoutubeMusic, "services then include YouTube Music");
    }
}
