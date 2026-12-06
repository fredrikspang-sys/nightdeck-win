namespace Nightdeck.Core;

/// <summary>
/// Type-to-jump for a library list that is already in the player's order.
/// Albums on a NAD stay under the first letter of the title ("The Wall" under T, "A Momentary Lapse" under A).
/// Artists skip a leading "The " ("The Beatles" under B). <see cref="SkipsThe"/> detects which the list is using.
/// </summary>
public static class LetterJump
{
    public static string SortKey(string text, bool skipThe)
    {
        string key = text.TrimStart();
        if (skipThe && key.Length > 4 && key.StartsWith("The ", StringComparison.OrdinalIgnoreCase))
            key = key[4..].TrimStart();
        return key;
    }

    public static bool SkipsThe(IReadOnlyList<string> titles)
    {
        bool raw = IsSorted(titles, false);
        bool skip = IsSorted(titles, true);
        return skip && !raw;
    }

    static bool IsSorted(IReadOnlyList<string> titles, bool skipThe)
    {
        string prev = "";
        bool first = true;
        foreach (var title in titles)
        {
            string key = SortKey(title, skipThe);
            if (!first && string.Compare(key, prev, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            prev = key;
            first = false;
        }
        return true;
    }

    /// <summary>
    /// Index of the item to select. Pressing the same letter again (fromIndex is the current row, last is that letter)
    /// cycles to the next starts-with match and wraps. When nothing starts with the letter, the nearest following item
    /// (first sort key that is greater than or equal to the letter) is used, or the last item if none follow.
    /// </summary>
    public static int Index(IReadOnlyList<string> titles, char ch, int fromIndex, bool skipThe, char last)
    {
        if (titles.Count == 0) return -1;
        char want = char.ToUpperInvariant(ch);
        if (!char.IsLetterOrDigit(want)) return fromIndex < 0 ? -1 : fromIndex;

        bool cycle = fromIndex >= 0 && char.ToUpperInvariant(last) == want;

        int FirstStarts(int start)
        {
            for (int i = start; i < titles.Count; i++)
            {
                string key = SortKey(titles[i], skipThe);
                if (key.Length > 0 && char.ToUpperInvariant(key[0]) == want) return i;
            }
            return -1;
        }

        if (cycle)
        {
            int next = FirstStarts(fromIndex + 1);
            if (next >= 0) return next;
            next = FirstStarts(0);
            if (next >= 0) return next;
        }
        else
        {
            int first = FirstStarts(0);
            if (first >= 0) return first;
        }

        string threshold = want.ToString();
        for (int i = 0; i < titles.Count; i++)
        {
            if (string.Compare(SortKey(titles[i], skipThe), threshold, StringComparison.OrdinalIgnoreCase) >= 0)
                return i;
        }
        return titles.Count - 1;
    }
}
