using Nightdeck.Core;
using Nightdeck.Mock;

namespace Nightdeck.Tests;

static class LibraryTests
{
    public static void Run()
    {
        Jump();
        Detect();
        Icons();
        Order();
        Nav();
        Complete().GetAwaiter().GetResult();
        Cancel().GetAwaiter().GetResult();
    }

    static string Seq(params int[] n) => string.Join(",", n);

    static void Nav()
    {
        static BrowseItem Album(string name, string key) => new() { Type = "album", Text = name, BrowseKey = key };
        var albums = new List<BrowseItem>();
        for (int i = 0; i < 40; i++) albums.Add(Album(((char)('A' + (i % 26))) + " Title " + i, "ALB:" + i));
        int m = albums.FindIndex(a => a.Text.StartsWith("M ", StringComparison.Ordinal));
        TestHarness.Check(m > 0, "there is an M album to return to");
        var atM = new BrowsePlace { Offset = Math.Max(0, m - 3), Key = BrowsePlace.ItemKey(albums[m]) };
        var stack = new Stack<(List<BrowseItem> Items, BrowsePlace Place)>();
        stack.Push((albums, atM));
        var tracks = new List<BrowseItem> { new() { Type = "track", Text = "01 Track", PlayUrl = "/Add?1" } };
        stack.Push((tracks, new BrowsePlace()));
        stack.Pop();
        var back = stack.Pop();
        TestHarness.Check(ReferenceEquals(back.Items, albums), "Back keeps the previous list, it does not reload");
        TestHarness.Equal(back.Place.IndexOf(back.Items), m, "Back finds the album that was open");
        TestHarness.Equal(back.Place.Offset, Math.Max(0, m - 3), "Back keeps the scroll offset");
        TestHarness.Equal(BrowsePlace.ItemKey(new BrowseItem { PlayUrl = "/Add?x", Text = "T" }), "/Add?x", "a track key falls back to playURL");
        TestHarness.Equal(new BrowsePlace().IndexOf(albums), -1, "an empty place has no selection");
    }

    static void Order()
    {
        TestHarness.Equal(Seq(ArtLoadOrder.Indices(10, 4, 6, 6)), "4,5,6,3,7,2,8,1,9", "viewport first, then alternate above and below");
        TestHarness.Equal(Seq(ArtLoadOrder.Indices(8, 0, 2, 4)), "0,1,2,3,4,5,6", "at the top only the rows below are added");
        TestHarness.Equal(Seq(ArtLoadOrder.Indices(8, 6, 7, 4)), "6,7,5,4,3,2", "at the bottom only the rows above are added");
        TestHarness.Equal(Seq(ArtLoadOrder.Indices(8, 2, 3, 0)), "2,3", "a zero cap stays on the viewport");
        TestHarness.Equal(ArtLoadOrder.Indices(0, 0, 0, 4).Length, 0, "an empty list has no work");
        TestHarness.Equal(Seq(ArtLoadOrder.Indices(100, 40, 44, 4)), "40,41,42,43,44,39,45,38,46", "the cap counts only rows outside the viewport");
        TestHarness.Equal(Seq(ArtLoadOrder.Indices(5, -2, 20, 8)), "0,1,2,3,4", "indices are clamped to the list");
        TestHarness.Equal(Seq(ArtLoadOrder.Indices(9, 3, 5, 3)), "3,4,5,2,6,1", "an odd cap ends on the side that comes first");
    }

    static void Icons()
    {
        TestHarness.Equal(LibraryIcons.Glyph("Artists"), "\uE77B", "Artists is a person");
        TestHarness.Check(LibraryIcons.IsDisc("Albums"), "Albums is a disc");
        TestHarness.Equal(LibraryIcons.Glyph("Albums"), "", "Albums uses the drawn disc");
        TestHarness.Equal(LibraryIcons.Glyph("Songs"), "\uE8D6", "Songs is a note");
        TestHarness.Equal(LibraryIcons.Glyph("Genres"), "\uE8EC", "Genres is a tag");
        TestHarness.Equal(LibraryIcons.Glyph("Playlists"), "\uE90B", "Playlists is music info");
        TestHarness.Equal(LibraryIcons.Glyph("Composers"), "\uE70F", "Composers is a pen");
        TestHarness.Equal(LibraryIcons.Glyph("Favourites"), "\uEB51", "Favourites is the Love heart");
        TestHarness.Equal(LibraryIcons.Glyph("Favorites"), "\uEB51", "US spelling uses the same heart");
        TestHarness.Equal(LibraryIcons.Glyph("Abbey Road"), "", "a titled album has no category glyph");
    }

