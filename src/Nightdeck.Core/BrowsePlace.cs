namespace Nightdeck.Core;

/// <summary>
/// A place in a library list: the scroll offset and the selected row's key.
/// Kept on the Back stack with the already-loaded items so a return can restore
/// the same spot without fetching the list again.
/// </summary>
public sealed class BrowsePlace
{
    public double Offset { get; set; }
    public string Key { get; set; } = "";

    public static string ItemKey(BrowseItem item)
    {
        if (item.BrowseKey.Length > 0) return item.BrowseKey;
        if (item.PlayUrl.Length > 0) return item.PlayUrl;
        return item.Text;
    }

    public int IndexOf(IReadOnlyList<BrowseItem> items)
    {
        if (Key.Length == 0) return -1;
        for (int i = 0; i < items.Count; i++)
            if (ItemKey(items[i]) == Key) return i;
        return -1;
    }
}
