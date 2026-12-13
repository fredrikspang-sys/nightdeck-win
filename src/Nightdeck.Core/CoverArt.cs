namespace Nightdeck.Core;

/// <summary>
/// Cache key and fetch URL for the track that is playing. A missing image falls back to
/// <c>/Artwork?service=…</c>, but that URL is the same for every track of a service, so the
/// cache key also carries the song. The key is absolute when the player host is known.
/// </summary>
public readonly record struct CoverRef(string CacheKey, string FetchUrl)
{
    public static CoverRef For(string? host, int port, PlayerStatus status)
    {
        string image = status.Image ?? "";
        string fetch = image;
        if (fetch.Length == 0 && status.Service.Length > 0)
            fetch = "/Artwork?service=" + Uri.EscapeDataString(status.Service);
        if (fetch.Length == 0) return new("", "");
        string key = ArtworkUrl.Resolve(host ?? "", port, fetch);
        if (image.Length == 0)
            key += "\n" + status.SongId + "\n" + status.File + "\n" + status.Title;
        return new(key, fetch);
    }
}

/// <summary>Artwork bytes published together with the key they belong to.</summary>
public sealed class CoverSnap
{
    public CoverSnap(string key, byte[] bytes)
    {
        Key = key;
        Bytes = bytes;
    }

    public string Key { get; }
    public byte[] Bytes { get; }
}

public readonly record struct CoverRequest(string Url, string Key, int Gen);

/// <summary>
/// The now-playing cover. Key and bytes are updated together, a late fetch for a previous
/// track is dropped, and a failed fetch is retried on a later update after a short delay.
/// </summary>
public sealed class CoverSlot
{
    readonly object _gate = new();
    int _gen;
    string _key = "";
    string _shown = "";
    CoverSnap? _snap;
    int _misses;
    long _retryAt;

    public string Key { get { lock (_gate) return _shown; } }

    public CoverSnap? Current
    {
        get
        {
            lock (_gate)
                return _snap != null && _snap.Key == _shown ? _snap : null;
        }
    }

    public byte[]? Bytes => Current?.Bytes;

    /// <summary>1s, 2s, 4s, 8s, then 16s.</summary>
    public static int RetryDelayMs(int misses)
    {
        int shift = Math.Min(Math.Max(misses, 1) - 1, 4);
        return 1000 << shift;
    }

    /// <summary>Null when the art already matches, or a failure is still inside its retry delay.</summary>
    public CoverRequest? Update(CoverRef next, long nowMs)
    {
        lock (_gate)
        {
            if (next.CacheKey == _key) return null;
            if (next.CacheKey.Length > 0 && next.CacheKey == _shown && nowMs < _retryAt)
                return null;
            if (!string.Equals(next.CacheKey, _shown, StringComparison.Ordinal))
            {
                _misses = 0;
                _retryAt = 0;
            }
            _key = next.CacheKey;
            _shown = next.CacheKey;
            _snap = null;
            int gen = ++_gen;
            if (next.CacheKey.Length == 0 || next.FetchUrl.Length == 0) return null;
            return new CoverRequest(next.FetchUrl, next.CacheKey, gen);
        }
    }

    /// <summary>False when a newer track already replaced this fetch.</summary>
    public bool TryPublish(int gen, string key, byte[] bytes)
    {
        lock (_gate)
        {
            if (gen != _gen || bytes.Length == 0) return false;
            _snap = new CoverSnap(key, bytes);
            _misses = 0;
            _retryAt = 0;
            return true;
        }
    }

    /// <summary>False when this fetch is no longer the current one. Otherwise the next update may retry.</summary>
    public bool Fail(int gen, long nowMs)
    {
        lock (_gate)
        {
            if (gen != _gen) return false;
            _misses++;
            _retryAt = nowMs + RetryDelayMs(_misses);
            _key = "";
            return true;
        }
    }

    public void Release(byte[] bytes)
    {
        lock (_gate)
        {
            if (_snap != null && ReferenceEquals(_snap.Bytes, bytes))
                _snap = null;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _gen++;
            _key = "";
            _shown = "";
            _snap = null;
            _misses = 0;
            _retryAt = 0;
        }
    }
}