    static void Jump()
    {
        var albums = new[]
        {
            "21",
            "Abbey Road",
            "Alpha",
            "Bravo",
            "Charlie",
            "Delta",
            "The Wall",
        };
        TestHarness.Equal(LetterJump.Index(albums, 'C', -1, false, '\0'), 4, "C jumps to Charlie");
        TestHarness.Equal(LetterJump.Index(albums, 'c', -1, false, '\0'), 4, "lowercase c matches");
        TestHarness.Equal(LetterJump.Index(albums, 'C', 4, false, 'C'), 4, "only one C wraps to itself");
        var two = new[] { "Alpha", "Charlie", "Cold", "Delta" };
        TestHarness.Equal(LetterJump.Index(two, 'C', 1, false, 'C'), 2, "second C cycles to Cold");
        TestHarness.Equal(LetterJump.Index(two, 'C', 2, false, 'C'), 1, "third C wraps to Charlie");
        TestHarness.Equal(LetterJump.Index(albums, 'Q', -1, false, '\0'), 6, "no Q jumps to the following The Wall");
        TestHarness.Equal(LetterJump.Index(albums, 'Z', -1, false, '\0'), 6, "nothing after Z stays on the last item");
        TestHarness.Equal(LetterJump.Index(albums, '2', -1, false, '\0'), 0, "digit 2 jumps to 21");
        TestHarness.Equal(LetterJump.Index(albums, 'T', -1, false, '\0'), 6, "albums keep The Wall under T");
        TestHarness.Equal(LetterJump.Index(albums, 'W', -1, false, '\0'), 6, "W with no W goes to last when The is not skipped");

        var artists = new[] { "Artist A", "The Beatles", "Charlie", "Delta" };
        TestHarness.Equal(LetterJump.Index(artists, 'B', -1, true, '\0'), 1, "The Beatles is under B when The is skipped");
        TestHarness.Equal(LetterJump.Index(artists, 'T', -1, true, '\0'), 3, "no T and nothing after T stays on the last artist");
    }

    static void Detect()
    {
        var albums = new[] { "Abbey Road", "Alpha", "The Wall" };
        TestHarness.Check(!LetterJump.SkipsThe(albums), "album order keeps The");
        var artists = new[] { "Artist A", "The Beatles", "Charlie" };
        TestHarness.Check(LetterJump.SkipsThe(artists), "artist order skips The");
        TestHarness.Equal(LetterJump.SortKey("The Beatles", true), "Beatles", "sort key drops The");
        TestHarness.Equal(LetterJump.SortKey("The Beatles", false), "The Beatles", "raw sort key keeps The");
        TestHarness.Equal(LetterJump.SortKey("A Momentary Lapse", true), "A Momentary Lapse", "A is not dropped");
    }

