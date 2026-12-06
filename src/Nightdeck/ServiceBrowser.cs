using Nightdeck.Core;
using System.Diagnostics;

namespace Nightdeck;

/// <summary>
/// Opens a link in the default browser. sovi:// is never handed to Windows.
/// https is the Google page from the login redirect. http is only the player's own /credentials or /services page.
/// </summary>
static class ServiceBrowser
{
    public static void Open(string url)
    {
        if (!Allowed(url)) throw new InvalidOperationException("Refusing to open that link");
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    public static bool Allowed(string? url) => ServiceSignIn.BrowserLinkAllowed(url);
}
