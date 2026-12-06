using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nightdeck.Core;

/// <summary>One &lt;service&gt; from GET /Services. Order in <see cref="ServiceCatalog.Services"/> is the player's order.</summary>
public sealed class MusicService
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Type { get; init; } = "";
    public string Icon { get; init; } = "";
    /// <summary>False when the element has no &lt;search&gt; child. &lt;searchRequest&gt; does not count.</summary>
    public bool HasSearch { get; init; }
    public string SearchPrompt { get; init; } = "";
    /// <summary>Direct &lt;browseRequest url&gt; under &lt;search&gt;. Empty falls back in <see cref="SearchPath"/>.</summary>
    public string SearchBrowseUrl { get; init; } = "";
    public string SearchParameter { get; init; } = "expr";
    public List<ServiceMenu> Menus { get; init; } = [];

    public bool IsYoutube
        => string.Equals(Name, "YTM", StringComparison.Ordinal);

    /// <summary>Spotify on BluOS is Connect-only; the player has no browse catalog for it.</summary>
    public bool IsSpotify
        => string.Equals(Name, "Spotify", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Type, "Spotify", StringComparison.OrdinalIgnoreCase);

    public bool IsRadio => string.Equals(Type, "RadioService", StringComparison.Ordinal);
    public bool IsCloud => string.Equals(Type, "CloudService", StringComparison.Ordinal);

    /// <summary>Catalog search URL, or null when the service has no &lt;search&gt;.</summary>
    public string? SearchPath(string expr)
    {
        if (!HasSearch) return null;
        string path = SearchBrowseUrl;
        if (path.Length == 0)
            path = IsYoutube ? "/RadioBrowse?c=topresults" : "/Search";
        else if (IsYoutube && (path == "/RadioBrowse" || (path.StartsWith("/RadioBrowse?", StringComparison.Ordinal) && !path.Contains("c=", StringComparison.Ordinal))))
            path += path.Contains('?') ? "&c=topresults" : "?c=topresults";
        string param = SearchParameter.Length == 0 ? "expr" : SearchParameter;
        string join = path.Contains('?') ? "&" : "?";
        return path + join + "service=" + BluOsXml.QueryEncode(Name) + "&" + BluOsXml.QueryEncode(param) + "=" + BluOsXml.QueryEncode(expr ?? "");
    }

    /// <summary>
    /// menuGroup whose context is Favourites and whose display name equals <paramref name="title"/>.
    /// Null when this service does not publish one.
    /// </summary>
    public string? FavouritesId(string title)
    {
        foreach (var menu in Menus)
        {
            if (!string.Equals(menu.Context, "Favourites", StringComparison.OrdinalIgnoreCase)) continue;
            if (menu.Id.Length == 0 || !string.Equals(menu.DisplayName, title, StringComparison.Ordinal)) continue;
            return menu.Id;
        }
        return null;
    }
}

/// <summary>A menuGroup (or one of its menuEntry names) used to open an item that has no action.</summary>
public sealed class ServiceMenu
{
    public string Id { get; init; } = "";
    public string Context { get; init; } = "";
    public string DisplayName { get; init; } = "";
}

public enum ServiceAccess
{
    /// <summary>Radio, or YouTube Music while its element is present.</summary>
    Browse,
    /// <summary>YouTube Music is absent from /Services.</summary>
    SignIn,
    /// <summary>Another cloud service. /Services does not say whether it is signed in.</summary>
    Unverified,
    /// <summary>Spotify Connect. Play from the Spotify app; there is no in-app browser.</summary>
    Connect,
}

/// <summary>One navigation entry. Cloud services other than YouTube Music stay <see cref="ServiceAccess.Unverified"/> unless they are Connect-only.</summary>
public sealed class ServiceEntry
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Title { get; init; } = "";
    public string Hint { get; init; } = "";
    public string Glyph { get; init; } = "";
    public ServiceAccess Access { get; init; }
    public MusicService? Service { get; init; }
    public bool HasSearch { get; init; }
}

/// <summary>GET /Services. YouTube Music is available when a service id or name is YTM.</summary>
public sealed class ServiceCatalog
{
    public List<MusicService> Services { get; init; } = [];
    /// <summary>Root url on /Services, usually /redirectToCp?href=/services?…</summary>
    public string ManagePath { get; init; } = "";

    public bool YoutubeMusic
    {
        get
        {
            foreach (var service in Services)
                if (service.IsYoutube) return true;
            return false;
        }
    }

    public string SearchParameter
    {
        get
        {
            var ytm = Youtube();
            return ytm != null && ytm.SearchParameter.Length > 0 ? ytm.SearchParameter : "expr";
        }
    }

    public string SearchPrompt
    {
        get
        {
            var ytm = Youtube();
            return ytm != null && ytm.SearchPrompt.Length > 0 ? ytm.SearchPrompt : "Search YouTube Music...";
        }
    }

