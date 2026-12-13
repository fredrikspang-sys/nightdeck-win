namespace Nightdeck.Core;

/// <summary>
/// Streaming navigation. Search is its own step: Back from an opened result returns to the
/// search, and Back from the search returns to the page underneath.
/// </summary>
public sealed class ServiceTrail
{
    public enum Action { None, LeaveSearch, Restore }

    public readonly record struct Frame(string Path, string Title, bool Search);

    public readonly record struct BackResult(Action Action, Frame Frame);

    readonly List<Frame> _frames = [];

    public bool Searching { get; private set; }
    public string Path { get; private set; } = "";
    public string Title { get; set; } = "";
    public int Count => _frames.Count;
    public bool CanBack => Searching || _frames.Count > 0;
    public Frame this[int index] => _frames[index];

    public void Reset(string title)
    {
        _frames.Clear();
        Searching = false;
        Path = "";
        Title = title ?? "";
    }

    /// <summary>Show a freshly loaded page without pushing. Used for the home request and for Back leaving a search.</summary>
    public void Replace(string path)
    {
        Path = path ?? "";
        Searching = false;
    }

    public void ShowSearch(string title)
    {
        Searching = true;
        if (!string.IsNullOrEmpty(title)) Title = title;
    }

    /// <summary>
    /// Push the current page when <paramref name="path"/> is a different screen.
    /// <paramref name="previousTitle"/> is the crumb label. The opened page is not a search.
    /// </summary>
    public void Open(string path, string previousTitle)
    {
        path ??= "";
        if (Path.Length > 0 && !string.Equals(Path, path, StringComparison.Ordinal))
            _frames.Add(new Frame(Path, previousTitle ?? "", Searching));
        Path = path;
        Searching = false;
    }

    public BackResult Back()
    {
        if (Searching)
        {
            Searching = false;
            return new BackResult(Action.LeaveSearch, new Frame(Path, Title, false));
        }
        if (_frames.Count == 0) return new BackResult(Action.None, default);
        var frame = _frames[^1];
        _frames.RemoveAt(_frames.Count - 1);
        Searching = frame.Search;
        Path = frame.Path;
        Title = frame.Title;
        return new BackResult(Action.Restore, frame);
    }

    public void Home()
    {
        _frames.Clear();
        Searching = false;
    }

    /// <summary>Restore a crumb, including one that was a search. False when the index is not a crumb.</summary>
    public bool TryRestore(int index, out Frame frame)
    {
        if ((uint)index >= (uint)_frames.Count)
        {
            frame = default;
            return false;
        }
        frame = _frames[index];
        _frames.RemoveRange(index, _frames.Count - index);
        Searching = frame.Search;
        Path = frame.Path;
        Title = frame.Title;
        return true;
    }
}
