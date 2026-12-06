using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Nightdeck.Core;

namespace Nightdeck;

public partial class StreamingView : UserControl
{
    readonly List<Row> _rows = [];
    readonly HashSet<string> _busy = new(StringComparer.Ordinal);
    PlayerSession? _session;
    string _sig = "";
    string _prefer = "";
    string _attached = "";
    int _iconGen;
    int _signIn;
    bool _filling;

    public StreamingView()
    {
        InitializeComponent();
        Services.ItemContainerGenerator.StatusChanged += (_, _) => NameRows();
    }

    public void Attach(PlayerSession session)
    {
        _session = session;
        session.Changed += (_, _) => Sync();
        session.EndpointChanged += (_, _) => Sync();
        Sync();
    }

    public void Sync(string open = "")
    {
        if (_session == null) return;
        if (open.Length > 0) _prefer = open;
        var entries = new List<ServiceEntry>(_session.Nav);
        string sig = Sig(entries);
        if (sig != _sig)
        {
            _sig = sig;
            Fill(entries);
        }
        else if (open.Length > 0)
            ApplySelection();
        else if (SignInPane.Visibility == Visibility.Visible)
            RefreshSignIn();
    }

    static string Sig(List<ServiceEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (var entry in entries)
            sb.Append(entry.Key).Append('\u001f').Append(entry.Title).Append('\u001f')
                .Append(entry.HasSearch ? '1' : '0').Append('\u001f').Append((int)entry.Access).Append('\u001e');
        return sb.ToString();
    }

    void Fill(List<ServiceEntry> entries)
    {
        int gen = ++_iconGen;
        _rows.Clear();
        foreach (var entry in entries)
        {
            var row = new Row(entry);
            if (ArtCache.Get(Resolve(row.IconUrl)) is { } icon) row.Icon = icon;
            _rows.Add(row);
        }
        _filling = true;
        Services.ItemsSource = null;
        Services.ItemsSource = _rows;
        _filling = false;
        _attached = "";
        if (_rows.Count == 0)
        {
            HidePanes();
            Hint.Visibility = Visibility.Visible;
            return;
        }
        Hint.Visibility = Visibility.Collapsed;
        ApplySelection();
        foreach (var row in _rows) _ = LoadIcon(row, gen);
    }

    void ApplySelection()
    {
        Row? row = null;
        foreach (var item in _rows)
            if (item.Key == _prefer) { row = item; break; }
        if (row == null)
        {
            foreach (var item in _rows)
                if (item.Entry.Access != ServiceAccess.SignIn) { row = item; break; }
        }
        if (row == null && _rows.Count > 0) row = _rows[0];
        _filling = true;
        Services.SelectedItem = row;
        _filling = false;
        if (row == null) return;
        _prefer = row.Key;
        Show(row, startSignIn: false);
    }

