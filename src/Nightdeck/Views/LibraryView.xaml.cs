using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nightdeck.Core;

namespace Nightdeck;

public partial class LibraryView : UserControl
{
    readonly Stack<Level> _back = new();
    readonly HashSet<string> _artBusy = new(StringComparer.Ordinal);
    readonly SemaphoreSlim _artGate = new(4);
    PlayerSession? _session;
    Level? _current;
    string _searchKey = "";
    int _nav;
    int _artGen;
    bool _scrollHooked;
    char _jumpLetter;
    bool _waitForPlayer;
    string _retryKey = "";
    string? _retryQuery;
    string _retryTitle = "Library";
    CancellationTokenSource? _loadCts;
    CancellationTokenSource? _artCts;
    const int ArtOutside = 48;
    const int ArtAtOnce = 4;

    public LibraryView()
    {
        InitializeComponent();
        Items.Loaded += (_, _) => HookScroll();
    }

    public void Attach(PlayerSession session)
    {
        _session = session;
        session.Changed += (_, _) =>
        {
            if (_session != null && LibraryStart.Retry(_waitForPlayer, _session.Connected))
                _ = OpenAsync(_retryKey.Length > 0 ? _retryKey : BluOs.LibraryRoot, _retryQuery, _retryTitle, push: false);
        };
        session.EndpointChanged += (_, _) =>
        {
            _back.Clear();
            _current = null;
            _searchKey = "";
            _waitForPlayer = true;
            _retryKey = BluOs.LibraryRoot;
            _retryQuery = null;
            _retryTitle = "Library";
            Items.ItemsSource = null;
            _ = OpenAsync(BluOs.LibraryRoot, null, "Library", push: false);
        };
        _ = OpenAsync(BluOs.LibraryRoot, null, "Library", push: false);
    }

    void CancelLoad()
    {
        var previous = _loadCts;
        _loadCts = null;
        if (previous == null) return;
        try { previous.Cancel(); }
        catch (ObjectDisposedException) { }
        previous.Dispose();
    }

    sealed class Level
    {
        public string Key = "";
        public string? Query;
        public string Title = "";
        public ObservableCollection<Row> Items = [];
        public BrowsePlace Place = new();
        public bool Complete;
    }

