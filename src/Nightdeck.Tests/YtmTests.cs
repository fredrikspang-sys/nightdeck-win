using Nightdeck.Core;
using Nightdeck.Mock;

namespace Nightdeck.Tests;

static class YtmTests
{
    public static void Run()
    {
        Parser();
        Client().GetAwaiter().GetResult();
    }

    static void Parser()
    {
        var missing = BluOsXml.ParseServices("""
            <services schemaVersion="36">
              <service name="LocalMusic" displayname="Library"/>
              <service id="TuneIn" name="TuneIn"/>
            </services>
            """);
        TestHarness.Check(!missing.YoutubeMusic, "services without YTM");

        var byName = BluOsXml.ParseServices("""
            <services schemaVersion="36">
              <service name="YTM" displayname="YouTube Music">
                <search prompt="Search YouTube Music..." parameterName="expr"/>
              </service>
            </services>
            """);
        TestHarness.Check(byName.YoutubeMusic, "service name YTM");
        TestHarness.Equal(byName.SearchParameter, "expr", "search parameter");
        TestHarness.Equal(byName.SearchPrompt, "Search YouTube Music...", "search prompt");

        var byId = BluOsXml.ParseServices("""<services><service id="YTM" displayname="YouTube Music"/></services>""");
        TestHarness.Check(byId.YoutubeMusic, "service id YTM");

        const string screen = """
            <screen id="screen-YTM" service="YTM" navigationTitle="YouTube Music"
                    navigationIcon="/Sources/images/YTMIcon.png">
              <expiry seconds="3600" onExpiry="refreshWhileVisible"/>
              <search prompt="Find music" parameterName="expr"/>
              <selectorMenu menuTitle="Filter">
                <item text="All">
                  <action type="player-link" URI="/ui/action?Cfilter=YTM-0~%40all" refreshScreen="true"/>
                </item>
                <item text="Music" selected="true">
                  <action type="player-link" URI="/ui/action?Cfilter=YTM-0~music" refreshScreen="true"/>
                </item>
              </selectorMenu>
              <row id="first-0" title="Library">
                <action type="browse" URI="/ui/browseMenuGroup?service=YTM&amp;menuGroupId=YTM-Favourites" resultType="screen"/>
              </row>
              <row id="YTM-musicSections/sec1" title="Speed dial" solidBackground="true">
                <menuAction text="View All">
                  <action type="browse" URI="/ui/BrowseObjects?type=BrowseMenu&amp;service=YTM&amp;title=Speed+dial" resultType="screen"/>
                </menuAction>
                <list>
                  <item title="Tatry we mgle" image="https://i.ytimg.com/vi/DYrByNjvhXQ/hqdefault.jpg" duration="3:50">
                    <action type="player-link" URI="/ui/prf?u=/Add?playnow=1&amp;file=YTM:tracks/DYrByNjvhXQ"/>
                    <nowPlayingMatch key="fn" value="YTM:tracks/DYrByNjvhXQ"/>
                  </item>
                </list>
              </row>
              <row id="mix" title="Mixed for you" scrollable="true">
                <largeThumbnail image="/Artwork?service=YTM" title="Ocean" subTitle="A mix">
                  <action type="browse" URI="/ui/browseContext?service=YTM&amp;type=Album&amp;title=Ocean" resultType="screen"/>
                  <playAction type="player-link" URI="/ui/prf?u=/Load?service=YTM&amp;id=playlists/RD1"/>
                </largeThumbnail>
              </row>
            </screen>
            """;
        var home = BluOsXml.ParseYtmScreen(screen);
        TestHarness.Equal(home.Title, "YouTube Music", "screen title");
        TestHarness.Equal(home.Icon, "/Sources/images/YTMIcon.png", "screen icon");
        TestHarness.Equal(home.ExpirySeconds, 3600, "expiry seconds");
        TestHarness.Equal(home.SearchParameter, "expr", "screen search parameter");
        TestHarness.Equal(home.SearchPrompt, "Find music", "screen search prompt");
        TestHarness.Equal(home.Filters.Count, 2, "two filters");
        TestHarness.Check(home.Filters[1].Selected, "music filter selected");
        TestHarness.Equal(home.Filters[0].Uri, "/ui/action?Cfilter=YTM-0~%40all", "filter keeps percent encoding");
        TestHarness.Equal(home.Rows.Count, 3, "three rows");
        TestHarness.Equal(home.Rows[0].BrowseUri, "/ui/browseMenuGroup?service=YTM&menuGroupId=YTM-Favourites", "library uri decodes amp");
        TestHarness.Equal(home.Rows[0].Items.Count, 0, "library row has no cards");
        TestHarness.Equal(home.Rows[1].ViewAllText, "View All", "view all text");
        TestHarness.Equal(home.Rows[1].ViewAllUri, "/ui/BrowseObjects?type=BrowseMenu&service=YTM&title=Speed+dial", "view all uri");
        TestHarness.Equal(home.Rows[1].Items[0].PlayUri, "/ui/prf?u=/Add?playnow=1&file=YTM:tracks/DYrByNjvhXQ", "player-link keeps query");
        TestHarness.Equal(home.Rows[1].Items[0].Image, "https://i.ytimg.com/vi/DYrByNjvhXQ/hqdefault.jpg", "absolute art");
        TestHarness.Equal(home.Rows[1].Items[0].MatchValue, "YTM:tracks/DYrByNjvhXQ", "now playing match");
        TestHarness.Check(home.Rows[2].Scrollable, "carousel scrolls");
        TestHarness.Check(home.Rows[2].Items[0].Large, "large thumbnail");
        TestHarness.Equal(home.Rows[2].Items[0].BrowseUri, "/ui/browseContext?service=YTM&type=Album&title=Ocean", "card browse");
        TestHarness.Equal(home.Rows[2].Items[0].PlayUri, "/ui/prf?u=/Load?service=YTM&id=playlists/RD1", "card play");

        var album = BluOsXml.ParseYtmScreen("""
            <screen id="screen-YTM-Album" navigationTitle="YouTube Music">
              <header image="https://yt3.googleusercontent.com/x" title="Ocean" subTitle="Nea" subSubTitle="Single • 3:55">
                <button text="Play all">
                  <action type="player-link" URI="/ui/prf?u=/Add?playnow=1&amp;service=YTM&amp;albumid=releases/abc&amp;shuffle=0"/>
                </button>
                <button text="Shuffle">
                  <action type="player-link" URI="/ui/prf?u=/Add?albumid=releases/abc&amp;shuffle=1"/>
                </button>
              </header>
              <list>
                <item track="1" title="Ocean" duration="3:55">
                  <action type="player-link" URI="/Add?playnow=1&amp;file=YTM:tracks/ie1mal-mjus"/>
                  <nowPlayingMatch key="fn" value="YTM:tracks/ie1mal-mjus"/>
                </item>
              </list>
            </screen>
            """);
        TestHarness.Equal(album.Header?.Title, "Ocean", "album title");
        TestHarness.Equal(album.Header?.Buttons.Count, 2, "play and shuffle");
        TestHarness.Equal(album.Header?.Buttons[0].Text, "Play all", "play all");
        TestHarness.Equal(album.Header?.Buttons[0].Uri, "/ui/prf?u=/Add?playnow=1&service=YTM&albumid=releases/abc&shuffle=0", "play all uri");
        TestHarness.Equal(album.Header?.Image, "https://yt3.googleusercontent.com/x", "header art");
        TestHarness.Equal(album.Tracks.Count, 1, "album tracks");
        TestHarness.Equal(album.Tracks[0].Track, "1", "track number");
        TestHarness.Equal(album.Tracks[0].PlayUri, "/Add?playnow=1&file=YTM:tracks/ie1mal-mjus", "track play uri");
        TestHarness.Equal(album.Tracks[0].Line, "1  ·  3:55", "track line");

        var songs = BluOsXml.ParseYtmScreen("""
            <songs service="YTM">
              <song id="YTM:tracks/DYrByNjvhXQ" title="Tatry we mgle" artist="Example" album="Single" image="/Artwork?service=YTM"/>
            </songs>
            """);
        TestHarness.Equal(songs.Tracks.Count, 1, "song result");
        TestHarness.Equal(songs.Tracks[0].Title, "Tatry we mgle", "song title");
        TestHarness.Equal(songs.Tracks[0].PlayUri, "/Add?playnow=1&file=YTM:tracks/DYrByNjvhXQ", "song play uri");
        TestHarness.Equal(songs.Tracks[0].Image, "/Artwork?service=YTM", "relative art");
        TestHarness.Equal(songs.Tracks[0].SubTitle, "Example", "song artist");

        var albums = BluOsXml.ParseYtmScreen("""<albums><album id="releases/abc" title="Ocean" artist="Nea"/></albums>""");
        TestHarness.Check(albums.Tracks[0].BrowseUri.Contains("type=Album", StringComparison.Ordinal), "album opens a screen");
        TestHarness.Check(albums.Tracks[0].BrowseUri.Contains("releases%2Fabc", StringComparison.Ordinal), "album id in browse url");

        string thin = "AAC 256\u2009kb/s";
        var st = BluOsXml.ParseStatus("<status etag=\"e\"><state>play</state><streamFormat>" + thin + "</streamFormat><quality>256</quality>"
            + "<fn>YTM:tracks/DYrByNjvhXQ</fn><songid>YTM:tracks/DYrByNjvhXQ</songid><isFavourite>1</isFavourite><service>YTM</service></status>");
        TestHarness.Equal(st.Format, thin, "streamFormat keeps the thin space");
        TestHarness.Equal(st.SongId, "YTM:tracks/DYrByNjvhXQ", "songid");
        TestHarness.Check(st.Favourite, "isFavourite");
        TestHarness.Equal(st.File, "YTM:tracks/DYrByNjvhXQ", "ytm fn");

        var loved = BluOsXml.ParseStatus("""
            <status etag="e"><state>pause</state><fn>YTM:tracks/abc</fn>
              <actions><action name="love" type="thumbs" state="1" text="Love"/></actions>
            </status>
            """);
        TestHarness.Check(loved.Favourite, "love state when isFavourite is absent");
        var notLoved = BluOsXml.ParseStatus("""
            <status etag="e"><state>play</state><fn>YTM:tracks/abc</fn><isFavourite>0</isFavourite>
              <actions><action name="love" state="1"/></actions>
            </status>
            """);
        TestHarness.Check(!notLoved.Favourite, "isFavourite wins over the action");

        bool message = false;
        try { BluOsXml.EnsureOk("<error><message>could not play</message></error>"); }
        catch (BluOsException ex) { message = ex.Message == "could not play"; }
        TestHarness.Check(message, "error message is shown");

        bool screenError = false;
        try { BluOsXml.ParseYtmScreen("<error><detail>browse failed</detail></error>"); }
        catch (BluOsException ex) { screenError = ex.Message == "browse failed"; }
        TestHarness.Check(screenError, "screen error");
    }