    void Services_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || Services.SelectedItem is not Row row) return;
        _prefer = row.Key;
        Show(row, startSignIn: row.Entry.Access == ServiceAccess.SignIn);
    }

    void Services_Click(object sender, MouseButtonEventArgs e)
    {
        if (_session == null || Services.SelectedItem is not Row row) return;
        if (row.Entry.Access == ServiceAccess.SignIn && !_session.YtmWaiting)
            _ = StartSignIn();
    }

    void HidePanes()
    {
        Browser.Visibility = Visibility.Collapsed;
        SignInPane.Visibility = Visibility.Collapsed;
        UnverifiedPane.Visibility = Visibility.Collapsed;
        ConnectPane.Visibility = Visibility.Collapsed;
        Hint.Visibility = Visibility.Collapsed;
    }

    void Show(Row row, bool startSignIn)
    {
        HidePanes();
        if (row.Entry.Access == ServiceAccess.SignIn)
        {
            _attached = "";
            SignInPane.Visibility = Visibility.Visible;
            RefreshSignIn();
            if (startSignIn) _ = StartSignIn();
            return;
        }
        if (row.Entry.Access == ServiceAccess.Connect)
        {
            _attached = "";
            ConnectPane.Text = "Play from the Spotify app. BluOS can receive Spotify Connect, but Nightdeck cannot browse Spotify.";
            ConnectPane.Visibility = Visibility.Visible;
            return;
        }
        if (row.Entry.Access == ServiceAccess.Unverified && _session?.MayBrowse(row.Entry.Name) != true)
        {
            _attached = "";
            UnverifiedText.Text = "Nightdeck can't tell if " + row.Entry.Title + " is signed in on the player.";
            UnverifiedSignIn.Content = "Sign in to " + row.Entry.Title;
            AutomationProperties.SetName(UnverifiedSignIn, "Sign in to " + row.Entry.Title);
            AutomationProperties.SetName(UnverifiedBrowse, "Browse " + row.Entry.Title + " anyway");
            UnverifiedPane.Visibility = Visibility.Visible;
            return;
        }
        Browser.Visibility = Visibility.Visible;
        if (_attached == row.Key || _session == null) return;
        _attached = row.Key;
        Browser.Attach(_session, row.Entry);
    }

    void UnverifiedSignIn_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || Services.SelectedItem is not Row row) return;
        try
        {
            ServiceBrowser.Open(ServiceSignIn.CredentialsUrl(_session.Client.Host, _session.CredentialsPort, row.Entry.Name));
        }
        catch (Exception ex) { UnverifiedText.Text = ex.Message; }
    }

    void UnverifiedBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || Services.SelectedItem is not Row row) return;
        _session.AllowBrowse(row.Entry.Name);
        _attached = "";
        Show(row, startSignIn: false);
    }

    void RefreshSignIn()
    {
        if (_session == null) return;
        bool waiting = _session.YtmWaiting;
        SignInBtn.Visibility = waiting ? Visibility.Collapsed : Visibility.Visible;
        SignInBtn.IsEnabled = !waiting && _session.Client.Host.Length > 0;
        SignInCancel.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        string msg = _session.YtmWaitMessage;
        SignInText.Text = msg.Length > 0
            ? msg
            : "Sign-in happens in your browser. Nightdeck does not see the Google account.";
    }

    async Task StartSignIn()
    {
        if (_session == null || _session.YtmWaiting || _session.YoutubeMusic) return;
        if (Interlocked.CompareExchange(ref _signIn, 1, 0) != 0) return;
        SignInBtn.IsEnabled = false;
        try { await YtmLogin.Start(_session, signOut: false); }
        catch (Exception ex)
        {
            SignInText.Text = ex.Message;
            SignInBtn.IsEnabled = _session.Client.Host.Length > 0 && !_session.YtmWaiting;
        }
        finally { Interlocked.Exchange(ref _signIn, 0); }
    }

    void SignIn_Click(object sender, RoutedEventArgs e) => _ = StartSignIn();

    void Cancel_Click(object sender, RoutedEventArgs e) => _session?.CancelYtmWait();

    void NameRows()
    {
        if (Services.ItemContainerGenerator.Status != System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated) return;
        for (int i = 0; i < _rows.Count; i++)
        {
            if (Services.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem item)
                AutomationProperties.SetName(item, _rows[i].Title);
        }
    }

    async Task LoadIcon(Row row, int gen)
    {
        string path = row.IconUrl;
        if (path.Length == 0 || _session == null) return;
        string url = Resolve(path);
        if (ArtCache.Get(url) is { } cached) { row.Icon = cached; return; }
        if (!_busy.Add(url)) return;
        try
        {
            var bytes = await _session.Client.GetBytesAsync(url, 200_000);
            if (gen != _iconGen || bytes == null) return;
            var bmp = ArtImage.Decode(bytes, 32);
            if (bmp == null) return;
            ArtCache.Put(url, bmp);
            foreach (var item in _rows)
                if (Resolve(item.IconUrl) == url) item.Icon = bmp;
        }
        catch { /* the glyph stays */ }
        finally { _busy.Remove(url); }
    }

    string Resolve(string image)
    {
        if (image.Length == 0 || _session == null) return "";
        return ArtworkUrl.Resolve(_session.Client.Host, _session.Client.Port, image);
    }

    sealed class Row : INotifyPropertyChanged
    {
        BitmapImage? _icon;

        public Row(ServiceEntry entry)
        {
            Entry = entry;
            Key = entry.Key;
            Title = entry.Title;
            Hint = entry.Hint;
            Glyph = entry.Glyph;
            IconUrl = entry.Service?.Icon ?? "";
            Subtle = entry.Access == ServiceAccess.SignIn;
        }

        public ServiceEntry Entry { get; }
        public string Key { get; }
        public string Title { get; }
        public string Hint { get; }
        public string Glyph { get; }
        public string IconUrl { get; }
        public bool Subtle { get; }
        public BitmapImage? Icon
        {
            get => _icon;
            set { if (ReferenceEquals(_icon, value)) return; _icon = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public override string ToString() => Title;
    }
}