    sealed class Row(BrowseItem item) : INotifyPropertyChanged
    {
        public BrowseItem Item { get; } = item;
        public string Text => Item.Text;
        public string Text2 => Item.Text2;
        public string Image => Item.Image;
        public string Glyph => LibraryIcons.Glyph(Item.Text);
        public bool Disc => LibraryIcons.IsDisc(Item.Text);
        BitmapImage? _art;
        public BitmapImage? Art
        {
            get => _art;
            set { if (!ReferenceEquals(_art, value)) { _art = value; Changed(); } }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        void Changed([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    async Task OpenAsync(string key, string? query, string title, bool push)
    {
        if (_session == null || key.Length == 0) return;
        CancelLoad();
        int gen = ++_nav;
        _jumpLetter = '\0';
        bool hasHost = !string.IsNullOrWhiteSpace(_session.Client.Host);
        var gate = LibraryStart.OnOpen(hasHost, _session.Connected);
        if (!gate.Load)
        {
            _waitForPlayer = gate.Waiting;
            _retryKey = key;
            _retryQuery = query;
            _retryTitle = title;
            LibStatus.Text = gate.Status;
            return;
        }
        _waitForPlayer = false;
        if (_current != null) Remember();
        var level = new Level { Key = key, Query = query, Title = title, Items = [] };
        if (push && _current != null) _back.Push(_current);
        _current = level;
        Show(level);
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var ct = cts.Token;
        try
        {
            string search = await LibraryList.LoadAsync(_session.Client, key, query, async (batch, token) =>
            {
                if (gen != _nav || token.IsCancellationRequested) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (gen != _nav || level != _current) return;
                    foreach (var item in batch)
                    {
                        var row = new Row(item);
                        if (ArtCache.Get(ArtKey(item.Image)) is { } hit) row.Art = hit;
                        level.Items.Add(row);
                    }
                    LibStatus.Text = CountText(level.Items.Count, done: false);
                    LoadVisibleArt();
                });
            }, ct: ct);
            if (gen != _nav || ct.IsCancellationRequested) return;
            level.Complete = true;
            if (search.Length > 0) _searchKey = search;
            LibStatus.Text = CountText(level.Items.Count, done: true);
            LoadVisibleArt();
        }
        catch (OperationCanceledException)
        {
            if (gen != _nav) return;
        }
        catch (Exception ex)
        {
            if (gen != _nav) return;
            _waitForPlayer = LibraryStart.WaitAfterError(_session.Connected);
            if (_waitForPlayer)
            {
                _retryKey = key;
                _retryQuery = query;
                _retryTitle = title;
            }
            LibStatus.Text = ex.Message;
        }
    }

    void Show(Level level)
    {
        Heading.Text = level.Title.Length == 0 ? "Library" : level.Title;
        Items.ItemsSource = level.Items;
        BackBtn.IsEnabled = _back.Count > 0;
        LibStatus.Text = CountText(level.Items.Count, done: level.Complete);
        HookScroll();
    }

    static string CountText(int n, bool done)
    {
        string items = n == 1 ? "1 item" : n + " items";
        return done ? items : "Loading… " + items;
    }

    void HookScroll()
    {
        if (_scrollHooked) return;
        Items.ApplyTemplate();
        if (ScrollOf(Items) is not ScrollViewer sv) return;
        sv.ScrollChanged += (_, _) => LoadVisibleArt();
        _scrollHooked = true;
    }

    void LoadVisibleArt()
    {
        if (_session == null || ScrollOf(Items) is not ScrollViewer sv) return;
        if (Items.ItemsSource is not ObservableCollection<Row> rows || rows.Count == 0) return;
        // The list is virtualized with item scrolling, so offset and viewport height are row counts.
        int first = Math.Max(0, (int)sv.VerticalOffset);
        int last = first + Math.Max(1, (int)Math.Ceiling(sv.ViewportHeight)) - 1;
        var order = ArtLoadOrder.Indices(rows.Count, first, last, ArtOutside);
        foreach (int i in order)
        {
            var row = rows[i];
            if (row.Art != null || row.Image.Length == 0) continue;
            if (ArtCache.Get(ArtKey(row.Image)) is { } cached) row.Art = cached;
        }
        _artCts?.Cancel();
        _artCts = new CancellationTokenSource();
        int gen = ++_artGen;
        _ = PumpArt(gen, order, _artCts.Token);
    }

    async Task PumpArt(int gen, int[] order, CancellationToken ct)
    {
        var inflight = new List<Task>(ArtAtOnce);
        foreach (int i in order)
        {
            if (gen != _artGen || ct.IsCancellationRequested) break;
            if (Items.ItemsSource is not ObservableCollection<Row> rows || i >= rows.Count) continue;
            var row = rows[i];
            if (row.Art != null || row.Image.Length == 0) continue;
            if (ArtCache.Get(ArtKey(row.Image)) is { } cached) { row.Art = cached; continue; }
            inflight.Add(FillArt(row, gen, ct));
            if (inflight.Count >= ArtAtOnce)
            {
                await Task.WhenAny(inflight);
                inflight.RemoveAll(t => t.IsCompleted);
            }
        }
        if (inflight.Count > 0)
        {
            try { await Task.WhenAll(inflight); }
            catch (OperationCanceledException) { }
        }
    }

    async Task FillArt(Row row, int gen, CancellationToken ct)
    {
        string path = row.Image;
        if (_session == null || path.Length == 0 || gen != _artGen || !_artBusy.Add(path)) return;
        try
        {
            await _artGate.WaitAsync(ct);
            try
            {
                if (gen != _artGen) return;
                if (ArtCache.Get(ArtKey(path)) is { } cached)
                {
                    await Dispatcher.InvokeAsync(() => ApplyArt(path, cached));
                    return;
                }
                var bytes = await _session.Client.GetBytesAsync(path, 200_000, ct);
                if (gen != _artGen || bytes == null) return;
                var bmp = ArtImage.Decode(bytes, 40);
                if (bmp == null) return;
                ArtCache.Put(ArtKey(path), bmp);
                await Dispatcher.InvokeAsync(() => ApplyArt(path, bmp));
            }
            finally { _artGate.Release(); }
        }
        catch (OperationCanceledException) { }
        catch { /* art is optional */ }
        finally { _artBusy.Remove(path); }
    }

    string ArtKey(string image)
        => _session == null ? image : ArtworkUrl.Resolve(_session.Client.Host, _session.Client.Port, image);

    void ApplyArt(string path, BitmapImage bmp)
    {
        if (Items.ItemsSource is not ObservableCollection<Row> rows) return;
        foreach (var row in rows)
            if (row.Image == path) row.Art = bmp;
    }

    static ScrollViewer? ScrollOf(DependencyObject root)
    {
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(root); i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            var nested = ScrollOf(child);
            if (nested != null) return nested;
        }
        return null;
    }