    public MusicService? Find(string name)
    {
        foreach (var service in Services)
            if (string.Equals(service.Name, name, StringComparison.Ordinal)) return service;
        return null;
    }

    MusicService? Youtube()
    {
        foreach (var service in Services)
            if (service.IsYoutube) return service;
        return null;
    }

    /// <summary>
    /// Every CloudService and RadioService, in the player's order. Radio and a present YouTube Music
    /// entry are browsable. Spotify is Connect-only. Every other cloud service is unverified: nothing
    /// on the element says it is signed in (checked for Qobuz on firmware 4.18). When YouTube Music is
    /// absent, a sign-in entry is last. LocalMusic, BluOS, Capture, Alarms, and other types are skipped.
    /// /Services lists enabled services only; addable-but-disabled ones are not in this document.
    /// </summary>
    public List<ServiceEntry> Navigation()
    {
        var list = new List<ServiceEntry>();
        bool ytm = false;
        foreach (var service in Services)
        {
            if (service.IsYoutube)
            {
                ytm = true;
                list.Add(Entry(service, service.DisplayName, "", ServiceAccess.Browse, "\uE8D6"));
                continue;
            }
            if (service.IsSpotify)
            {
                list.Add(Entry(service, service.DisplayName, "Play from the Spotify app", ServiceAccess.Connect, "\uE8D6"));
                continue;
            }
            if (service.IsRadio)
                list.Add(Entry(service, service.DisplayName, "", ServiceAccess.Browse, "\uE93E"));
            else if (service.IsCloud)
                list.Add(Entry(service, service.DisplayName, "Not verified", ServiceAccess.Unverified, "\uE8D6"));
        }
        if (!ytm)
        {
            list.Add(new ServiceEntry
            {
                Key = "signin:YTM",
                Name = "YTM",
                Title = "Sign in to YouTube Music",
                Glyph = "\uE8D6",
                Access = ServiceAccess.SignIn,
            });
        }
        return list;
    }

    /// <summary>Same as <see cref="Navigation"/>; every offered streaming service is listed.</summary>
    public List<ServiceEntry> Streaming() => Navigation();

    static ServiceEntry Entry(MusicService service, string title, string hint, ServiceAccess access, string glyph)
        => new()
        {
            Key = "svc:" + service.Name,
            Name = service.Name,
            Title = title,
            Hint = hint,
            Glyph = glyph,
            Access = access,
            Service = service,
            HasSearch = service.HasSearch,
        };
}

public sealed class YtmScreen
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Icon { get; init; } = "";
    public int ExpirySeconds { get; init; }
    public string SearchParameter { get; init; } = "";
    public string SearchPrompt { get; init; } = "";
    public List<YtmFilter> Filters { get; init; } = [];
    public List<YtmRow> Rows { get; init; } = [];
    public YtmHeader? Header { get; init; }
    public List<YtmEntry> Tracks { get; init; } = [];
    /// <summary>Text of a screen &lt;infoPanel&gt;, such as a canceled search.</summary>
    public string Notice { get; init; } = "";
}

public sealed class YtmFilter
{
    public string Text { get; init; } = "";
    public bool Selected { get; init; }
    public string Uri { get; init; } = "";
}

public sealed class YtmRow
{
    public string Id { get; set; } = "";
    public string Title { get; init; } = "";
    public bool Scrollable { get; init; }
    public string BrowseUri { get; init; } = "";
    public string ViewAllText { get; init; } = "";
    public string ViewAllUri { get; init; } = "";
    /// <summary>The row list's &lt;nextLink&gt;. A GET answers a bare &lt;list&gt; with the next items.</summary>
    public string NextUri { get; init; } = "";
    public List<YtmEntry> Items { get; init; } = [];
}

public sealed class YtmHeader
{
    public string Title { get; init; } = "";
    public string SubTitle { get; init; } = "";
    public string SubSubTitle { get; init; } = "";
    public string Image { get; init; } = "";
    public List<YtmButton> Buttons { get; init; } = [];
}

public sealed class YtmButton
{
    public string Text { get; init; } = "";
    public string Uri { get; init; } = "";
}

public sealed class YtmEntry
{
    public string Title { get; init; } = "";
    public string SubTitle { get; init; } = "";
    public string SubSubTitle { get; init; } = "";
    public string Image { get; init; } = "";
    public string Duration { get; init; } = "";
    public string Track { get; init; } = "";
    public string PlayUri { get; init; } = "";
    public string BrowseUri { get; init; } = "";
    public string MatchKey { get; init; } = "";
    public string MatchValue { get; init; } = "";
    public bool Large { get; init; }
    /// <summary>iconShape="circle" (artists).</summary>
    public bool Circle { get; init; }

