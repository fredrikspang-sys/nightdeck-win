namespace Nightdeck.Core;

/// <summary>
/// BluOS HTTP API used by bluplay 0.3.1. Implementations must be safe to call
/// while a long-poll is in flight. Query values are encoded like bluplay's urlq
/// (space as '+', unreserved left as-is). Action paths returned by the player
/// (playURL, actionURL, nextLink) are not encoded again. Absolute http URLs are
/// fetched from this player; https is accepted only for artwork.
/// </summary>
public interface IBluOsClient : IAsyncDisposable
{
    string Host { get; }
    int Port { get; }
    string BaseUrl { get; }

    void SetEndpoint(string host, int port);

    Task<PlayerStatus> GetStatusAsync(CancellationToken ct = default);

    /// <summary>
    /// GET /Status?timeout=SECONDS&amp;etag=ETAG. Completes when the etag changes,
    /// the player closes the poll, or the timeout elapses. Must honour <paramref name="ct"/>
    /// immediately (HttpClient.Timeout must not be the only deadline).
    /// </summary>
    Task<PlayerStatus> PollStatusAsync(string etag, int timeoutSeconds, CancellationToken ct = default);

    Task<PlayQueue> GetQueueAsync(CancellationToken ct = default);
    Task<(int Length, string Id)> GetQueueMetaAsync(CancellationToken ct = default);

    Task<BrowseResult> BrowseAsync(string key, string? query = null, CancellationToken ct = default);

    /// <summary>Follows nextKey. Stops on a repeated key or after <paramref name="maxPages"/>.</summary>
    Task<IReadOnlyList<BrowseItem>> BrowseAllAsync(string key, string? query = null, int maxPages = 200, CancellationToken ct = default);

    /// <summary>
    /// GET a player-supplied path such as /Add?... or /Load?... or an absolute URL. uiService is the service
    /// whose screen the link came from. /ui/prf links often carry no service= of their own, and the player
    /// then falls back to whatever is playing, so a track from YouTube Music would not start over a Library song.
    /// </summary>
    Task SendPathAsync(string pathOrAbsoluteUrl, CancellationToken ct = default, string? uiService = null);

    Task PlayAsync(CancellationToken ct = default);
    Task PauseToggleAsync(CancellationToken ct = default);
    Task PauseAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task SkipAsync(CancellationToken ct = default);
    Task BackAsync(CancellationToken ct = default);
    Task SeekAsync(int seconds, CancellationToken ct = default);
    Task PlaySongAsync(int id, CancellationToken ct = default);

    Task SetVolumeAsync(int level, CancellationToken ct = default);
    Task NudgeVolumeDbAsync(int deltaDb, CancellationToken ct = default);
    Task SetMuteAsync(bool mute, CancellationToken ct = default);

    Task SetShuffleAsync(bool on, CancellationToken ct = default);
    Task SetRepeatAsync(int state, CancellationToken ct = default);

    Task DeleteSongAsync(int id, CancellationToken ct = default);
    Task ClearQueueAsync(CancellationToken ct = default);
    Task MoveSongAsync(int oldIndex, int newIndex, CancellationToken ct = default);

    /// <summary>
    /// bluplay add(): context menu action, else recurse containers (depth &lt; 3, max 1500 nodes),
    /// else playURL. playNow inserts after the current track (where=next, clear=0). Otherwise appends.
    /// Returns the number of successful player calls.
    /// </summary>
    Task<int> AddItemAsync(BrowseItem item, bool playNow, CancellationToken ct = default);

    /// <summary>GET /Sleep (cycles 15, 30, 45, 60, 90, off). Returns the new minutes, 0 = off.</summary>
    Task<int> StepSleepAsync(CancellationToken ct = default);

    Task<IReadOnlyList<Preset>> GetPresetsAsync(CancellationToken ct = default);
    Task PlayPresetAsync(string id, CancellationToken ct = default);

