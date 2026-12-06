namespace Nightdeck.Core;

/// <summary>
/// Cover-load order for a vertical list. The viewport is first, then one row above and one
/// row below, nearest first, up to a cap of rows outside the view.
/// </summary>
public static class ArtLoadOrder
{
    public static int[] Indices(int count, int first, int last, int outsideCap)
    {
        if (count <= 0) return [];
        first = Math.Clamp(first, 0, count - 1);
        last = Math.Clamp(last, first, count - 1);
        int extra = Math.Max(0, outsideCap);
        var list = new List<int>(last - first + 1 + extra);
        for (int i = first; i <= last; i++) list.Add(i);
        int above = first - 1, below = last + 1;
        while (extra > 0 && (above >= 0 || below < count))
        {
            if (above >= 0)
            {
                list.Add(above--);
                extra--;
                if (extra == 0) break;
            }
            if (below < count)
            {
                list.Add(below++);
                extra--;
            }
        }
        return list.ToArray();
    }
}
