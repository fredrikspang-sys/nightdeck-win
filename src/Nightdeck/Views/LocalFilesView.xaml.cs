using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Nightdeck.Core;

namespace Nightdeck;

public partial class LocalFilesView : UserControl
{
    public const string AudioFilter =
        "Audio files|*.mp3;*.flac;*.m4a;*.aac;*.alac;*.wav;*.aif;*.aiff;*.aifc;*.ogg;*.oga|All files|*.*";

    readonly List<Row> _rows = [];
    PlayerSession? _session;
    int _ver = -1;
    readonly Dictionary<string, string> _durations = new(StringComparer.OrdinalIgnoreCase);

    public LocalFilesView() => InitializeComponent();

    public void Attach(PlayerSession session)
    {
        _session = session;
        session.Changed += (_, _) => Render();
        Render();
    }

    public static void PromptAndAdd(Window? owner, PlayerSession session)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add local audio files",
            Filter = AudioFilter,
            Multiselect = true,
            CheckFileExists = true,
        };
        bool? ok = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (ok == true && dialog.FileNames.Length > 0)
            session.AddLocalFiles(dialog.FileNames);
    }

    sealed class Row : INotifyPropertyChanged
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = "";
        public string Path { get; init; } = "";
        string _duration = "";
        public string Duration
        {
            get => _duration;
            set
            {
                if (_duration == value) return;
                _duration = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Duration)));
            }
        }
        bool _current;
        public bool Current
        {
            get => _current;
            set
            {
                if (_current == value) return;
                _current = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Current)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    void Render()
    {
        if (_session == null) return;
        var q = _session.LocalQueue;
        Guid? highlighted = q.Highlighted;
        if (q.Version != _ver)
        {
            _ver = q.Version;
            var selected = new HashSet<Guid>();
            foreach (var item in Files.SelectedItems)
                if (item is Row r) selected.Add(r.Id);

            _rows.Clear();
            foreach (var item in q.Items)
                _rows.Add(new Row { Id = item.Id, Name = item.DisplayName, Path = item.Path, Current = item.Id == highlighted });

            Files.ItemsSource = null;
            Files.ItemsSource = _rows;
            foreach (var row in _rows)
                if (selected.Contains(row.Id)) Files.SelectedItems.Add(row);
            _ = LoadDurationsAsync(_rows.ToList());
        }
        else
        {
            foreach (var row in _rows) row.Current = row.Id == highlighted;
        }
        Empty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearBtn.IsEnabled = _rows.Count > 0;
        LStatus.Text = _rows.Count == 0 ? "" : _rows.Count == 1 ? "1 local file" : _rows.Count + " local files";
    }

    /// <summary>Fills in durations off the UI thread; rows already read are served from the cache.</summary>
    async Task LoadDurationsAsync(List<Row> rows)
    {
        var missing = new List<Row>();
        foreach (var row in rows)
        {
            if (_durations.TryGetValue(row.Path, out var known)) row.Duration = known;
            else missing.Add(row);
        }
        if (missing.Count == 0) return;
        var read = await Task.Run(() => missing.Select(r => (Row: r, Text: AudioDuration.Read(r.Path))).ToList());
        foreach (var (row, text) in read)
        {
            _durations[row.Path] = text;
            row.Duration = text;
        }
    }

    Row? Selected() => Files.SelectedItem as Row;
    void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        PromptAndAdd(Window.GetWindow(this), _session);
    }

    void List_Key(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Play_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            Remove_Click(sender, e);
            e.Handled = true;
        }
    }

    void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        if (Selected() is not Row row) { LStatus.Text = "Select a track"; return; }
        _ = _session.PlayLocalAsync(row.Id);
    }

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null) return;
        var ids = new List<Guid>();
        foreach (var item in Files.SelectedItems)
            if (item is Row r) ids.Add(r.Id);
        if (ids.Count == 0) { LStatus.Text = "Select a track"; return; }
        _session.RemoveLocalFiles(ids);
    }

    void Up_Click(object sender, RoutedEventArgs e) => Move(-1);
    void Down_Click(object sender, RoutedEventArgs e) => Move(1);

    void Move(int delta)
    {
        if (_session == null || Selected() is not Row row) return;
        int index = _rows.IndexOf(row);
        int dest = index + delta;
        if (index < 0 || dest < 0 || dest >= _rows.Count) return;
        _session.MoveLocalFile(index, dest);
    }

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_session == null || _rows.Count == 0) return;
        _session.ClearLocalFiles();
    }
}
