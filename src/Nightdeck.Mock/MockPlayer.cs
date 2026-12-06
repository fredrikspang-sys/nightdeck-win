using System.Net;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace Nightdeck.Mock;

/// <summary>
/// Loopback BluOS stand-in for tests. Long-polls block until the state changes.
/// Network shares are shaped like a NAD C390 (BluOS 4.18) with invented addresses: /Settings on
/// <see cref="Port"/> answers 301 to <see cref="SettingsPort"/> (like 11000 -&gt; 11001), which serves
/// Settings?id=networkShares|addShare|library; POST /cp/AddShare is handled on <see cref="Port"/> (the real player gives 404 for it on 11001) and its errors are &lt;error&gt;&lt;message&gt;; <see cref="WebPort"/> stands in for the
/// player's port 80 and takes POST /findremoveshares (answers 302 to /sharecfg). Request paths are recorded
/// (POSTs as "POST /path"), bodies never; of a password only its length is kept.
/// </summary>
public sealed class MockPlayer : IDisposable
{
    public const string LibraryRoot = "LocalMusic:";
    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
    static readonly int[] Sleeps = [15, 30, 45, 60, 90, 0];
    const int PageSize = 50;
    static readonly string[] GenreNames = ["Rock", "Jazz", "Electronic", "Classical", "Folk", "Metal", "Pop", "Soundtrack"];
    static readonly Album[] Albums = BuildLibrary();

    readonly object _gate = new();
    readonly List<string> _paths = [];
    readonly Dictionary<string, string> _queries = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _uiHeaders = new(StringComparer.Ordinal);
    string _acceptEncoding = "";
    int _searchCancels;
    bool _ui;
    readonly List<(string Id, int Port)> _slaves = [];
    readonly List<Song> _queue = [];
    readonly Dictionary<string, List<Song>> _saved = new(StringComparer.Ordinal);
    readonly List<string> _shares = [@"\\10.0.0.5\Media\Music", @"\\nas.example\Rock & Roll"];
    readonly HashSet<string> _loved = new(StringComparer.Ordinal);
    HttpListener? _listener, _settingsListener, _webListener;
    Task? _loop, _settingsLoop, _webLoop;
    DateTime _indexUntil;
    bool _stop;
    string _state = "play";
    int _volume = 40;
    int _song;
    int _pid = 1;
    int _shuffle;
    int _repeat = 2;
    int _mute;
    int _sleep;
    double _base;
    DateTime _t0 = DateTime.UtcNow;

    public int Port { get; private set; }
    public string BaseUrl => "http://127.0.0.1:" + Port + "/";
    public string Name { get; set; } = "Mock";
    public bool FailGroup { get; set; }
    public int SettingsPort { get; private set; }
    public int WebPort { get; private set; }
    /// <summary>The next POST /cp/AddShare answers 307 to /cp/AddShare2 (which adds).</summary>
    public bool RedirectNextAdd { get; set; }
    /// <summary>The next POST /cp/AddShare fails like a share the player cannot mount ("Addshare failed").</summary>
    public bool FailNextAdd { get; set; }
    /// <summary>When true, GET /Services includes the YTM service. Tests flip this during a sign-in poll.</summary>
    public bool YoutubeMusic { get; set; }
    /// <summary>YTM home as two lists that share id YTM-, with a Library item that has no action.</summary>
    public bool TwoListHome { get; set; }
    /// <summary>
    /// YTM home and View All come from the sanitised captures of a real player (Fixtures/*-live.xml).
    /// Like the player, the home is a flat title list unless the request carries the x-sovi-ui headers.
    /// </summary>
    public bool LiveHome { get; set; }
    /// <summary>The next this many /ui/Search requests with a query answer an infoPanel "context canceled".</summary>
    public int SearchCancels { get => _searchCancels; set => _searchCancels = value; }
    /// <summary>The Accept-Encoding of the last request.</summary>
    public string LastAcceptEncoding { get { lock (_gate) return _acceptEncoding; } }
    /// <summary>GET /ui/BrowseObjects returns album and playlist context-browse cards.</summary>
    public bool ContextCards { get; set; }
    /// <summary>POST /credentials with login=Login and service=YTM was accepted. The form body is not kept.</summary>
    public bool YoutubeLoginPosted { get; private set; }
    /// <summary>The next /Add or /ui/prf answers &lt;error&gt;&lt;detail&gt;could not play&lt;/detail&gt;&lt;/error&gt;.</summary>
    public bool FailNextYtm { get; set; }

    /// <summary>GET /Add waits this long before answering, outside the player lock.</summary>
    public TimeSpan AddDelay { get; set; }
    public string LastShareUser { get; private set; } = "";
    public int LastSharePasswordLength { get; private set; } = -1;
    public bool LastShareContentTypeOk { get; private set; }
    /// <summary>How long /Reindex keeps &lt;indexing&gt;1 in /Status.</summary>
    public TimeSpan IndexDuration { get; set; } = TimeSpan.FromSeconds(1.5);

    public IReadOnlyList<string> Paths { get { lock (_gate) return _paths.ToList(); } }
    public IReadOnlyList<string> Shares { get { lock (_gate) return _shares.ToList(); } }
    public void SetShares(params string[] shares) { lock (_gate) { _shares.Clear(); _shares.AddRange(shares); } }

    public int Count(string path)
    {
        lock (_gate)
        {
            int n = 0;
            foreach (string p in _paths)
                if (p == path) n++;
            return n;
        }
    }

    /// <summary>The x-sovi-* headers of the last request to the path, as "schema=7;api=35;tz=...;ctx={json}". Empty when none were sent.</summary>
    public string LastUiHeaders(string absolutePath)
    {
        lock (_gate)
            return _uiHeaders.TryGetValue(absolutePath, out string? headers) ? headers : "";
    }

    public string LastQuery(string absolutePath)
    {
        lock (_gate)
            return _queries.TryGetValue(absolutePath, out string? query) ? query : "";
    }

    public MockPlayer()
    {
        for (int i = 1; i <= 4; i++)
            _queue.Add(new Song("Track " + i, "Queue Artist", "Queue Album", "/mnt/music/queue/0" + i + ".flac"));
    }

    public void Start()
    {
        (_listener, Port) = Bind();
        (_settingsListener, SettingsPort) = Bind();
        (_webListener, WebPort) = Bind();
        var main = _listener; var settings = _settingsListener; var web = _webListener;
        _loop = Task.Run(() => Loop(main));
        _settingsLoop = Task.Run(() => Loop(settings));
        _webLoop = Task.Run(() => Loop(web));
    }

