using System.Globalization;

namespace Nightdeck.Core;

/// <summary>
/// Player-supplied links. Commands (playURL, actionURL, nextLink) are fetched from this
/// player only. Artwork may also be an absolute https URL. Anything else is refused.
/// </summary>
public static class PlayerLink
{
    public static string? Command(string? host, int port, string? url)
        => Pin(host, port, url, allowHttps: false);

    public static string? Artwork(string? host, int port, string? url)
        => Pin(host, port, url, allowHttps: true);

    static string? Pin(string? host, int port, string? url, bool allowHttps)
    {
        url = (url ?? "").Trim();
        if (url.Length == 0 || url.Contains('\r') || url.Contains('\n') || url.Contains('\\'))
            return null;
        if (url.StartsWith("//", StringComparison.Ordinal)) return null;
        if (!url.Contains("://", StringComparison.Ordinal))
        {
            if (!url.StartsWith('/') && url.Contains(':')) return null;
            return OnPlayer(host, port, url.StartsWith('/') ? url : "/" + url);
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0)
            return null;
        if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            if (!allowHttps || uri.Host.Length == 0) return null;
            return uri.AbsoluteUri;
        }
        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return null;
        if (uri.PathAndQuery.Length == 0 || uri.PathAndQuery[0] != '/') return null;
        return OnPlayer(host, port, uri.PathAndQuery);
    }

    static string? OnPlayer(string? host, int port, string pathAndQuery)
    {
        host = (host ?? "").Trim();
        if (!ServiceSignIn.PlainHost(host)) return null;
        if (port is < 1 or > 65535) port = 11000;
        return "http://" + host + ":" + port.ToString(CultureInfo.InvariantCulture) + pathAndQuery;
    }
}
