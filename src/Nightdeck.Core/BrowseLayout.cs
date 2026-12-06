namespace Nightdeck.Core;

public enum BrowseBlockKind
{
    /// <summary>Menu links and playable rows that have no artwork. A compact list, never a tile.</summary>
    Links,
    /// <summary>A scrollable row with artwork. One horizontal shelf of tiles.</summary>
    Carousel,
    /// <summary>A plain row with artwork. Rows with a thumbnail, title, subtitle and duration.</summary>
    List,
}

/// <summary>One titled section of a service page. Built without WPF so the limits can be tested.</summary>
public sealed class BrowseBlock
{
    public string RowId { get; init; } = "";
    /// <summary>The row's &lt;nextLink&gt;. "More" appends the page it returns.</summary>
    public string NextUri { get; init; } = "";
    public string Title { get; init; } = "";
    public string ViewAllText { get; init; } = "";
    public string ViewAllUri { get; init; } = "";
    public BrowseBlockKind Kind { get; init; }
    public bool Truncated { get; init; }
    public List<YtmEntry> Items { get; init; } = [];
}

/// <summary>
/// How a service screen becomes sections. Home card shelves stop at <see cref="HomeCardLimit"/>
/// when a view-all link exists. A sub-page shows every card. Items with no artwork stay rows.
/// </summary>
public static class BrowseLayout
{
    public const int HomeCardLimit = 12;
    /// <summary>A shelf holds at most this many tiles. The rest is behind View all or More.</summary>
    public const int CarouselLimit = 40;

    public static bool IsCard(YtmEntry entry)
        => entry.Image.Length > 0 || entry.Large;

    /// <summary>Segoe MDL2 glyph for a shortcut row. Library (and Favourites) gets the library icon.</summary>
    public static string ShortcutGlyph(YtmEntry entry)
    {
        if (entry.PlayUri.Length > 0 && entry.BrowseUri.Length == 0) return "\uE768";
        if (entry.Title.Equals("Library", StringComparison.OrdinalIgnoreCase)
            || entry.BrowseUri.Contains("Favourites", StringComparison.OrdinalIgnoreCase))
            return "\uE8F1";
        return "\uE8B7";
    }

    public static List<BrowseBlock> Blocks(YtmScreen screen, bool home)
    {
        var list = new List<BrowseBlock>();
        foreach (var row in screen.Rows)
        {
            var block = Block(row, home);
            if (block != null) list.Add(block);
        }
        return list;
    }

    static BrowseBlock? Block(YtmRow row, bool home)
    {
        if (row.Items.Count == 0)
        {
            if (row.BrowseUri.Length == 0) return null;
            string title = row.Title.Length > 0 ? row.Title : "Open";
            return new BrowseBlock
            {
                Kind = BrowseBlockKind.Links,
                Items = [new YtmEntry { Title = title, BrowseUri = row.BrowseUri }],
            };
        }
        bool art = false;
        bool large = true;
        foreach (var item in row.Items)
        {
            if (IsCard(item)) art = true;
            if (!item.Large) large = false;
        }
        if (!art)
        {
            return new BrowseBlock
            {
                RowId = row.Id,
                NextUri = row.NextUri,
                Title = row.Title,
                Kind = BrowseBlockKind.Links,
                ViewAllText = row.ViewAllText,
                ViewAllUri = row.ViewAllUri,
                Items = row.Items,
            };
        }
        var items = row.Items;
        bool truncated = false;
        var kind = row.Scrollable ? BrowseBlockKind.Carousel : BrowseBlockKind.List;
        int limit = kind == BrowseBlockKind.Carousel ? CarouselLimit : HomeCardLimit;
        bool cut = kind switch
        {
            BrowseBlockKind.Carousel => items.Count > limit,
            BrowseBlockKind.List => large && home && row.ViewAllUri.Length > 0 && items.Count > limit,
            _ => false,
        };
        if (cut)
        {
            items = items.GetRange(0, limit);
            truncated = true;
        }
        return new BrowseBlock
        {
            RowId = row.Id,
            NextUri = row.NextUri,
            Title = row.Title,
            Kind = kind,
            ViewAllText = row.ViewAllText,
            ViewAllUri = row.ViewAllUri,
            Items = items,
            Truncated = truncated,
        };
    }
}
