namespace Nightdeck.Core;

/// <summary>
/// Bounded LRU map. The caller serializes access. A smaller replacement is ignored and the
/// existing entry is touched, so a thumbnail does not replace a larger decode of the same art.
/// An equal or larger value replaces the stored one.
/// </summary>
public sealed class BoundedLru<T>
{
    readonly int _maxEntries;
    readonly long _maxBytes;
    readonly Func<T, long> _sizeOf;
    readonly Dictionary<string, LinkedListNode<Entry>> _map;
    readonly LinkedList<Entry> _lru = new();
    long _bytes;

    readonly record struct Entry(string Key, T Value, long Size);

    public BoundedLru(int maxEntries, long maxBytes, Func<T, long> sizeOf)
    {
        _maxEntries = Math.Max(1, maxEntries);
        _maxBytes = Math.Max(1, maxBytes);
        _sizeOf = sizeOf;
        _map = new Dictionary<string, LinkedListNode<Entry>>(StringComparer.Ordinal);
    }

    public int Count => _map.Count;
    public long Bytes => _bytes;

    public bool TryGet(string key, out T value)
    {
        if (_map.TryGetValue(key, out var node))
        {
            _lru.Remove(node);
            _lru.AddLast(node);
            value = node.Value.Value;
            return true;
        }
        value = default!;
        return false;
    }

    public void Set(string key, T value)
    {
        long size = Math.Max(1, _sizeOf(value));
        if (_map.TryGetValue(key, out var node))
        {
            if (node.Value.Size > size)
            {
                _lru.Remove(node);
                _lru.AddLast(node);
                return;
            }
            Drop(node);
        }
        node = _lru.AddLast(new Entry(key, value, size));
        _map[key] = node;
        _bytes += size;
        while ((_map.Count > _maxEntries || _bytes > _maxBytes) && _lru.First is { } old && old != node)
            Drop(old);
    }

    void Drop(LinkedListNode<Entry> node)
    {
        _bytes -= node.Value.Size;
        if (_bytes < 0) _bytes = 0;
        _map.Remove(node.Value.Key);
        _lru.Remove(node);
    }
}