    static async Task Client()
    {
        using var mock = new MockPlayer();
        mock.Start();
        await using var client = new BluOsClient("127.0.0.1", mock.Port);

        var off = await client.GetServicesAsync();
        TestHarness.Check(!off.YoutubeMusic, "mock services omit YTM");
        TestHarness.Check(mock.LastQuery("/Services").Contains("schemaVersion=36", StringComparison.Ordinal), "services schema 36");

        mock.YoutubeMusic = true;
        var on = await client.GetServicesAsync();
        TestHarness.Check(on.YoutubeMusic, "mock services include YTM");
        TestHarness.Equal(on.SearchParameter, "expr", "mock search parameter");

        var home = await client.GetYtmScreenAsync("/ui/browseMenuGroup?service=YTM");
        TestHarness.Equal(home.Title, "YouTube Music", "browse title");
        TestHarness.Equal(home.Rows[1].Items[0].Title, "Tatry we mgle", "home track");
        TestHarness.Check(mock.Count("/ui/browseMenuGroup") >= 1, "browse path");

        string view = home.Rows[1].ViewAllUri;
        var all = await client.GetYtmScreenAsync(view);
        TestHarness.Equal(all.Tracks.Count, 8, "view all list");
        TestHarness.Check(mock.Paths.Contains("/ui/BrowseObjects"), "view all path");

        string albumUri = home.Rows[2].Items[0].BrowseUri;
        var album = await client.GetYtmScreenAsync(albumUri);
        TestHarness.Equal(album.Header?.Title, "Ocean", "album from card");
        TestHarness.Equal(album.Tracks.Count, 2, "album tracks from mock");
        TestHarness.Equal(album.Header?.Buttons[1].Text, "Shuffle", "shuffle button");

        string filter = home.Filters.First(f => f.Text == "Podcasts").Uri;
        var podcasts = await client.GetYtmScreenAsync(filter);
        TestHarness.Equal(podcasts.Rows[1].Title, "Podcasts for you", "filter reloads the screen");
        TestHarness.Check(podcasts.Filters.First(f => f.Text == "Podcasts").Selected, "podcast chip selected");

        var songs = await client.SearchYtmAsync("songs", "Tatry", on.SearchParameter);
        TestHarness.Equal(songs.Tracks[0].Title, "Tatry we mgle", "song search");
        TestHarness.Equal(songs.Tracks[0].PlayUri, "/Add?playnow=1&file=YTM:tracks/DYrByNjvhXQ", "song search play");
        string songQuery = mock.LastQuery("/Songs");
        TestHarness.Check(songQuery.Contains("service=YTM", StringComparison.Ordinal), "songs service");
        TestHarness.Check(songQuery.Contains("expr=Tatry", StringComparison.Ordinal), "songs expr");

        await client.SearchYtmAsync("Albums", "hello world", "expr");
        string albumQuery = mock.LastQuery("/Albums");
        TestHarness.Check(albumQuery.Contains("expr=hello+world", StringComparison.Ordinal), "expr encodes space as plus");

        await client.SearchYtmAsync("artists", "a&b", "expr");
        TestHarness.Check(mock.LastQuery("/Artists").Contains("expr=a%26b", StringComparison.Ordinal), "expr encodes ampersand");

        var lists = await client.SearchYtmAsync("playlists", "tatry", "expr");
        TestHarness.Equal(lists.Tracks[0].Title, "Dance", "playlist search");
        TestHarness.Check(lists.Tracks[0].PlayUri.Contains("playlistid=", StringComparison.Ordinal), "playlist play");

        var top = await client.SearchYtmAsync("topresults", "Tatry", "expr");
        TestHarness.Equal(top.Tracks[0].Title, "Tatry we mgle", "top results");
        string topQuery = mock.LastQuery("/RadioBrowse");
        TestHarness.Check(topQuery.Contains("c=topresults", StringComparison.Ordinal), "topresults category");
        TestHarness.Check(topQuery.Contains("service=YTM", StringComparison.Ordinal), "topresults service");

        string play = home.Rows[1].Items[0].PlayUri;
        await client.SendPathAsync(play);
        TestHarness.Check(mock.Paths.Contains("/ui/prf"), "play hits /ui/prf");
        TestHarness.Check(mock.LastQuery("/ui/prf").Contains("file=YTM:tracks/DYrByNjvhXQ", StringComparison.Ordinal), "play keeps the file query");
        TestHarness.Check(mock.LastUiHeaders("/ui/prf").EndsWith("ctx=", StringComparison.Ordinal), "a /ui/prf link without service= has no service context");
        await client.SendPathAsync(play, CancellationToken.None, "YTM");
        TestHarness.Check(mock.LastUiHeaders("/ui/prf").EndsWith("ctx={\"v\":1,\"Ss\":\"YTM\"}", StringComparison.Ordinal), "the service screen supplies the context for its /ui/prf play");
        var playing = await client.GetStatusAsync();
        TestHarness.Equal(playing.Service, "YTM", "status service");
        TestHarness.Equal(playing.Format, "AAC 256 kb/s", "status streamFormat");
        TestHarness.Equal(playing.SongId, "YTM:tracks/DYrByNjvhXQ", "status songid");
        TestHarness.Check(!playing.Favourite, "not loved yet");

        await client.SendPathAsync("/Action?service=YTM&love=tracks/DYrByNjvhXQ");
        var loved = await client.GetStatusAsync();
        TestHarness.Check(loved.Favourite, "love sets isFavourite");
        await client.SendPathAsync("/Action?service=YTM&unthumb=tracks/DYrByNjvhXQ");
        var unloved = await client.GetStatusAsync();
        TestHarness.Check(!unloved.Favourite, "unthumb clears isFavourite");

        string shuffle = album.Header!.Buttons[1].Uri;
        await client.SendPathAsync(shuffle);
        TestHarness.Check(mock.LastQuery("/ui/prf").Contains("shuffle=1", StringComparison.Ordinal), "shuffle uri is sent as given");

        mock.FailNextYtm = true;
        bool failed = false;
        try { await client.SendPathAsync("/Add?playnow=1&file=YTM:tracks/nope"); }
        catch (BluOsException ex) { failed = ex.Message == "could not play"; }
        TestHarness.Check(failed, "play error message");

        mock.YoutubeMusic = false;
        int before = mock.Count("/Services");
        var waiting = client.WaitForYoutubeMusicAsync(true, TimeSpan.FromMilliseconds(40), TimeSpan.FromSeconds(4));
        var until = DateTime.UtcNow.AddSeconds(2);
        while (mock.Count("/Services") <= before && DateTime.UtcNow < until)
            await Task.Delay(15);
        TestHarness.Check(mock.Count("/Services") > before, "sign-in poll requests /Services");
        mock.YoutubeMusic = true;
        var appeared = await waiting;
        TestHarness.Check(appeared is { YoutubeMusic: true }, "sign-in poll completes when YTM appears");

        int signed = mock.Count("/Services");
        var leaving = client.WaitForYoutubeMusicAsync(false, TimeSpan.FromMilliseconds(40), TimeSpan.FromSeconds(4));
        until = DateTime.UtcNow.AddSeconds(2);
        while (mock.Count("/Services") <= signed && DateTime.UtcNow < until)
            await Task.Delay(15);
        mock.YoutubeMusic = false;
        var gone = await leaving;
        TestHarness.Check(gone is { YoutubeMusic: false }, "sign-out poll completes when YTM disappears");

        var gaveUp = await client.WaitForYoutubeMusicAsync(true, TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(90));
        TestHarness.Check(gaveUp == null, "sign-in poll gives up");
    }
}
