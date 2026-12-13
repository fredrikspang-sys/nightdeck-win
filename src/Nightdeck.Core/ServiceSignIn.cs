using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

namespace Nightdeck.Core;

/// <summary>
/// YouTube Music sign-in posts the player's port-80 Login form and reads the 303 Location.
/// The Location is sovi://redirect?href=&lt;Google URL&gt;. Only an absolute https URL on a Google host may leave the app.
/// Nightdeck does not register sovi://, does not ship a Google client id, and does not store tokens.
/// </summary>
public static class ServiceSignIn
{
    public const string GoogleMissing = "Sign-in page did not return a Google link";

    /// <summary>The fields the credentials page posts. user and password stay empty: YouTube Music has no password form.</summary>
    public const string YoutubeForm =
        "noheader=1&schemaVersion=36&user=&password=&captchaguess=&captchaid=&hasroomname=&playnum=1&service=YTM&login=Login";

    public static bool PlainHost(string? host)
    {
        host = (host ?? "").Trim();
        return host.Length > 0 && host.IndexOfAny(['/', ' ', ':', '@']) < 0;
    }

    /// <param name="port">80 on a player. Tests pass the mock's web port. There is no fixed port inside the tests.</param>
    public static string CredentialsUrl(string host, int port, string service)
    {
        host = (host ?? "").Trim();
        if (!PlainHost(host)) throw new InvalidOperationException("No player");
        if (port is < 1 or > 65535) port = 80;
        string id = string.IsNullOrWhiteSpace(service) ? "YTM" : service.Trim();
        return "http://" + host + ":" + port.ToString(CultureInfo.InvariantCulture)
            + "/credentials?service=" + Uri.EscapeDataString(id)
            + "&noheader=1&schemaVersion=36&playnum=1";
    }

    const string ServicesFallback = "/services?noheader=1&schemaVersion=36";