    void Remember()
    {
        if (_current == null) return;
        if (ScrollOf(Items) is ScrollViewer sv) _current.Place.Offset = sv.VerticalOffset;
        _current.Place.Key = Items.SelectedItem is Row row ? BrowsePlace.ItemKey(row.Item) : "";
    }

    void Restore(Level? level)
    {
        if (level == null || _current != level) return;
        Items.UpdateLayout();
        if (ScrollOf(Items) is ScrollViewer sv)
            sv.ScrollToVerticalOffset(level.Place.Offset);
        int at = level.Place.IndexOf(level.Items.Select(r => r.Item).ToList());
        if (at >= 0) Items.SelectedItem = level.Items[at];
        LoadVisibleArt();
    }

    void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_back.Count == 0) return;
        CancelLoad();
        _nav++;
        _jumpLetter = '\0';
        var level = _back.Pop();
        if (!LibraryList.CanRestore(level.Complete))
        {
            _ = OpenAsync(level.Key, level.Query, level.Title, push: false);
            return;
        }
        _current = level;
        Items.IsEnabled = true;
        Show(_current);
        Dispatcher.BeginInvoke(() => Restore(_current), DispatcherPriority.Loaded);
    }

    void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) _ = OpenAsync(BluOs.LibraryRoot, null, "Library", push: false);
        else _ = OpenAsync(_current.Key, _current.Query, _current.Title, push: false);
    }

    void Search_Key(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        _ = SearchAsync();
        e.Handled = true;
    }

    void Search_Click(object sender, RoutedEventArgs e) => _ = SearchAsync();

    async Task SearchAsync()
    {
        string q = SearchBox.Text.Trim();
        if (q.Length == 0) { LibStatus.Text = "Type a search"; return; }
        if (_searchKey.Length == 0) { LibStatus.Text = "Search is not available"; return; }
        await OpenAsync(_searchKey, q, "Search: " + q, push: true);
    }

    void List_Text(object sender, TextCompositionEventArgs e)
    {
        if (e.Handled || Keyboard.Modifiers is ModifierKeys.Control or ModifierKeys.Alt) return;
        if (e.OriginalSource is TextBox) return;
        if (e.Text.Length != 1) return;
        char ch = e.Text[0];
        if (!char.IsLetterOrDigit(ch)) return;
        if (!JumpTo(ch)) return;
        e.Handled = true;
    }

    bool JumpTo(char ch)
    {
        if (_current == null || _current.Items.Count == 0) return false;
        var titles = _current.Items.Select(r => r.Text).ToList();
        bool skipThe = LetterJump.SkipsThe(titles);
        int from = Items.SelectedIndex;
        int at = LetterJump.Index(titles, ch, from, skipThe, _jumpLetter);
        if (at < 0 || at >= _current.Items.Count) return false;
        _jumpLetter = char.ToUpperInvariant(ch);
        var row = _current.Items[at];
        Items.SelectedItem = row;
        Items.ScrollIntoView(row);
        LoadVisibleArt();
        return true;
    }

    void List_Key(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        _ = OpenSelectionAsync();
        e.Handled = true;
    }

    void Open_Click(object sender, MouseButtonEventArgs e) => _ = OpenSelectionAsync();

    void PlayNow_Click(object sender, RoutedEventArgs e) => _ = AddSelectedAsync(playNow: true);

    void Add_Click(object sender, RoutedEventArgs e) => _ = AddSelectedAsync(playNow: false);

    async Task OpenSelectionAsync()
    {
        if (!Items.IsEnabled) return;
        if (Items.SelectedItem is not Row row) { LibStatus.Text = "Select an item"; return; }
        var item = row.Item;
        if (item.IsContainer)
        {
            string title = item.Text.Length == 0 ? "Library" : item.Text;
            await OpenAsync(item.BrowseKey, null, title, push: true);
            return;
        }
        await AddSelectedAsync(item, playNow: true);
    }

    async Task AddSelectedAsync(BrowseItem? item = null, bool playNow = false)
    {
        if (_session == null) return;
        item ??= (Items.SelectedItem as Row)?.Item;
        if (item == null) { LibStatus.Text = "Select an item"; return; }
        try
        {
            LibStatus.Text = playNow ? "Playing…" : "Adding…";
            await _session.AddBrowseItemAsync(item, playNow);
            LibStatus.Text = _session.Message.Length == 0 ? (playNow ? "Playing" : "Added") : _session.Message;
        }
        catch (Exception ex) { LibStatus.Text = ex.Message; }
    }
}