    static async Task Complete()
    {
        using var mock = new MockPlayer();
        mock.Start();
        await using var client = new BluOsClient("127.0.0.1", mock.Port);

        var root = await client.BrowseAsync(BluOs.LibraryRoot);
        TestHarness.Check(root.Items.Any(i => i.Text == "Albums"), "root has Albums");
        TestHarness.Check(root.Items.Any(i => i.Text == "Artists"), "root has Artists");
        TestHarness.Check(root.Items.Any(i => i.Text == "Songs"), "root has Songs");
        TestHarness.Check(root.Items.Any(i => i.Text == "Genres"), "root has Genres");
        TestHarness.Check(root.Items.Any(i => i.Text == "Playlists"), "root has Playlists");
        TestHarness.Check(root.Items.Any(i => i.Text == "Composers"), "root has Composers");
        TestHarness.Check(root.Items.Any(i => i.Text == "Favourites"), "root has Favourites");
        TestHarness.Equal(string.Join(",", root.Items.Select(i => i.Text)),
            "Artists,Albums,Songs,Genres,Playlists,Composers,Favourites", "root order matches the player");

        var albumsIndex = await client.BrowseAsync(root.Items.First(i => i.Text == "Albums").BrowseKey);
        TestHarness.Check(LibraryList.IsSectionIndex(albumsIndex), "Albums is a letter index");
        TestHarness.Check(albumsIndex.Items.Count >= 26, "letter index covers the alphabet");
        int expected = albumsIndex.Items.Sum(i => int.TryParse(i.Text2, out int n) ? n : 0);
        TestHarness.Check(expected >= 2000, "section counts add up to at least 2000 albums (got " + expected + ")");

        var aPage = await client.BrowseAsync(albumsIndex.Items.First(i => i.Text == "A").BrowseKey);
        TestHarness.Check(aPage.Items.Count > 0 && aPage.Items.Count <= 50, "a letter page is capped");
        TestHarness.Check(aPage.NextKey.Length > 0, "a full letter has a nextKey");
        TestHarness.Check(aPage.Items[0].Image.Length > 0, "album rows have artwork");
        TestHarness.Check(aPage.Items.TrueForAll(i => i.Type != "section"), "a letter page is albums, not letters");

        int batches = 0;
        int seen = 0;
        string search = await LibraryList.LoadAsync(client, root.Items.First(i => i.Text == "Albums").BrowseKey, null, (batch, _) =>
        {
            batches++;
            seen += batch.Count;
            TestHarness.Check(batch.All(i => !i.Type.Equals("section", StringComparison.OrdinalIgnoreCase)), "flattened batches have no section rows");
            return Task.CompletedTask;
        });
        TestHarness.Equal(seen, expected, "complete load matches the section counts");
        TestHarness.Check(batches > 26, "later pages arrive as further batches (got " + batches + ")");
        TestHarness.Check(mock.Paths.Count(p => p.StartsWith("/Browse", StringComparison.Ordinal)) > 26, "nextKey pages were requested");
        TestHarness.Equal(search, "LocalMusic:Search", "index searchKey is kept");

        var all = await LibraryList.CollectAsync(client, root.Items.First(i => i.Text == "Albums").BrowseKey);
        TestHarness.Check(all.Any(i => i.Text == "Alpha"), "Alpha is in the complete album list");
        TestHarness.Check(all.Any(i => i.Text == "The Wall"), "The Wall is in the complete album list");
        var names = all.Select(i => i.Text).ToList();
        TestHarness.Check(!LetterJump.SkipsThe(names), "complete albums do not skip The");
        int wall = LetterJump.Index(names, 'T', -1, false, '\0');
        TestHarness.Check(wall >= 0 && names[wall].StartsWith("T", StringComparison.OrdinalIgnoreCase), "T jumps to a T album, not a skipped The");

        var artists = await LibraryList.CollectAsync(client, root.Items.First(i => i.Text == "Artists").BrowseKey);
        TestHarness.Check(artists.Count >= 8, "complete artist list");
        var artistNames = artists.Select(i => i.Text).ToList();
        TestHarness.Check(LetterJump.SkipsThe(artistNames), "complete artists skip The");
        TestHarness.Check(artists.Any(i => i.Text == "The Beatles"), "The Beatles is listed");
        int b = LetterJump.Index(artistNames, 'B', -1, true, '\0');
        TestHarness.Check(b >= 0 && LetterJump.SortKey(artistNames[b], true).StartsWith("B", StringComparison.OrdinalIgnoreCase), "B jumps to a B artist (got " + artistNames[b] + ")");
        int beatles = artistNames.FindIndex(n => n == "The Beatles");
        TestHarness.Check(beatles >= 0 && char.ToUpperInvariant(LetterJump.SortKey(artistNames[beatles], true)[0]) == 'B', "The Beatles sorts under B");

        var genres = await LibraryList.CollectAsync(client, root.Items.First(i => i.Text == "Genres").BrowseKey);
        TestHarness.Check(genres.Count >= 4, "genres load as a complete flat list");
        TestHarness.Check(genres.TrueForAll(i => i.Type == "genre" || i.BrowseKey.Length > 0), "genre rows are openable");

        var composers = await LibraryList.CollectAsync(client, root.Items.First(i => i.Text == "Composers").BrowseKey);
        TestHarness.Check(composers.Count >= 8, "composers load complete");
    }

    static async Task Cancel()
    {
        var client = new FakeClient();
        int calls = 0;
        using var cts = new CancellationTokenSource();
        client.Browse = (key, _, ct) =>
        {
            calls++;
            ct.ThrowIfCancellationRequested();
            if (calls == 4) cts.Cancel();
            if (key == "root")
            {
                return Task.FromResult(new BrowseResult
                {
                    Type = "sections",
                    SearchKey = "LocalMusic:Search",
                    Items = [new BrowseItem { Type = "section", Text = "A", Text2 = "3", BrowseKey = "letterA" }],
                });
            }
            return Task.FromResult(new BrowseResult
            {
                Items = [new BrowseItem { Type = "album", Text = "Album " + calls }],
                NextKey = "page-" + calls,
            });
        };
        bool cancelled = false;
        try
        {
            await LibraryList.LoadAsync(client, "root", null, (_, _) => Task.CompletedTask, ct: cts.Token);
        }
        catch (OperationCanceledException) { cancelled = true; }
        TestHarness.Check(cancelled, "a cancelled library load stops");
        TestHarness.Check(calls < 20, "cancel does not keep crawling (got " + calls + ")");
    }
}