    /// <summary>YouTube Music sign-in hosts. A lookalike such as google.com.evil.test does not match.</summary>
    public static bool GoogleHost(string? host)
    {
        host = (host ?? "").Trim().TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0 || host.AsSpan().IndexOfAny([':', '/', '\\', '@', ' ']) >= 0) return false;
        return HostIs(host, "google.com")
            || HostIs(host, "youtube.com")
            || HostIs(host, "youtubekids.com")
            || HostIs(host, "googleapis.com")
            || HostIs(host, "gstatic.com")
            || HostIs(host, "googleusercontent.com");
    }

    static bool HostIs(string host, string root)
        => host.Equals(root, StringComparison.Ordinal) || host.EndsWith("." + root, StringComparison.Ordinal);

    /// <summary>
    /// Links Nightdeck may hand to the default browser: https on a Google sign-in host,
    /// and the player's own http /credentials or /services page. sovi:// is never allowed.
    /// </summary>
    public static bool BrowserLinkAllowed(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length > 0) return false;
        if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return GoogleHost(uri.IdnHost);
        if (uri.Scheme != Uri.UriSchemeHttp) return false;
        return uri.AbsolutePath is "/credentials" or "/services" && uri.Query.Length > 1;
    }

    /// <summary>
    /// The player's Music Services page (port 80). /Services publishes /redirectToCp?href=/services?…;
    /// this unwraps href and opens that path. sovi:// and anything that is not a /services path are ignored.
    /// </summary>
    public static string ServicesUrl(string host, int port, string? managePath = null)
    {
        host = (host ?? "").Trim();
        if (!PlainHost(host)) throw new InvalidOperationException("No player");
        if (port is < 1 or > 65535) port = 80;
        return "http://" + host + ":" + port.ToString(CultureInfo.InvariantCulture) + ServicesPath(managePath);
    }

    public static string ServicesPath(string? managePath)
    {
        string path = UnwrapServicesPath(managePath);
        if (path.Length == 0) path = ServicesFallback;
        return path;
    }

    static string UnwrapServicesPath(string? managePath)
    {
        string path = (managePath ?? "").Trim();
        if (path.Length == 0) return "";
        if (path.StartsWith("sovi:", StringComparison.OrdinalIgnoreCase)) return "";
        int q = path.IndexOf('?');
        string name = q < 0 ? path : path[..q];
        if (name.EndsWith("/redirectToCp", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "redirectToCp", StringComparison.OrdinalIgnoreCase))
        {
            string? raw = RawQuery(path.Contains('?') ? path : "?" + path, "href");
            if (string.IsNullOrEmpty(raw)) return "";
            string href;
            try { href = Uri.UnescapeDataString(raw); }
            catch (UriFormatException) { return ""; }
            href = href.Trim();
            if (href.StartsWith("sovi:", StringComparison.OrdinalIgnoreCase)) return "";
            if (href.Contains('\r') || href.Contains('\n')) return "";
            path = href;
        }
        if (!path.StartsWith("/services", StringComparison.OrdinalIgnoreCase)) return "";
        if (path.StartsWith("//", StringComparison.Ordinal) || path.Contains(':')) return "";
        return path;
    }

    /// <summary>
    /// Decodes sovi://redirect?href=. Returns the href only when it is an absolute https URL
    /// on a Google host. sovi://, http://, and any other host return null.
    /// </summary>
    public static string? HttpsHref(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return null;
        location = location.Trim();
        if (!location.StartsWith("sovi://redirect?", StringComparison.OrdinalIgnoreCase)) return null;
        string? raw = RawQuery(location, "href");
        if (string.IsNullOrEmpty(raw)) return null;
        string href;
        try { href = Uri.UnescapeDataString(raw); }
        catch (UriFormatException) { return null; }
        if (href.Contains('\r') || href.Contains('\n')) return null;
        if (!href.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri)) return null;
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) || uri.Host.Length == 0) return null;
        if (uri.UserInfo.Length > 0 || !GoogleHost(uri.IdnHost)) return null;
        return href;
    }

    /// <summary>
    /// POST login=Login. AllowAutoRedirect is false, so the sovi:// Location is not followed.
    /// Returns the https href, or throws <see cref="GoogleMissing"/>.
    /// </summary>
    public static async Task<string> PostYoutubeLoginAsync(string host, int port, CancellationToken ct = default)
    {
        string url = CredentialsUrl(host, port, "YTM");
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        var body = new ByteArrayContent(Encoding.UTF8.GetBytes(YoutubeForm));
        body.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = body };
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        // NonValidated keeps a sovi:// Location. The parsed Location property drops it because it is not an http(s) URI.
        string location = "";
        if (resp.Headers.NonValidated.TryGetValues("Location", out var values))
        {
            foreach (string value in values)
            {
                location = value;
                break;
            }
        }
        int code = (int)resp.StatusCode;
        string? href = code is 301 or 302 or 303 ? HttpsHref(location) : null;
        if (href == null || href.StartsWith("sovi:", StringComparison.OrdinalIgnoreCase))
            throw new BluOsException(GoogleMissing);
        return href;
    }

    static string? RawQuery(string url, string key)
    {
        int q = url.IndexOf('?');
        if (q < 0) return null;
        foreach (string part in url[(q + 1)..].Split('&'))
        {
            int eq = part.IndexOf('=');
            string name = eq < 0 ? part : part[..eq];
            if (!string.Equals(name, key, StringComparison.Ordinal)) continue;
            return eq < 0 ? "" : part[(eq + 1)..];
        }
        return null;
    }
}

/// <summary>
/// Poll /Services until a predicate holds. delay and utcNow are injectable so a 5-minute wait does not sleep in tests.
/// No timer is started except the delays the caller asks for.
/// </summary>
public static class ServicePoll
{
    public static async Task<ServiceCatalog?> UntilAsync(
        Func<CancellationToken, Task<ServiceCatalog>> read,
        Func<ServiceCatalog, bool> done,
        TimeSpan interval,
        TimeSpan timeout,
        Func<TimeSpan, CancellationToken, Task>? delay,
        Func<DateTime>? utcNow,
        CancellationToken ct)
    {
        if (interval < TimeSpan.FromMilliseconds(20)) interval = TimeSpan.FromMilliseconds(20);
        if (timeout < TimeSpan.Zero) timeout = TimeSpan.Zero;
        delay ??= Task.Delay;
        utcNow ??= static () => DateTime.UtcNow;
        var deadline = utcNow() + timeout;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var cat = await read(ct).ConfigureAwait(false);
            if (done(cat)) return cat;
            var left = deadline - utcNow();
            if (left <= TimeSpan.Zero) return null;
            await delay(left < interval ? left : interval, ct).ConfigureAwait(false);
        }
    }
}
