using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Nightdeck.Core;

namespace Nightdeck;

public partial class ServiceView : UserControl
{
    readonly ServiceTrail _nav = new();
    readonly List<SavedPage> _pages = [];
    readonly List<Tile> _tiles = [];
    readonly List<Tile> _eager = [];
    readonly HashSet<string> _artBusy = new(StringComparer.Ordinal);
    PlayerSession? _session;
    ServiceEntry? _entry;
    YtmScreen? _screen;
    int _gen;
    int _artPlan;
    CancellationTokenSource? _searchCts;
    CancellationTokenSource? _artCts;
    bool _opened;
    const int ArtOutside = 48;
    const int ArtAtOnce = 4;
    Image? _headerImage;
    string _headerUrl = "";
    Image? _logo;
    string _logoUrl = "";
    readonly SemaphoreSlim _artGate = new(4);

    public ServiceView()
    {
        InitializeComponent();
        PageScroll.ScrollChanged += (_, _) => PumpArt();
        SearchBox.TextChanged += (_, _) => FitHint();
        SearchBox.IsVisibleChanged += (_, _) => FitHint();
    }

    public void Attach(PlayerSession session, ServiceEntry entry)
    {
        Detach();
        _session = session;
        _entry = entry;
        string prompt = entry.Service?.SearchPrompt ?? "";
        if (prompt.Length == 0) prompt = "Press Enter to search";
        SearchBox.ToolTip = prompt;
        SearchHint.Text = entry.Service?.SearchPrompt is { Length: > 0 } text ? text : "Search";
        AutomationProperties.SetName(SearchBox, prompt);
        session.EndpointChanged += OnEndpoint;
        session.Changed += OnChanged;
        IsVisibleChanged += OnVisible;
        Reset();
        ApplyChrome();
        MaybeHome();
    }

    public void Detach()
    {
        IsVisibleChanged -= OnVisible;
        if (_session == null) return;
        _session.EndpointChanged -= OnEndpoint;
        _session.Changed -= OnChanged;
        _session = null;
        _entry = null;
    }

    void OnVisible(object sender, DependencyPropertyChangedEventArgs e) => MaybeHome();

    void OnEndpoint(object? sender, EventArgs e)
    {
        Reset();
        ApplyChrome();
        MaybeHome();
    }

    void OnChanged(object? sender, EventArgs e) => Highlight();

    string Home => "/ui/browseMenuGroup?service=" + BluOsXml.QueryEncode(_entry?.Name ?? "");

    void MaybeHome()
    {
        if (_opened || _session == null || _entry == null || !IsVisible) return;
        if (_entry.Access != ServiceAccess.Browse && !_session.MayBrowse(_entry.Name)) return;
        _opened = true;
        _ = LoadAsync(Home);
    }

