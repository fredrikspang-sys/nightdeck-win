using System.Globalization;
using Nightdeck.Core;

namespace Nightdeck;

/// <summary>
/// Owns the long-poll loop, queue refresh, cover fetch and sleep fade.
/// Views call these methods for anything that changes the player.
/// Browse and other reads may use <see cref="Client"/> directly.
/// Long adds and playback starts do not hold the session gate, so status, pause, and volume stay responsive.
/// </summary>
public sealed class PlayerSession : IDisposable
{
    readonly CancellationTokenSource _life = new();
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly SynchronizationContext? _ui;
    int _pollGen;
    readonly CoverSlot _covers = new();
    int _statusGen;
    int _queueGen;
    int _followSleep;
    int _sleepLoop;
    int _owedLevel = int.MinValue;
    int _groupEpoch;
    int _groupRev;
    int _servicesGen;
    int _ytmGen;
    string _openRequest = "";
    int _volSteps;
    CancellationTokenSource? _ytmCts;
    bool _disposed;
    List<KnownPlayer> _known = [];
    List<GroupSlave> _slaves = [];

    public PlayerSession(IBluOsClient client, AppSettings settings)
    {
        Client = client;
        Settings = settings;
        _ui = SynchronizationContext.Current;
        Sleep.Enabled = settings.SleepFade;
        Sleep.FadeSeconds = settings.SleepFadeSeconds;
        Sleep.EndWithStop = settings.SleepEndStop;
    }

    public IBluOsClient Client { get; }
    public AppSettings Settings { get; }
    public SleepFade Sleep { get; } = new();
    /// <summary>Nightdeck's own queue of local files, separate from the player's queue.</summary>
    public LocalQueue LocalQueue { get; } = new();
    readonly LocalFileServer _localServer = LocalFileServer.Shared;

    public PlayerStatus Status { get; private set; } = new() { Ok = false, Song = -1 };
    public PlayQueue Queue { get; private set; } = new();
    public int QueueVersion { get; private set; }
    public string Message { get; private set; } = "";
    public bool Connected { get; private set; }
    public byte[]? CoverBytes => _covers.Bytes;
    public string CoverKey => _covers.Key;
    /// <summary>Key and bytes from the same publish, or null while art is loading or failed.</summary>
    public CoverSnap? Cover => _covers.Current;
    public IReadOnlyList<KnownPlayer> KnownPlayers => _known;
    public IReadOnlyList<GroupSlave> Slaves => _slaves;
    public string GroupLabel { get; private set; } = "";

    public int? PendingVolume { get; private set; }
    public bool? PendingStop { get; private set; }
    public bool? PendingMute { get; private set; }
    public bool? PendingShuffle { get; private set; }
    public int? PendingRepeat { get; private set; }
    public bool? PendingPlaying { get; private set; }
    public bool? PendingFavourite { get; private set; }

    public bool YoutubeMusic { get; private set; }
    public string YtmSearchParameter { get; private set; } = "expr";
    public string YtmSearchPrompt { get; private set; } = "Search YouTube Music...";
    public bool YtmWaiting { get; private set; }
    public string YtmWaitMessage { get; private set; } = "";
    /// <summary>Port of the player's credentials page. 80 on a player; tests can point this at a mock.</summary>
    public int CredentialsPort { get; set; } = 80;
    /// <summary>Root url from /Services, used to open the Music Services page.</summary>
    public string ManagePath { get; private set; } = "";
    public IReadOnlyList<ServiceEntry> Nav { get; private set; } = [];
    readonly HashSet<string> _browseAnyway = new(StringComparer.Ordinal);

    public bool MayBrowse(string name)
        => name.Length > 0 && _browseAnyway.Contains(name);

    public void AllowBrowse(string name)
    {
        if (name.Length == 0 || !_browseAnyway.Add(name)) return;
        Raise();
    }

    double _secs;
    DateTime _secsAt = DateTime.UtcNow;

    public event EventHandler? Changed;
    public event EventHandler? EndpointChanged;

    public double DisplaySeconds
    {
        get
        {
            double s = _secs;
            if (Status.IsPlaying) s += (DateTime.UtcNow - _secsAt).TotalSeconds;
            if (s < 0) s = 0;
            if (Status.TotalSeconds > 0 && s > Status.TotalSeconds) s = Status.TotalSeconds;
            return s;
        }
    }

    public string RepeatLabel => BluOs.RepeatName(PendingRepeat ?? Status.Repeat);

    /// <summary>Title to show. A local file stream without tags carries no title, so use its file name.</summary>
    public string ShownTitle => Status.Title.Length > 0 ? Status.Title : LocalQueue.HighlightedTitle ?? "";

    /// <summary>Seeking is disabled while a local file plays, because /Play?seek would leave it for the player's queue.</summary>
    public bool CanSeek => Status.CanSeek && LocalQueue.Highlighted == null;

    /// <summary>True when a stop click should be sent. Disabled while disconnected or already stopped.</summary>
    public bool CanStop => Connected && PendingStop != true && (PendingPlaying == true || Status.State != "stop");

