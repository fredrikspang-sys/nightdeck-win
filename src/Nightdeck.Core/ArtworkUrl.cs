namespace Nightdeck.Core;

/// <summary>Absolute form used as the artwork cache key, so every view shares one entry.</summary>
public static class ArtworkUrl
{
    public static string Resolve(string host, int port, string image)
    {
        if (string.IsNullOrEmpty(image)) return "";
        if (image.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || image.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return image;
        string path = image.StartsWith('/') ? image : "/" + image;
        if (string.IsNullOrEmpty(host)) return path;
        int p = port is > 0 and <= 65535 ? port : 11000;
        return "http://" + host + ":" + p + path;
    }
}