    void ApplyChrome()
    {
        SearchBox.Visibility = _entry?.HasSearch == true ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The prompt shows inside an empty search box, like a placeholder.</summary>
    void FitHint()
        => SearchHint.Visibility = SearchBox.IsVisible && SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void Reset()
    {
        _gen++;
        _opened = false;
        _nav.Reset(_entry?.Title ?? "");
        _pages.Clear();
        _screen = null;
        _tiles.Clear();
        _eager.Clear();
        Page.Children.Clear();
        BackBtn.IsEnabled = false;
        Info.Text = "";
        RenderCrumbs(_nav.Title);
    }

    async Task LoadAsync(string path)
    {
        if (_session == null || path.Length == 0) return;
        int gen = ++_gen;
        Info.Text = "Loading…";
        try
        {
            var screen = await _session.Client.GetYtmScreenAsync(path, _entry?.Service);
            if (gen != _gen) return;
            _nav.Replace(path);
            Show(screen, null);
        }
        catch (Exception ex) { Fail(gen, ex.Message); }
    }

    async Task OpenAsync(string path)
    {
        if (_session == null || path.Length == 0) return;
        string prevTitle = _nav.Title;
        int gen = ++_gen;
        Info.Text = "Loading…";
        try
        {
            var screen = await _session.Client.GetYtmScreenAsync(path, _entry?.Service);
            if (gen != _gen) return;
            int before = _nav.Count;
            _nav.Open(path, prevTitle.Length > 0 ? prevTitle : _entry?.Title ?? "Back");
            if (_nav.Count > before)
                _pages.Add(new SavedPage(_screen, PageScroll.VerticalOffset));
            Show(screen, null);
        }
        catch (Exception ex) { Fail(gen, ex.Message); }
    }

    void Fail(int gen, string message)
    {
        if (gen != _gen) return;
        Info.Text = message;
    }

    void Show(YtmScreen screen, string? title, double offset = 0)
    {
        _screen = screen;
        _tiles.Clear();
        _eager.Clear();
        Page.Children.Clear();
        _headerImage = null;
        _headerUrl = "";
        string current = title ?? "";
        if (current.Length == 0 && screen.Header != null && screen.Header.Title.Length > 0) current = screen.Header.Title;
        if (current.Length == 0 && screen.Title.Length > 0) current = screen.Title;
        if (current.Length == 0) current = _entry?.Title ?? "";
        RenderCrumbs(current);
        AddLogo(screen.Icon);
        BackBtn.IsEnabled = _nav.CanBack;
        bool tracks = screen.Tracks.Count > 0 && screen.Rows.Count == 0;
        if (offset <= 0) PageScroll.ScrollToTop();
        if (screen.Header != null) Page.Children.Add(BuildHeader(screen.Header));
        if (tracks) Page.Children.Add(BuildTrackList(screen.Tracks));
        else
        {
            bool home = !_nav.Searching && _nav.Count == 0;
            foreach (var block in BrowseLayout.Blocks(screen, home))
                Page.Children.Add(BuildBlock(block));
        }
        Highlight();
        Info.Text = screen.Notice.Length > 0 ? screen.Notice
            : tracks || screen.Rows.Count > 0 || screen.Header != null ? "" : "No results";
        Dispatcher.BeginInvoke(() =>
        {
            if (offset > 0) PageScroll.ScrollToVerticalOffset(offset);
            PumpArt();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The service logo (the screen's navigationIcon, else the icon from /Services) left of the breadcrumb.</summary>
    void AddLogo(string icon)
    {
        _logo = null;
        _logoUrl = icon.Length > 0 ? icon : _entry?.Service?.Icon ?? "";
        if (_logoUrl.Length == 0) return;
        _logo = new Image { Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Stretch = Stretch.Uniform };
        if (ArtCache.Get(Resolve(_logoUrl)) is { } logo) _logo.Source = logo;
        DockPanel.SetDock(_logo, Dock.Left);
        Crumbs.Children.Insert(0, _logo);
    }

    void RenderCrumbs(string current)
    {
        _nav.Title = current;
        Crumbs.Children.Clear();
        var parts = new List<(string Label, int Jump)>();
        if (_nav.Count == 0 && !_nav.Searching)
            parts.Add((current, -1));
        else
        {
            if (_nav.Count == 0) parts.Add((_entry?.Title ?? current, -1));
            for (int i = 0; i < _nav.Count; i++) parts.Add((_nav[i].Title, i));
            parts.Add((current, -2));
        }
        var names = new List<string>(parts.Count);
        var block = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var muted = (Brush)FindResource("MutedBrush");
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0) block.Inlines.Add(new Run(" › ") { Foreground = muted });
            bool last = i == parts.Count - 1;
            if (last) block.Inlines.Add(new Run(parts[i].Label) { FontWeight = FontWeights.SemiBold });
            else block.Inlines.Add(CrumbLink(parts[i].Label, parts[i].Jump, muted));
            names.Add(parts[i].Label);
        }
        Crumbs.Children.Add(block);
        string joined = string.Join(" › ", names);
        AutomationProperties.SetName(Crumbs, joined);
        AutomationProperties.SetName(block, joined);
    }

    Hyperlink CrumbLink(string text, int jump, Brush muted)
    {
        var link = new Hyperlink(new Run(text)) { TextDecorations = null, Foreground = muted };
        int target = jump;
        link.Click += (_, _) => Jump(target);
        return link;
    }

    void Jump(int index)
    {
        if (index < 0)
        {
            _pages.Clear();
            _nav.Home();
            _ = LoadAsync(Home);
            return;
        }
        if (!_nav.TryRestore(index, out var frame)) return;
        SavedPage saved = default;
        bool have = index < _pages.Count;
        if (have) saved = _pages[index];
        if (index < _pages.Count) _pages.RemoveRange(index, _pages.Count - index);
        if (have && saved.Screen != null)
        {
            _gen++;
            Show(saved.Screen, null, saved.Offset);
            return;
        }
        _ = LoadAsync(frame.Path);
    }

    const double TileArt = 120;
    const double RowArt = 40;

    UIElement BuildHeader(YtmHeader header)
    {
        const double side = 116;
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var image = new Image { Width = side, Height = side, Stretch = Stretch.UniformToFill };
        var frame = new Border
        {
            Width = side,
            Height = side,
            Margin = new Thickness(0, 0, 16, 0),
            Clip = new RectangleGeometry(new Rect(0, 0, side, side), 6, 6),
            Child = image,
        };
        frame.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
        _headerImage = image;
        _headerUrl = header.Image;
        if (ArtCache.Get(Resolve(_headerUrl)) is { } cover) image.Source = cover;
        grid.Children.Add(frame);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(stack, 1);
        stack.Children.Add(new TextBlock { Text = header.Title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxHeight = 56, TextTrimming = TextTrimming.CharacterEllipsis });
        if (header.SubTitle.Length > 0)
            stack.Children.Add(Muted(header.SubTitle, new Thickness(0, 3, 0, 0)));
        if (header.SubSubTitle.Length > 0)
        {
            var sub = Muted(header.SubSubTitle, new Thickness(0, 1, 0, 0));
            sub.FontSize = 12;
            stack.Children.Add(sub);
        }
        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var button in header.Buttons)
        {
            string uri = button.Uri;
            var ui = new Button
            {
                Content = button.Text,
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(14, 5, 14, 5),
                ToolTip = button.Text,
            };
            if (buttons.Children.Count == 0) ui.SetResourceReference(BorderBrushProperty, "AccentBrush");
            AutomationProperties.SetName(ui, button.Text);
            ui.Click += (_, _) => { if (uri.Length > 0) _ = PlayAsync(uri); };
            buttons.Children.Add(ui);
        }
        stack.Children.Add(buttons);
        grid.Children.Add(stack);
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.SizeChanged += (_, e) =>
        {
            // Narrow pane: put the text under the cover instead of squeezing it.
            bool narrow = e.NewSize.Width < 380;
            Grid.SetRow(stack, narrow ? 1 : 0);
            Grid.SetColumn(stack, narrow ? 0 : 1);
            Grid.SetColumnSpan(stack, narrow ? 2 : 1);
            frame.Margin = narrow ? new Thickness(0, 0, 0, 10) : new Thickness(0, 0, 16, 0);
        };
        return grid;
    }

    UIElement BuildBlock(BrowseBlock block)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        bool shelf = block.Kind == BrowseBlockKind.Carousel;
        var scroller = shelf ? NewShelf() : null;
        if (block.Title.Length > 0 || block.ViewAllUri.Length > 0 || shelf)
            panel.Children.Add(SectionHead(block, scroller));
        Panel host;
        Func<Tile, UIElement> make;
        switch (block.Kind)
        {
            case BrowseBlockKind.Carousel:
                host = new StackPanel { Orientation = Orientation.Horizontal };
                make = BuildTile;
                scroller!.Content = host;
                panel.Children.Add(scroller);
                break;
            default:
                host = new StackPanel();
                make = BuildRow;
                panel.Children.Add(host);
                break;
        }
        foreach (var entry in block.Items)
            host.Children.Add(make(Take(entry, eager: true)));
        if (block.NextUri.Length > 0)
        {
            var more = MoreButton(block.NextUri, host, make);
            if (shelf) host.Children.Add(more);
            else panel.Children.Add(more);
        }
        return panel;
    }

    const int TrackChunk = 150;

    /// <summary>An album, playlist or search page: one row per track. Long lists are added in chunks.</summary>
    UIElement BuildTrackList(List<YtmEntry> entries)
    {
        var host = new StackPanel();
        AddTrackRows(host, entries, 0);
        return host;
    }

    void AddTrackRows(StackPanel host, List<YtmEntry> entries, int from)
    {
        int end = Math.Min(entries.Count, from + TrackChunk);
        for (int i = from; i < end; i++)
            host.Children.Add(BuildRow(Take(entries[i], eager: true)));
        if (end < entries.Count)
        {
            var more = new Button { Content = "Show more (" + (entries.Count - end) + ")", Margin = new Thickness(4, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            more.Click += (_, _) =>
            {
                host.Children.Remove(more);
                AddTrackRows(host, entries, end);
                Highlight();
                _ = Dispatcher.BeginInvoke(PumpArt, DispatcherPriority.Loaded);
            };
            host.Children.Add(more);
        }
    }

    /// <summary>A horizontal shelf. The wheel scrolls the page (Shift scrolls the shelf); the arrows scroll the shelf.</summary>
    ScrollViewer NewShelf()
    {
        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        scroller.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            if (Keyboard.Modifiers == ModifierKeys.Shift)
            {
                scroller.ScrollToHorizontalOffset(scroller.HorizontalOffset - e.Delta);
                return;
            }
            PageScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = scroller });
        };
        return scroller;
    }

