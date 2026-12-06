using System.Windows.Media.Imaging;
using Nightdeck.Core;

namespace Nightdeck;

/// <summary>
/// Shared in-memory cache of decoded, frozen cover art. Hits are applied synchronously so a
/// rebuilt tile does not flash empty. About 512 entries or 48 MB, whichever comes first.
/// </summary>
static class ArtCache
{
    public const int MaxEntries = 512;
    public const long MaxBytes = 48L * 1024 * 1024;

    static readonly object Gate = new();
    static readonly BoundedLru<BitmapImage> Map = new(MaxEntries, MaxBytes, SizeOf);

    public static BitmapImage? Get(string key)
    {
        if (key.Length == 0) return null;
        lock (Gate) return Map.TryGet(key, out var bmp) ? bmp : null;
    }

    public static void Put(string key, BitmapImage bmp)
    {
        if (key.Length == 0) return;
        lock (Gate) Map.Set(key, bmp);
    }

    static long SizeOf(BitmapImage bmp)
        => (long)Math.Max(1, bmp.PixelWidth) * Math.Max(1, bmp.PixelHeight) * 4;
}
