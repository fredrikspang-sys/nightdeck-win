using Nightdeck.Core;

namespace Nightdeck;

/// <summary>YouTube Music sign-in and sign-out. The browser does the Google page; Nightdeck only posts the player's form.</summary>
static class YtmLogin
{
    public static async Task Start(PlayerSession session, bool signOut)
    {
        if (signOut || session.YoutubeMusic)
        {
            ServiceBrowser.Open(ServiceSignIn.CredentialsUrl(session.Client.Host, session.CredentialsPort, "YTM"));
            session.BeginYtmWait(false);
            return;
        }
        string href = await ServiceSignIn.PostYoutubeLoginAsync(session.Client.Host, session.CredentialsPort);
        ServiceBrowser.Open(href);
        session.BeginYtmWait(true);
    }
}
