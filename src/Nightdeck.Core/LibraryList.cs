namespace Nightdeck.Core;

/// <summary>
/// Loads a complete LocalMusic list. The player first returns a letter index
/// (<c>type="sections"</c>, one item per letter with a count in text2). Each letter is a
/// <c>/Browse</c> of <c>LocalMusic:S:…&amp;limit=50&amp;section=X</c>; some firmware then pages
/// with <c>nextKey</c>, others return the whole letter in one reply even when it is over the limit.
/// Genres are a single flat page. This follows every letter and every nextKey and reports each
/// batch so the UI can show rows while later pages are still arriving.
/// </summary>
public static class LibraryList
{
    public const int MaxPages = 2000;

    public static bool IsSectionIndex(BrowseResult page)
    {
        if (page.Type.Equals("sections", StringComparison.OrdinalIgnoreCase)) return true;
        return page.Items.Count > 0 && page.Items.TrueForAll(i => i.Type.Equals("section", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<List<BrowseItem>> CollectAsync(
        IBluOsClient client, string key, string? query = null, int maxPages = MaxPages, CancellationToken ct = default)
    {
        var all = new List<BrowseItem>();
        await LoadAsync(client, key, query, (batch, _) =>
        {
            all.AddRange(batch);
            return Task.CompletedTask;
        }, maxPages, ct).ConfigureAwait(false);
        return all;
    }

    /// <returns>The searchKey from the first page, if the player sent one.</returns>
    public static async Task<string> LoadAsync(
        IBluOsClient client,
        string key,
        string? query,
        Func<IReadOnlyList<BrowseItem>, CancellationToken, Task> append,
        int maxPages = MaxPages,
        CancellationToken ct = default)
    {
        var first = await client.BrowseAsync(key, query, ct).ConfigureAwait(false);
        if (IsSectionIndex(first))
        {
            int used = 1;
            foreach (var section in first.Items)
            {
                if (section.BrowseKey.Length == 0) continue;
                int got = await PagesAsync(client, section.BrowseKey, null, append, maxPages - used, ct).ConfigureAwait(false);
                used += got;
                if (used >= maxPages) break;
            }
            return first.SearchKey;
        }
        if (first.Items.Count > 0)
            await append(first.Items, ct).ConfigureAwait(false);
        if (first.NextKey.Length > 0)
            await PagesAsync(client, first.NextKey, null, append, maxPages - 1, ct).ConfigureAwait(false);
        return first.SearchKey;
    }

    /// <summary>Back may show a list only after its crawl finished. A partial list is loaded again.</summary>
    public static bool CanRestore(bool loadFinished) => loadFinished;

    static async Task<int> PagesAsync(
        IBluOsClient client,
        string key,
        string? query,
        Func<IReadOnlyList<BrowseItem>, CancellationToken, Task> append,
        int maxPages,
        CancellationToken ct)
    {
        if (maxPages < 1) return 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int pages = 0;
        string? q = query;
        while (key.Length > 0 && pages < maxPages && seen.Add(key))
        {
            ct.ThrowIfCancellationRequested();
            var page = await client.BrowseAsync(key, pages == 0 ? q : null, ct).ConfigureAwait(false);
            pages++;
            if (page.Items.Count > 0)
                await append(page.Items, ct).ConfigureAwait(false);
            key = page.NextKey;
        }
        return pages;
    }
}

/// <summary>
/// The library crawl waits until the player is connected, then runs.
/// A failure while the player is still disconnected is tried again on the next connect.
/// </summary>
public static class LibraryStart
{
    public readonly record struct Gate(bool Load, bool Waiting, string Status);

    public static Gate OnOpen(bool hasHost, bool connected)
    {
        if (!hasHost) return new(false, true, "No player");
        if (!connected) return new(false, true, "Waiting for player…");
        return new(true, false, "");
    }

    public static bool Retry(bool waiting, bool connected) => waiting && connected;

    public static bool WaitAfterError(bool connected) => !connected;
}
