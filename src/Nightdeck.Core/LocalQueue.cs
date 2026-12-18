using System.IO;

namespace Nightdeck.Core;

public sealed record LocalQueueItem(Guid Id, string Path)
{
    public string DisplayName => System.IO.Path.GetFileNameWithoutExtension(Path);
}

/// <summary>What to do after a player status report.</summary>
public readonly record struct LocalQueueStep(bool IsStop, Guid NextId)
{
    public static LocalQueueStep Play(Guid id) => new(false, id);
    public static LocalQueueStep Stop() => new(true, Guid.Empty);
}

/// <summary>Nightdeck's own queue of local files. Pure logic; PlayerSession serves and plays.</summary>
public sealed class LocalQueue
{
    static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".m4a", ".aac", ".alac", ".wav", ".aif", ".aiff", ".aifc", ".ogg", ".oga",
    };

    readonly object _lock = new();
    readonly List<LocalQueueItem> _items = [];
    Guid? _current;
    bool _starting;
    string _token = "";
    bool _seen;
    int _markSong;
    string _markPlaylistId = "";
    int _seconds;
    int _total;
    DateTime _reportedAt = DateTime.MinValue;
    bool _playing;
    int _version;

    public IReadOnlyList<LocalQueueItem> Items
    {
        get { lock (_lock) return _items.ToList(); }
    }

    public int Version
    {
        get { lock (_lock) return _version; }
    }

    public Guid? Current
    {
        get { lock (_lock) return _current; }
    }

    public string Token
    {
        get { lock (_lock) return _token; }
    }

    public bool IsActive
    {
        get { lock (_lock) return _token.Length > 0; }
    }

    /// <summary>The row to highlight: the current local track while it is starting, playing or paused.
    /// Null once it stopped or another source took over the player.</summary>
    public Guid? Highlighted
    {
        get { lock (_lock) return (_token.Length > 0 || _starting) ? _current : null; }
    }

    /// <summary>Display name of the highlighted local track: its file name without extension.</summary>
    public string? HighlightedTitle
    {
        get
        {
            lock (_lock)
            {
                Guid? id = (_token.Length > 0 || _starting) ? _current : null;
                if (id == null) return null;
                foreach (var item in _items)
                    if (item.Id == id.Value) return item.DisplayName;
                return null;
            }
        }
    }

    /// <summary>Files as they are, folders as their audio files sorted by path.</summary>
    public static List<string> Expand(IEnumerable<string> paths)
    {
        var result = new List<string>();
        foreach (string raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (File.Exists(raw))
            {
                result.Add(raw);
            }
            else if (Directory.Exists(raw))
            {
                var found = new List<string>();
                CollectAudioFiles(raw, found);
                found.Sort(StringComparer.OrdinalIgnoreCase);
                result.AddRange(found);
            }
        }
        return result;
    }

    static void CollectAudioFiles(string dir, List<string> output)
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith('.')) continue;
                try
                {
                    if ((File.GetAttributes(file) & FileAttributes.Hidden) != 0) continue;
                }
                catch { continue; }
                if (AudioExtensions.Contains(Path.GetExtension(file)))
                    output.Add(file);
            }
            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.')) continue;
                try
                {
                    if ((File.GetAttributes(sub) & FileAttributes.Hidden) != 0) continue;
                }
                catch { continue; }
                CollectAudioFiles(sub, output);
            }
        }
        catch { /* unreadable directory */ }
    }

    /// <summary>Append files. Returns the row to start when nothing local is active.</summary>
    public Guid? Add(IEnumerable<string> paths)
    {
        var expanded = Expand(paths);
        if (expanded.Count == 0) return null;
        lock (_lock)
        {
            Guid? first = null;
            foreach (string path in expanded)
            {
                var item = new LocalQueueItem(Guid.NewGuid(), path);
                first ??= item.Id;
                _items.Add(item);
            }
            _version++;
            return _token.Length > 0 ? null : first;
        }
    }

    public string? PathOf(Guid? id)
    {
        if (id == null) return null;
        lock (_lock)
        {
            foreach (var item in _items)
                if (item.Id == id.Value) return item.Path;
            return null;
        }
    }

    /// <summary>Mark a row as started. The token is set once the file is served.</summary>
    public void Start(Guid id)
    {
        lock (_lock) StartLocked(id);
    }

    void StartLocked(Guid id)
    {
        _current = id;
        _starting = true;
        _token = "";
        _seen = false;
        _seconds = 0;
        _total = 0;
        _playing = false;
    }

    public void Started(string token)
    {
        lock (_lock)
        {
            _token = token ?? "";
            _starting = false;
        }
    }

    /// <summary>Stop following the player.</summary>
    public void Deactivate()
    {
        lock (_lock) DeactivateLocked();
    }

    void DeactivateLocked()
    {
        _token = "";
        _starting = false;
        _seen = false;
    }

    /// <summary>Previous (-1) or next (+1) row while a local file is active.</summary>
    public Guid? Neighbor(int delta)
    {
        lock (_lock)
        {
            if (_token.Length == 0 || _current == null) return null;
            int idx = _items.FindIndex(i => i.Id == _current.Value);
            int next = idx + delta;
            if (idx < 0 || next < 0 || next >= _items.Count) return null;
            return _items[next].Id;
        }
    }

    public void Remove(IEnumerable<Guid> ids)
    {
        var set = new HashSet<Guid>(ids);
        if (set.Count == 0) return;
        lock (_lock)
        {
            int removed = _items.RemoveAll(i => set.Contains(i.Id));
            if (removed > 0) _version++;
            if (_current is Guid cur && set.Contains(cur))
            {
                _current = null;
                DeactivateLocked();
            }
        }
    }

    public bool Move(int fromIndex, int toIndex)
    {
        lock (_lock)
        {
            if (fromIndex < 0 || fromIndex >= _items.Count || toIndex < 0 || toIndex >= _items.Count || fromIndex == toIndex)
                return false;
            var item = _items[fromIndex];
            _items.RemoveAt(fromIndex);
            _items.Insert(toIndex, item);
            _version++;
            return true;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            if (_items.Count > 0) _version++;
            _items.Clear();
            _current = null;
            DeactivateLocked();
        }
    }

    /// <summary>Feed each player status. Returns what to do next, if the local track ended.</summary>
    public LocalQueueStep? Update(string streamUrl, int song, string playlistId, string state,
                                  int secs, int totalSeconds, DateTime? now = null, int repeat = BluOs.RepeatOff)
    {
        DateTime ts = now ?? DateTime.UtcNow;
        bool isPlaying = state is "play" or "stream";
        bool isStop = state == "stop";
        bool isConnecting = state == "connecting";
        string url = streamUrl ?? "";
        string pid = playlistId ?? "";

        lock (_lock)
        {
            if (_token.Length == 0) return null;
            if (url.Contains("/" + _token + "/", StringComparison.Ordinal))
            {
                if (!_seen)
                {
                    _markSong = song;
                    _markPlaylistId = pid;
                }
                _seen = true;
                _playing = isPlaying;
                if (isPlaying)
                {
                    _seconds = secs;
                    _total = totalSeconds;
                    _reportedAt = ts;
                }
                else if (isStop)
                {
                    if (EndedLocked(secs)) return AdvanceLocked(playerMovedOn: false, repeat);
                    DeactivateLocked();
                }
                return null;
            }
            // Before our stream shows up, the player still reports what played before.
            if (!_seen) return null;
            // The player left our stream. Near the end, it finished the track and moved on to its own queue.
            if (NearEndLocked(ts)) return AdvanceLocked(playerMovedOn: !isStop, repeat);
            bool markChanged = song != _markSong || !string.Equals(pid, _markPlaylistId, StringComparison.Ordinal);
            if (isPlaying || isConnecting || markChanged)
            {
                DeactivateLocked();
                return null;
            }
            if (isStop)
            {
                if (EndedLocked(_seconds)) return AdvanceLocked(playerMovedOn: false, repeat);
                DeactivateLocked();
            }
            return null;
        }
    }

    /// <summary>The projected position of our track is within 5 s of its end.</summary>
    bool NearEndLocked(DateTime now)
    {
        if (_total <= 0) return false;
        double projected = _seconds + (_playing ? Math.Max(0, (now - _reportedAt).TotalSeconds) : 0);
        return projected >= _total - 5;
    }

    /// <summary>Stopped at the end. A stop earlier in the track is the user stopping.</summary>
    bool EndedLocked(int secs)
        => _total > 0 ? secs >= _total - 3 : _seconds > 0 && secs >= _seconds - 3;

    /// <summary>Next local row. Repeat track plays the same row again, and repeat queue starts over
    /// after the last row. Otherwise, after the last one, stop the player if it moved on to its own queue.</summary>
    LocalQueueStep? AdvanceLocked(bool playerMovedOn, int repeat)
    {
        if (_current == null)
        {
            DeactivateLocked();
            return playerMovedOn ? LocalQueueStep.Stop() : null;
        }
        int idx = _items.FindIndex(i => i.Id == _current.Value);
        if (idx >= 0 && repeat == BluOs.RepeatTrack)
        {
            StartLocked(_current.Value);
            return LocalQueueStep.Play(_current.Value);
        }
        if (idx >= 0 && idx + 1 >= _items.Count && repeat == BluOs.RepeatQueue && _items.Count > 0)
        {
            Guid first = _items[0].Id;
            StartLocked(first);
            return LocalQueueStep.Play(first);
        }
        if (idx < 0 || idx + 1 >= _items.Count)
        {
            DeactivateLocked();
            return playerMovedOn ? LocalQueueStep.Stop() : null;
        }
        Guid next = _items[idx + 1].Id;
        StartLocked(next);
        return LocalQueueStep.Play(next);
    }
}
