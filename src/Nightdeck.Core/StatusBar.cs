namespace Nightdeck.Core;

/// <summary>
/// Status-bar text. A command timeout must not sit there after the player is playing
/// or after a later command succeeds. Sleep notes and other acknowledgements stay.
/// </summary>
public static class StatusBar
{
    public const string Starting = "Starting…";

    public static bool IsNote(string message)
    {
        if (message.Length == 0) return true;
        if (message is Starting or "Playing" or "Added to queue" or "Nothing to add") return true;
        if (message.StartsWith("Sleep timer:", StringComparison.Ordinal)) return true;
        if (message.StartsWith("Sleep:", StringComparison.Ordinal)) return true;
        if (message.StartsWith("Saved playlist ", StringComparison.Ordinal)) return true;
        if (message.StartsWith("Deleted playlist:", StringComparison.Ordinal)) return true;
        if (message.StartsWith("Grouped ", StringComparison.Ordinal)) return true;
        if (message.StartsWith("Ungrouped ", StringComparison.Ordinal)) return true;
        if (message.StartsWith("No player yet.", StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Called when a command finished without throwing. Drops a leftover error.</summary>
    public static string AfterSuccess(string message)
        => IsNote(message) ? message : "";

    /// <summary>
    /// Called when a /Status arrives. "Waiting for …" was the disconnect line.
    /// "timeout" and "Starting…" are stale once the player is playing or streaming.
    /// </summary>
    public static string AfterStatus(string message, bool playing)
    {
        if (message.StartsWith("Waiting for ", StringComparison.Ordinal)) return "";
        if (playing && message is "timeout" or Starting) return "";
        return message;
    }
}
