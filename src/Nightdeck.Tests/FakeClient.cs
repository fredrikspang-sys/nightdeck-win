using Nightdeck.Core;

namespace Nightdeck.Tests;

/// <summary>In-memory player. Tests set the funcs they care about; everything else is a no-op.</summary>
sealed class FakeClient : IBluOsClient
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 11000;
    public string BaseUrl => "http://" + Host + ":" + Port + "/";
    public void SetEndpoint(string host, int port) { Host = host; Port = port; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public Func<CancellationToken, Task<PlayerStatus>>? Status;
    public Func<string, int, CancellationToken, Task<PlayerStatus>>? Poll;
    public Func<BrowseItem, bool, CancellationToken, Task<int>>? Add;
    public Func<int, CancellationToken, Task>? Volume;
    public Func<CancellationToken, Task>? PauseToggle;
    public Func<string, string?, CancellationToken, Task<BrowseResult>>? Browse;
    public Func<string, CancellationToken, Task<byte[]?>>? Bytes { get; set; }

    public Task<PlayerStatus> GetStatusAsync(CancellationToken ct = default)
        => Status != null ? Status(ct) : Task.FromResult(new PlayerStatus { Ok = true });

    public Task<PlayerStatus> PollStatusAsync(string etag, int timeoutSeconds, CancellationToken ct = default)
        => Poll != null ? Poll(etag, timeoutSeconds, ct) : GetStatusAsync(ct);

    public Task<PlayQueue> GetQueueAsync(CancellationToken ct = default) => Task.FromResult(new PlayQueue());
    public Task<(int Length, string Id)> GetQueueMetaAsync(CancellationToken ct = default) => Task.FromResult((0, ""));

    public Task<BrowseResult> BrowseAsync(string key, string? query = null, CancellationToken ct = default)
        => Browse != null ? Browse(key, query, ct) : Task.FromResult(new BrowseResult());

    public Task<IReadOnlyList<BrowseItem>> BrowseAllAsync(string key, string? query = null, int maxPages = 200, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<BrowseItem>>([]);

    public Task SendPathAsync(string pathOrAbsoluteUrl, CancellationToken ct = default, string? uiService = null) => Task.CompletedTask;
    public Task PlayAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task PauseToggleAsync(CancellationToken ct = default) => PauseToggle != null ? PauseToggle(ct) : Task.CompletedTask;
    public Task PauseAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task SkipAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task BackAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task SeekAsync(int seconds, CancellationToken ct = default) => Task.CompletedTask;
    public Task PlaySongAsync(int id, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetVolumeAsync(int level, CancellationToken ct = default) => Volume != null ? Volume(level, ct) : Task.CompletedTask;
    public Task NudgeVolumeDbAsync(int deltaDb, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetMuteAsync(bool mute, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetShuffleAsync(bool on, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetRepeatAsync(int state, CancellationToken ct = default) => Task.CompletedTask;
    public Task DeleteSongAsync(int id, CancellationToken ct = default) => Task.CompletedTask;
    public Task ClearQueueAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task MoveSongAsync(int oldIndex, int newIndex, CancellationToken ct = default) => Task.CompletedTask;

    public Task<int> AddItemAsync(BrowseItem item, bool playNow, CancellationToken ct = default)
        => Add != null ? Add(item, playNow, ct) : Task.FromResult(0);

    public Task<int> StepSleepAsync(CancellationToken ct = default) => Task.FromResult(0);
    public Task<IReadOnlyList<Preset>> GetPresetsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Preset>>([]);
    public Task PlayPresetAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
    public Task<int> SavePlaylistAsync(string name, CancellationToken ct = default) => Task.FromResult(0);
    public Task<IReadOnlyList<BrowseItem>> ListPlaylistsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<BrowseItem>>([]);

    public Task<byte[]?> GetBytesAsync(string pathOrAbsoluteUrl, int maxBytes, CancellationToken ct = default)
        => Bytes != null ? Bytes(pathOrAbsoluteUrl, ct) : Task.FromResult<byte[]?>(null);

    public Task<SyncStatus> GetSyncStatusAsync(CancellationToken ct = default) => Task.FromResult(new SyncStatus());
    public Task AddSlaveAsync(string host, int port, CancellationToken ct = default) => Task.CompletedTask;
    public Task RemoveSlaveAsync(string host, int port, CancellationToken ct = default) => Task.CompletedTask;
    public Task ReindexAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task<SharesPage> GetNetworkSharesAsync(CancellationToken ct = default) => Task.FromResult(new SharesPage());
    public Task<AddShareForm> GetAddShareFormAsync(CancellationToken ct = default) => Task.FromResult(new AddShareForm());
    public Task AddNetworkShareAsync(AddShareForm form, string sharePath, string user, string password, CancellationToken ct = default) => Task.CompletedTask;
    public Task RemoveNetworkSharesAsync(SharesPage page, IEnumerable<string> sharePaths, CancellationToken ct = default) => Task.CompletedTask;
    public Task<ServiceCatalog> GetServicesAsync(CancellationToken ct = default) => Task.FromResult(new ServiceCatalog());
    public Task<YtmScreen> GetYtmScreenAsync(string path, CancellationToken ct = default) => Task.FromResult(new YtmScreen());
    public Task<YtmScreen> GetYtmScreenAsync(string path, MusicService? service, CancellationToken ct = default) => Task.FromResult(new YtmScreen());
    public Task<YtmScreen> SearchYtmAsync(string category, string expr, string parameterName, CancellationToken ct = default) => Task.FromResult(new YtmScreen());
    public Task<YtmScreen> SearchServiceAsync(MusicService service, string expr, CancellationToken ct = default) => Task.FromResult(new YtmScreen());
    public Task<ServiceCatalog?> WaitForYoutubeMusicAsync(bool signedIn, TimeSpan interval, TimeSpan timeout, CancellationToken ct = default)
        => Task.FromResult<ServiceCatalog?>(null);
}