    public string VolumeText
    {
        get
        {
            bool mute = PendingMute ?? Status.Mute;
            int volume = PendingVolume ?? Status.Volume;
            if (mute) return "Muted";
            if (volume < 0) return "Fixed";
            bool dbCurrent = PendingVolume == null || PendingVolume == Status.Volume;
            if (dbCurrent && double.TryParse(Status.Db, NumberStyles.Float, CultureInfo.InvariantCulture, out double db))
                return volume.ToString(CultureInfo.InvariantCulture) + " \u00b7 " + (db + Settings.DbOffset).ToString("0.0", CultureInfo.InvariantCulture) + " dB";
            return volume.ToString(CultureInfo.InvariantCulture);
        }
    }

    public string SleepLabel
    {
        get
        {
            if (Sleep.Active && Sleep.Phase >= 2) return "Sleep fading";
            if (Status.SleepMinutes > 0) return "Sleep " + Status.SleepMinutes + " min";
            return "Sleep off";
        }
    }

    /// <summary>Drop cover bytes once the view and the media overlay have copied them.</summary>
    public void ReleaseCover(byte[] bytes) => _covers.Release(bytes);

    public void Start()
    {
        if (string.IsNullOrWhiteSpace(Client.Host))
        {
            Message = "No player yet. Open the player list, or set a host in Settings.";
            Raise();
        }
        RestartPoll();
    }

    public void SetKnownPlayers(IReadOnlyList<KnownPlayer> players)
    {
        _known = players.ToList();
        GroupLabel = FormatGroup(_slaves);
        Raise();
    }

