using Nightdeck.Core;

namespace Nightdeck.Tests;

static class CacheTests
{
    public static void Run()
    {
        Keys();
        Lru();
    }

    static void Keys()
    {
        TestHarness.Equal(ArtworkUrl.Resolve("192.168.1.142", 11000, ""), "", "an empty image has no cache key");
        TestHarness.Equal(ArtworkUrl.Resolve("192.168.1.142", 11000, "https://i.ytimg.com/vi/x/hqdefault.jpg"), "https://i.ytimg.com/vi/x/hqdefault.jpg", "an absolute image URL is the key");
        TestHarness.Equal(ArtworkUrl.Resolve("192.168.1.142", 11000, "/Artwork?service=LocalMusic&album=One"), "http://192.168.1.142:11000/Artwork?service=LocalMusic&album=One", "a player path is made absolute");
        TestHarness.Equal(ArtworkUrl.Resolve("127.0.0.1", 11000, "Artwork?id=2"), "http://127.0.0.1:11000/Artwork?id=2", "a path without a slash is still made absolute");
        TestHarness.Equal(ArtworkUrl.Resolve("", 11000, "/Artwork?id=2"), "/Artwork?id=2", "a path stays a path when the host is unknown");
    }

    static void Lru()
    {
        var cache = new BoundedLru<int>(maxEntries: 3, maxBytes: 10, sizeOf: n => n);
        TestHarness.Check(!cache.TryGet("a", out _), "a missing key is a miss");
        cache.Set("a", 2);
        cache.Set("b", 3);
        cache.Set("c", 4);
        TestHarness.Equal(cache.Count, 3, "three entries fit");
        TestHarness.Equal(cache.Bytes, 9L, "bytes are the sum of sizes");
        cache.Set("d", 2);
        TestHarness.Check(!cache.TryGet("a", out _), "the least recent entry is evicted");
        TestHarness.Check(cache.TryGet("b", out int b) && b == 3, "a remaining entry is still there");
        cache.Set("e", 2);
        TestHarness.Check(!cache.TryGet("c", out _), "getting an entry keeps it off the eviction end");
        TestHarness.Check(cache.TryGet("b", out _), "the touched entry survived");

        var mem = new BoundedLru<int>(maxEntries: 50, maxBytes: 5, sizeOf: n => n);
        mem.Set("a", 2);
        mem.Set("b", 2);
        mem.Set("c", 2);
        TestHarness.Equal(mem.Count, 2, "the byte cap evicts even when entries remain");
        TestHarness.Check(!mem.TryGet("a", out _), "the oldest is dropped to stay under the byte cap");
        TestHarness.Equal(mem.Bytes, 4L, "bytes stay at or under the cap");

        var huge = new BoundedLru<int>(maxEntries: 2, maxBytes: 3, sizeOf: n => n);
        huge.Set("big", 10);
        TestHarness.Check(huge.TryGet("big", out int v) && v == 10, "a single entry larger than the cap is kept");

        var same = new BoundedLru<int>(maxEntries: 4, maxBytes: 100, sizeOf: n => n);
        same.Set("k", 8);
        same.Set("k", 3);
        TestHarness.Check(same.TryGet("k", out int keep) && keep == 8, "a smaller value for the same key is ignored");
        same.Set("k", 9);
        TestHarness.Check(same.TryGet("k", out int bigger) && bigger == 9, "a larger value for the same key replaces the smaller one");
        TestHarness.Equal(same.Bytes, 9L, "replacing updates the byte total");

        var refresh = new BoundedLru<string>(maxEntries: 4, maxBytes: 100, sizeOf: s => s.Length);
        refresh.Set("k", "old-art!");
        refresh.Set("k", "tiny");
        TestHarness.Check(refresh.TryGet("k", out string kept) && kept == "old-art!", "a smaller image does not replace a larger one");
        refresh.Set("k", "new-art!");
        TestHarness.Check(refresh.TryGet("k", out string replaced) && replaced == "new-art!", "an equal-size image replaces the cached one");
        TestHarness.Equal(refresh.Bytes, 8L, "an equal-size replace keeps the same byte count");
    }
}
