namespace Nightdeck.Core;

/// <summary>Close-to-tray must not swallow Windows shutdown, and the tray icon is re-added after Explorer restarts.</summary>
public static class TrayMessages
{
    public const int QueryEndSession = 0x0011;
    public const int EndSession = 0x0016;

    public static bool IsSessionEnd(int msg) => msg is QueryEndSession or EndSession;

    /// <summary>Hide instead of exiting, unless the user chose Exit or Windows is ending the session.</summary>
    public static bool CancelCloseToTray(bool trayEnabled, bool quitRequested, bool sessionEnding)
        => trayEnabled && !quitRequested && !sessionEnding;

    public static bool IsTaskbarCreated(int msg, uint registered)
        => registered != 0 && unchecked((uint)msg) == registered;
}