    public bool InGroup(string host, int port)
    {
        foreach (var slave in _slaves)
            if (slave.Port == port && string.Equals(slave.Id, host, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public async Task RefreshGroupAsync()
    {
        int epoch = Volatile.Read(ref _groupEpoch);
        int rev = Volatile.Read(ref _groupRev);
        string host = Client.Host;
        int port = Client.Port;
        try
        {
            var sync = await Client.GetSyncStatusAsync(_life.Token).ConfigureAwait(false);
            if (epoch != Volatile.Read(ref _groupEpoch) || rev != Volatile.Read(ref _groupRev)) return;
            if (!SameEndpoint(host, port)) return;
            _slaves = sync.Slaves.ToList();
            GroupLabel = FormatGroup(_slaves);
            Raise();
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // A failed read leaves membership as it was. It is not a failed group command.
        }
    }

    public async Task ToggleGroupAsync(string host, int port)
    {
        host = (host ?? "").Trim();
        if (host.Length == 0 || port is < 1 or > 65535) return;
        string master = Client.Host;
        int masterPort = Client.Port;
        int epoch = Volatile.Read(ref _groupEpoch);
        try
        {
            await _gate.WaitAsync(_life.Token).ConfigureAwait(false);
            try
            {
                if (epoch != Volatile.Read(ref _groupEpoch)) return;
                if (!string.Equals(Client.Host, master, StringComparison.OrdinalIgnoreCase) || Client.Port != masterPort) return;
                if (string.Equals(host, master, StringComparison.OrdinalIgnoreCase) && port == masterPort) return;
                bool on = InGroup(host, port);
                Interlocked.Increment(ref _groupRev);
                if (on) await Client.RemoveSlaveAsync(host, port, _life.Token).ConfigureAwait(false);
                else await Client.AddSlaveAsync(host, port, _life.Token).ConfigureAwait(false);
                if (epoch != Volatile.Read(ref _groupEpoch)) return;
                if (!string.Equals(Client.Host, master, StringComparison.OrdinalIgnoreCase) || Client.Port != masterPort) return;
                var sync = await Client.GetSyncStatusAsync(_life.Token).ConfigureAwait(false);
                if (epoch != Volatile.Read(ref _groupEpoch)) return;
                if (!string.Equals(Client.Host, master, StringComparison.OrdinalIgnoreCase) || Client.Port != masterPort) return;
                _slaves = sync.Slaves.ToList();
                GroupLabel = FormatGroup(_slaves);
                Interlocked.Increment(ref _groupRev);
                Message = (on ? "Ungrouped " : "Grouped ") + DisplayName(host, port);
            }
            finally { _gate.Release(); }
            Raise();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (epoch != Volatile.Read(ref _groupEpoch)) return;
            Message = "Group failed: " + ex.Message;
            Raise();
        }
    }

    bool SameEndpoint(string host, int port)
        => Client.Port == port && string.Equals(Client.Host, host, StringComparison.OrdinalIgnoreCase);

    string DisplayName(string host, int port)
    {
        foreach (var player in _known)
            if (player.Port == port && string.Equals(player.Host, host, StringComparison.OrdinalIgnoreCase) && player.Name.Length > 0)
                return player.Name;
        return port == 11000 ? host : host + ":" + port;
    }

    string FormatGroup(List<GroupSlave> slaves)
    {
        if (slaves.Count == 0) return "";
        var parts = new string[slaves.Count];
        for (int i = 0; i < slaves.Count; i++)
            parts[i] = DisplayName(slaves[i].Id, slaves[i].Port);
        return "+ " + string.Join(" + ", parts);
    }

    public void ApplySettings()
    {
        Sleep.Enabled = Settings.SleepFade;
        Sleep.FadeSeconds = Settings.SleepFadeSeconds <= 0 ? 24 : Settings.SleepFadeSeconds;
        Sleep.EndWithStop = Settings.SleepEndStop;
        string host = (Settings.Host ?? "").Trim();
        int port = Settings.Port;
        if (host.Length == 0 || port is < 1 or > 65535)
        {
            Raise();
            return;
        }
        if (!string.Equals(host, Client.Host, StringComparison.OrdinalIgnoreCase) || port != Client.Port)
        {
            var restore = Sleep.Disarm();
            Volatile.Write(ref _followSleep, 0);
            Interlocked.Increment(ref _pollGen);
            _ = SwitchEndpointAsync(host, port, restore);
            return;
        }
        Raise();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var restore = Sleep.Disarm();
        int level = restore.Op == SleepOp.Restore ? restore.Level : _owedLevel;
        try { _life.Cancel(); } catch (ObjectDisposedException) { }
        if (level != int.MinValue && Client.Host.Length > 0)
        {
            try
            {
                Task.Run(() =>
                {
                    // Wait out an in-flight fade step so its /Volume cannot land after the restore.
                    bool held = false;
                    try
                    {
                        held = _gate.Wait(TimeSpan.FromSeconds(1));
                        Client.SetVolumeAsync(level, CancellationToken.None).GetAwaiter().GetResult();
                    }
                    finally { if (held) _gate.Release(); }
                }).Wait(TimeSpan.FromSeconds(2));
            }
            catch { /* shutting down */ }
        }
        try { Task.Run(() => Client.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(2)); }
        catch { /* shutting down */ }
        _life.Dispose();
    }

    public async Task PlayPauseAsync()
    {
        bool pause;
        try
        {
            await _gate.WaitAsync(_life.Token).ConfigureAwait(false);
            try
            {
                await ApplySleepAsync(Sleep.Abort(), _life.Token).ConfigureAwait(false);
                PendingStop = null;
                bool playing = PendingPlaying ?? Status.IsPlaying;
                PendingPlaying = !playing;
                pause = playing;
            }
            finally { _gate.Release(); }
            Raise();
            // /Play can take the long playback deadline. Do not hold the gate across it.
            if (pause) await Client.PauseToggleAsync(_life.Token).ConfigureAwait(false);
            else await Client.PlayAsync(_life.Token).ConfigureAwait(false);
            await NoteSuccessAsync().ConfigureAwait(false);
            Raise();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            try
            {
                await _gate.WaitAsync(_life.Token).ConfigureAwait(false);
                try
                {
                    PendingPlaying = null;
                    Message = ex.Message;
                }
                finally { _gate.Release(); }
            }
            catch (OperationCanceledException) { return; }
            Raise();
        }
    }

    public Task NextAsync() => StepLocal(1) ?? Run(() => Client.SkipAsync(_life.Token));
    public Task PreviousAsync() => StepLocal(-1) ?? Run(() => Client.BackAsync(_life.Token));

    Task? StepLocal(int delta)
    {
        if (!LocalQueue.IsActive) return null;
        return LocalQueue.Neighbor(delta) is Guid id ? PlayLocalAsync(id) : Task.CompletedTask;
    }

    public void AddLocalFiles(IEnumerable<string> paths)
    {
        Guid? first = LocalQueue.Add(paths);
        Raise();
        if (first is Guid id) _ = PlayLocalAsync(id);
    }

    /// <summary>Serve a local queue row from this PC and ask the player to play it.</summary>
    public Task PlayLocalAsync(Guid id)
    {
        string? path = LocalQueue.PathOf(id);
        if (!Connected || string.IsNullOrEmpty(path)) return Task.CompletedTask;
        LocalQueue.Start(id);
        Raise();
        return RunFree(async () =>
        {
            string? address = LocalAddress.Reaching(Client.Host);
            if (string.IsNullOrEmpty(address)) throw new BluOsException("Could not determine local network address.");
            var served = _localServer.Serve(path, address);
            if (LocalQueue.Current != id) return null;
            LocalQueue.Started(served.Token);
            await Client.SendPathAsync(served.PlayPath, _life.Token).ConfigureAwait(false);
            return null;
        });
    }

    public void RemoveLocalFiles(IEnumerable<Guid> ids)
    {
        LocalQueue.Remove(ids);
        Raise();
    }

    public void MoveLocalFile(int fromIndex, int toIndex)
    {
        if (LocalQueue.Move(fromIndex, toIndex)) Raise();
    }

    public void ClearLocalFiles()
    {
        LocalQueue.Clear();
        Raise();
    }

    public Task StopAsync() => Run(async () =>
    {
        await ApplySleepAsync(Sleep.Abort(), _life.Token).ConfigureAwait(false);
        if (!Connected || PendingStop == true) return;
        if (Status.State == "stop" && PendingPlaying != true) return;
        PendingStop = true;
        PendingPlaying = false;
        try { await Client.StopAsync(_life.Token).ConfigureAwait(false); }
        catch
        {
            PendingStop = null;
            PendingPlaying = null;
            throw;
        }
    });

    public Task SeekToAsync(int seconds) => !CanSeek ? Task.CompletedTask : Run(() => Client.SeekAsync(Math.Max(0, seconds), _life.Token), after: () =>
    {
        _secs = Math.Max(0, seconds);
        _secsAt = DateTime.UtcNow;
    });

    public Task SetVolumeAsync(int level) => ChangeVolumeAsync(_ => level);

    /// <summary>Arrow keys: one step per press or auto-repeat. Steps queued behind a slow /Volume collapse into one call.</summary>
    public Task StepVolumeAsync(int delta)
    {
        Interlocked.Add(ref _volSteps, delta);
        return ChangeVolumeAsync(v => v + Interlocked.Exchange(ref _volSteps, 0));
    }

    Task ChangeVolumeAsync(Func<int, int> target) => Run(async () =>
    {
        if (!Connected || (Status.Volume < 0 && PendingVolume == null))
        {
            Interlocked.Exchange(ref _volSteps, 0);
            return;
        }
        int current = PendingVolume ?? Status.Volume;
        int clamped = Math.Clamp(target(current), 0, 100);
        if (current >= 0 && clamped == current) return;
        PendingVolume = clamped;
        try
        {
            await ApplySleepAsync(Sleep.Abort(), _life.Token).ConfigureAwait(false);
            await Client.SetVolumeAsync(clamped, _life.Token).ConfigureAwait(false);
        }
        catch
        {
            PendingVolume = null;
            throw;
        }
    });

    public Task ToggleMuteAsync() => Run(async () =>
    {
        await ApplySleepAsync(Sleep.Abort(), _life.Token).ConfigureAwait(false);
        bool mute = PendingMute ?? Status.Mute;
        PendingMute = !mute;
        try { await Client.SetMuteAsync(!mute, _life.Token).ConfigureAwait(false); }
        catch
        {
            PendingMute = null;
            throw;
        }
    });

    public Task ToggleShuffleAsync() => Run(async () =>
    {
        bool shuffle = PendingShuffle ?? Status.Shuffle;
        PendingShuffle = !shuffle;
        try { await Client.SetShuffleAsync(!shuffle, _life.Token).ConfigureAwait(false); }
        catch
        {
            PendingShuffle = null;
            throw;
        }
    });

    public Task CycleRepeatAsync() => Run(async () =>
    {
        int next = BluOs.NextRepeat(PendingRepeat ?? Status.Repeat);
        PendingRepeat = next;
        try { await Client.SetRepeatAsync(next, _life.Token).ConfigureAwait(false); }
        catch
        {
            PendingRepeat = null;
            throw;
        }
    });

    public Task StepSleepAsync() => Run(async () =>
    {
        await ApplySleepAsync(Sleep.Abort(), _life.Token).ConfigureAwait(false);
        int minutes = await Client.StepSleepAsync(_life.Token).ConfigureAwait(false);
        Sleep.NoteUserSleep(minutes);
        Volatile.Write(ref _followSleep, 1);
        Message = minutes > 0 ? "Sleep timer: " + minutes + " min" : "Sleep timer: off";
        EnsureSleepLoop();
    });

    public Task PlayQueueSongAsync(int id)
    {
        LocalQueue.Deactivate();
        return RunFree(async () =>
        {
            await EnsureQueueCurrent().ConfigureAwait(false);
            await Client.PlaySongAsync(id, _life.Token).ConfigureAwait(false);
            return null;
        });
    }

    public Task RemoveFromQueueAsync(int id) => Run(async () =>
    {
        await EnsureQueueCurrent().ConfigureAwait(false);
        await Client.DeleteSongAsync(id, _life.Token).ConfigureAwait(false);
    }, refreshQueue: true);

    public Task MoveInQueueAsync(int oldId, int newId) => Run(async () =>
    {
        await EnsureQueueCurrent().ConfigureAwait(false);
        await Client.MoveSongAsync(oldId, newId, _life.Token).ConfigureAwait(false);
    }, refreshQueue: true);

    public Task ClearQueueAsync() => Run(() => Client.ClearQueueAsync(_life.Token), refreshQueue: true);

    public Task AddBrowseItemAsync(BrowseItem item, bool playNow)
    {
        if (playNow) LocalQueue.Deactivate();
        return RunFree(async () =>
        {
            int n = await Client.AddItemAsync(item, playNow, _life.Token).ConfigureAwait(false);
            return n == 0 ? "Nothing to add" : playNow ? "Playing" : "Added to queue";
        }, refreshQueue: true);
    }

    public Task<IReadOnlyList<Preset>> PresetsAsync() => Client.GetPresetsAsync(_life.Token);
    public Task PlayPresetAsync(string id)
    {
        LocalQueue.Deactivate();
        return RunFree(async () =>
        {
            await Client.PlayPresetAsync(id, _life.Token).ConfigureAwait(false);
            return null;
        }, refreshQueue: true);
    }
    public Task SavePlaylistAsync(string name) => Run(async () =>
    {
        int n = await Client.SavePlaylistAsync(name, _life.Token).ConfigureAwait(false);
        Message = "Saved playlist '" + name + "' (" + n + " tracks)";
    });
    public Task<IReadOnlyList<BrowseItem>> PlaylistsAsync() => Client.ListPlaylistsAsync(_life.Token);
    public Task LoadPlaylistAsync(BrowseItem item)
    {
        LocalQueue.Deactivate();
        return RunFree(async () =>
        {
            await Client.SendPathAsync(item.PlayUrl, _life.Token).ConfigureAwait(false);
            return null;
        }, refreshQueue: true);
    }
    public Task DeletePlaylistAsync(BrowseItem item) => Run(async () =>
    {
        string? url = await DeleteUrlAsync(item, _life.Token).ConfigureAwait(false);
        if (url == null) throw new BluOsException("The player offers no delete for '" + item.Text + "'.");
        await Client.SendPathAsync(url, _life.Token).ConfigureAwait(false);
        Message = "Deleted playlist: " + item.Text;
    });

    async Task EnsureQueueCurrent()
    {
        if (Queue.Id.Length == 0) return;
        var meta = await Client.GetQueueMetaAsync(_life.Token).ConfigureAwait(false);
        if (!string.Equals(meta.Id, Queue.Id, StringComparison.Ordinal))
            throw new BluOsException("The queue changed. Refresh and try again.");
    }

    async Task<string?> DeleteUrlAsync(BrowseItem item, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(item.ContextMenuKey)) return null;
        var menu = await Client.BrowseAllAsync(item.ContextMenuKey, null, 4, ct).ConfigureAwait(false);
        foreach (var entry in menu)
            if (string.Equals(entry.Type, "delete", StringComparison.Ordinal) && entry.ActionUrl.Length > 0)
                return entry.ActionUrl;
        return null;
    }

    async Task SwitchEndpointAsync(string host, int port, SleepAction restore)
    {
        Interlocked.Increment(ref _groupEpoch);
        try
        {
            await _gate.WaitAsync(_life.Token).ConfigureAwait(false);
            try
            {
                int owed = _owedLevel;
                int restoreLevel = restore.Op == SleepOp.Restore ? restore.Level : owed;
                if (restoreLevel != int.MinValue && Client.Host.Length > 0)
                {
                    try { await Client.SetVolumeAsync(restoreLevel, _life.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    catch { /* the old player did not take the restore */ }
                }
                Client.SetEndpoint(host, port);
                ClearPlayerState();
            }
            finally { _gate.Release(); }
            Raise();
            RaiseEndpoint();
            RestartPoll();
            _ = RefreshGroupAsync();
        }
        catch (OperationCanceledException) { }
    }

    void ClearPlayerState()
    {
        Status = new PlayerStatus { Ok = false, Song = -1 };
        Queue = new PlayQueue();
        QueueVersion++;
        Interlocked.Increment(ref _statusGen);
        Interlocked.Increment(ref _queueGen);
        _covers.Clear();
        _owedLevel = int.MinValue;
        PendingVolume = PendingRepeat = null;
        PendingMute = PendingShuffle = PendingPlaying = PendingStop = null;
        Connected = false;
        Message = "";
        YoutubeMusic = false;
        PendingFavourite = null;
        Nav = [];
        ManagePath = "";
        _browseAnyway.Clear();
        _openRequest = "";
        Interlocked.Increment(ref _servicesGen);
        StopYtmWait(clearMessage: true);
        _slaves = [];
        GroupLabel = "";
        _secs = 0;
        _secsAt = DateTime.UtcNow;
    }

    void RestartPoll()
    {
        int gen = Interlocked.Increment(ref _pollGen);
        if (string.IsNullOrWhiteSpace(Client.Host)) return;
        _ = PollAsync(gen, _life.Token);
    }

    async Task PollAsync(int gen, CancellationToken ct)
    {
        string? etag = null;
        int errors = 0;
        while (!ct.IsCancellationRequested && gen == Volatile.Read(ref _pollGen))
        {
            long started = Environment.TickCount64;
            int seen = Volatile.Read(ref _statusGen);
            bool longPoll = etag != null;
            try
            {
                PlayerStatus st = longPoll
                    ? await Client.PollStatusAsync(etag!, 60, ct).ConfigureAwait(false)
                    : await Client.GetStatusAsync(ct).ConfigureAwait(false);
                if (gen != Volatile.Read(ref _pollGen) || ct.IsCancellationRequested) return;
                errors = 0;
                string? next = string.IsNullOrEmpty(st.Etag) ? null : st.Etag;
                bool sameFast = longPoll && next != null && next == etag && Environment.TickCount64 - started < 30_000;
                etag = next;
                bool restore = false;
                bool stop = false;
                await _gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (gen != Volatile.Read(ref _pollGen)) stop = true;
                    else if (seen == Volatile.Read(ref _statusGen))
                    {
                        ApplyStatus(st);
                        if (_owedLevel != int.MinValue && st.Volume == _owedLevel) _owedLevel = int.MinValue;
                        restore = _owedLevel != int.MinValue;
                    }
                }
                finally { _gate.Release(); }
                if (stop) return;
                if (restore) _ = RestoreOwedAsync();
                await GapAsync(started, etag == null || sameFast, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (gen != Volatile.Read(ref _pollGen) || ct.IsCancellationRequested) return;
                if (ex is BluOsException && ex.Message == "timeout")
                {
                    // The long-poll budget is timeout+8s. Hitting it is not a player failure
                    // and must not put "timeout" in the status bar. Retry the same poll.
                    try { await Task.Delay(1000, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    continue;
                }
                errors++;
                try
                {
                    await _gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        if (gen != Volatile.Read(ref _pollGen)) return;
                        var lost = Sleep.Tick(new PlayerStatus { Ok = false, Song = -1 }, MonoNow());
                        if (lost.Op == SleepOp.Restore) _owedLevel = lost.Level;
                        Connected = false;
                        Message = string.IsNullOrEmpty(lost.Message)
                            ? "Waiting for " + Client.Host + ":" + Client.Port + " — " + ex.Message
                            : lost.Message;
                    }
                    finally { _gate.Release(); }
                }
                catch (OperationCanceledException) { return; }
                Raise();
                etag = null;
                int delay = Math.Min(4000, 1000 << Math.Min(errors - 1, 2));
                try { await Task.Delay(delay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    static async Task GapAsync(long started, bool slow, CancellationToken ct)
    {
        double gap = (slow ? 5.0 : 1.0) - (Environment.TickCount64 - started) / 1000.0;
        if (gap > 0.01)
            await Task.Delay(TimeSpan.FromMilliseconds(gap * 1000.0), ct).ConfigureAwait(false);
    }

    async Task RestoreOwedAsync()
    {
        int level = _owedLevel;
        if (level == int.MinValue) return;
        try
        {
            await _gate.WaitAsync(_life.Token).ConfigureAwait(false);
            try
            {
                if (_owedLevel != level || _life.IsCancellationRequested) return;
                await Client.SetVolumeAsync(level, _life.Token).ConfigureAwait(false);
                if (_owedLevel == level) _owedLevel = int.MinValue;
            }
            finally { _gate.Release(); }
            Raise();
        }
        catch (OperationCanceledException) { }
        catch { /* keep the owed level for the next status */ }
    }

    void ApplyStatus(PlayerStatus st)
    {
        // BluOS clears streamFormat while seeking the same track.
        st = PlayerStatus.KeepFormat(Status, st);
        string previousPid = Status.PlaylistId;
        Status = st;
        _secs = st.Secs;
        _secsAt = DateTime.UtcNow;
        bool opened = !Connected;
        Connected = true;
        var localStep = LocalQueue.Update(st.StreamUrl, st.Song, st.PlaylistId, st.State, st.Secs, st.TotalSeconds, repeat: PendingRepeat ?? st.Repeat);
        if (localStep is { } step)
        {
            if (step.IsStop) _ = StopAsync();
            else _ = PlayLocalAsync(step.NextId);
        }
        if (opened)
        {
            _ = RefreshGroupAsync();
            QueueServices();
        }
        if (PendingPlaying is bool playing && playing == st.IsPlaying) PendingPlaying = null;
        if (PendingStop == true && st.State == "stop") PendingStop = null;
        if (PendingMute is bool mute && mute == st.Mute) PendingMute = null;
        if (PendingShuffle is bool shuffle && shuffle == st.Shuffle) PendingShuffle = null;
        if (PendingRepeat is int repeat && repeat == st.Repeat) PendingRepeat = null;
        if (PendingVolume is int volume && (st.Volume < 0 || volume == st.Volume)) PendingVolume = null;
        if (PendingFavourite is bool fav && fav == st.Favourite) PendingFavourite = null;
        string note = StatusBar.AfterStatus(Message, st.IsPlaying);
        if (!string.Equals(note, Message, StringComparison.Ordinal)) Message = note;
        if (Volatile.Read(ref _followSleep) == 1 || Sleep.Active)
            Sleep.Observe(st.SleepMinutes);
        if (!string.Equals(previousPid, st.PlaylistId, StringComparison.Ordinal))
            _ = RefreshQueueAsync();
        else if (Queue.Songs.Count == 0 && st.Song >= 0)
            _ = RefreshQueueAsync();
        MaybeCover(st);
        EnsureSleepLoop();
        Raise();
    }

    void MaybeCover(PlayerStatus st)
    {
        var request = _covers.Update(CoverRef.For(Client.Host, Client.Port, st), Environment.TickCount64);
        if (request is { } fetch) _ = FetchCoverAsync(fetch);
    }

    async Task FetchCoverAsync(CoverRequest fetch)
    {
        try
        {
            var bytes = await Client.GetBytesAsync(fetch.Url, 1_500_000, _life.Token).ConfigureAwait(false);
            if (bytes is { Length: > 0 } && _covers.TryPublish(fetch.Gen, fetch.Key, bytes))
                Raise();
            else
                _covers.Fail(fetch.Gen, Environment.TickCount64);
        }
        catch (OperationCanceledException) { }
        catch
        {
            _covers.Fail(fetch.Gen, Environment.TickCount64);
        }
    }

    async Task RefreshQueueAsync()
    {
        int gen = Interlocked.Increment(ref _queueGen);
        try
        {
            var q = await Client.GetQueueAsync(_life.Token).ConfigureAwait(false);
            if (gen != Volatile.Read(ref _queueGen)) return;
            Queue = q;
            QueueVersion++;
            Raise();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // A slow /Playlist must not leave "timeout" in the status bar.
            if (ex.Message == "timeout") return;
            Message = ex.Message;
            Raise();
        }
    }

    void EnsureSleepLoop()
    {
        if (!Sleep.Active && (Volatile.Read(ref _followSleep) == 0 || Status.SleepMinutes <= 0)) return;
        if (Interlocked.CompareExchange(ref _sleepLoop, 1, 0) != 0) return;
        _ = SleepLoopAsync();
    }

    async Task SleepLoopAsync()
    {
        try
        {
            while (!_life.IsCancellationRequested)
            {
                // A switch clears the follow flag and disarms. Do not tick the next
                // player's countdown: that would fade or pause a timer this process did not start.
                if (SleepFollowIdle()) break;
                await _gate.WaitAsync(_life.Token).ConfigureAwait(false);
                try
                {
                    if (SleepFollowIdle()) break;
                    var action = Sleep.Tick(Status, MonoNow());
                    if (action.Op == SleepOp.NeedFresh)
                    {
                        var fresh = await Client.GetStatusAsync(_life.Token).ConfigureAwait(false);
                        Interlocked.Increment(ref _statusGen);
                        Status = fresh;
                        _secs = fresh.Secs;
                        _secsAt = DateTime.UtcNow;
                        if (Volatile.Read(ref _followSleep) == 1 || Sleep.Active)
                            Sleep.Observe(fresh.SleepMinutes);
                        var now = MonoNow();
                        action = Sleep.Phase == 3 ? Sleep.Resolve(fresh, now) : Sleep.Begin(fresh, now);
                        Raise();
                    }
                    if (SleepFollowIdle()) break;
                    await ApplySleepAsync(action, _life.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    Message = "Sleep: " + ex.Message;
                    Raise();
                }
                finally { _gate.Release(); }

                if (SleepFollowIdle()) break;
                if (!Sleep.Active && Status.SleepMinutes <= 0)
                {
                    Volatile.Write(ref _followSleep, 0);
                    Sleep.Disarm();
                    break;
                }
                try { await Task.Delay(Sleep.Active ? 200 : 1000, _life.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Interlocked.Exchange(ref _sleepLoop, 0);
            if (!_life.IsCancellationRequested && (Sleep.Active || (Volatile.Read(ref _followSleep) == 1 && Status.SleepMinutes > 0)))
                EnsureSleepLoop();
        }
    }

    /// <summary>True when this process is no longer following a sleep timer and no fade is running.</summary>
    bool SleepFollowIdle()
    {
        if (Volatile.Read(ref _followSleep) != 0 || Sleep.Active) return false;
        Sleep.Disarm();
        return true;
    }

    static DateTime MonoNow() => DateTime.UnixEpoch.AddMilliseconds(Environment.TickCount64);

    /// <summary>
    /// Player I/O that can take a long time (a large add, a stream resolve). The gate is taken
    /// only to publish the message, so a status poll, pause, or volume change is not stuck behind it.
    /// A null message leaves the current text alone, then <see cref="StatusBar.AfterSuccess"/> runs.
    /// </summary>
    async Task RunFree(Func<Task<string?>> work, bool refreshQueue = false)
    {
        try
        {
            string? message = await work().ConfigureAwait(false);
            await NoteSuccessAsync(message).ConfigureAwait(false);
            if (refreshQueue) await RefreshQueueAsync().ConfigureAwait(false);
            Raise();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            try
            {
                await _gate.WaitAsync(_life.Token).ConfigureAwait(false);
                try { Message = ex.Message; }
                finally { _gate.Release(); }
            }
            catch (OperationCanceledException) { return; }
            Raise();
        }
    }

    async Task NoteSuccessAsync(string? message = null)
    {
        await _gate.WaitAsync(_life.Token).ConfigureAwait(false);
        try
        {
            if (message != null) Message = message;
            string note = StatusBar.AfterSuccess(Message);
            if (!string.Equals(note, Message, StringComparison.Ordinal)) Message = note;
        }
        finally { _gate.Release(); }
    }

    async Task Run(Func<Task> work, bool refreshQueue = false, Action? after = null)
    {
        try
        {
            await _gate.WaitAsync(_life.Token).ConfigureAwait(false);
            try
            {
                await work().ConfigureAwait(false);
                after?.Invoke();
                string note = StatusBar.AfterSuccess(Message);
                if (!string.Equals(note, Message, StringComparison.Ordinal)) Message = note;
            }
            finally { _gate.Release(); }
            if (refreshQueue) await RefreshQueueAsync().ConfigureAwait(false);
            Raise();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Message = ex.Message;
            Raise();
        }
    }

    async Task ApplySleepAsync(SleepAction action, CancellationToken ct)
    {
        if (!action.HasWork || ct.IsCancellationRequested) return;
        if (!string.IsNullOrEmpty(action.Message)) Message = action.Message;
        try
        {
            await DoSleepOp(action.Op, action.Level, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            await DoSleepOp(action.Then, action.Level, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            var abort = Sleep.Abort();
            Message = "Sleep: " + ex.Message;
            if (abort.Op == SleepOp.Restore)
            {
                if (ct.IsCancellationRequested) _owedLevel = abort.Level;
                else
                {
                    try { await Client.SetVolumeAsync(abort.Level, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { _owedLevel = abort.Level; }
                    catch { _owedLevel = abort.Level; }
                }
            }
        }
        if (!ct.IsCancellationRequested) Raise();
    }

    Task DoSleepOp(SleepOp op, int level, CancellationToken ct) => op switch
    {
        SleepOp.SetLevel or SleepOp.Restore => Client.SetVolumeAsync(level, ct),
        SleepOp.Pause => Client.PauseAsync(ct),
        SleepOp.Stop => Client.StopAsync(ct),
        _ => Task.CompletedTask,
    };

    public void SetMessage(string message)
    {
        Message = message ?? "";
        Raise();
    }

    /// <summary>GET a player-link exactly as the screen gave it. False puts the failure in <see cref="Message"/>.</summary>
    public async Task<bool> PlayPathAsync(string path, string uiService = "")
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        LocalQueue.Deactivate();
        SetMessage(StatusBar.Starting);
        bool ok = false;
        await RunFree(async () =>
        {
            await Client.SendPathAsync(path, _life.Token, uiService.Length > 0 ? uiService : null).ConfigureAwait(false);
            ok = true;
            return "";
        }).ConfigureAwait(false);
        return ok;
    }

    /// <summary>Settings changed outside a player command. Views listening to <see cref="Changed"/> rebuild.</summary>
    public void NoteSettings() => Raise();

    public bool YtmTrack
    {
        get
        {
            if (Status.File.StartsWith("YTM:", StringComparison.Ordinal)) return true;
            return Status.SongId.StartsWith("YTM:", StringComparison.Ordinal);
        }
    }

    public bool YtmLoved => PendingFavourite ?? Status.Favourite;

    public Task ToggleYtmLoveAsync()
    {
        string raw = Status.SongId.StartsWith("YTM:", StringComparison.Ordinal) ? Status.SongId : Status.File;
        if (!raw.StartsWith("YTM:", StringComparison.Ordinal)) return Task.CompletedTask;
        string rest = raw[4..];
        int slash = rest.IndexOf('/');
        string target = slash < 0
            ? Uri.EscapeDataString(rest)
            : rest[..(slash + 1)] + Uri.EscapeDataString(rest[(slash + 1)..]);
        bool next = !YtmLoved;
        PendingFavourite = next;
        Raise();
        string path = "/Action?service=YTM&" + (next ? "love=" : "unthumb=") + target;
        return LoveAsync(path);
    }

    async Task LoveAsync(string path)
    {
        bool ok = false;
        await Run(async () =>
        {
            await Client.SendPathAsync(path, _life.Token).ConfigureAwait(false);
            ok = true;
        }).ConfigureAwait(false);
        if (!ok)
        {
            PendingFavourite = null;
            Raise();
        }
    }

    /// <summary>
    /// Poll /Services every 3 seconds until YouTube Music matches <paramref name="signedIn"/>,
    /// or for about 5 minutes. Cancel with <see cref="CancelYtmWait"/>.
    /// </summary>
    public void BeginYtmWait(bool signedIn)
    {
        int gen = Interlocked.Increment(ref _ytmGen);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        var old = Interlocked.Exchange(ref _ytmCts, cts);
        try { old?.Cancel(); } catch { /* replaced */ }
        YtmWaiting = true;
        YtmWaitMessage = signedIn
            ? "Finish signing in to Google in your browser. If the browser says it can't open a link at the end, that's fine."
            : "Waiting for YouTube Music to sign out…";
        Raise();
        _ = YtmWaitAsync(gen, cts, signedIn);
    }

    public void CancelYtmWait()
    {
        Interlocked.Increment(ref _ytmGen);
        var old = Interlocked.Exchange(ref _ytmCts, null);
        try { old?.Cancel(); } catch { /* already done */ }
        YtmWaiting = false;
        YtmWaitMessage = "Cancelled";
        Raise();
    }

    void StopYtmWait(bool clearMessage)
    {
        Interlocked.Increment(ref _ytmGen);
        var old = Interlocked.Exchange(ref _ytmCts, null);
        try { old?.Cancel(); } catch { /* switching player */ }
        YtmWaiting = false;
        if (clearMessage) YtmWaitMessage = "";
    }

    async Task YtmWaitAsync(int gen, CancellationTokenSource cts, bool signedIn)
    {
        try
        {
            var cat = await Client.WaitForYoutubeMusicAsync(signedIn, TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(5), cts.Token).ConfigureAwait(false);
            if (gen != Volatile.Read(ref _ytmGen)) return;
            YtmWaiting = false;
            if (cat != null)
            {
                ApplyCatalog(cat);
                if (signedIn) _openRequest = "svc:YTM";
                YtmWaitMessage = signedIn ? "Signed in to YouTube Music" : "Signed out of YouTube Music";
            }
            else
            {
                YtmWaitMessage = signedIn
                    ? "Timed out waiting for sign-in"
                    : "Timed out waiting for sign-out";
            }
            if (gen != Volatile.Read(ref _ytmGen)) return;
            Raise();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (gen != Volatile.Read(ref _ytmGen)) return;
            YtmWaiting = false;
            YtmWaitMessage = ex.Message;
            Raise();
        }
        finally
        {
            if (ReferenceEquals(_ytmCts, cts)) _ytmCts = null;
            cts.Dispose();
        }
    }

    void QueueServices()
    {
        int gen = Interlocked.Increment(ref _servicesGen);
        _ = LoadServicesAsync(gen);
    }

    async Task LoadServicesAsync(int gen)
    {
        try
        {
            var cat = await Client.GetServicesAsync(_life.Token).ConfigureAwait(false);
            if (gen != Volatile.Read(ref _servicesGen)) return;
            ApplyCatalog(cat);
            Raise();
        }
        catch (OperationCanceledException) { }
        catch { /* the sign-in button stays available */ }
    }

    public void ReloadServices() => QueueServices();

    public string TakeOpenRequest()
    {
        string name = _openRequest;
        _openRequest = "";
        return name;
    }

    void ApplyCatalog(ServiceCatalog cat)
    {
        Nav = cat.Navigation();
        ManagePath = cat.ManagePath;
        YoutubeMusic = cat.YoutubeMusic;
        var ytm = cat.Find("YTM");
        if (ytm != null && ytm.SearchParameter.Length > 0) YtmSearchParameter = ytm.SearchParameter;
        if (ytm != null && ytm.SearchPrompt.Length > 0) YtmSearchPrompt = ytm.SearchPrompt;
    }

    void Raise() => Post(Changed);
    void RaiseEndpoint() => Post(EndpointChanged);

    void Post(EventHandler? handler)
    {
        if (handler == null) return;
        if (_ui != null) _ui.Post(_ => handler(this, EventArgs.Empty), null);
        else handler(this, EventArgs.Empty);
    }
}

public sealed class KnownPlayer
{
    public string Name { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; } = 11000;
    public bool Manual { get; init; }
}
