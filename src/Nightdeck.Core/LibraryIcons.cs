namespace Nightdeck.Core;

/// <summary>
/// Icons for LocalMusic category rows that have no artwork.
/// Font glyphs are Segoe MDL2, the same family as the transport buttons.
/// Albums is a drawn disc (the MusicAlbum glyph reads as a camera at this size).
/// Favourites uses the Love heart.
/// </summary>
public static class LibraryIcons
{
    public static bool IsDisc(string text)
        => Match(text, "Albums", "Album");

    public static string Glyph(string text)
    {
        if (string.IsNullOrEmpty(text) || IsDisc(text)) return "";
        if (Match(text, "Artists", "Artist")) return "\uE77B";
        if (Match(text, "Songs", "Song")) return "\uE8D6";
        if (Match(text, "Genres", "Genre")) return "\uE8EC";
        if (Match(text, "Playlists", "Playlist")) return "\uE90B";
        if (Match(text, "Composers", "Composer")) return "\uE70F";
        if (Match(text, "Favourites", "Favorites", "Favourite", "Favorite")) return "\uEB51";
        return "";
    }

    static bool Match(string text, params string[] names)
    {
        foreach (string name in names)
            if (text.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