    static (HttpListener, int) Bind()
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            var tcp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            tcp.Stop();
            try
            {
                var listener = new HttpListener();
                listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                listener.Start();
                return (listener, port);
            }
            catch { Thread.Sleep(20); }
        }
        throw new InvalidOperationException("could not bind the mock player");
    }

    public void Dispose()
    {
        lock (_gate) { _stop = true; Monitor.PulseAll(_gate); }
        foreach (var l in new[] { _listener, _settingsListener, _webListener })
        {
            try { l?.Stop(); } catch { }
            try { l?.Close(); } catch { }
        }
        foreach (var t in new[] { _loop, _settingsLoop, _webLoop })
            try { t?.Wait(1500); } catch { }
    }

    async Task Loop(HttpListener? listener)
    {
        if (listener == null) return;
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync().ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() =>
            {
                try { Handle(ctx); }
                catch { try { ctx.Response.Abort(); } catch { } }
            });
        }
    }

    void Handle(HttpListenerContext ctx)
    {
        string path = ctx.Request.Url?.AbsolutePath ?? "/";
        var qs = Query(ctx.Request.Url?.Query);
        byte[] body;
        string type;
        int port = ctx.Request.LocalEndPoint?.Port ?? Port;
        if (port != Port || path == "/Settings" || ctx.Request.HttpMethod == "POST")
        {
            HandleShares(ctx, port, path, qs);
            return;
        }
        if (port == Port && string.Equals(path, "/Add", StringComparison.Ordinal) && AddDelay > TimeSpan.Zero)
            Thread.Sleep(AddDelay);
        lock (_gate)
        {
            _paths.Add(path);
            string raw = ctx.Request.Url?.Query ?? "";
            if (raw.Length > 0 && raw[0] == '?') raw = raw[1..];
            _queries[path] = raw;
            string ui = ctx.Request.Headers["x-sovi-ui-schema-version"] ?? "";
            _ui = ui.Length > 0;
            _uiHeaders[path] = ui.Length == 0 ? ""
                : "schema=" + ui + ";api=" + ctx.Request.Headers["x-sovi-schema-version"] + ";tz=" + ctx.Request.Headers["x-sovi-tz"]
                  + ";ctx=" + DecodeContext(ctx.Request.Headers["x-sovi-ui-context"]);
            _acceptEncoding = ctx.Request.Headers["Accept-Encoding"] ?? "";
            if (path == "/Search")
            {
                // Firmware 4.18 answers 404 for /Search. Recorded above; no XML body.
                try
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.ContentType = "text/plain";
                    byte[] missing = Encoding.UTF8.GetBytes("404 page not found\n");
                    ctx.Response.ContentLength64 = missing.Length;
                    ctx.Response.OutputStream.Write(missing, 0, missing.Length);
                    ctx.Response.Close();
                }
                catch { }
                return;
            }
            if (path == "/Artwork" || path.StartsWith("/Sources/images/", StringComparison.Ordinal))
            {
                // ?c=N draws a small gradient cover in a colour picked by N. Without it the 1x1 pixel stays.
                body = int.TryParse(qs.GetValueOrDefault("c"), out int seed) ? ArtPng(seed) : Png;
                type = "image/png";
            }
            else
            {
                string xml = path == "/Status" ? WaitStatus(qs) : Route(path, qs);
                body = Encoding.UTF8.GetBytes("""<?xml version="1.0" encoding="UTF-8"?>""" + xml);
                type = "text/xml; charset=utf-8";
            }
        }
        try
        {
            ctx.Response.StatusCode = body.Length == 0 ? 404 : 200;
            ctx.Response.ContentType = type;
            ctx.Response.ContentLength64 = body.Length;
            ctx.Response.OutputStream.Write(body, 0, body.Length);
            ctx.Response.Close();
        }
        catch { }
    }

    void HandleShares(HttpListenerContext ctx, int port, string path, Dictionary<string, string> qs)
    {
        bool post = ctx.Request.HttpMethod == "POST";
        string form = "";
        if (post)
        {
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            form = reader.ReadToEnd();
        }
        int code = 200;
        string? location = null;
        string xml = "";
        string html = "";
        lock (_gate)
        {
            _paths.Add(post ? "POST " + path : path);
            var f = post ? Query(form) : new Dictionary<string, string>(StringComparer.Ordinal);
            bool formType = (ctx.Request.ContentType ?? "").Split(';')[0].Trim() == "application/x-www-form-urlencoded";
            if (port == Port)
            {
                if (path == "/Settings" && !post) { code = 301; location = "http://127.0.0.1:" + SettingsPort + (ctx.Request.Url?.PathAndQuery ?? path); }
                else if (path == "/cp/AddShare" && post && RedirectNextAdd) { RedirectNextAdd = false; code = 307; location = "/cp/AddShare2"; }
                else if (path is "/cp/AddShare" or "/cp/AddShare2" && post) xml = AddShare(f, formType);
                else code = 404;
            }
            else if (port == SettingsPort)
            {
                if (path == "/Settings" && !post) xml = SettingsXml(qs.GetValueOrDefault("id", ""));
                else code = 404;
            }
            else if (port == WebPort)
            {
                if (path == "/findremoveshares" && post)
                {
                    if (f.GetValueOrDefault("remove") != "Remove selected shares") xml = "<error><detail>no remove button</detail></error>";
                    else
                    {
                        var gone = f.Where(kv => kv.Value == "on").Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
                        _shares.RemoveAll(gone.Contains);
                        code = 302; location = "/sharecfg?noheader=1";
                    }
                }
                else if (path == "/sharecfg") { code = 302; location = "/settings/library/networkShares?noheader=1"; }
                else if (path == "/credentials" && post)
                {
                    // Same form the player's YouTube Music page posts. Password stays empty and is not stored.
                    if (f.GetValueOrDefault("login") == "Login" && f.GetValueOrDefault("service") == "YTM")
                    {
                        YoutubeLoginPosted = true;
                        code = 303;
                        location = "sovi://redirect?href=" + Uri.EscapeDataString("https://accounts.example.test/o/oauth2/auth?client_id=example") + "&external=1";
                    }
                    else code = 400;
                }
                else if (path == "/oauth2Redirect/YTM")
                {
                    // The browser lands here after Google. The code is not kept. This flips the mock to signed in.
                    YoutubeMusic = true;
                    xml = "<ok/>";
                }
                else if (path == "/services" && !post)
                {
                    html = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><title>Configure Music Services</title></head>"
                        + "<body><h1>Configure Music Services</h1><ul><li>Example Radio</li></ul></body></html>";
                }
                else code = 404;
            }
            else code = 404;
        }
        try
        {
            byte[] body;
            string type;
            if (html.Length > 0)
            {
                body = Encoding.UTF8.GetBytes(html);
                type = "text/html; charset=utf-8";
            }
            else
            {
                body = xml.Length == 0 ? [] : Encoding.UTF8.GetBytes("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""" + "\n" + xml);
                type = "text/xml; charset=utf-8";
            }
            ctx.Response.StatusCode = code;
            if (location != null) ctx.Response.RedirectLocation = location;
            ctx.Response.ContentType = type;
            ctx.Response.ContentLength64 = body.Length;
            ctx.Response.OutputStream.Write(body, 0, body.Length);
            ctx.Response.Close();
        }
        catch { }
    }

    string AddShare(Dictionary<string, string> f, bool formType)
    {
        LastShareContentTypeOk = formType;
        LastShareUser = f.GetValueOrDefault("username", "");
        LastSharePasswordLength = f.GetValueOrDefault("password", "").Length;
        string name = f.GetValueOrDefault("sharename", "");
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^\\\\(.*?)\\(.*)$"))
            return @"<error><message>Share URL must be in the form \\computer\share</message></error>";
        if (_shares.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase)))
            return "<error><message>Share already exists</message></error>";
        if (FailNextAdd) { FailNextAdd = false; return "<error><message>Addshare failed</message></error>"; }
        _shares.Add(name);
        return "<success/>";
    }

    // Same markup as the NAD: a style block, then the form, escaped into the setting's value attribute.
    string SharesHtml()
    {
        var sb = new StringBuilder("<style>\n#configshareform{font-family:inherit;color:inherit;}\n#configshareform label{cursor:pointer;flex:1;}\n</style>");
        sb.Append("<form id=\"configshareform\" method=\"POST\" action=\"http://127.0.0.1:").Append(WebPort).Append("/findremoveshares\"><fieldset>");
        for (int i = 0; i < _shares.Count; i++)
        {
            string sp = _shares[i];
            string rest = sp.Length > 2 ? sp[2..] : sp;
            int b = rest.IndexOf('\\');
            string host = b < 0 ? rest : rest[..b], share = b < 0 ? "" : rest[(b + 1)..];
            sb.Append("<div class=\"row\"><input name=\"").Append(WebUtility.HtmlEncode(sp)).Append("\" id=\"checkbox").Append(i + 1)
              .Append("\" type=\"checkbox\" /><label for=\"checkbox").Append(i + 1).Append("\">").Append(WebUtility.HtmlEncode(share)).Append(" on ")
              .Append(WebUtility.HtmlEncode(host)).Append(" (").Append(WebUtility.HtmlEncode(sp)).Append(")</label></div>");
        }
        sb.Append("</fieldset><input type=\"submit\" name=\"remove\" value=\"Remove selected shares\" /></form>");
        return sb.ToString();
    }

    string SettingsXml(string id)
    {
        string addUrl = "/cp/AddShare";
        return id switch
        {
            "networkShares" => "<settings pageId=\"networkShares\" schemaVersion=\"28\"><menuGroup id=\"networkShares\" displayName=\"Network Shares\" refresh=\"true\">"
                + "<setting id=\"shares\" name=\"shares\" displayName=\"Current music shares\" class=\"html\" value=\"" + Esc(SharesHtml()).Replace("\n", "&#xA;") + "\" readonly=\"true\"></setting>"
                + "<menuGroup id=\"addShare\" displayName=\"Add shares\" url=\"" + Esc(addUrl) + "\" class=\"form\" buttonText=\"Add share\" notification=\"Share added\" closeOnInvoke=\"true\"></menuGroup>"
                + "</menuGroup></settings>",
            "addShare" => "<settings pageId=\"addShare\" schemaVersion=\"28\"><menuGroup id=\"addShare\" displayName=\"Add shares\" url=\"" + Esc(addUrl) + "\" class=\"form\" buttonText=\"Add share\" notification=\"Share added\" closeOnInvoke=\"true\">"
                + "<setting id=\"sharename\" name=\"sharename\" displayName=\"Enter share name (as \\\\ComputerName\\share)\" class=\"text\" pattern=\"^\\\\\\\\(.*?)\\\\(.*)$\" patternError=\"Share URL must be in the form \\\\computer\\share\" requiredError=\"This field is required.\" required=\"true\"></setting>"
                + "<setting id=\"username\" name=\"username\" displayName=\"User name (if required)\" class=\"text\"></setting>"
                + "<setting id=\"password\" name=\"password\" displayName=\"Password (if required)\" class=\"text\" style=\"password\"></setting></menuGroup></settings>",
            _ => "<error><detail>unknown settings page</detail></error>",
        };
    }

    string WaitStatus(Dictionary<string, string> qs)
    {
        qs.TryGetValue("etag", out string? etag);
        double timeout = qs.TryGetValue("timeout", out string? t) && double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : 0;
        var until = DateTime.UtcNow.AddSeconds(timeout);
        while (!_stop && timeout > 0 && !string.IsNullOrEmpty(etag) && etag == Etag() && DateTime.UtcNow < until)
        {
            int ms = (int)Math.Min(250, Math.Max(1, (until - DateTime.UtcNow).TotalMilliseconds));
            Monitor.Wait(_gate, ms);
        }
        return StatusXml();
    }

    string Route(string path, Dictionary<string, string> qs)
    {
        switch (path)
        {
            case "/Playlist" when qs.ContainsKey("length"):
                return "<playlist><length>" + _queue.Count + "</length><id>" + _pid + "</id></playlist>";
            case "/Playlist":
                return PlaylistXml();
            case "/Browse":
                return Browse(qs.GetValueOrDefault("key", LibraryRoot), qs.GetValueOrDefault("q", ""));
            case "/Play":
                if (qs.TryGetValue("url", out string? station) && station.Length > 0)
                {
                    // Radio: /Play?url= is the whole command. Do not invent where or clear.
                    string stationTitle = qs.GetValueOrDefault("title1") ?? "Station";
                    _queue.Clear();
                    _queue.Add(new Song(stationTitle, "Radio", "", station));
                    _song = 0;
                    SetPos(0);
                    _pid++;
                }
                else if (qs.TryGetValue("seek", out string? seek) && double.TryParse(seek, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double at))
                    SetPos(at);
                else if (qs.TryGetValue("id", out string? id) && int.TryParse(id, out int song) && song >= 0 && song < _queue.Count)
                {
                    _song = song;
                    SetPos(0);
                }
                else SetPos(Secs());
                _state = "play";
                Pulse();
                return "<state>play</state>";
            case "/Pause":
                SetPos(Secs());
                if (qs.GetValueOrDefault("toggle") == "1") _state = _state == "play" ? "pause" : "play";
                else if (_state == "play") _state = "pause";
                Pulse();
                return "<state>" + _state + "</state>";
            case "/Stop":
                SetPos(0);
                _state = "stop";
                Pulse();
                return "<state>stop</state>";
            case "/Skip":
                if (_queue.Count > 0) _song = (_song + 1) % _queue.Count;
                SetPos(0);
                Pulse();
                return "<id>" + _song + "</id>";
            case "/Back":
                SetPos(0);
                Pulse();
                return "<id>" + _song + "</id>";
            case "/Volume" when qs.ContainsKey("mute"):
                _mute = qs["mute"] == "1" ? 1 : 0;
                Pulse();
                return _mute == 1 ? "<volume db=\"-100\" mute=\"1\">0</volume>" : "<volume db=\"" + Db + "\" mute=\"0\">" + _volume + "</volume>";
            case "/Volume":
                if (qs.TryGetValue("level", out string? level) && int.TryParse(level, out int lv))
                {
                    _volume = Math.Clamp(lv, 0, 100);
                }
                else if (qs.TryGetValue("db", out string? delta) && int.TryParse(delta, out int db))
                {
                    int next = Math.Clamp(Db + db, -80, 0);
                    _volume = next + 80;
                }
                Pulse();
                return "<volume db=\"" + Db + "\">" + _volume + "</volume>";
            case "/Shuffle":
                _shuffle = qs.GetValueOrDefault("state") == "1" ? 1 : 0;
                Pulse();
                return "<playlist shuffle=\"" + _shuffle + "\"/>";
            case "/Repeat":
                _repeat = int.TryParse(qs.GetValueOrDefault("state"), out int r) ? r : 0;
                Pulse();
                return "<playlist repeat=\"" + _repeat + "\"/>";
            case "/Delete" when qs.ContainsKey("name"):
                _saved.Remove(qs["name"]);
                return "<deleted>" + Esc(qs["name"]) + "</deleted>";
            case "/Delete":
                if (int.TryParse(qs.GetValueOrDefault("id"), out int del) && del >= 0 && del < _queue.Count)
                {
                    _queue.RemoveAt(del);
                    if (del < _song) _song--;
                    if (_song >= _queue.Count) _song = _queue.Count - 1;
                    _pid++;
                    Pulse();
                }
                return "<deleted>" + qs.GetValueOrDefault("id") + "</deleted>";
            case "/Clear":
                _queue.Clear();
                _song = -1;
                _pid++;
                Pulse();
                return "<playlist/>";
            case "/Move":
                if (int.TryParse(qs.GetValueOrDefault("old"), out int oldI) && int.TryParse(qs.GetValueOrDefault("new"), out int newI)
                    && oldI >= 0 && newI >= 0 && oldI < _queue.Count && newI < _queue.Count && oldI != newI)
                {
                    var item = _queue[oldI];
                    _queue.RemoveAt(oldI);
                    _queue.Insert(newI, item);
                    if (_song == oldI) _song = newI;
                    else if (oldI < _song && _song <= newI) _song--;
                    else if (newI <= _song && _song < oldI) _song++;
                    _pid++;
                    Pulse();
                }
                return "<moved>moved</moved>";
            case "/Add":
                if (FailNextYtm) { FailNextYtm = false; return "<error><detail>could not play</detail></error>"; }
                Add(qs);
                return "<addsong/>";
            case "/Services":
                return ServicesXml();
            case "/ui/Search":
                return UiSearch(qs);
            case "/ui/browseMenuGroup":
                return BrowseMenu(qs);
            case "/ui/BrowseObjects":
                return BrowseObjects(qs);
            case "/ui/browseContext":
                return YtmContext(qs);
            case "/ui/action":
                return YtmHome(SelectedFilter(qs));
            case "/ui/prf":
                if (FailNextYtm) { FailNextYtm = false; return "<error><detail>could not play</detail></error>"; }
                Add(qs);
                return StatusXml();
            case "/Action":
                return YtmAction(qs);
            case "/Songs":
                return YtmSongs(qs);
            case "/Albums":
                return YtmAlbums(qs);
            case "/Artists":
                return YtmArtists(qs);
            case "/Playlists" when qs.ContainsKey("service") || qs.ContainsKey("expr"):
                return YtmPlaylists(qs);
            case "/RadioBrowse":
                return YtmRadio(qs);
            case "/Sleep":
                int idx = Array.IndexOf(Sleeps, _sleep);
                if (idx < 0) idx = Sleeps.Length - 1;
                _sleep = Sleeps[(idx + 1) % Sleeps.Length];
                Pulse();
                return "<sleep>" + (_sleep == 0 ? "" : _sleep.ToString()) + "</sleep>";
            case "/Presets":
                return "<presets><preset id=\"1\" name=\"Radio One\"/><preset id=\"2\" name=\"Jazz &amp; Blues\"/></presets>";
            case "/Preset":
                string preset = qs.GetValueOrDefault("id") == "2" ? "Jazz & Blues" : "Radio One";
                _queue.Clear();
                _queue.Add(new Song(preset, "Preset", "Radio", ""));
                _song = 0;
                _state = "play";
                SetPos(0);
                _pid++;
                Pulse();
                return "<state>play</state>";
            case "/Save":
                string name = qs.GetValueOrDefault("name") ?? "";
                _saved[name] = _queue.Select(s => s).ToList();
                _pid++;
                Pulse();
                return "<saved><entries>" + _queue.Count + "</entries></saved>";
            case "/Load":
                string load = qs.GetValueOrDefault("name") ?? "";
                _queue.Clear();
                if (_saved.TryGetValue(load, out var copy)) _queue.AddRange(copy);
                _song = _queue.Count > 0 ? 0 : -1;
                _state = _queue.Count > 0 ? "play" : "stop";
                SetPos(0);
                _pid++;
                Pulse();
                return "<loaded><entries>" + _queue.Count + "</entries></loaded>";
            case "/Playlists":
                return "<playlists>" + string.Concat(_saved.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => "<name>" + Esc(k) + "</name>")) + "</playlists>";
            case "/SyncStatus":
                return SyncXml();
            case "/Reindex":
                if (DateTime.UtcNow >= _indexUntil) _indexUntil = DateTime.UtcNow + IndexDuration;
                Pulse();
                return "<indexing>1</indexing>";
            case "/AddSlave":
            case "/RemoveSlave":
                return Group(path, qs);
            default:
                return "";
        }
    }

    string ServicesXml()
    {
        // Synthetic catalog in the player's order. YTM is omitted until the mock is signed in.
        // No attribute on Qobuz says whether an account is signed in.
        var sb = new StringBuilder("<services schemaVersion=\"36\" url=\"/redirectToCp?href=%2Fservices%3Fnoheader%3D1%26schemaVersion%3D0\">");
        sb.Append("<service name=\"BluOS\" displayname=\"BluOS\" type=\"BluOSPlaylists\"/>");
        sb.Append("<service name=\"Capture\" displayname=\"Capture\" type=\"AudioInputs\"/>");
        sb.Append("<service name=\"Alarms\" displayname=\"Alarms\" type=\"Alarms\"/>");
        sb.Append("<service name=\"LocalMusic\" displayname=\"Library\" type=\"LocalMusic\">")
            .Append("<search prompt=\"Search...\" parameterName=\"expr\"><browseRequest url=\"/library/v1/Search\"/></search></service>");
        sb.Append("<service name=\"TuneIn\" displayname=\"TuneIn\" type=\"RadioService\" icon=\"/Sources/images/TuneInIcon.png\">")
            .Append("<search prompt=\"Search stations\" parameterName=\"expr\"><browseRequest url=\"/RadioBrowse\"/></search></service>");
        sb.Append("<service\n  name=\"Qobuz\"\n  type=\"CloudService\"\n  displayname=\"Qobuz\"\n  icon=\"/Sources/images/QobuzIcon.png\">")
            .Append("<search prompt=\"Search Qobuz...\" parameterName=\"expr\"><browseRequest url=\"/Search\"/></search>")
            .Append("<menuGroup id=\"Qobuz-Favourites\" context=\"Favourites\" displayName=\"Favourites\"/></service>");
        sb.Append("<service name=\"Airable\" displayname=\"Radio\" type=\"RadioService\">")
            .Append("<search prompt=\"Search stations and podcasts\" parameterName=\"expr\"><menuGroup/></search></service>");
        sb.Append("<service name=\"RadioParadise\" displayname=\"Radio Paradise\" type=\"RadioService\"/>");
        sb.Append("<service name=\"Spotify\" displayname=\"Spotify\" type=\"CloudService\" icon=\"/Sources/images/SpotifyIcon.png\"/>");
        sb.Append("<service name=\"Tidal\" displayname=\"TIDAL\" type=\"CloudService\" icon=\"/Sources/images/TidalIcon.png\">")
            .Append("<search prompt=\"Search TIDAL...\" parameterName=\"expr\"><browseRequest url=\"/Search\"/></search></service>");
        sb.Append("<service name=\"Deezer\" displayname=\"Deezer\" type=\"CloudService\">")
            .Append("<search prompt=\"Search Deezer...\" parameterName=\"expr\"><browseRequest url=\"/Search\"/></search></service>");
        sb.Append("<service name=\"Amazon\" displayname=\"Amazon Music\" type=\"CloudService\"/>");
        if (YoutubeMusic)
            sb.Append("<service name=\"YTM\" displayname=\"YouTube Music\" icon=\"/Sources/images/YTMIcon.png\" type=\"CloudService\">")
                .Append("<menu><search prompt=\"Search YouTube Music...\" parameterName=\"expr\" hasSuggestions=\"true\">")
                .Append("<browseRequest url=\"/RadioBrowse\"/></search></menu>")
                .Append("<menuGroup id=\"YTM-Favourites\" context=\"Favourites\" displayName=\"Library\"/></service>");
        return sb.Append("</services>").ToString();
    }

    static string DecodeContext(string? value)
    {
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(value ?? "")); }
        catch { return ""; }
    }

    static string Fixture(string name)
    {
        using var stream = typeof(MockPlayer).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("missing fixture " + name);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string xml = reader.ReadToEnd();
        int end = xml.StartsWith("<?xml", StringComparison.Ordinal) ? xml.IndexOf("?>", StringComparison.Ordinal) + 2 : 0;
        return xml[end..].TrimStart();
    }

    string UiSearch(Dictionary<string, string> qs)
    {
        string svc = qs.GetValueOrDefault("forService") ?? qs.GetValueOrDefault("CsearchService") ?? "";
        string q = qs.GetValueOrDefault("q") ?? "";
        // Only YTM is served as a rich /ui/Search. Other services fall back to /RadioBrowse or the catalog.
        if (!string.Equals(svc, "YTM", StringComparison.Ordinal) && svc.Length > 0)
            return "<error><detail>not supported</detail></error>";
        if (q.Length == 0) return Fixture("ytm-search-empty.xml");
        if (_searchCancels > 0)
        {
            _searchCancels--;
            return "<screen id=\"screen-YTM-Search\" screenTitle=\"Search\" service=\"YTM\">"
                + "<search value=\"" + Esc(q) + "\" prompt=\"Search YouTube Music...\" parameterName=\"q\" "
                + "type=\"browse\" URI=\"/ui/Search?forService=YTM\" resultType=\"screen\" title=\"Search\" service=\"YTM\"/>"
                + "<infoPanel icon=\"/images/ui/ic_info_error.png\" text=\"Get &amp;quot;https://youtubemediaconnect.googleapis.com/v1/music:search?fields=topResults&amp;amp;query=example&amp;quot;: context canceled\"/></screen>";
        }
        return Fixture("ytm-search-live.xml");
    }

    string BrowseMenu(Dictionary<string, string> qs)
    {
        string svc = qs.GetValueOrDefault("service") ?? "";
        string group = qs.GetValueOrDefault("menuGroupId") ?? "";
        if (svc.Length == 0 || svc == "YTM")
        {
            if (group.Length > 0) return YtmFavourites();
            if (TwoListHome || (LiveHome && !_ui)) return YtmTwoLists();
            return LiveHome ? Fixture("ytm-home-live.xml") : YtmHome(SelectedFilter(qs));
        }
        if (svc == "TuneIn") return TuneInHome();
        if (svc == "Airable") return AirableHome();
        if (svc == "RadioParadise") return ParadiseHome();
        if (svc == "Qobuz") return group == "Qobuz-Favourites" ? QobuzFavourites() : QobuzHome();
        if (svc is "Tidal" or "Deezer" or "Amazon") return CloudHome(svc);
        return "<error><detail>service not available</detail></error>";
    }

    string BrowseObjects(Dictionary<string, string> qs)
    {
        string svc = qs.GetValueOrDefault("service") ?? "";
        // A <nextLink> GET answers a bare <list> with the next items and no further link.
        if (qs.ContainsKey("listContinuation"))
            return "<list>" + YtmTrack("", "Late arrival", "YTM:tracks/more000001", "3:12", art: 6)
                + YtmTrack("", "One more song", "YTM:tracks/more000002", "2:48", art: 7) + "</list>";
        if (LiveHome && svc == "YTM" && (qs.GetValueOrDefault("url") ?? "").Contains("musicSections", StringComparison.Ordinal))
            return Fixture("ytm-section-live.xml");
        if (svc == "TuneIn") return StationList("TuneIn", "Example Station", "/Play?url=TuneIn:station1");
        if (svc == "Airable") return StationList("Airable", "Sample Jazz", "/Play?url=Airable:station1");
        if (svc is "Qobuz" or "Tidal" or "Deezer" or "Amazon") return ContextShelf(svc);
        if (ContextCards) return ContextShelf("YTM");
        return YtmViewAll();
    }

    static string YtmTwoLists()
    {
        string speed = "/ui/BrowseObjects?type=BrowseMenu&service=YTM&title=Speed+dial";
        string albums = "/ui/BrowseObjects?type=BrowseMenu&service=YTM&title=Albums";
        string mixed = "/ui/BrowseObjects?type=BrowseMenu&service=YTM&title=Mixed";
        return "<screen id=\"screen-YTM\" service=\"YTM\" navigationTitle=\"YouTube Music\">"
            + "<list id=\"YTM-\"><item title=\"Library\"></item></list>"
            + "<list id=\"YTM-\" title=\"Shelves\">"
            + LinkItem("Speed dial", speed)
            + LinkItem("Albums for you", albums)
            + LinkItem("Mixed for you", mixed)
            + "</list></screen>";
    }

    static string LinkItem(string title, string uri)
        => "<item title=\"" + Esc(title) + "\"><action type=\"browse\" resultType=\"screen\" URI=\"" + Esc(uri) + "\"/></item>";

    static string TuneInHome()
        => "<screen id=\"screen-TuneIn\" service=\"TuneIn\" navigationTitle=\"TuneIn\"><list id=\"TuneIn\" title=\"Stations\">"
         + LinkItem("For You", "/ui/BrowseObjects?type=BrowseMenu&service=TuneIn&title=For+You")
         + LinkItem("Local", "/ui/BrowseObjects?type=BrowseMenu&service=TuneIn&title=Local")
         + "</list></screen>";

    static string AirableHome()
        => "<screen id=\"screen-Airable\" service=\"Airable\" navigationTitle=\"Radio\"><list id=\"Airable\" title=\"\">"
         + LinkItem("Popular", "/ui/BrowseObjects?type=BrowseMenu&service=Airable&title=Popular")
         + "</list></screen>";

    static string ParadiseHome()
        => "<screen id=\"screen-RadioParadise\" service=\"RadioParadise\" navigationTitle=\"Radio Paradise\">"
         + "<list id=\"RadioParadise-a\" title=\"Main\"><item title=\"Example Mix\"><action type=\"player-link\" URI=\""
         + Esc("/Play?url=RadioParadise:example-mix") + "\"/></item></list>"
         + "<list id=\"RadioParadise-b\" title=\"Calm\"><item title=\"Sample Mix\"><action type=\"player-link\" URI=\""
         + Esc("/Play?url=RadioParadise:sample-mix") + "\"/></item></list></screen>";

    static string QobuzHome()
        => "<screen id=\"screen-Qobuz\" service=\"Qobuz\" navigationTitle=\"Qobuz\">"
         + "<row id=\"new\" title=\"New Albums\" scrollable=\"true\">"
         + "<menuAction text=\"View all\"><action type=\"browse\" URI=\""
         + Esc("/ui/BrowseObjects?service=Qobuz&title=New+Albums") + "\" resultType=\"screen\"/></menuAction>"
         + "<largeThumbnail title=\"Example Album\" subTitle=\"Example Artist\">"
         + "<action type=\"context-browse\" resultType=\"Album\" service=\"Qobuz\" title=\"Example Album\" URI=\""
         + Esc("/Albums?service=Qobuz&albumid=album001") + "\"/>"
         + "<playAction type=\"player-link\" URI=\"" + Esc("/Add?playnow=1&service=Qobuz&albumid=album001") + "\"/>"
         + "</largeThumbnail></row>"
         + "<row id=\"genres\" title=\"Genres\"><action type=\"browse\" URI=\""
         + Esc("/ui/browseMenuGroup?service=Qobuz&menuGroupId=Qobuz-Genres") + "\" resultType=\"screen\"/></row>"
         + "<list id=\"Qobuz-nav\" title=\"Library\"><item title=\"Favourites\"></item></list>"
         + "</screen>";

    static string CloudHome(string service)
        => "<screen id=\"screen-" + Esc(service) + "\" service=\"" + Esc(service) + "\" navigationTitle=\"" + Esc(service) + "\">"
         + "<row id=\"new\" title=\"New Albums\">"
         + "<largeThumbnail title=\"Example Album\" subTitle=\"Example Artist\">"
         + "<action type=\"context-browse\" resultType=\"Album\" service=\"" + Esc(service) + "\" title=\"Example Album\" URI=\""
         + Esc("/Albums?service=" + service + "&albumid=album001") + "\"/>"
         + "</largeThumbnail></row></screen>";

    static string QobuzFavourites()
        => "<screen id=\"screen-Qobuz-Favourites\" service=\"Qobuz\" navigationTitle=\"Favourites\"><list>"
         + "<item title=\"Saved album\"><action type=\"player-link\" URI=\""
         + Esc("/Add?playnow=1&service=Qobuz&albumid=album002") + "\"/></item></list></screen>";

    static string StationList(string service, string title, string play)
        => "<screen id=\"screen-" + Esc(service) + "-objects\" service=\"" + Esc(service) + "\" navigationTitle=\"" + Esc(title) + "\"><list>"
         + "<item title=\"" + Esc(title) + "\"><action type=\"player-link\" URI=\"" + Esc(play) + "\"/></item></list></screen>";

    static string ContextShelf(string service)
    {
        string album = "/Albums?service=" + service + "&albumid=album001";
        string list = "/Playlists?service=" + service + "&playlistid=" + service + ":mix:list001";
        return "<screen id=\"screen-" + Esc(service) + "-objects\" service=\"" + Esc(service) + "\" navigationTitle=\"Shelf\"><list>"
            + "<item title=\"Example Track\"><action type=\"player-link\" URI=\""
            + Esc("/Add?playnow=1&file=" + service + ":tracks/track001") + "\"/></item>"
            + "<item title=\"Example Single\" subTitle=\"Example Artist\">"
            + "<action type=\"context-browse\" resultType=\"Album\" service=\"" + Esc(service) + "\" title=\"Example Single\" URI=\"" + Esc(album) + "\"/></item>"
            + "<item title=\"Example Mix\" subTitle=\"A mix\">"
            + "<action type=\"context-browse\" resultType=\"Playlist\" service=\"" + Esc(service) + "\" title=\"Example Mix\" URI=\"" + Esc(list) + "\"/></item>"
            + "</list></screen>";
    }

    static string SelectedFilter(Dictionary<string, string> qs)
    {
        string filter = qs.GetValueOrDefault("Cfilter") ?? "";
        if (filter.Contains("podcast", StringComparison.Ordinal)) return "Podcasts";
        if (filter.Contains("@all", StringComparison.Ordinal) || filter.Contains("%40all", StringComparison.Ordinal)) return "All";
        return "Music";
    }

    string YtmHome(string selected)
    {
        string shelf = selected == "Podcasts" ? "Podcasts for you" : "Speed dial";
        string view = "/ui/BrowseObjects?type=BrowseMenu&service=YTM&title=Speed+dial&url=/RadioBrowse?url=musicSections/sec1";
        string album = "/ui/browseContext?service=YTM&title=Ocean&type=Album&url=/Albums?service=YTM&albumid=releases/abc";
        string playAlbum = "/ui/prf?u=/Add?playnow=1&service=YTM&albumid=releases/abc&shuffle=0";
        return "<screen id=\"screen-YTM\" version=\"1\" service=\"YTM\" navigationTitle=\"YouTube Music\" navigationIcon=\"/Sources/images/YTMIcon.png\" refreshOnPlayerChange=\"true\">"
            + "<expiry seconds=\"3600\" onExpiry=\"refreshWhileVisible\"/>"
            + "<search prompt=\"Search YouTube Music...\" parameterName=\"expr\"/>"
            + "<selectorMenu menuTitle=\"Filter\" replaceScreen=\"false\">"
            + Chip("All", "YTM-0~%40all", selected == "All")
            + Chip("Music", "YTM-0~music", selected == "Music")
            + Chip("Podcasts", "YTM-0~podcast", selected == "Podcasts")
            + "</selectorMenu>"
            + "<row id=\"first-0\" title=\"Library\" solidBackground=\"false\"><action type=\"browse\" URI=\""
            + Esc("/ui/browseMenuGroup?service=YTM&menuGroupId=YTM-Favourites") + "\" resultType=\"screen\" title=\"Library\"/></row>"
            + "<row id=\"YTM-musicSections/sec1\" title=\"" + Esc(shelf) + "\" solidBackground=\"true\">"
            + "<action type=\"browse\" URI=\"" + Esc(view) + "\" resultType=\"screen\"/>"
            + "<menuAction text=\"View All\"><action type=\"browse\" URI=\"" + Esc(view) + "\" resultType=\"screen\"/></menuAction>"
            + "<list>"
            + YtmTrack("", "Tatry we mgle", "YTM:tracks/DYrByNjvhXQ", "3:50", "/ui/prf?u=/Add?playnow=1&file=YTM:tracks/DYrByNjvhXQ", 0)
            + YtmTrack("", "Second song", "YTM:tracks/abc12345678", "4:01", "/Add?playnow=1&file=YTM:tracks/abc12345678", 1)
            + YtmTrack("", "Harbour lights", "YTM:tracks/harbour0001", "3:22", null, 2)
            + YtmTrack("", "Night bus", "YTM:tracks/nightbus001", "5:09", null, 3)
            + "<nextLink>" + Esc("/ui/BrowseObjects?listContinuation=1&service=YTM&title=Speed+dial&type=BrowseMenu") + "</nextLink>"
            + "</list></row>"
            + Shelf("YTM-musicSections/sec2", "Mixed for you", view, album, playAlbum, ["Ocean", "Ember", "Glass houses", "Tidewater", "Paper moon", "Low sun", "Northern"], 4)
            + Shelf("YTM-musicSections/sec3", "New albums", view, album, playAlbum, ["Signal", "Afterglow", "Fieldwork", "Quiet engines", "Halcyon", "Slow burn"], 0)
            + "<row id=\"YTM-musicSections/sec4\" title=\"Artists you follow\" scrollable=\"true\" solidBackground=\"false\">"
            + "<menuAction text=\"View All\"><action type=\"browse\" URI=\"" + Esc(view) + "\" resultType=\"screen\"/></menuAction>"
            + string.Concat(new[] { "Nea", "The Lanterns", "Orla Voss", "Mono Field", "Kite & Ash", "Sable" }.Select((name, i) =>
                "<smallThumbnail icon=\"/Artwork?service=YTM&amp;c=" + (i * 3 + 1) + "\" iconShape=\"circle\" title=\"" + Esc(name) + "\" subTitle=\"Artist\">"
                + "<action type=\"browse\" URI=\"" + Esc(album) + "\" resultType=\"screen\" service=\"YTM\"/></smallThumbnail>"))
            + "</row></screen>";
    }

    static string Shelf(string id, string title, string view, string album, string playAlbum, string[] names, int art)
        => "<row id=\"" + id + "\" title=\"" + Esc(title) + "\" scrollable=\"true\" solidBackground=\"false\">"
         + "<action type=\"browse\" URI=\"" + Esc(view) + "\" resultType=\"screen\"/>"
         + "<menuAction text=\"View All\"><action type=\"browse\" URI=\"" + Esc(view) + "\" resultType=\"screen\"/></menuAction>"
         + string.Concat(names.Select((name, i) =>
             "<largeThumbnail image=\"/Artwork?service=YTM&amp;c=" + (art + i) + "\" title=\"" + Esc(name) + "\" subTitle=\"Test Artist\">"
             + "<action type=\"browse\" URI=\"" + Esc(album) + "\" resultType=\"screen\" service=\"YTM\"/>"
             + "<playAction type=\"player-link\" URI=\"" + Esc(playAlbum) + "\"/></largeThumbnail>"))
         + "</row>";

    static string Chip(string text, string filter, bool on)
        => "<item text=\"" + Esc(text) + "\"" + (on ? " selected=\"true\"" : "") + "><action type=\"player-link\" URI=\""
         + Esc("/ui/action?Cfilter=" + filter) + "\" refreshScreen=\"true\"/></item>";

    static string YtmTrack(string track, string title, string id, string duration, string? play = null, int art = -1)
    {
        play ??= "/Add?playnow=1&file=" + id;
        string no = track.Length == 0 ? "" : " track=\"" + Esc(track) + "\"";
        return "<item" + no + " title=\"" + Esc(title) + "\" image=\"/Artwork?service=YTM" + (art >= 0 ? "&amp;c=" + art : "") + "\" duration=\"" + Esc(duration) + "\">"
            + "<action type=\"player-link\" URI=\"" + Esc(play) + "\"/>"
            + "<nowPlayingMatch key=\"fn\" value=\"" + Esc(id) + "\"/></item>";
    }

    /// <summary>A 48x48 diagonal-gradient PNG. The hue comes from seed. No imaging library is needed.</summary>
    static byte[] ArtPng(int seed)
    {
        const int n = 48;
        var raw = new byte[n * (1 + n * 3)];
        double hue = (seed * 47 + 12) % 360;
        for (int y = 0; y < n; y++)
        {
            int row = y * (1 + n * 3);
            for (int x = 0; x < n; x++)
            {
                double v = 0.85 - 0.5 * (x + y) / (2.0 * n);
                double h = (hue + (x + y) * 0.6) % 360 / 60;
                double c = v * 0.6, m = v - c, k = c * (1 - Math.Abs(h % 2 - 1));
                (double r, double g, double b) = (int)h switch { 0 => (c, k, 0.0), 1 => (k, c, 0.0), 2 => (0.0, c, k), 3 => (0.0, k, c), 4 => (k, 0.0, c), _ => (c, 0.0, k) };
                raw[row + 1 + x * 3] = (byte)((r + m) * 255);
                raw[row + 2 + x * 3] = (byte)((g + m) * 255);
                raw[row + 3 + x * 3] = (byte)((b + m) * 255);
            }
        }
        uint a = 1, bsum = 0;
        foreach (byte value in raw) { a = (a + value) % 65521; bsum = (bsum + a) % 65521; }
        var z = new List<byte> { 0x78, 0x01, 1, (byte)raw.Length, (byte)(raw.Length >> 8), (byte)~raw.Length, (byte)(~raw.Length >> 8) };
        z.AddRange(raw);
        uint adler = (bsum << 16) | a;
        z.AddRange([(byte)(adler >> 24), (byte)(adler >> 16), (byte)(adler >> 8), (byte)adler]);
        var png = new List<byte> { 137, 80, 78, 71, 13, 10, 26, 10 };
        Chunk(png, "IHDR", [0, 0, 0, n, 0, 0, 0, n, 8, 2, 0, 0, 0]);
        Chunk(png, "IDAT", z.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    static void Chunk(List<byte> png, string type, byte[] data)
    {
        png.AddRange([(byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length]);
        var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        png.AddRange(body);
        uint crc = 0xFFFFFFFF;
        foreach (byte value in body)
        {
            crc ^= value;
            for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        crc = ~crc;
        png.AddRange([(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc]);
    }

    string YtmFavourites()
        => "<screen id=\"screen-YTM\" service=\"YTM\" navigationTitle=\"Library\">"
         + "<list>" + YtmTrack("1", "Liked song", "YTM:tracks/liked000001", "2:10") + "</list></screen>";

    string YtmViewAll()
    {
        var sb = new StringBuilder("<screen id=\"screen-YTM\" service=\"YTM\" navigationTitle=\"Speed dial\"><list>");
        for (int i = 1; i <= 8; i++)
            sb.Append(YtmTrack(i.ToString(), "Shelf " + i, "YTM:tracks/shelf" + i.ToString("00"), "3:0" + (i % 10)));
        return sb.Append("</list></screen>").ToString();
    }

    string YtmContext(Dictionary<string, string> qs)
    {
        if (string.Equals(qs.GetValueOrDefault("type"), "Playlist", StringComparison.OrdinalIgnoreCase))
            return PlaylistScreen(qs);
        string album = qs.GetValueOrDefault("albumid") ?? "";
        if (album.Length == 0)
        {
            string url = qs.GetValueOrDefault("url") ?? "";
            int at = url.IndexOf("albumid=", StringComparison.Ordinal);
            if (at >= 0) album = Uri.UnescapeDataString(url[(at + "albumid=".Length)..]);
        }
        string title = qs.GetValueOrDefault("title") ?? "";
        if (title.Length == 0) title = "Album";
        string service = qs.GetValueOrDefault("service") ?? "";
        if (service.Length == 0) service = "YTM";
        string play = "/ui/prf?u=/Add?playnow=1&service=" + service + "&albumid=" + album + "&shuffle=0";
        string shuffle = "/ui/prf?u=/Add?albumid=" + album + "&playnow=1&service=" + service + "&shuffle=1&where=nextAlbum";
        return "<screen id=\"screen-YTM-Album\" service=\"YTM\" navigationTitle=\"YouTube Music\">"
            + "<header image=\"/Artwork?service=YTM\" title=\"" + Esc(title) + "\" subTitle=\"YTM Artist\" subSubTitle=\"Single • 3:55\">"
            + "<button text=\"Play all\"><action type=\"player-link\" URI=\"" + Esc(play) + "\"/></button>"
            + "<button text=\"Shuffle\"><action type=\"player-link\" URI=\"" + Esc(shuffle) + "\"/></button></header><list>"
            + YtmTrack("1", "Ocean", "YTM:tracks/ie1mal-mjus", "3:55")
            + YtmTrack("2", "Breeze", "YTM:tracks/abc12345678", "4:01")
            + "</list></screen>";
    }

    string PlaylistScreen(Dictionary<string, string> qs)
    {
        string title = qs.GetValueOrDefault("title") ?? "";
        if (title.Length == 0) title = "Playlist";
        string service = qs.GetValueOrDefault("service") ?? "";
        if (service.Length == 0) service = "YTM";
        string play = "/Load?service=" + service + "&id=list001&name=" + Uri.EscapeDataString(title);
        string shuffle = play + "&shuffle=1";
        return "<screen id=\"screen-playlist\" service=\"" + Esc(service) + "\" navigationTitle=\"" + Esc(service) + "\">"
            + "<header title=\"" + Esc(title) + "\" subTitle=\"A mix\">"
            + "<button text=\"Play all\"><action type=\"player-link\" URI=\"" + Esc(play) + "\"/></button>"
            + "<button text=\"Shuffle\"><action type=\"player-link\" URI=\"" + Esc(shuffle) + "\"/></button></header><list>"
            + "<item track=\"1\" title=\"Mix track\" duration=\"3:00\"><action type=\"player-link\" URI=\""
            + Esc("/Add?playnow=1&file=" + service + ":tracks/track003") + "\"/></item></list></screen>";
    }

    string YtmAction(Dictionary<string, string> qs)
    {
        if (!string.Equals(qs.GetValueOrDefault("service"), "YTM", StringComparison.Ordinal))
            return "<error><detail>unknown service</detail></error>";
        if (qs.TryGetValue("love", out string? love) && love.Length > 0)
        {
            _loved.Add(love.StartsWith("YTM:", StringComparison.Ordinal) ? love : "YTM:" + love);
            Pulse();
            return "<message>Saved to liked songs</message>";
        }
        if (qs.TryGetValue("unthumb", out string? un) && un.Length > 0)
        {
            _loved.Remove(un.StartsWith("YTM:", StringComparison.Ordinal) ? un : "YTM:" + un);
            Pulse();
            return "<unthumb></unthumb>";
        }
        return "<error><detail>unknown action</detail></error>";
    }

    string YtmSongs(Dictionary<string, string> qs) => SongList(qs.GetValueOrDefault("expr") ?? "");

    string YtmAlbums(Dictionary<string, string> qs)
    {
        string expr = qs.GetValueOrDefault("expr") ?? "";
        if (expr.Length == 0) return "<albums></albums>";
        string title = expr.Contains("tatry", StringComparison.OrdinalIgnoreCase) ? "Ocean" : expr;
        return "<albums><album id=\"releases/abc\" title=\"" + Esc(title) + "\" artist=\"YTM Artist\" image=\"/Artwork?service=YTM\"/></albums>";
    }

    string YtmArtists(Dictionary<string, string> qs)
    {
        string expr = qs.GetValueOrDefault("expr") ?? "";
        if (expr.Length == 0) return "<artists></artists>";
        string name = expr.Contains("tatry", StringComparison.OrdinalIgnoreCase) ? "YTM Artist" : expr;
        return "<artists><artist id=\"artists/UC1\" name=\"" + Esc(name) + "\" image=\"/Artwork?service=YTM\"/></artists>";
    }

    string YtmPlaylists(Dictionary<string, string> qs)
    {
        string expr = qs.GetValueOrDefault("expr") ?? "";
        if (expr.Length == 0) return "<playlists></playlists>";
        string name = expr.Contains("tatry", StringComparison.OrdinalIgnoreCase) ? "Dance" : expr;
        return "<playlists><playlist id=\"playlists/RD1\" name=\"" + Esc(name) + "\" image=\"/Artwork?service=YTM\"/></playlists>";
    }

    string YtmRadio(Dictionary<string, string> qs)
    {
        string svc = qs.GetValueOrDefault("service") ?? "";
        bool top = string.Equals(qs.GetValueOrDefault("c"), "topresults", StringComparison.Ordinal);
        if (!(svc == "YTM" && top))
            return RadioTime(svc.Length == 0 ? "YTM" : svc, qs.GetValueOrDefault("expr") ?? "");
        string expr = qs.GetValueOrDefault("expr") ?? "";
        if (expr.Length == 0) return "<radiotime service=\"YTM\"/>";
        string title = expr.Contains("tatry", StringComparison.OrdinalIgnoreCase) ? "Tatry we mgle" : expr;
        string id = expr.Contains("tatry", StringComparison.OrdinalIgnoreCase) ? "YTM:tracks/DYrByNjvhXQ" : "YTM:tracks/search1";
        // The real player answers topresults with <radiotime>: a playable track and an album.
        return "<radiotime service=\"YTM\">"
            + "<item text=\"" + Esc(title) + "\" type=\"audio\" filename=\"" + id + "\" subtext=\"Test Artist\" duration=\"230\" image=\"/Artwork?service=YTM\"/>"
            + "<item text=\"Example Album\" type=\"album\" albumid=\"album001\" subtext=\"Test Artist\"/>"
            + "</radiotime>";
    }

    static string RadioTime(string service, string expr)
    {
        if (expr.Length == 0) return "<radiotime service=\"" + Esc(service) + "\"></radiotime>";
        if (service == "TuneIn")
            return "<radiotime service=\"TuneIn\">"
                + "<item text=\"Stations\" type=\"link\" URL=\"https%3A%2F%2Fstations.example.test%2Flist\"/>"
                + "<item text=\"News Desk\" type=\"audio\" URL=\"TuneIn%3Astation1\" subtext=\"Talk\"/>"
                + "</radiotime>";
        if (service == "Airable")
            return "<radiotime service=\"Airable\">"
                + "<item text=\"Jazz\" type=\"link\" URL=\"https%3A%2F%2Fstations.example.test%2Fjazz\"/>"
                + "<item text=\"Sample Jazz\" type=\"audio\" URL=\"Airable%3Astation1\" subtext=\"Radio\"/>"
                + "</radiotime>";
        if (service == "YTM")
            return "<radiotime service=\"YTM\"><item text=\"" + Esc(expr) + "\" type=\"audio\" filename=\"YTM:tracks/track001\" subtext=\"Result\"/></radiotime>";
        return "<radiotime service=\"" + Esc(service) + "\"></radiotime>";
    }

    static string SongList(string expr)
    {
        if (expr.Length == 0) return "<songs service=\"YTM\"></songs>";
        bool tatry = expr.Contains("tatry", StringComparison.OrdinalIgnoreCase);
        string title = tatry ? "Tatry we mgle" : expr;
        string id = tatry ? "YTM:tracks/DYrByNjvhXQ" : "YTM:tracks/search1";
        return "<songs service=\"YTM\"><song id=\"" + Esc(id) + "\" title=\"" + Esc(title)
            + "\" artist=\"Example\" album=\"Single\" image=\"/Artwork?service=YTM\"/></songs>";
    }

    string SyncXml()
    {
        var sb = new StringBuilder("<SyncStatus name=\"" + Esc(Name) + "\" modelName=\"FAKE\">");
        foreach (var slave in _slaves)
            sb.Append("<slave id=\"").Append(Esc(slave.Id)).Append("\" port=\"").Append(slave.Port).Append("\"/>");
        return sb.Append("</SyncStatus>").ToString();
    }

    string Group(string path, Dictionary<string, string> qs)
    {
        if (FailGroup) return "<error><detail>refused</detail></error>";
        string slave = qs.GetValueOrDefault("slave") ?? "";
        if (string.IsNullOrWhiteSpace(slave)) return "<error><detail>missing slave</detail></error>";
        int port = 11000;
        if (qs.TryGetValue("port", out string? text) && int.TryParse(text, out int parsed)) port = parsed;
        int at = -1;
        for (int i = 0; i < _slaves.Count; i++)
        {
            if (_slaves[i].Port == port && string.Equals(_slaves[i].Id, slave, StringComparison.OrdinalIgnoreCase))
            {
                at = i;
                break;
            }
        }
        if (path == "/AddSlave")
        {
            if (at < 0) _slaves.Add((slave, port));
        }
        else if (at >= 0)
            _slaves.RemoveAt(at);
        return "<addSlave/>";
    }

    void Add(Dictionary<string, string> qs)
    {
        // /ui/prf?u=/Add?playnow=1&file=... splits playnow into u and file into its own key.
        if (qs.TryGetValue("u", out string? nested) && nested.Length > 0)
        {
            int q = nested.IndexOf('?');
            if (q >= 0) nested = nested[(q + 1)..];
            foreach (var pair in Query(nested))
                if (!qs.ContainsKey(pair.Key)) qs[pair.Key] = pair.Value;
        }
        if (qs.TryGetValue("album", out string? album) && int.TryParse(album, out int ai) && ai >= 0 && ai < Albums.Length)
        {
            var a = Albums[ai];
            for (int t = 0; t < a.Tracks.Length; t++)
                _queue.Add(new Song(a.Tracks[t], a.Artist, a.Name, "/mnt/music/" + a.Name + "/" + a.Tracks[t] + ".flac"));
        }
        else if (qs.TryGetValue("file", out string? file))
        {
            string title = Path.GetFileNameWithoutExtension(file.Replace('/', Path.DirectorySeparatorChar));
            if (string.IsNullOrEmpty(title)) title = "Track";
            string artist = file.StartsWith("YTM:", StringComparison.Ordinal) ? "YTM Artist" : "Added Artist";
            _queue.Add(new Song(title, artist, "Added Album", file));
        }
        else if (qs.TryGetValue("albumid", out string? albumId) && albumId.Length > 0)
            _queue.Add(new Song("Album track", "YTM Artist", albumId, "YTM:tracks/from-album"));
        else if (qs.TryGetValue("playlistid", out string? playlistId) && playlistId.Length > 0)
            _queue.Add(new Song(playlistId, "YTM Artist", "Playlist", playlistId.StartsWith("YTM:", StringComparison.Ordinal) ? playlistId : "YTM:" + playlistId));
        if (qs.GetValueOrDefault("playnow") == "1" && _queue.Count > 0)
        {
            _song = _queue.Count - 1;
            _state = "play";
            SetPos(0);
        }
        _pid++;
        Pulse();
    }

    string Browse(string key, string q)
    {
        if (key == LibraryRoot)
        {
            return "<browse serviceName=\"Library\" searchKey=\"LocalMusic:Search\">"
                + Item("Artists", "link", "LocalMusic:bySection:Artist/x")
                + Item("Albums", "link", "LocalMusic:bySection:Album/x")
                + Item("Songs", "link", "LocalMusic:Songs")
                + Item("Genres", "link", "LocalMusic:GG/Genres")
                + Item("Playlists", "link", "LocalMusic:Playlists")
                + Item("Composers", "link", "LocalMusic:bySection:Composer/x")
                + Item("Favourites", "link", "LocalMusic:Favourites")
                + "</browse>";
        }
        if (key == "LocalMusic:Songs")
        {
            var sb = new StringBuilder("<browse serviceName=\"Songs\">");
            int n = 0;
            for (int i = 0; i < Albums.Length && n < 40; i++)
            {
                for (int t = 0; t < Albums[i].Tracks.Length && n < 40; t++)
                {
                    string file = "/mnt/music/" + Albums[i].Name + "/" + Albums[i].Tracks[t] + ".flac";
                    sb.Append("<item text=\"").Append(Esc(Albums[i].Tracks[t])).Append("\" type=\"track\" text2=\"")
                        .Append(Esc(Albums[i].Artist)).Append("\" playURL=\"")
                        .Append(Esc("/Add?playnow=1&file=" + Uri.EscapeDataString(file))).Append("\" contextMenuKey=\"CMT:")
                        .Append(i).Append(':').Append(t).Append("\"/>");
                    n++;
                }
            }
            return sb.Append("</browse>").ToString();
        }
        if (key == "LocalMusic:Playlists")
            return "<browse serviceName=\"Playlists\"></browse>";
        if (key == "LocalMusic:Favourites")
            return "<browse serviceName=\"Favourites\"></browse>";
        if (key.StartsWith("LocalMusic:bySection:Album", StringComparison.Ordinal))
            return SectionIndex("Album", skipThe: false);
        if (key.StartsWith("LocalMusic:bySection:Artist", StringComparison.Ordinal))
            return SectionIndex("Artist", skipThe: true);
        if (key.StartsWith("LocalMusic:bySection:Composer", StringComparison.Ordinal))
            return SectionIndex("Composer", skipThe: true);
        if (key == "LocalMusic:GG/Genres")
            return GenreIndex();
        if (key.StartsWith("ART:", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), out int artist) && artist >= 0 && artist < Albums.Length)
        {
            string name = Albums[artist].Artist;
            var sb = new StringBuilder("<browse serviceName=\"Library\">");
            for (int i = 0; i < Albums.Length; i++)
                if (Albums[i].Artist == name) sb.Append(AlbumItem(i));
            return sb.Append("</browse>").ToString();
        }
        if (key.StartsWith("CMP:", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), out int cmp) && cmp >= 0 && cmp < Albums.Length)
        {
            string name = Albums[cmp].Artist;
            var sb = new StringBuilder("<browse serviceName=\"Library\">");
            for (int i = 0; i < Albums.Length; i++)
                if (Albums[i].Artist == name) sb.Append(AlbumItem(i));
            return sb.Append("</browse>").ToString();
        }
        if (key.StartsWith("GEN:", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), out int gi) && gi >= 0 && gi < GenreNames.Length)
        {
            var sb = new StringBuilder("<browse serviceName=\"Library\">");
            for (int i = 0; i < Albums.Length; i++)
                if (i % GenreNames.Length == gi) sb.Append(AlbumItem(i));
            return sb.Append("</browse>").ToString();
        }
        if (key.StartsWith("SEC:", StringComparison.Ordinal) || key.StartsWith("NEXT:", StringComparison.Ordinal))
            return SectionPage(key);
        if (key.StartsWith("ALB:", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), out int album) && album >= 0 && album < Albums.Length)
        {
            var a = Albums[album];
            var sb = new StringBuilder("<browse serviceName=\"" + Esc(a.Name) + "\">");
            for (int t = 0; t < a.Tracks.Length; t++)
            {
                string file = "/mnt/music/" + a.Name + "/" + a.Tracks[t] + ".flac";
                sb.Append("<item text=\"").Append(Esc(a.Tracks[t])).Append("\" type=\"track\" playURL=\"")
                    .Append(Esc("/Add?playnow=1&file=" + Uri.EscapeDataString(file))).Append("\" contextMenuKey=\"CMT:")
                    .Append(album).Append(':').Append(t).Append("\"/>");
            }
            return sb.Append("</browse>").ToString();
        }
        if (key.StartsWith("CMA:", StringComparison.Ordinal) && int.TryParse(key.AsSpan(4), out int cma))
        {
            return "<browse type=\"contextMenu\">"
                + "<item type=\"addAll-now\" text=\"Play now\" actionURL=\"" + Esc("/Add?clear=0&playnow=1&where=next&album=" + cma) + "\"/>"
                + "<item type=\"addAll-last\" text=\"Add\" actionURL=\"" + Esc("/Add?playnow=-1&where=last&album=" + cma) + "\"/>"
                + "</browse>";
        }
        if (key.StartsWith("CMT:", StringComparison.Ordinal))
        {
            var bits = key.Split(':');
            if (bits.Length == 3 && int.TryParse(bits[1], out int ai) && int.TryParse(bits[2], out int ti) && ai >= 0 && ai < Albums.Length && ti >= 0 && ti < Albums[ai].Tracks.Length)
            {
                string file = Uri.EscapeDataString("/mnt/music/" + Albums[ai].Name + "/" + Albums[ai].Tracks[ti] + ".flac");
                return "<browse type=\"contextMenu\">"
                    + "<item type=\"add-now\" text=\"Play now\" actionURL=\"" + Esc("/Add?clear=0&playnow=1&where=next&file=" + file) + "\"/>"
                    + "<item type=\"add-last\" text=\"Add\" actionURL=\"" + Esc("/Add?playnow=-1&where=last&file=" + file) + "\"/>"
                    + "</browse>";
            }
        }
        if (key.EndsWith(":Search", StringComparison.Ordinal) && key != "LocalMusic:Search")
        {
            string svc = key[..^":Search".Length];
            if (q.Length == 0) return "<browse serviceName=\"" + Esc(svc) + "\"></browse>";
            return "<browse serviceName=\"" + Esc(svc) + "\"><item text=\"Example hit\" type=\"album\" playURL=\""
                + Esc("/Add?playnow=1&service=" + svc + "&albumid=album001") + "\"/></browse>";
        }
        if (key == "LocalMusic:Search")
        {
            string query = q.Trim().ToLowerInvariant();
            var sb = new StringBuilder("<browse serviceName=\"Library\" type=\"menu\">");
            if (Albums.Any(a => a.Artist.Contains(query, StringComparison.OrdinalIgnoreCase)))
                sb.Append(Item("Artists", "link", "FIND:artist:" + query));
            if (Albums.Any(a => a.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
                sb.Append(Item("Albums", "link", "FIND:album:" + query));
            if (Albums.Any(a => a.Tracks.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase))))
                sb.Append(Item("Songs", "link", "FIND:song:" + query));
            return sb.Append("</browse>").ToString();
        }
        if (key.StartsWith("FIND:", StringComparison.Ordinal))
        {
            var parts = key.Split(':', 3);
            string kind = parts.Length > 1 ? parts[1] : "";
            string query = parts.Length > 2 ? parts[2] : "";
            var sb = new StringBuilder("<browse serviceName=\"Library\">");
            if (kind == "album")
            {
                for (int i = 0; i < Albums.Length; i++)
                    if (Albums[i].Name.Contains(query, StringComparison.OrdinalIgnoreCase)) sb.Append(AlbumItem(i));
            }
            else if (kind == "artist")
            {
                for (int i = 0; i < Albums.Length; i++)
                    if (Albums[i].Artist.Contains(query, StringComparison.OrdinalIgnoreCase)) sb.Append(Item(Albums[i].Artist, "artist", "ART:" + i));
            }
            else
            {
                for (int i = 0; i < Albums.Length; i++)
                    for (int t = 0; t < Albums[i].Tracks.Length; t++)
                        if (Albums[i].Tracks[t].Contains(query, StringComparison.OrdinalIgnoreCase))
                        {
                            string file = "/mnt/music/" + Albums[i].Name + "/" + Albums[i].Tracks[t] + ".flac";
                            sb.Append("<item text=\"").Append(Esc(Albums[i].Tracks[t])).Append("\" type=\"track\" playURL=\"")
                                .Append(Esc("/Add?playnow=1&file=" + Uri.EscapeDataString(file))).Append("\" contextMenuKey=\"CMT:")
                                .Append(i).Append(':').Append(t).Append("\"/>");
                        }
            }
            return sb.Append("</browse>").ToString();
        }
        if (key == "BluOS:")
        {
            var sb = new StringBuilder("<browse serviceName=\"BluOS\" type=\"playlists\">");
            foreach (var name in _saved.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                string enc = Uri.EscapeDataString(name);
                sb.Append("<item type=\"playlist\" text=\"").Append(Esc(name))
                    .Append("\" browseKey=\"BluOS:PL:").Append(Esc(enc))
                    .Append("\" contextMenuKey=\"BluOS:CM:").Append(Esc(enc))
                    .Append("\" playURL=\"").Append(Esc("/Load?service=BluOS&name=" + enc)).Append("\"/>");
            }
            return sb.Append("</browse>").ToString();
        }
        if (key.StartsWith("BluOS:CM:", StringComparison.Ordinal))
        {
            string enc = key["BluOS:CM:".Length..];
            return "<browse serviceName=\"BluOS\" type=\"contextMenu\">"
                + "<item type=\"add-now\" text=\"Play now\" actionURL=\"" + Esc("/Load?service=BluOS&name=" + enc) + "\"/>"
                + "<item type=\"delete\" text=\"Delete\" actionURL=\"" + Esc("/Delete?name=" + enc + "&service=BluOS") + "\"/>"
                + "</browse>";
        }
        return "<browse serviceName=\"?\"></browse>";
    }

    string Etag()
    {
        Song? song = Current;
        string file = song?.File ?? "";
        string core = _state + "|" + _pid + "|" + _song + "|" + (song?.Title ?? "") + "|" + (song?.Artist ?? "") + "|" + (song?.Album ?? "")
            + "|" + _volume + "|" + _shuffle + "|" + _repeat + "|" + _mute + "|" + _sleep + "|" + file
            + "|" + (_loved.Contains(file) ? "1" : "0");
        return Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(core)));
    }

    Song? Current => _song >= 0 && _song < _queue.Count ? _queue[_song] : null;

    string StatusXml()
    {
        Song? song = Current;
        string file = song?.File ?? "";
        bool ytm = file.StartsWith("YTM:", StringComparison.Ordinal);
        bool fav = ytm && _loved.Contains(file);
        string format = ytm ? "AAC 256 kb/s" : "FLAC 16/44.1";
        string service = ytm ? "YTM" : "LocalMusic";
        string image = ytm ? "/Artwork?service=YTM" : "/Artwork?service=LocalMusic";
        string extra = "";
        if (ytm)
        {
            extra = "<songid>" + Esc(file) + "</songid><isFavourite>" + (fav ? "1" : "0") + "</isFavourite><actions><action name=\"love\" type=\"thumbs\" state=\""
                + (fav ? "1" : "-1") + "\" text=\"Love\" url=\"/Action?service=YTM&amp;love=" + Esc(file[4..]) + "\"/></actions>";
        }
        return "<status etag=\"" + Etag() + "\"><state>" + _state + "</state><pid>" + _pid + "</pid><song>" + _song
            + "</song><title1>" + Esc(song?.Title ?? "") + "</title1><title2>" + Esc(song?.Artist ?? "") + "</title2><title3>" + Esc(song?.Album ?? "")
            + "</title3><volume>" + _volume + "</volume><db>" + Db + "</db><secs>" + Secs() + "</secs><totlen>200</totlen>"
            + "<indexing>" + (DateTime.UtcNow < _indexUntil ? 1 : 0) + "</indexing><streamFormat>" + format + "</streamFormat><shuffle>" + _shuffle + "</shuffle><repeat>" + _repeat + "</repeat><mute>" + _mute
            + "</mute><sleep>" + (_sleep == 0 ? "" : _sleep.ToString()) + "</sleep><fn>" + Esc(file)
            + "</fn><service>" + service + "</service><image>" + image + "</image>" + extra + "</status>";
    }

    string PlaylistXml()
    {
        var sb = new StringBuilder("<playlist length=\"" + _queue.Count + "\" id=\"" + _pid + "\">");
        for (int i = 0; i < _queue.Count; i++)
        {
            var s = _queue[i];
            sb.Append("<song id=\"").Append(i).Append("\"><art>").Append(Esc(s.Artist)).Append("</art><alb>").Append(Esc(s.Album))
                .Append("</alb><title>").Append(Esc(s.Title)).Append("</title><fn>").Append(Esc(s.File)).Append("</fn></song>");
        }
        return sb.Append("</playlist>").ToString();
    }

    static Album[] BuildLibrary()
    {
        var list = new List<Album>
        {
            new("Alpha", "Artist A", ["01 Alpha t1", "02 Alpha t2"]),
            new("Bravo", "Artist B", ["01 Bravo t1"]),
            new("Charlie", "Artist C", ["01 Charlie t1", "02 Charlie t2", "03 Charlie t3"]),
            new("Delta", "Artist D", ["01 Delta t1"]),
            new("Echo", "Artist E", ["01 Echo t1"]),
            new("Foxtrot", "Artist F", ["01 Foxtrot t1"]),
            new("Golf", "Artist G", ["01 Golf t1"]),
            new("Hotel", "Artist H", ["01 Hotel t1", "02 Hotel t2"]),
            new("Abbey Road", "The Beatles", ["01 Come Together"]),
            new("The Wall", "Pink Floyd", ["01 In the Flesh"]),
            new("21", "Adele", ["01 Song"]),
        };
        for (int i = 0; i < 2000; i++)
        {
            char letter = (char)('A' + (i % 26));
            string name = letter + " Title " + i.ToString("0000");
            if (i % 37 == 0) name = "The " + name;
            if (i % 41 == 0) name = "A " + name;
            string artist = i % 53 == 0 ? "The " + letter + " Ensemble" : "Artist " + letter + (i % 17);
            list.Add(new Album(name, artist, [name + " t1"]));
        }
        return list.ToArray();
    }

    static string SectionIndex(string kind, bool skipThe)
    {
        var letters = new SortedSet<string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in Entries(kind))
        {
            string letter = Section(entry.Name, skipThe);
            letters.Add(letter);
            counts[letter] = counts.GetValueOrDefault(letter) + 1;
        }
        var sb = new StringBuilder("<browse serviceName=\"Library\" searchKey=\"LocalMusic:Search\" type=\"sections\">");
        foreach (var letter in letters)
            sb.Append(Item(letter, "section", "SEC:" + kind + ":" + letter, text2: counts[letter].ToString()));
        return sb.Append("</browse>").ToString();
    }

    static string SectionPage(string key)
    {
        var parts = key.Split(':');
        // SEC:Album:A or NEXT:Album:A:50  (legacy SEC:A / NEXT:A:3 still accepted)
        string kind, letter;
        int off;
        if (parts.Length >= 3 && (parts[0] == "SEC" || parts[0] == "NEXT") && (parts[1] is "Album" or "Artist" or "Composer"))
        {
            kind = parts[1];
            letter = parts[2];
            off = parts.Length > 3 && int.TryParse(parts[3], out int o) ? o : 0;
        }
        else if (key.StartsWith("SEC:", StringComparison.Ordinal))
        {
            kind = "Album";
            letter = key[4..];
            off = 0;
        }
        else
        {
            kind = "Album";
            letter = parts.Length > 1 ? parts[1] : "";
            off = parts.Length > 2 && int.TryParse(parts[2], out int o) ? o : 0;
        }
        bool skipThe = kind is "Artist" or "Composer";
        int[] idx = Entries(kind)
            .Where(x => Section(x.Name, skipThe) == letter)
            .OrderBy(x => SortKey(x.Name, skipThe), StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Index)
            .Skip(off)
            .ToArray();
        string next = idx.Length > PageSize ? " nextKey=\"" + Esc("NEXT:" + kind + ":" + letter + ":" + (off + PageSize)) + "\"" : "";
        string type = kind == "Artist" ? " type=\"artists\"" : kind == "Composer" ? " type=\"composers\"" : " type=\"albums\" searchKey=\"LocalMusic:Search\"";
        var sb = new StringBuilder("<browse serviceName=\"Library\"" + type + next + ">");
        foreach (int i in idx.Take(PageSize))
        {
            if (kind == "Artist") sb.Append(Item(Albums[i].Artist, "artist", "ART:" + i));
            else if (kind == "Composer") sb.Append(Item(Albums[i].Artist, "composer", "CMP:" + i));
            else sb.Append(AlbumItem(i));
        }
        return sb.Append("</browse>").ToString();
    }

    static string GenreIndex()
    {
        var sb = new StringBuilder("<browse serviceName=\"Library\" searchKey=\"LocalMusic:Search\" type=\"genres\">");
        for (int i = 0; i < GenreNames.Length; i++)
            sb.Append(Item(GenreNames[i], "genre", "GEN:" + i));
        return sb.Append("</browse>").ToString();
    }

    static IEnumerable<(string Name, int Index)> Entries(string kind)
    {
        if (kind is "Artist" or "Composer")
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < Albums.Length; i++)
                if (seen.Add(Albums[i].Artist)) yield return (Albums[i].Artist, i);
            yield break;
        }
        for (int i = 0; i < Albums.Length; i++) yield return (Albums[i].Name, i);
    }

    static string AlbumItem(int i)
    {
        var a = Albums[i];
        return "<item type=\"album\" text=\"" + Esc(a.Name) + "\" text2=\"" + Esc(a.Artist) + "\" browseKey=\"ALB:" + i
            + "\" contextMenuKey=\"CMA:" + i + "\" playURL=\"" + Esc("/Add?playnow=1&album=" + i)
            + "\" image=\"/Artwork?service=LocalMusic&amp;c=" + i + "\"/>";
    }

    static string Item(string text, string type, string key, string text2 = "")
    {
        string extra = text2.Length == 0 ? "" : " text2=\"" + Esc(text2) + "\"";
        return "<item type=\"" + type + "\" text=\"" + Esc(text) + "\"" + extra + " browseKey=\"" + Esc(key) + "\"/>";
    }

    int Db => _volume - 80;

    int Secs()
    {
        double s = _base + (_state == "play" ? (DateTime.UtcNow - _t0).TotalSeconds : 0);
        if (s < 0) s = 0;
        if (s > 200) s = 200;
        return (int)s;
    }

    void SetPos(double seconds)
    {
        _base = Math.Clamp(seconds, 0, 200);
        _t0 = DateTime.UtcNow;
    }

    void Pulse() => Monitor.PulseAll(_gate);

    static string SortKey(string name, bool skipThe)
    {
        string key = name.TrimStart();
        if (skipThe && key.Length > 4 && key.StartsWith("The ", StringComparison.OrdinalIgnoreCase))
            key = key[4..].TrimStart();
        return key;
    }

    static string Section(string name, bool skipThe = false)
    {
        string key = SortKey(name, skipThe);
        return key.Length > 0 && char.IsAsciiLetter(key[0]) ? char.ToUpperInvariant(key[0]).ToString() : "#";
    }

    static string Esc(string s) => SecurityElement.Escape(s) ?? "";

    static Dictionary<string, string> Query(string? query)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(query)) return d;
        if (query[0] == '?') query = query[1..];
        foreach (string part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int i = part.IndexOf('=');
            string k = Decode(i < 0 ? part : part[..i]);
            string v = i < 0 ? "" : Decode(part[(i + 1)..]);
            d[k] = v;
        }
        return d;
    }

    static string Decode(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));

    readonly record struct Album(string Name, string Artist, string[] Tracks);
    readonly record struct Song(string Title, string Artist, string Album, string File);
}