    public string Line
    {
        get
        {
            string line = Join(SubTitle, SubSubTitle, Duration);
            return Track.Length == 0 ? line : line.Length == 0 ? Track : Track + "  ·  " + line;
        }
    }

    static string Join(string a, string b, string c)
    {
        string s = a;
        if (b.Length > 0) s = s.Length == 0 ? b : s + "  ·  " + b;
        if (c.Length > 0) s = s.Length == 0 ? c : s + "  ·  " + c;
        return s;
    }
}

public static partial class BluOsXml
{
    public static ServiceCatalog ParseServices(string xml)
    {
        var root = Load(xml);
        if (root.Name.LocalName == "error") throw new BluOsException(ErrorText(root));
        var services = new List<MusicService>();
        foreach (var el in root.Elements())
        {
            if (el.Name.LocalName != "service") continue;
            var service = ParseService(el);
            if (service != null) services.Add(service);
        }
        return new ServiceCatalog { Services = services, ManagePath = Attr(root, "url") };
    }

    /// <summary>Same encoding as the player's query string: space is '+', unreserved characters stay.</summary>
    public static string QueryEncode(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s ?? "");
        var sb = new StringBuilder(bytes.Length * 3);
        foreach (byte c in bytes)
        {
            if (c is (>= (byte)'a' and <= (byte)'z') or (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'0' and <= (byte)'9') or (byte)'_' or (byte)'.' or (byte)'-' or (byte)'~')
                sb.Append((char)c);
            else if (c == (byte)' ') sb.Append('+');
            else sb.Append('%').Append(c.ToString("X2"));
        }
        return sb.ToString();
    }

    /// <summary>
    /// An item with no action opens the Favourites menuGroup whose display name equals the title.
    /// YouTube Music falls back to YTM-Favourites (its Library row has no action). Other services do not.
    /// </summary>
    public static string FavouritesPath(MusicService? service, string screenService, string title)
    {
        string id = service?.FavouritesId(title) ?? "";
        string name = service?.Name ?? "";
        if (id.Length > 0 && name.Length > 0)
            return "/ui/browseMenuGroup?service=" + QueryEncode(name) + "&menuGroupId=" + QueryEncode(id);
        bool ytm = string.Equals(screenService, "YTM", StringComparison.Ordinal) || (service?.IsYoutube ?? false);
        if (ytm && string.Equals(title, "Library", StringComparison.Ordinal))
            return "/ui/browseMenuGroup?service=YTM&menuGroupId=YTM-Favourites";
        return "";
    }

    /// <summary>
    /// context-browse Album and Playlist cards are not screens. /ui/browseContext renders Play all, Shuffle, and the tracks.
    /// A URI that already starts with /ui/ is fetched as given.
    /// </summary>
    public static string ContextBrowseUrl(string service, string title, string type, string uri)
    {
        if (uri.StartsWith("/ui/", StringComparison.Ordinal)) return uri;
        string kind = type;
        if (kind.Length == 0)
            kind = uri.Contains("/Playlists", StringComparison.Ordinal) ? "Playlist" : "Album";
        return "/ui/browseContext?service=" + QueryEncode(service)
            + "&title=" + QueryEncode(title)
            + "&type=" + QueryEncode(kind)
            + "&url=" + QueryEncode(uri);
    }

    /// <summary>
    /// Player-link URIs are sent as given. /Play?url= must not gain where, clear, or playnow.
    /// A /ui/prf link (the player returns these when the official /ui headers are sent) wraps the real request in u=,
    /// /ui/prf?a=...&t=1&u=%2FAdd%3Fplaynow%3D1%26file%3DYTM%253Atracks%252Fx. That u is sent instead,
    /// /Add?playnow=1&file=YTM%3Atracks%2Fx, the request the player gave for the same row before those headers.
    /// </summary>
    public static string PlaybackPath(string uri)
    {
        uri ??= "";
        if (!uri.StartsWith("/ui/prf?", StringComparison.Ordinal)) return uri;
        var m = Regex.Match(uri, "[?&]u=([^&]*)");
        string inner = m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : "";
        return inner.StartsWith('/') ? inner : uri;
    }

    /// <summary>Stream resolves (/Add, /Play, /Load, /ui/prf) can take longer than the usual command deadline.</summary>
    public const int PlaybackDeadlineSeconds = 30;

    public static bool IsSlowPlayback(string pathOrUrl)
    {
        if (string.IsNullOrEmpty(pathOrUrl)) return false;
        string path = pathOrUrl;
        if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(path, UriKind.Absolute, out var uri)) return false;
            path = uri.AbsolutePath;
        }
        int q = path.IndexOf('?');
        if (q >= 0) path = path[..q];
        if (path.Length > 1 && path[^1] == '/') path = path.TrimEnd('/');
        return path is "/Add" or "/Play" or "/Load" or "/ui/prf";
    }

    /// <summary>
    /// First /ui/Search?forService= (the official app), then the catalog path, then /RadioBrowse
    /// when that is not already the catalog path. A path already tried is not repeated.
    /// Empty when the service has no search. The old /Browse?key=id:Search chain is not used.
    /// </summary>
    public static List<string> SearchAttempts(MusicService service, string expr)
    {
        var list = new List<string>();
        if (!service.HasSearch) return list;
        list.Add("/ui/Search?forService=" + QueryEncode(service.Name) + "&q=" + QueryEncode(expr ?? ""));
        string? first = service.SearchPath(expr ?? "");
        if (first != null && !first.StartsWith("/ui/Search", StringComparison.Ordinal))
            list.Add(first);
        if (!list.Exists(p => p.StartsWith("/RadioBrowse", StringComparison.Ordinal)))
            list.Add("/RadioBrowse?service=" + QueryEncode(service.Name) + "&expr=" + QueryEncode(expr ?? ""));
        return list;
    }

    public static bool IsCanceledSearch(YtmScreen screen)
        => screen.Notice.Contains("context canceled", StringComparison.OrdinalIgnoreCase);

    public static YtmScreen ParseYtmScreen(string xml)
        => ParseYtmScreen(xml, null);

    public static YtmScreen ParseYtmScreen(string xml, MusicService? service)
    {
        var root = Load(xml);
        if (root.Name.LocalName == "error") throw new BluOsException(ErrorText(root));
        if (root.Name.LocalName == "screen") return ParseScreen(root, service);
        if (root.Name.LocalName == "radiotime") return ParseRadioTime(root);
        if (root.Name.LocalName == "list") return ParseMore(root);
        if (root.Name.LocalName == "browse") return ParseBrowse(root);
        return ParseResults(root);
    }

    static MusicService? ParseService(XElement el)
    {
        string id = Attr(el, "id");
        string name = Attr(el, "name");
        if (name.Length == 0) name = id;
        if (name.Length == 0) return null;
        bool youtube = string.Equals(name, "YTM", StringComparison.Ordinal) || string.Equals(id, "YTM", StringComparison.Ordinal);
        if (youtube) name = "YTM";
        var search = FindSearch(el);
        string browse = "";
        string param = "expr";
        string prompt = "";
        if (search != null)
        {
            string p = Attr(search, "parameterName");
            if (p.Length > 0) param = p;
            prompt = Attr(search, "prompt");
            foreach (var child in search.Elements())
            {
                if (child.Name.LocalName != "browseRequest") continue;
                browse = Attr(child, "url");
                break;
            }
        }
        string display = Attr(el, "displayname");
        if (display.Length == 0) display = Attr(el, "displayName");
        if (display.Length == 0) display = name;
        return new MusicService
        {
            Name = name,
            DisplayName = display,
            Type = Attr(el, "type"),
            Icon = Attr(el, "icon"),
            HasSearch = search != null,
            SearchPrompt = prompt,
            SearchBrowseUrl = browse,
            SearchParameter = param,
            Menus = MenuGroups(el),
        };
    }

    /// <summary>First &lt;search&gt; under the service. &lt;searchRequest&gt; is a cross-service action, not search.</summary>
    static XElement? FindSearch(XElement node)
    {
        foreach (var child in node.Elements())
        {
            if (child.Name.LocalName == "search") return child;
            if (child.Name.LocalName == "searchRequest") continue;
            var found = FindSearch(child);
            if (found != null) return found;
        }
        return null;
    }

    static List<ServiceMenu> MenuGroups(XElement service)
    {
        var list = new List<ServiceMenu>();
        foreach (var el in service.Descendants())
        {
            if (el.Name.LocalName != "menuGroup") continue;
            string context = Attr(el, "context");
            string id = Attr(el, "id");
            if (id.Length == 0) id = Attr(el, "menuGroupId");
            AddMenu(list, id, context, Attr(el, "displayname"));
            AddMenu(list, id, context, Attr(el, "displayName"));
            foreach (var entry in el.Elements())
            {
                if (entry.Name.LocalName != "menuEntry") continue;
                AddMenu(list, id, context, Attr(entry, "displayname"));
                AddMenu(list, id, context, Attr(entry, "displayName"));
            }
        }
        return list;
    }

    static void AddMenu(List<ServiceMenu> list, string id, string context, string display)
    {
        if (display.Length == 0) return;
        foreach (var have in list)
            if (have.Id == id && have.Context == context && have.DisplayName == display) return;
        list.Add(new ServiceMenu { Id = id, Context = context, DisplayName = display });
    }

    static YtmScreen ParseScreen(XElement root, MusicService? known)
    {
        var filters = new List<YtmFilter>();
        var rows = new List<YtmRow>();
        var tracks = new List<YtmEntry>();
        YtmHeader? header = null;
        string searchParam = "";
        string searchPrompt = "";
        string notice = "";
        int expiry = 0;
        string service = Attr(root, "service");
        foreach (var el in root.Elements())
        {
            switch (el.Name.LocalName)
            {
                case "expiry":
                    expiry = Int(Attr(el, "seconds"), 0);
                    break;
                case "search":
                    searchParam = Attr(el, "parameterName");
                    searchPrompt = Attr(el, "prompt");
                    break;
                case "selectorMenu":
                    foreach (var item in el.Elements())
                    {
                        if (item.Name.LocalName != "item") continue;
                        filters.Add(new YtmFilter
                        {
                            Text = Attr(item, "text"),
                            Selected = On(Attr(item, "selected")),
                            Uri = PlayerLink(item),
                        });
                    }
                    break;
                case "infoPanel":
                    notice = Attr(el, "text");
                    if (notice.Length == 0) notice = el.Value.Trim();
                    break;
                case "header":
                    header = ParseHeader(el);
                    break;
                case "row":
                    rows.Add(ParseRow(el, known, service));
                    break;
                case "list":
                    var nav = TryNavList(el, known, service, rows.Count);
                    if (nav != null) rows.Add(nav);
                    else
                    {
                        foreach (var item in el.Elements())
                            if (IsEntry(item))
                                tracks.Add(ParseEntry(item, item.Name.LocalName == "largeThumbnail", known, service));
                    }
                    break;
            }
        }
        Uniquify(rows);
        return new YtmScreen
        {
            Id = Attr(root, "id"),
            Title = Attr(root, "navigationTitle").Length > 0 ? Attr(root, "navigationTitle") : Attr(root, "screenTitle"),
            Icon = Attr(root, "navigationIcon"),
            ExpirySeconds = expiry < 0 ? 0 : expiry,
            SearchParameter = searchParam,
            SearchPrompt = searchPrompt,
            Filters = filters,
            Rows = rows,
            Header = header,
            Tracks = tracks,
            Notice = notice,
        };
    }

    static YtmHeader ParseHeader(XElement el)
    {
        var buttons = new List<YtmButton>();
        foreach (var button in el.Elements())
        {
            if (button.Name.LocalName != "button") continue;
            string uri = PlayerLink(button);
            if (uri.Length == 0) continue;
            buttons.Add(new YtmButton { Text = Attr(button, "text"), Uri = uri });
        }
        return new YtmHeader
        {
            Title = Attr(el, "title"),
            SubTitle = Attr(el, "subTitle"),
            SubSubTitle = Attr(el, "subSubTitle"),
            Image = Attr(el, "image"),
            Buttons = buttons,
        };
    }

    static void Uniquify(List<YtmRow> rows)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < rows.Count; i++)
        {
            string id = rows[i].Id;
            if (id.Length == 0) id = "row-" + i.ToString();
            if (!seen.Add(id))
            {
                id += "-" + i.ToString();
                seen.Add(id);
            }
            rows[i].Id = id;
        }
    }

    /// <summary>
    /// A top-level list of links (or a Library item with no action) is a row.
    /// A list whose items all play stays a track list, so an album page still fills <see cref="YtmScreen.Tracks"/>.
    /// </summary>
    static YtmRow? TryNavList(XElement el, MusicService? known, string service, int index)
    {
        var items = new List<YtmEntry>();
        bool nav = false;
        foreach (var item in el.Elements())
        {
            if (!IsEntry(item)) continue;
            var entry = ParseEntry(item, item.Name.LocalName == "largeThumbnail", known, service);
            items.Add(entry);
            if (entry.BrowseUri.Length > 0 || entry.PlayUri.Length == 0) nav = true;
        }
        // A titled list (search shelves, View All) is a row. An untitled playable list stays on the album page.
        if (Attr(el, "title").Length > 0) return ParseRow(el, known, service);
        if (!nav) return null;
        string id = Attr(el, "id");
        if (id.Length == 0) id = "list-" + index.ToString();
        return new YtmRow { Id = id, Title = Attr(el, "title"), Items = items, NextUri = NextLink(el) };
    }

    static YtmRow ParseRow(XElement el, MusicService? known, string service)
    {
        string browse = "";
        string viewText = "";
        string viewUri = "";
        var items = new List<YtmEntry>();
        string next = "";
        foreach (var child in el.Elements())
        {
            switch (child.Name.LocalName)
            {
                case "action" when child.Parent == el && browse.Length == 0:
                    browse = ActionTarget(child, el, known, service, linksOnly: true);
                    break;
                case "menuAction":
                    viewText = Attr(child, "text");
                    viewUri = BrowseUri(child, known, service);
                    break;
                case "item":
                case "smallThumbnail":
                    items.Add(ParseEntry(child, false, known, service));
                    break;
                case "largeThumbnail":
                    items.Add(ParseEntry(child, true, known, service));
                    break;
                case "list":
                    foreach (var item in child.Elements())
                        if (IsEntry(item))
                            items.Add(ParseEntry(item, item.Name.LocalName == "largeThumbnail", known, service));
                    next = NextLink(child);
                    break;
            }
        }
        return new YtmRow
        {
            Id = Attr(el, "id"),
            Title = Attr(el, "title"),
            Scrollable = On(Attr(el, "scrollable")) || IsCoverShelf(items),
            BrowseUri = browse,
            ViewAllText = viewText,
            ViewAllUri = viewUri,
            NextUri = next,
            Items = items,
        };
    }

    /// <summary>Albums, artists, playlists and shows: artwork and no duration, shown as a horizontal shelf.</summary>
    static bool IsCoverShelf(List<YtmEntry> items)
    {
        if (items.Count == 0) return false;
        bool art = false;
        foreach (var item in items)
        {
            if (item.Duration.Length > 0) return false;
            if (item.Image.Length > 0) art = true;
        }
        return art;
    }

    static bool IsEntry(XElement el) => el.Name.LocalName is "item" or "largeThumbnail" or "smallThumbnail";

    static string NextLink(XElement list)
    {
        foreach (var child in list.Elements())
            if (child.Name.LocalName == "nextLink") return child.Value.Trim();
        return "";
    }

    /// <summary>A bare &lt;list&gt; (the answer to a nextLink) is one row the caller appends to the row it came from.</summary>
    static YtmScreen ParseMore(XElement root)
    {
        var items = new List<YtmEntry>();
        foreach (var item in root.Elements())
            if (IsEntry(item)) items.Add(ParseEntry(item, item.Name.LocalName == "largeThumbnail", null, ""));
        return new YtmScreen { Id = "more", Rows = [new YtmRow { Id = "more", Items = items, NextUri = NextLink(root) }] };
    }

    static YtmEntry ParseEntry(XElement el, bool large)
        => ParseEntry(el, large, null, "");

    static YtmEntry ParseEntry(XElement el, bool large, MusicService? known, string service)
    {
        string play = "";
        string browse = "";
        string matchKey = "";
        string matchValue = "";
        foreach (var child in el.Elements())
        {
            string name = child.Name.LocalName;
            if (name is "action" or "playAction")
            {
                string type = Attr(child, "type");
                string uri = Link(child);
                if (uri.Length == 0) continue;
                if (string.Equals(type, "player-link", StringComparison.Ordinal)) play = uri;
                else
                {
                    string target = ActionTarget(child, el, known, service, linksOnly: false);
                    if (target.Length > 0) browse = target;
                }
            }
            else if (name == "nowPlayingMatch")
            {
                matchKey = Attr(child, "key");
                matchValue = Attr(child, "value");
            }
        }
        string title = Attr(el, "title");
        if (play.Length == 0 && browse.Length == 0)
        {
            string fav = FavouritesPath(known, service, title);
            if (fav.Length > 0) browse = fav;
        }
        return new YtmEntry
        {
            Title = title,
            SubTitle = Attr(el, "subTitle"),
            SubSubTitle = Attr(el, "subSubTitle"),
            Image = Attr(el, "image").Length > 0 ? Attr(el, "image") : Attr(el, "icon"),
            Duration = Attr(el, "duration"),
            Track = Attr(el, "track"),
            PlayUri = play,
            BrowseUri = browse,
            MatchKey = matchKey,
            MatchValue = matchValue,
            Large = large,
            Circle = Attr(el, "iconShape") == "circle" || Attr(el, "imageShape") == "circle",
        };
    }

    static string ActionTarget(XElement action, XElement owner, MusicService? known, string service, bool linksOnly)
    {
        string type = Attr(action, "type");
        string uri = Link(action);
        if (uri.Length == 0) return "";
        if (string.Equals(type, "context-browse", StringComparison.Ordinal))
            return ContextOf(action, owner, service, uri);
        if (IsBrowse(action)) return uri;
        if (linksOnly) return "";
        return "";
    }

    static string ContextOf(XElement action, XElement owner, string screenService, string uri)
    {
        string service = Attr(action, "service");
        if (service.Length == 0) service = QueryValue(uri, "service");
        if (service.Length == 0) service = screenService;
        string title = Attr(action, "title");
        if (title.Length == 0) title = Attr(owner, "title");
        return ContextBrowseUrl(service, title, Attr(action, "resultType"), uri);
    }

    /// <summary>
    /// Classic search lists were not in the capture. Accept song/album/artist/playlist/item
    /// elements (attributes or children) and turn them into the same cards the screen UI uses.
    /// </summary>
    static YtmScreen ParseResults(XElement root)
    {
        var nodes = root.Elements().ToList();
        if (nodes.Count == 1 && nodes[0].Name.LocalName is "songs" or "albums" or "artists" or "playlists" or "results" or "browse")
            nodes = nodes[0].Elements().ToList();
        var tracks = new List<YtmEntry>();
        foreach (var el in nodes)
        {
            if (el.Name.LocalName is not ("song" or "album" or "artist" or "playlist" or "item")) continue;
            tracks.Add(ResultEntry(el));
        }
        return new YtmScreen { Id = root.Name.LocalName, Title = "Search", Tracks = tracks };
    }

    static YtmScreen ParseBrowse(XElement root)
    {
        var tracks = new List<YtmEntry>();
        foreach (var el in root.Descendants())
        {
            if (el.Name.LocalName != "item") continue;
            string title = Val(el, "text", "title", "name");
            string play = Attr(el, "playURL");
            if (play.Length == 0) play = Attr(el, "playUrl");
            string browse = "";
            string type = Attr(el, "type");
            if (play.Length == 0 && type is "link" or "")
            {
                string key = Val(el, "browseKey", "URL", "url", "key");
                if (key.Length > 0 && key.StartsWith('/')) browse = key;
            }
            tracks.Add(new YtmEntry
            {
                Title = title.Length > 0 ? title : "—",
                SubTitle = Val(el, "text2", "subTitle"),
                Image = Val(el, "image"),
                PlayUri = play,
                BrowseUri = browse,
                Large = type is "album" or "playlist" or "artist",
            });
        }
        string heading = Attr(root, "serviceName");
        return new YtmScreen { Id = "browse", Title = heading.Length > 0 ? heading : "Search", Tracks = tracks };
    }

    /// <summary>
    /// /RadioBrowse search answers with a radiotime root for YouTube Music and TuneIn.
    /// Items that hold items are titled sections. Loose items are a flat list. An empty root is an empty list.
    /// </summary>
    static YtmScreen ParseRadioTime(XElement root)
    {
        string service = Attr(root, "service");
        var loose = new List<YtmEntry>();
        var rows = new List<YtmRow>();
        foreach (var node in root.Elements())
        {
            if (node.Name.LocalName != "item") continue;
            var kids = node.Elements().Where(e => e.Name.LocalName == "item").ToList();
            if (kids.Count == 0) { loose.Add(RadioEntry(node, service)); continue; }
            rows.Add(new YtmRow
            {
                Id = "group-" + rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Title = Attr(node, "text"),
                Items = kids.Select(k => RadioEntry(k, service)).ToList(),
            });
        }
        if (rows.Count == 0) return new YtmScreen { Id = "radiotime", Title = "Search", Tracks = loose };
        if (loose.Count > 0) rows.Insert(0, new YtmRow { Id = "results", Title = "Results", Items = loose });
        return new YtmScreen { Id = "radiotime", Title = "Search", Rows = rows };
    }

    static YtmEntry RadioEntry(XElement el, string service)
    {
        string type = Attr(el, "type");
        string title = Attr(el, "text");
        if (title.Length == 0) title = Attr(el, "title");
        string sub = Attr(el, "subtext");
        if (sub.Length == 0) sub = Attr(el, "subTitle");
        string file = Attr(el, "filename");
        string url = RadioUrl(el);
        string play = "";
        string browse = "";
        if (file.Length > 0) play = "/Add?playnow=1&file=" + QueryEncode(file);
        else if (type is "audio" or "track" or "song" && url.Length > 0)
            play = "/Play?url=" + QueryEncode(url) + (title.Length > 0 ? "&title1=" + QueryEncode(title) : "");
        switch (type)
        {
            case "album": browse = RadioContext(service, title, "Album", "/Albums", "albumid", Attr(el, "albumid")); break;
            case "artist": browse = RadioContext(service, title, "Artist", "/Artists", "artistid", Attr(el, "artistid")); break;
            case "playlist":
                string id = Attr(el, "playlistid");
                browse = RadioContext(service, title, "Playlist", "/Playlists", "playlistid", id.Length > 0 ? id : Attr(el, "id"));
                break;
            case "link":
                if (url.Length > 0)
                    browse = "/ui/BrowseObjects?type=BrowseMenu&service=" + QueryEncode(service)
                        + "&title=" + QueryEncode(title) + "&url=" + QueryEncode("/RadioBrowse?url=" + QueryEncode(url));
                break;
        }
        return new YtmEntry
        {
            Title = title.Length > 0 ? title : "\u2014",
            SubTitle = sub,
            Image = Attr(el, "image"),
            Duration = Clock(Attr(el, "duration")),
            PlayUri = play,
            BrowseUri = browse,
            MatchValue = file,
            Large = type is "album" or "artist" or "playlist",
        };
    }

    static string RadioContext(string service, string title, string type, string path, string idName, string id)
        => id.Length == 0 ? "" : ContextBrowseUrl(service, title, type,
            path + "?service=" + QueryEncode(service) + "&" + idName + "=" + QueryEncode(id));

    /// <summary>Seconds as m:ss or h:mm:ss. Zero is empty. Anything that is not a number is shown as given.</summary>
    static string Clock(string raw)
    {
        if (!int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int total)) return raw;
        if (total <= 0) return "";
        int h = total / 3600, m = total % 3600 / 60, sec = total % 60;
        return h > 0 ? $"{h}:{m:00}:{sec:00}" : $"{m}:{sec:00}";
    }

    static string RadioUrl(XElement el)
    {
        string url = Attr(el, "URL");
        if (url.Length == 0) url = Attr(el, "url");
        if (url.Length == 0) return "";
        try { return Uri.UnescapeDataString(url); }
        catch (UriFormatException) { return url; }
    }

    static YtmEntry ResultEntry(XElement el)
    {
        string kind = el.Name.LocalName;
        string title = Val(el, "title", "name", "text");
        string artist = Val(el, "artist");
        string art = Val(el, "art");
        if (artist.Length == 0 && !LooksLikeImage(art)) artist = art;
        string album = Val(el, "album", "alb");
        string image = Val(el, "image", "thumb", "artwork");
        if (image.Length == 0 && LooksLikeImage(art)) image = art;
        string id = Val(el, "songid", "fn", "id", "albumid", "artistid", "playlistid");
        string play = PlayerLink(el);
        string browse = BrowseUri(el, null, "");
        if (play.Length == 0 && (kind is "song" or "item") && id.StartsWith("YTM:", StringComparison.Ordinal))
            play = "/Add?playnow=1&file=" + id;
        if (browse.Length == 0 && kind == "album" && id.Length > 0)
            browse = ContextUri("Album", title, "/Albums?service=YTM&albumid=" + id);
        if (browse.Length == 0 && kind == "playlist" && id.Length > 0)
            browse = ContextUri("Playlist", title, "/Playlists?service=YTM&playlistid=" + id);
        if (browse.Length == 0 && kind == "artist" && id.Length > 0)
            browse = ContextUri("Artist", title, "/Artists?service=YTM&artistid=" + id);
        if (play.Length == 0 && kind == "playlist" && id.Length > 0)
            play = "/Add?playnow=1&service=YTM&playlistid=" + Uri.EscapeDataString(id);
        string sub = Val(el, "subTitle");
        if (sub.Length == 0) sub = artist;
        return new YtmEntry
        {
            Title = title,
            SubTitle = sub,
            SubSubTitle = album,
            Image = image,
            Duration = Val(el, "duration"),
            PlayUri = play,
            BrowseUri = browse,
            MatchValue = id.StartsWith("YTM:", StringComparison.Ordinal) ? id : "",
            Large = kind is "album" or "playlist" or "artist",
        };
    }

    static string ContextUri(string type, string title, string inner)
        => "/ui/browseContext?service=YTM&title=" + Uri.EscapeDataString(title)
         + "&type=" + type + "&url=" + Uri.EscapeDataString(inner);

    static string PlayerLink(XElement el)
    {
        foreach (var child in el.DescendantsAndSelf())
        {
            if (child.Name.LocalName is not ("action" or "playAction")) continue;
            if (!string.Equals(Attr(child, "type"), "player-link", StringComparison.Ordinal)) continue;
            string uri = Link(child);
            if (uri.Length > 0) return uri;
        }
        return "";
    }

    static string BrowseUri(XElement el, MusicService? known, string service)
    {
        foreach (var child in el.DescendantsAndSelf())
        {
            if (child.Name.LocalName != "action") continue;
            string target = ActionTarget(child, el, known, service, linksOnly: true);
            if (target.Length > 0) return target;
        }
        return "";
    }

    static string QueryValue(string uri, string key)
    {
        int q = uri.IndexOf('?');
        if (q < 0) return "";
        foreach (var part in uri[(q + 1)..].Split('&'))
        {
            int eq = part.IndexOf('=');
            string name = eq < 0 ? part : part[..eq];
            if (!string.Equals(name, key, StringComparison.Ordinal)) continue;
            if (eq < 0) return "";
            string raw = part[(eq + 1)..];
            try { return Uri.UnescapeDataString(raw); }
            catch (UriFormatException) { return raw; }
        }
        return "";
    }

    static bool IsBrowse(XElement el)
        => string.Equals(Attr(el, "type"), "browse", StringComparison.Ordinal)
        || string.Equals(Attr(el, "resultType"), "screen", StringComparison.Ordinal);

    static string Link(XElement el)
    {
        string uri = Attr(el, "URI");
        return uri.Length > 0 ? uri : Attr(el, "uri");
    }

    static string Val(XElement el, params string[] names)
    {
        foreach (string name in names)
        {
            string a = Attr(el, name);
            if (a.Length > 0) return a;
            string c = Child(el, name);
            if (c.Length > 0) return c;
        }
        return "";
    }

    static bool LooksLikeImage(string value)
        => value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith('/');

    static bool On(string value)
        => value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}