    Button ArrowButton(string glyph, string name)
    {
        var button = new Button
        {
            Content = glyph,
            Style = (Style)FindResource("IconButton"),
            Width = 28,
            Height = 24,
            FontSize = 11,
            Margin = new Thickness(2, 0, 0, 0),
            ToolTip = name,
        };
        AutomationProperties.SetName(button, name);
        return button;
    }

    DockPanel SectionHead(BrowseBlock block, ScrollViewer? shelf)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 4, 0, 8), LastChildFill = true };
        if (shelf != null)
        {
            var next = ArrowButton("\uE76C", "Scroll right");
            var prev = ArrowButton("\uE76B", "Scroll left");
            next.Click += (_, _) => shelf.ScrollToHorizontalOffset(shelf.HorizontalOffset + Math.Max(120, shelf.ViewportWidth * 0.8));
            prev.Click += (_, _) => shelf.ScrollToHorizontalOffset(shelf.HorizontalOffset - Math.Max(120, shelf.ViewportWidth * 0.8));
            shelf.ScrollChanged += (_, _) =>
            {
                var show = shelf.ScrollableWidth > 1 ? Visibility.Visible : Visibility.Collapsed;
                prev.Visibility = next.Visibility = show;
                prev.IsEnabled = shelf.HorizontalOffset > 1;
                next.IsEnabled = shelf.HorizontalOffset < shelf.ScrollableWidth - 1;
            };
            prev.Visibility = next.Visibility = Visibility.Collapsed;
            DockPanel.SetDock(next, Dock.Right);
            DockPanel.SetDock(prev, Dock.Right);
            dock.Children.Add(next);
            dock.Children.Add(prev);
        }
        if (block.ViewAllUri.Length > 0)
        {
            string uri = block.ViewAllUri;
            string text = block.ViewAllText.Length > 0 ? block.ViewAllText : "View all";
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            label.Children.Add(new TextBlock { Text = "\uE76C", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 9, Margin = new Thickness(4, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            var link = new Button
            {
                Content = label,
                ToolTip = text,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(8, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            link.SetResourceReference(ForegroundProperty, "AccentBrush");
            AutomationProperties.SetName(link, text + " " + block.Title);
            DockPanel.SetDock(link, Dock.Right);
            link.Click += (_, _) => _ = OpenAsync(uri);
            dock.Children.Add(link);
        }
        dock.Children.Add(new TextBlock
        {
            Text = block.Title,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return dock;
    }

    /// <summary>Follows a row's nextLink and appends the items of the bare list it answers.</summary>
    Button MoreButton(string nextUri, Panel host, Func<Tile, UIElement> make)
    {
        var button = new Button
        {
            Content = "More",
            Padding = new Thickness(14, 4, 14, 4),
            Margin = new Thickness(4, 4, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left,
            Tag = nextUri,
        };
        AutomationProperties.SetName(button, "More");
        button.Click += async (_, _) =>
        {
            if (_session == null || button.Tag is not string uri || uri.Length == 0) return;
            int gen = _gen;
            button.IsEnabled = false;
            try
            {
                var page = await _session.Client.GetYtmScreenAsync(uri, _entry?.Service);
                if (gen != _gen) return;
                var row = page.Rows.Count > 0 ? page.Rows[0] : null;
                int at = host.Children.IndexOf(button);
                if (at < 0) at = host.Children.Count;
                if (row != null)
                    foreach (var entry in row.Items)
                        host.Children.Insert(at++, make(Take(entry, eager: true)));
                button.Tag = row?.NextUri ?? "";
                if (((string)button.Tag).Length == 0)
                {
                    if (button.Parent is Panel owner) owner.Children.Remove(button);
                }
                _ = Dispatcher.BeginInvoke(PumpArt, DispatcherPriority.Loaded);
            }
            catch (Exception ex) { Fail(gen, ex.Message); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    /// <summary>Square or round artwork. The Border background shows until the image arrives.</summary>
    Border ArtFrame(Tile tile, double size, bool circle, double radius)
    {
        double r = circle ? size / 2 : radius;
        var frame = new Border { Width = size, Height = size, Clip = new RectangleGeometry(new Rect(0, 0, size, size), r, r) };
        frame.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
        if (tile.HasArt)
        {
            var image = new Image { Stretch = Stretch.UniformToFill };
            image.SetBinding(Image.SourceProperty, new Binding(nameof(Tile.Art)) { Source = tile });
            frame.Child = image;
        }
        else
        {
            var glyph = new TextBlock
            {
                Text = circle ? "\uE77B" : "\uE8D6",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = size / 3,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            glyph.SetResourceReference(ForegroundProperty, "MutedBrush");
            frame.Child = glyph;
        }
        tile.Host = frame;
        return frame;
    }

    Button PlayBadge(Tile tile, double size)
    {
        var play = new Button
        {
            Content = "\uE768",
            Style = (Style)FindResource("IconButton"),
            Width = size,
            Height = size,
            FontSize = 12,
            Margin = new Thickness(0),
            Tag = tile,
            ToolTip = "Play",
        };
        play.SetResourceReference(BackgroundProperty, "BgBrush");
        play.SetResourceReference(ForegroundProperty, "AccentBrush");
        AutomationProperties.SetName(play, "Play " + tile.Title);
        play.Click += CardPlay_Click;
        return play;
    }

    /// <summary>A cover tile. Artwork, title, subtitle. The play badge shows on hover or keyboard focus.</summary>
    Button BuildTile(Tile tile)
    {
        var button = new Button
        {
            Width = TileArt + 12,
            Margin = new Thickness(0, 0, 4, 0),
            Padding = new Thickness(6),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
            Tag = tile,
        };
        AutomationProperties.SetName(button, tile.Title);
        var stack = new StackPanel { Width = TileArt };
        var art = new Grid { Width = TileArt, Height = TileArt, HorizontalAlignment = HorizontalAlignment.Left };
        art.Children.Add(ArtFrame(tile, TileArt, tile.Circle, 6));
        var mark = new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6), FontWeight = FontWeights.SemiBold };
        mark.SetResourceReference(ForegroundProperty, "AccentBrush");
        mark.SetBinding(TextBlock.TextProperty, new Binding(nameof(Tile.Mark)) { Source = tile });
        art.Children.Add(mark);
        if (tile.CanPlay && tile.BrowseUri.Length > 0)
        {
            var play = PlayBadge(tile, 30);
            play.HorizontalAlignment = HorizontalAlignment.Right;
            play.VerticalAlignment = VerticalAlignment.Bottom;
            play.Margin = new Thickness(0, 0, 6, 6);
            play.Opacity = 0;
            art.MouseEnter += (_, _) => play.Opacity = 1;
            art.MouseLeave += (_, _) => play.Opacity = play.IsKeyboardFocused ? 1 : 0;
            play.GotKeyboardFocus += (_, _) => play.Opacity = 1;
            play.LostKeyboardFocus += (_, _) => play.Opacity = art.IsMouseOver ? 1 : 0;
            art.Children.Add(play);
        }
        stack.Children.Add(art);
        var title = new TextBlock
        {
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 8, 0, 0),
            TextAlignment = tile.Circle ? TextAlignment.Center : TextAlignment.Left,
            ToolTip = tile.Title,
        };
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(Tile.Title)) { Source = tile });
        stack.Children.Add(title);
        if (tile.Line.Length > 0)
        {
            var line = Muted(tile.Line, new Thickness(0, 1, 0, 0));
            line.FontSize = 12;
            line.TextAlignment = tile.Circle ? TextAlignment.Center : TextAlignment.Left;
            stack.Children.Add(line);
        }
        button.Content = stack;
        button.Click += (_, _) => Use(tile);
        return button;
    }

    /// <summary>A list row: thumbnail (or a glyph), title, subtitle, duration, play badge.</summary>
    Button BuildRow(Tile tile)
    {
        var button = new Button
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 4, 6, 4),
            Margin = new Thickness(0),
            Tag = tile,
        };
        AutomationProperties.SetName(button, tile.Title);
        var dock = new DockPanel();
        FrameworkElement lead;
        if (tile.HasArt) lead = ArtFrame(tile, RowArt, tile.Circle, 4);
        else if (tile.TrackNo.Length > 0)
        {
            var number = new TextBlock { Text = tile.TrackNo, Width = 28, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 0) };
            number.SetResourceReference(ForegroundProperty, "MutedBrush");
            lead = number;
        }
        else
        {
            var glyph = new TextBlock
            {
                Text = BrowseLayout.ShortcutGlyph(tile.Entry),
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 16,
                Width = 22,
                VerticalAlignment = VerticalAlignment.Center,
            };
            glyph.SetResourceReference(ForegroundProperty, "MutedBrush");
            lead = glyph;
        }
        lead.Margin = new Thickness(0, 0, 10, 0);
        lead.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(lead, Dock.Left);
        dock.Children.Add(lead);
        bool link = tile.BrowseUri.Length > 0;
        if (link && tile.CanPlay)
        {
            var play = PlayBadge(tile, 28);
            play.VerticalAlignment = VerticalAlignment.Center;
            play.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(play, Dock.Right);
            dock.Children.Add(play);
        }
        if (link || tile.Duration.Length > 0)
        {
            var right = new TextBlock
            {
                Text = tile.Duration.Length > 0 ? tile.Duration : "\uE76C",
                FontFamily = new FontFamily(tile.Duration.Length > 0 ? "Segoe UI" : "Segoe MDL2 Assets"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 2, 0),
            };
            right.SetResourceReference(ForegroundProperty, "MutedBrush");
            DockPanel.SetDock(right, Dock.Right);
            dock.Children.Add(right);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var head = new DockPanel();
        var mark = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        mark.SetResourceReference(ForegroundProperty, "AccentBrush");
        mark.SetBinding(TextBlock.TextProperty, new Binding(nameof(Tile.Mark)) { Source = tile });
        DockPanel.SetDock(mark, Dock.Left);
        head.Children.Add(mark);
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(Tile.Title)) { Source = tile });
        head.Children.Add(title);
        text.Children.Add(head);
        if (tile.Line.Length > 0)
        {
            var line = Muted(tile.Line, new Thickness(0, 1, 0, 0));
            line.FontSize = 12;
            text.Children.Add(line);
        }
        dock.Children.Add(text);
        button.Content = dock;
        button.Click += (_, _) => Use(tile);
        return button;
    }

    Tile Take(YtmEntry entry, bool eager)
    {
        var tile = new Tile(entry);
        if (ArtCache.Get(Resolve(tile.ImageUrl)) is { } art) tile.Art = art;
        _tiles.Add(tile);
        if (eager) _eager.Add(tile);
        return tile;
    }

    List<Tile> ToTiles(List<YtmEntry> entries, bool eager)
    {
        var tiles = new List<Tile>(entries.Count);
        foreach (var entry in entries) tiles.Add(Take(entry, eager));
        return tiles;
    }

    void Highlight()
    {
        if (_session == null) return;
        string file = _session.Status.File;
        string song = _session.Status.SongId;
        foreach (var tile in _tiles)
        {
            bool on = tile.Match.Length > 0 && (tile.Match == file || tile.Match == song);
            tile.Mark = on ? "\u25B6" : "";
        }
    }

    void CardPlay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: Tile tile } && tile.PlayUri.Length > 0)
            _ = PlayAsync(tile.PlayUri);
        e.Handled = true;
    }

    void Use(Tile tile)
    {
        if (tile.BrowseUri.Length > 0) _ = OpenAsync(tile.BrowseUri);
        else if (tile.PlayUri.Length > 0) _ = PlayAsync(tile.PlayUri);
    }

    /// <summary>
    /// A filter chip is a player-link with refreshScreen: GET it with the service context. A screen in the reply is shown;
    /// an empty reply means the player took the filter, so the current page is requested again with the same context.
    /// </summary>
    async Task PlayAsync(string path)
    {
        if (_session == null || path.Length == 0) return;
        int gen = _gen;
        bool ok = await _session.PlayPathAsync(BluOsXml.PlaybackPath(path), _entry?.Name ?? "");
        if (gen != _gen) return;
        Info.Text = ok ? "Playing" : _session.Message;
    }

    void Back_Click(object sender, RoutedEventArgs e)
    {
        var back = _nav.Back();
        if (back.Action == ServiceTrail.Action.LeaveSearch)
        {
            _ = LoadAsync(back.Frame.Path.Length > 0 ? back.Frame.Path : Home);
            return;
        }
        if (back.Action != ServiceTrail.Action.Restore) return;
        SavedPage saved = default;
        bool have = _pages.Count > 0;
        if (have)
        {
            saved = _pages[^1];
            _pages.RemoveAt(_pages.Count - 1);
        }
        if (have && saved.Screen != null)
        {
            _gen++;
            Show(saved.Screen, null, saved.Offset);
            return;
        }
        _ = LoadAsync(back.Frame.Path);
    }

    void Search_Key(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _ = SearchAsync();
    }

    async Task SearchAsync()
    {
        if (_session == null || _entry?.Service == null || !_entry.HasSearch) return;
        string expr = SearchBox.Text.Trim();
        if (expr.Length == 0) return;
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        int gen = ++_gen;
        Info.Text = "Searching…";
        _nav.ShowSearch("Search");
        BackBtn.IsEnabled = _nav.CanBack;
        Page.Children.Clear();
        RenderCrumbs("Search");
        try
        {
            var screen = await _session.Client.SearchServiceAsync(_entry.Service, expr, cts.Token);
            if (gen != _gen) return;
            Show(screen, "Search");
        }
        catch (OperationCanceledException) { if (gen == _gen) Info.Text = ""; }
        catch (Exception ex) { Fail(gen, ex.Message); }
    }

    void PumpArt()
    {
        int gen = _gen;
        _artCts?.Cancel();
        _artCts = new CancellationTokenSource();
        int plan = ++_artPlan;
        if (_headerImage != null && _headerUrl.Length > 0)
            _ = LoadArt(_headerUrl, gen, plan, CancellationToken.None, 240, bmp => { if (_headerImage != null) _headerImage.Source = bmp; });
        if (_logo != null && _logoUrl.Length > 0)
            _ = LoadArt(_logoUrl, gen, plan, CancellationToken.None, 48, bmp => { if (_logo != null) _logo.Source = bmp; });
        int first = -1, last = -1;
        for (int i = 0; i < _eager.Count; i++)
        {
            if (!InViewport(_eager[i])) continue;
            if (first < 0) first = i;
            last = i;
        }
        if (first < 0) return;
        var order = ArtLoadOrder.Indices(_eager.Count, first, last, ArtOutside);
        foreach (int i in order)
        {
            var tile = _eager[i];
            if (tile.Art != null || tile.ImageUrl.Length == 0) continue;
            if (ArtCache.Get(Resolve(tile.ImageUrl)) is { } cached) tile.Art = cached;
        }
        _ = PumpTiles(gen, plan, order, _artCts.Token);
    }

    async Task PumpTiles(int gen, int plan, int[] order, CancellationToken ct)
    {
        var inflight = new List<Task>(ArtAtOnce);
        foreach (int i in order)
        {
            if (gen != _gen || plan != _artPlan || ct.IsCancellationRequested) break;
            if (i >= _eager.Count) continue;
            var tile = _eager[i];
            if (tile.Art != null || tile.ImageUrl.Length == 0) continue;
            if (ArtCache.Get(Resolve(tile.ImageUrl)) is { } cached) { tile.Art = cached; continue; }
            inflight.Add(LoadTile(tile, gen, plan, ct));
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

    /// <summary>True when the tile intersects the page viewport.</summary>
    bool InViewport(Tile tile)
    {
        if (tile.Host is not { IsVisible: true, ActualWidth: > 0 } host) return false;
        try
        {
            var r = host.TransformToAncestor(PageScroll).TransformBounds(new Rect(0, 0, host.ActualWidth, host.ActualHeight));
            return r.Right > 0 && r.Left < PageScroll.ViewportWidth && r.Bottom > 0 && r.Top < PageScroll.ViewportHeight;
        }
        catch (InvalidOperationException) { return false; }
    }

    Task LoadTile(Tile tile, int gen, int plan, CancellationToken ct)
        => LoadArt(tile.ImageUrl, gen, plan, ct, tile.Large ? 240 : 160, bmp =>
        {
            string url = Resolve(tile.ImageUrl);
            foreach (var item in _tiles)
                if (Resolve(item.ImageUrl) == url) item.Art = bmp;
        });

    /// <summary>Cached, at most four fetches at a time, dropped when the screen or scroll plan changed.</summary>
    async Task LoadArt(string raw, int gen, int plan, CancellationToken ct, int width, Action<BitmapImage> apply)
    {
        string url = Resolve(raw);
        if (url.Length == 0) return;
        if (ArtCache.Get(url) is { } cached) { apply(cached); return; }
        if (!_artBusy.Add(url)) return;
        try
        {
            await _artGate.WaitAsync(ct);
            try
            {
                if (gen != _gen || plan != _artPlan) return;
                if (ArtCache.Get(url) is { } ready) { apply(ready); return; }
                var bytes = await Fetch(url, ct);
                if (gen != _gen || plan != _artPlan || bytes == null) return;
                var bmp = ArtImage.Decode(bytes, width);
                if (bmp == null) return;
                ArtCache.Put(url, bmp);
                apply(bmp);
            }
            finally { _artGate.Release(); }
        }
        catch { /* art is optional */ }
        finally { _artBusy.Remove(url); }
    }

    Task<byte[]?> Fetch(string url, CancellationToken ct = default)
    {
        if (_session == null) return Task.FromResult<byte[]?>(null);
        return _session.Client.GetBytesAsync(url, 700_000, ct);
    }

    string Resolve(string image)
    {
        if (image.Length == 0 || _session == null) return "";
        return ArtworkUrl.Resolve(_session.Client.Host, _session.Client.Port, image);
    }

    TextBlock Muted(string text, Thickness margin)
    {
        var block = new TextBlock { Text = text, Margin = margin, TextTrimming = TextTrimming.CharacterEllipsis };
        block.SetResourceReference(ForegroundProperty, "MutedBrush");
        return block;
    }

    readonly record struct SavedPage(YtmScreen? Screen, double Offset);

    sealed class Tile : INotifyPropertyChanged
    {
        BitmapImage? _art;
        string _mark = "";

        public Tile(YtmEntry entry)
        {
            Entry = entry;
            Title = entry.Title.Length > 0 ? entry.Title : "—";
            Artist = entry.SubTitle.Length > 0 ? entry.SubTitle : entry.SubSubTitle;
            Line = Artist;
            ImageUrl = entry.Image;
            PlayUri = entry.PlayUri;
            BrowseUri = entry.BrowseUri;
            Match = entry.MatchValue;
            Large = entry.Large;
            Duration = entry.Duration;
            TrackNo = entry.Track;
        }

        public YtmEntry Entry { get; }
        public string Title { get; }
        public string Artist { get; }
        public string Line { get; }
        public string ImageUrl { get; }
        public string PlayUri { get; }
        public string BrowseUri { get; }
        public string Match { get; }
        public bool Large { get; }
        public string Duration { get; }
        public string TrackNo { get; }
        public bool Circle => Entry.Circle;
        public FrameworkElement? Host { get; set; }
        public bool HasArt => ImageUrl.Length > 0;
        public bool CanPlay => PlayUri.Length > 0;
        public BitmapImage? Art
        {
            get => _art;
            set { if (ReferenceEquals(_art, value)) return; _art = value; Notify(nameof(Art)); }
        }
        public string Mark
        {
            get => _mark;
            set
            {
                if (_mark == value) return;
                _mark = value;
                Notify(nameof(Mark));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