    /// <summary>Returns the entries count from the save response when present.</summary>
    Task<int> SavePlaylistAsync(string name, CancellationToken ct = default);
    Task<IReadOnlyList<BrowseItem>> ListPlaylistsAsync(CancellationToken ct = default);

    /// <summary>Relative path or absolute URL. Null when the player returns 404. Caps the body at maxBytes.</summary>
    Task<byte[]?> GetBytesAsync(string pathOrAbsoluteUrl, int maxBytes, CancellationToken ct = default);

    /// <summary>GET /SyncStatus. Slave membership is &lt;slave id=".." port=".."/&gt;. An &lt;error&gt; root throws BluOsException.</summary>
    Task<SyncStatus> GetSyncStatusAsync(CancellationToken ct = default);

    /// <summary>GET /AddSlave?slave=IP&amp;port=PORT. &lt;error&gt; throws BluOsException.</summary>
    Task AddSlaveAsync(string host, int port, CancellationToken ct = default);

    /// <summary>GET /RemoveSlave?slave=IP&amp;port=PORT. &lt;error&gt; throws BluOsException.</summary>
    Task RemoveSlaveAsync(string host, int port, CancellationToken ct = default);

    /// <summary>GET /Reindex: the player rescans its music library. /Status shows indexing while it runs.</summary>
    Task ReindexAsync(CancellationToken ct = default);

    /// <summary>
    /// Network shares the player indexes, from Settings?id=networkShares (undocumented; port 11000
    /// redirects to the settings port). Credentials are never returned by the player.
    /// </summary>
    Task<SharesPage> GetNetworkSharesAsync(CancellationToken ct = default);

    /// <summary>Field names, URL and path pattern of the player's Add share form (Settings?id=addShare).</summary>
    Task<AddShareForm> GetAddShareFormAsync(CancellationToken ct = default);

    /// <summary>
    /// POSTs the Add share form. The player sends the password to the share in clear text on the LAN;
    /// Nightdeck never stores or logs it. &lt;error&gt; in the reply throws BluOsException.
    /// </summary>
    Task AddNetworkShareAsync(AddShareForm form, string sharePath, string user, string password, CancellationToken ct = default);

    /// <summary>POSTs the remove form (PATH=on for each share plus the submit field) to the page's form action.</summary>
    Task RemoveNetworkSharesAsync(SharesPage page, IEnumerable<string> sharePaths, CancellationToken ct = default);

    /// <summary>GET /Services?schemaVersion=36. YouTube Music is present when a service id or name is YTM.</summary>
    Task<ServiceCatalog> GetServicesAsync(CancellationToken ct = default);

    /// <summary>GET a player path that returns a YTM &lt;screen&gt; (or a search result list).</summary>
    Task<YtmScreen> GetYtmScreenAsync(string path, CancellationToken ct = default);

    /// <summary>Same as <see cref="GetYtmScreenAsync(string, CancellationToken)"/>, using the catalog service to open items that have no action.</summary>
    Task<YtmScreen> GetYtmScreenAsync(string path, MusicService? service, CancellationToken ct = default);

    /// <summary>
    /// Search YouTube Music. category is topresults, songs, albums, artists, or playlists.
    /// The query uses parameterName (from the service or screen) and is sent only for this call.
    /// </summary>
    Task<YtmScreen> SearchYtmAsync(string category, string expr, string parameterName, CancellationToken ct = default);

    /// <summary>
    /// Search one service using /ui/Search?forService=, then the catalog path and /RadioBrowse.
    /// A 404 or an empty page tries the next path.
    /// </summary>
    Task<YtmScreen> SearchServiceAsync(MusicService service, string expr, CancellationToken ct = default);

    /// <summary>
    /// GET /Services until YouTube Music presence matches <paramref name="signedIn"/>, or the timeout elapses.
    /// Null on timeout. The caller chooses the interval; this does not start a timer of its own.
    /// </summary>
    Task<ServiceCatalog?> WaitForYoutubeMusicAsync(bool signedIn, TimeSpan interval, TimeSpan timeout, CancellationToken ct = default);
}
