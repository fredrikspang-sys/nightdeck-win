using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace Nightdeck.Core;

public sealed class BluOsClient : IBluOsClient
{
    readonly HttpClient _http;
    readonly SocketsHttpHandler _handler;
    readonly HttpClient _settingsHttp;
    readonly SocketsHttpHandler _settingsHandler;

    public BluOsClient(string host, int port)
    {
        _handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        _http = new HttpClient(_handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Nightdeck/1.2.0");
        // Settings pages and share forms: redirects are handled by hand so a POST is never turned into a GET.
        _settingsHandler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        _settingsHttp = new HttpClient(_settingsHandler) { Timeout = Timeout.InfiniteTimeSpan };
        _settingsHttp.DefaultRequestHeaders.UserAgent.ParseAdd("Nightdeck/1.2.0");
        SetEndpoint(host, port);
    }

    public string Host { get; private set; } = "";
    public int Port { get; private set; }
    public string BaseUrl => "http://" + Host + ":" + Port + "/";

    public void SetEndpoint(string host, int port)
    {
        Host = (host ?? "").Trim();
        Port = port is > 0 and <= 65535 ? port : 11000;
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        _handler.Dispose();
        _settingsHttp.Dispose();
        _settingsHandler.Dispose();
        await Task.CompletedTask;
    }

    public async Task<PlayerStatus> GetStatusAsync(CancellationToken ct = default)
        => BluOsXml.ParseStatus(await Xml("/Status", ct, 8, 4_000_000).ConfigureAwait(false));

    public async Task<PlayerStatus> PollStatusAsync(string etag, int timeoutSeconds, CancellationToken ct = default)
    {
        if (timeoutSeconds < 1) timeoutSeconds = 1;
        if (timeoutSeconds > 120) timeoutSeconds = 120;
        string path = "/Status?timeout=" + timeoutSeconds.ToString() + "&etag=" + Enc(etag ?? "");
        return BluOsXml.ParseStatus(await Xml(path, ct, timeoutSeconds + 8, 4_000_000).ConfigureAwait(false));
    }

    public async Task<PlayQueue> GetQueueAsync(CancellationToken ct = default)
        => BluOsXml.ParseQueue(await Xml("/Playlist", ct).ConfigureAwait(false));

    public async Task<(int Length, string Id)> GetQueueMetaAsync(CancellationToken ct = default)
        => BluOsXml.ParseQueueMeta(await Xml("/Playlist?length=1", ct).ConfigureAwait(false));

    public async Task<BrowseResult> BrowseAsync(string key, string? query = null, CancellationToken ct = default)
    {
        string path = "/Browse?key=" + Enc(key);
        if (!string.IsNullOrEmpty(query)) path += "&q=" + Enc(query);
        return BluOsXml.ParseBrowse(await Xml(path, ct).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<BrowseItem>> BrowseAllAsync(string key, string? query = null, int maxPages = 200, CancellationToken ct = default)
    {
        if (maxPages < 1) maxPages = 1;
        var all = new List<BrowseItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? q = query;
        for (int i = 0; i < maxPages; i++)
        {
            if (!seen.Add(key)) break;
            var page = await BrowseAsync(key, i == 0 ? q : null, ct).ConfigureAwait(false);
            all.AddRange(page.Items);
            if (page.NextKey.Length == 0) break;
            key = page.NextKey;
        }
        return all;
    }

    public Task SendPathAsync(string pathOrAbsoluteUrl, CancellationToken ct = default, string? uiService = null)
        => Send(pathOrAbsoluteUrl, ct, BluOsXml.IsSlowPlayback(pathOrAbsoluteUrl) ? BluOsXml.PlaybackDeadlineSeconds : 8, uiService);

    public Task PlayAsync(CancellationToken ct = default) => Send("/Play", ct);
    public Task PauseToggleAsync(CancellationToken ct = default) => Send("/Pause?toggle=1", ct);
    public Task PauseAsync(CancellationToken ct = default) => Send("/Pause", ct);
    public Task StopAsync(CancellationToken ct = default) => Send("/Stop", ct);
    public Task SkipAsync(CancellationToken ct = default) => Send("/Skip", ct);
    public Task BackAsync(CancellationToken ct = default) => Send("/Back", ct);
    public Task SeekAsync(int seconds, CancellationToken ct = default) => Send("/Play?seek=" + seconds.ToString(), ct);
    public Task PlaySongAsync(int id, CancellationToken ct = default) => Send("/Play?id=" + id.ToString(), ct);
    public Task SetVolumeAsync(int level, CancellationToken ct = default) => Send("/Volume?level=" + level.ToString(), ct);
    public Task NudgeVolumeDbAsync(int deltaDb, CancellationToken ct = default) => Send("/Volume?db=" + Enc(deltaDb.ToString()), ct);
    public Task SetMuteAsync(bool mute, CancellationToken ct = default) => Send("/Volume?mute=" + (mute ? "1" : "0"), ct);
    public Task SetShuffleAsync(bool on, CancellationToken ct = default) => Send("/Shuffle?state=" + (on ? "1" : "0"), ct);
    public Task SetRepeatAsync(int state, CancellationToken ct = default) => Send("/Repeat?state=" + state.ToString(), ct);
    public Task DeleteSongAsync(int id, CancellationToken ct = default) => Send("/Delete?id=" + id.ToString(), ct);
    public Task ClearQueueAsync(CancellationToken ct = default) => Send("/Clear", ct);
    public Task MoveSongAsync(int oldIndex, int newIndex, CancellationToken ct = default)
        => Send("/Move?old=" + oldIndex.ToString() + "&new=" + newIndex.ToString(), ct);

    public Task<int> AddItemAsync(BrowseItem item, bool playNow, CancellationToken ct = default)
        => Add(item, playNow, 0, new Counter(), ct);

    public async Task<int> StepSleepAsync(CancellationToken ct = default)
        => BluOsXml.ParseSleepMinutes(await Xml("/Sleep", ct).ConfigureAwait(false));

    public async Task<IReadOnlyList<Preset>> GetPresetsAsync(CancellationToken ct = default)
        => BluOsXml.ParsePresets(await Xml("/Presets", ct).ConfigureAwait(false));

    public Task PlayPresetAsync(string id, CancellationToken ct = default) => Send("/Preset?id=" + Enc(id), ct);

    public async Task<int> SavePlaylistAsync(string name, CancellationToken ct = default)
        => BluOsXml.ParseEntries(await Xml("/Save?name=" + Enc(name), ct).ConfigureAwait(false));

    public async Task<IReadOnlyList<BrowseItem>> ListPlaylistsAsync(CancellationToken ct = default)
    {
        var items = await BrowseAllAsync(BluOs.PlaylistRoot, null, 20, ct).ConfigureAwait(false);
        return items.Where(i => i.Text.Length > 0 && i.PlayUrl.Length > 0).ToList();
    }

    public Task<byte[]?> GetBytesAsync(string pathOrAbsoluteUrl, int maxBytes, CancellationToken ct = default)
        => Fetch(pathOrAbsoluteUrl, ct, 8, maxBytes < 1 ? 1 : maxBytes, nullOn404: true, artwork: true);

    public async Task<SyncStatus> GetSyncStatusAsync(CancellationToken ct = default)
        => BluOsXml.ParseSyncStatus(await Xml("/SyncStatus", ct).ConfigureAwait(false));

    public Task AddSlaveAsync(string host, int port, CancellationToken ct = default)
        => Slave("/AddSlave", host, port, ct);

    public Task RemoveSlaveAsync(string host, int port, CancellationToken ct = default)
        => Slave("/RemoveSlave", host, port, ct);

    public Task ReindexAsync(CancellationToken ct = default) => Send("/Reindex", ct);

    public async Task<ServiceCatalog> GetServicesAsync(CancellationToken ct = default)
        => BluOsXml.ParseServices(await Xml("/Services?schemaVersion=36", ct).ConfigureAwait(false));

    public Task<YtmScreen> GetYtmScreenAsync(string path, CancellationToken ct = default)
        => GetYtmScreenAsync(path, null, ct);

    public async Task<YtmScreen> GetYtmScreenAsync(string path, MusicService? service, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new BluOsException("empty path");
        return BluOsXml.ParseYtmScreen(await Xml(path.Trim(), ct, 20, uiService: service?.Name).ConfigureAwait(false), service);
    }

    public async Task<YtmScreen> SearchYtmAsync(string category, string expr, string parameterName, CancellationToken ct = default)
    {
        string param = string.IsNullOrWhiteSpace(parameterName) ? "expr" : parameterName.Trim();
        string q = "service=YTM&" + Enc(param) + "=" + Enc(expr ?? "");
        string path = (category ?? "").Trim().ToLowerInvariant() switch
        {
            "songs" => "/Songs?" + q,
            "albums" => "/Albums?" + q,
            "artists" => "/Artists?" + q,
            "playlists" => "/Playlists?" + q,
            _ => "/RadioBrowse?c=topresults&" + q,
        };
        return BluOsXml.ParseYtmScreen(await Xml(path, ct, 20).ConfigureAwait(false));
    }

    /// <summary>How long to wait before retrying a canceled /ui/Search (the official app hits this often).</summary>
    public static readonly TimeSpan SearchRetryDelay = TimeSpan.FromMilliseconds(300);

    public Task<YtmScreen> SearchServiceAsync(MusicService service, string expr, CancellationToken ct = default)
        => SearchServiceAsync(service, expr, null, ct);

    /// <summary>
    /// Tries /ui/Search?forService= first (the official app), then the catalog path and /RadioBrowse.
    /// A failure or an empty page continues. An infoPanel "context canceled" is retried once after
    /// <see cref="SearchRetryDelay"/>, then shown. The last empty page is returned when every attempt was empty.
    /// </summary>
    public async Task<YtmScreen> SearchServiceAsync(
        MusicService service,
        string expr,
        Func<string, CancellationToken, Task<YtmScreen>>? fetch,
        CancellationToken ct = default)
    {
        if (service == null) throw new BluOsException("No search");
        var attempts = BluOsXml.SearchAttempts(service, expr ?? "");
        if (attempts.Count == 0) throw new BluOsException("No search for " + (service.DisplayName.Length > 0 ? service.DisplayName : service.Name));
        fetch ??= (path, token) => GetYtmScreenAsync(path, token);
        YtmScreen? empty = null;
        BluOsException? last = null;
        foreach (string path in attempts)
        {
            try
            {
                var screen = await fetch(path, ct).ConfigureAwait(false);
                if (BluOsXml.IsCanceledSearch(screen))
                {
                    await Task.Delay(SearchRetryDelay, ct).ConfigureAwait(false);
                    screen = await fetch(path, ct).ConfigureAwait(false);
                    if (BluOsXml.IsCanceledSearch(screen)) return screen;
                }
                if (!IsBlank(screen)) return screen;
                empty = screen;
            }
            catch (OperationCanceledException) { throw; }
            catch (BluOsException ex) { last = ex; }
        }
        if (empty != null) return empty;
        throw last ?? new BluOsException("Search failed");
    }

    static bool IsBlank(YtmScreen screen)
    {
        if (screen.Tracks.Count > 0) return false;
        foreach (var row in screen.Rows)
            if (row.Items.Count > 0 || row.BrowseUri.Length > 0) return false;
        return screen.Header == null || screen.Header.Buttons.Count == 0;
    }

    public Task<ServiceCatalog?> WaitForYoutubeMusicAsync(bool signedIn, TimeSpan interval, TimeSpan timeout, CancellationToken ct = default)
        => ServicePoll.UntilAsync(GetServicesAsync, cat => cat.YoutubeMusic == signedIn, interval, timeout, null, null, ct);

    public async Task<SharesPage> GetNetworkSharesAsync(CancellationToken ct = default)
    {
        var (xml, port) = await SettingsCall("/Settings?id=networkShares", Port, null, ct).ConfigureAwait(false);
        return ShareXml.ParseSharesPage(xml, port);
    }

    public async Task<AddShareForm> GetAddShareFormAsync(CancellationToken ct = default)
    {
        var (xml, port) = await SettingsCall("/Settings?id=addShare", Port, null, ct).ConfigureAwait(false);
        return ShareXml.ParseAddShareForm(xml, port);
    }

    public async Task AddNetworkShareAsync(AddShareForm form, string sharePath, string user, string password, CancellationToken ct = default)
    {
        string path = form.Normalize(sharePath) ?? throw new BluOsException(form.PatternError);
        string body = ShareXml.FormBody(
        [
            new(form.ShareField, path),
            new(form.UserField, user ?? ""),
            new(form.PasswordField, password ?? ""),
        ]);
        // /Settings is served on the settings port (11000 answers 301 to 11001), but the add form's relative URL
        // (/cp/AddShare) is handled on the API port: a NAD C390 (BluOS 4.18) answers 404 for it on 11001.
        await SettingsCall(form.Url, Port, body, ct).ConfigureAwait(false);
    }

    public async Task RemoveNetworkSharesAsync(SharesPage page, IEnumerable<string> sharePaths, CancellationToken ct = default)
    {
        var pairs = sharePaths.Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).Select(p => new KeyValuePair<string, string>(p, "on")).ToList();
        if (pairs.Count == 0) throw new BluOsException("no share selected");
        pairs.Add(new(page.RemoveName, page.RemoveValue));
        await SettingsCall(page.RemoveAction, page.SettingsPort > 0 ? page.SettingsPort : Port, ShareXml.FormBody(pairs), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// GET (form null) or POST form-urlencoded to a settings URL. Requests only go to this player's host;
    /// a URL naming another host keeps its port and path but is sent to the player. Redirects are followed
    /// by hand (max 4): a POST is re-sent on 307/308, and on 301/302/303 only when the path stays the same
    /// (a port move such as 11000 -> 11001); a redirect to another path after a POST is the form's done
    /// page and is not fetched. A reply holding &lt;error&gt; throws. The body is never logged or put in
    /// an exception message.
    /// </summary>
    async Task<(string Xml, int Port)> SettingsCall(string url, int defaultPort, string? form, CancellationToken ct)
    {
        Uri target = PlayerUri(url, defaultPort);
        byte[]? payload = form == null ? null : Encoding.UTF8.GetBytes(form);
        try
        {
            for (int hop = 0; ; hop++)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                try
                {
                    using var req = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, target);
                    if (payload != null)
                    {
                        req.Content = new ByteArrayContent(payload);
                        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
                    }
                    using var resp = await _settingsHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
                    int code = (int)resp.StatusCode;
                    if (code is >= 300 and < 400 && resp.Headers.Location != null)
                    {
                        if (hop >= 4) throw new BluOsException("too many redirects from the player");
                        Uri next = PlayerUri(new Uri(target, resp.Headers.Location).AbsoluteUri, target.Port);
                        if (payload != null && code is not (307 or 308) && next.PathAndQuery != target.PathAndQuery)
                            return ("", target.Port);
                        target = next;
                        continue;
                    }
                    await using var stream = await resp.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
                    var ms = new MemoryStream();
                    var buf = new byte[8192];
                    while (true)
                    {
                        int n = await stream.ReadAsync(buf, linked.Token).ConfigureAwait(false);
                        if (n == 0) break;
                        if (ms.Length + n > 4_000_000) throw new BluOsException("response from player too large");
                        ms.Write(buf, 0, n);
                    }
                    string xml = BluOsXml.Decode(ms.ToArray());
                    string? detail = xml.Contains("<error", StringComparison.Ordinal) ? ErrorText(xml) : null;
                    if (detail != null) throw new BluOsException(detail);
                    if (code >= 400) throw new BluOsException("HTTP Error " + code);
                    return (xml, target.Port);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (OperationCanceledException) { throw new BluOsException("timeout"); }
                catch (BluOsException) { throw; }
                catch (Exception ex) { throw new BluOsException(ex.Message); }
            }
        }
        finally
        {
            if (payload != null) Array.Clear(payload);
        }
    }

    static string ErrorText(string xml)
    {
        string? detail = BluOsXml.ErrorDetail(xml);
        if (string.IsNullOrWhiteSpace(detail))
        {
            var m = Regex.Match(xml, "<error[^>]*>(.*?)</error>", RegexOptions.Singleline);
            detail = m.Success ? WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]*>", " ")).Trim() : "";
        }
        return detail.Length == 0 ? "error" : detail;
    }

    /// <summary>"/path" (on <paramref name="defaultPort"/>) or "http://host[:port]/path", always aimed at this player's host.</summary>
    Uri PlayerUri(string url, int defaultPort)
    {
        url = (url ?? "").Trim();
        int port = defaultPort;
        string pathAndQuery;
        if (url.StartsWith('/')) pathAndQuery = url;
        else if (Uri.TryCreate(url, UriKind.Absolute, out var abs) && abs.Scheme == Uri.UriSchemeHttp)
        {
            port = abs.Port;
            pathAndQuery = abs.PathAndQuery;
        }
        else throw new BluOsException("unexpected URL from the player");
        if (port is < 1 or > 65535) port = Port;
        var b = new UriBuilder("http", Host, port);
        int q = pathAndQuery.IndexOf('?');
        if (q < 0) b.Path = pathAndQuery;
        else { b.Path = pathAndQuery[..q]; b.Query = pathAndQuery[(q + 1)..]; }
        return b.Uri;
    }

    async Task<int> Add(BrowseItem item, bool playNow, int depth, Counter nodes, CancellationToken ct)
    {
        if (++nodes.N > 1500) throw new BluOsException("too many items to add (max 1500)");
        if (item.ContextMenuKey.Length > 0)
        {
            var menu = await BrowseAllAsync(item.ContextMenuKey, null, 8, ct).ConfigureAwait(false);
            string a = playNow ? "add-now" : "add-last";
            string b = playNow ? "addAll-now" : "addAll-last";
            foreach (var entry in menu)
            {
                if ((entry.Type == a || entry.Type == b) && entry.ActionUrl.Length > 0)
                {
                    await SendPathAsync(entry.ActionUrl, ct).ConfigureAwait(false);
                    return 1;
                }
            }
        }
        if (item.IsContainer && depth < 3 && item.Type is not ("section" or "link" or "genre"))
        {
            var children = await BrowseAllAsync(item.BrowseKey, null, 200, ct).ConfigureAwait(false);
            int n = 0;
            foreach (var child in children)
            {
                int added = await Add(child, playNow && n == 0, depth + 1, nodes, ct).ConfigureAwait(false);
                n += added;
            }
            return n;
        }
        if (item.PlayUrl.Length > 0)
        {
            await SendPathAsync(QueueUrl(item.PlayUrl, playNow), ct).ConfigureAwait(false);
            return 1;
        }
        return 0;
    }

    static string QueueUrl(string url, bool playNow)
    {
        if (playNow)
        {
            if (!url.Contains("clear=", StringComparison.Ordinal)) url += "&clear=0";
            if (!url.Contains("where=", StringComparison.Ordinal)) url += "&where=next";
            return url;
        }
        var sb = new StringBuilder(url.Length + 16);
        int i = 0;
        while (true)
        {
            int at = url.IndexOf("playnow=1", i, StringComparison.Ordinal);
            if (at < 0)
            {
                sb.Append(url, i, url.Length - i);
                break;
            }
            sb.Append(url, i, at - i).Append("playnow=-1");
            i = at + 9;
        }
        string result = sb.ToString();
        if (!result.Contains("where=", StringComparison.Ordinal)) result += "&where=last";
        return result;
    }

    Task Slave(string path, string host, int port, CancellationToken ct)
    {
        host = (host ?? "").Trim();
        if (host.Length == 0) throw new BluOsException("empty host");
        if (port is < 1 or > 65535) port = 11000;
        return Send(path + "?slave=" + Enc(host) + "&port=" + port.ToString(), ct);
    }

    async Task Send(string path, CancellationToken ct, int seconds = 8, string? uiService = null)
    {
        BluOsXml.EnsureOk(await Xml(path, ct, seconds, uiService: uiService).ConfigureAwait(false));
    }

    async Task<string> Xml(string path, CancellationToken ct, int seconds = 8, int maxBytes = 8_000_000, string? uiService = null)
    {
        var bytes = await Fetch(path, ct, seconds, maxBytes, nullOn404: false, uiService).ConfigureAwait(false);
        return BluOsXml.Decode(bytes);
    }

    async Task<byte[]?> Fetch(string path, CancellationToken ct, int seconds, int maxBytes, bool nullOn404, string? uiService = null, bool artwork = false)
    {
        string? target = artwork
            ? PlayerLink.Artwork(Host, Port, path)
            : PlayerLink.Command(Host, Port, path);
        if (target == null) throw new BluOsException("unexpected URL from the player");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, seconds)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, target);
            if (IsUiPath(path) || IsUiPath(target))
                AddUiHeaders(req, IsUiPath(path) ? path : target, uiService);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            if (nullOn404 && resp.StatusCode == HttpStatusCode.NotFound) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            int cap = (int)resp.StatusCode >= 400 ? Math.Min(maxBytes, 65_536) : maxBytes;
            var ms = new MemoryStream();
            var buf = new byte[8192];
            while (true)
            {
                int n = await stream.ReadAsync(buf, linked.Token).ConfigureAwait(false);
                if (n == 0) break;
                if (ms.Length + n > cap) throw new BluOsException("response from player too large");
                ms.Write(buf, 0, n);
            }
            if ((int)resp.StatusCode >= 400)
            {
                string? detail = BluOsXml.ErrorDetail(BluOsXml.Decode(ms.ToArray()));
                if (detail != null) throw new BluOsException(detail.Length == 0 ? "error" : detail);
                throw new BluOsException("HTTP Error " + (int)resp.StatusCode);
            }
            return ms.ToArray();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { throw new BluOsException("timeout"); }
        catch (BluOsException) { throw; }
        catch (Exception ex) { throw new BluOsException(ex.Message); }
    }

    /// <summary>
    /// The official app's /ui/* headers. Without them the player answers a flat title list, one small
    /// thumbnail per section, instead of shelves. x-sovi-ui-context is a UI hint ({"v":1,"Ss":"service"}), not a credential.
    /// </summary>
    internal static void AddUiHeaders(HttpRequestMessage req, string path, string? uiService = null)
    {
        req.Headers.TryAddWithoutValidation("x-sovi-ui-schema-version", "7");
        req.Headers.TryAddWithoutValidation("x-sovi-schema-version", "35");
        string tz = TimeZoneInfo.Local.Id;
        if (!tz.Contains('/') && TimeZoneInfo.TryConvertWindowsIdToIanaId(tz, out string? iana)) tz = iana;
        if (tz.Contains('/') || tz == "UTC") req.Headers.TryAddWithoutValidation("x-sovi-tz", tz);
        var m = Regex.Match(path, @"[?&]service=([^&]*)");
        string service = m.Success ? Uri.UnescapeDataString(m.Groups[1].Value.Replace('+', ' ')) : (uiService ?? "");
        if (service.Length > 0)
        {
            string json = "{\"v\":1,\"Ss\":" + System.Text.Json.JsonSerializer.Serialize(service) + "}";
            req.Headers.TryAddWithoutValidation("x-sovi-ui-context", Convert.ToBase64String(Encoding.UTF8.GetBytes(json)));
        }
    }

    static bool IsUiPath(string path)
        => path.StartsWith("/ui/", StringComparison.Ordinal)
           || (path.Contains("://", StringComparison.Ordinal) && path.Contains("/ui/", StringComparison.Ordinal));

    static string Enc(string s) => BluOsXml.QueryEncode(s);

    sealed class Counter { public int N; }
}
