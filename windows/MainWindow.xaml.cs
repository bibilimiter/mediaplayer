using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MediaPlayerWin;

public record HeadRow(string Text);

public partial class MainWindow : Window
{
    string _dir = "";                           // いま開いているフォルダ
    string? _sel;                               // 選んでいる行の場所
    readonly Stack<string> _back = new(), _fwd = new();
    List<FolderItem> _dirs = new();             // 中のフォルダ
    List<VideoItem> _files = new();             // 中の動画（探しているときは、見つかった動画）
    string? _error;
    CancellationTokenSource _load = new();
    DateTime _movedAt;                          // 画面が変わった時刻（続けて押したときの2回目を拾わないため）
    readonly Dictionary<string, double> _scroll = new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer _toastTimer = new();
    readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    PlayerView? _player;
    bool _loading, _opening, _closing;

    public MainWindow()
    {
        InitializeComponent();
        var s = Store.S;
        Width = Math.Max(MinWidth, s.W); Height = Math.Max(MinHeight, s.H);
        bool on = s.X >= SystemParameters.VirtualScreenLeft - 20 && s.Y >= SystemParameters.VirtualScreenTop - 20
            && s.X + 200 < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
            && s.Y + 100 < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
        if (on) { Left = s.X; Top = s.Y; } else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.Max) WindowState = WindowState.Maximized;
        LookBtn.Content = "見た目：" + Look.Now.Name;

        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        Where.DirClicked += d => Go(d);
        Where.Entered += t => EnterPath(t);
        Where.StarClicked += () => Star(_dir);
        Where.EditEnded += FocusList;
        SizeChanged += (_, _) => FitBrowser();
        SetZoom(Store.S.Zoom, false);
        PreviewKeyDown += OnKey;
        Drop += OnDrop;
        DragOver += OnDragOver;
        Closing += OnClosing;
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); Reload(); };
        Loaded += (_, _) => { _ = LoadPlaces(); if (_dir == "") Go(FirstDir()); };
    }

    // ---------------------------------------------------------------- フォルダを読む

    static string FirstDir()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return Store.S.LastDir != "" ? Store.S.LastDir : Store.S.Folders.FirstOrDefault() ?? (videos != "" ? videos : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    /// <summary>フォルダを開く。sel は、開いたあとに選んでおく行。hist は「もどる・進む」で動いたとき。</summary>
    void Go(string dir, bool hist = false, string? sel = null)
    {
        _scroll[PageKey] = Sv?.VerticalOffset ?? 0;
        if (!hist && _dir != "" && !Nav.Same(_dir, dir)) { _back.Push(_dir); _fwd.Clear(); }
        _dir = dir;
        _sel = sel;
        _movedAt = DateTime.UtcNow;
        Store.S.LastDir = dir; Store.Save();
        if (Search.Text != "") { Search.Text = ""; _searchTimer.Stop(); }
        Browser.Focus(); // 探す欄にカーソルが残ると、キーが効かなくなる
        _dirs = new(); _files = new();
        Reload(hist ? _scroll.GetValueOrDefault(PageKey) : 0, true);
    }

    /// <summary>フォルダの中身。「PC」ならドライブの一覧。裏で呼ぶ。</summary>
    public (List<FolderItem>, List<VideoItem>, string?) ReadDir(string dir)
    {
        if (dir != Nav.Pc) return Library.Read(dir);
        var set = PlacesNow == PlaceSet.Empty ? PlaceSet.Read(new(), new()) : PlacesNow;
        return (set.Drives.Select(d => new FolderItem(d.Path, d.Name, d.Icon)).ToList(), new(), null);
    }

    /// <summary>いまのフォルダ（または探した結果）を、裏で読み直す。at は読んだあとの縦の位置（null なら今のまま）。</summary>
    async void Reload(double? at = null, bool focus = false)
    {
        _load.Cancel();
        var ct = (_load = new()).Token;
        string dir = _dir, q = Search.Text.Trim();
        _loading = true; _error = null;
        Render();
        var r = await Task.Run(() => q != "" && dir != Nav.Pc ? Library.Find(dir, q, ct) : ReadDir(dir));
        if (ct.IsCancellationRequested) return;
        _loading = false;
        (_dirs, _files, _error) = r;
        if (_player != null) return;
        Render();
        if (at is { } y) { List.UpdateLayout(); Sv?.ScrollToVerticalOffset(y); }
        if (focus) FocusList();
    }

    /// <summary>左の欄に出すもの。再生中の左の一覧でも使う。</summary>
    public PlaceSet PlacesNow { get; private set; } = PlaceSet.Empty;

    public async Task LoadPlaces()
    {
        var mine = Store.S.Folders.ToList();
        var seen = Store.Data.Videos.Values.ToList();
        PlacesNow = await Task.Run(() => PlaceSet.Read(mine, seen));
        var rows = new List<object> { new HeadRow("よく使う場所") };
        rows.AddRange(PlacesNow.Quick);
        rows.Add(new HeadRow("PC"));
        rows.Add(new Place("PC", Nav.Pc, "pc"));
        rows.AddRange(PlacesNow.Drives);
        if (PlacesNow.Recent.Count > 0) rows.Add(new HeadRow("最近見た動画"));
        rows.AddRange(PlacesNow.Recent);
        Places.ItemsSource = rows;
        MarkPlace();
    }

    void MarkPlace()
    {
        foreach (var x in Places.Items.OfType<Place>()) x.On = Nav.Same(x.Path, _dir);
    }

    public bool IsStar(string dir) => Store.S.Folders.Contains(dir, StringComparer.OrdinalIgnoreCase);
    /// <summary>よく使う場所に入れる・はずす。</summary>
    public async void Star(string dir)
    {
        bool had = Store.S.Folders.RemoveAll(x => Nav.Same(x, dir)) > 0;
        if (!had) Store.S.Folders.Add(dir);
        Store.Save();
        ShowToast($"「{Nav.Name(dir)}」を、よく使う場所" + (had ? "からはずしました。" : "に入れました。"));
        if (_player == null) Where.Set(_dir, null, IsStar(_dir));
        await LoadPlaces();
        _player?.PlacesChanged();
    }

    // ---------------------------------------------------------------- 一覧を描く

    ScrollViewer? Sv => List.Template?.FindName("Sv", List) as ScrollViewer;
    string PageKey => _dir + "|" + Search.Text;
    bool _drawing;

    void Render()
    {
        string q = Search.Text.Trim();
        Where.Set(_dir, null, IsStar(_dir));
        BackBtn.IsEnabled = _back.Count > 0; FwdBtn.IsEnabled = _fwd.Count > 0;
        UpBtn.IsEnabled = ExploreBtn.IsEnabled = _dir != Nav.Pc;
        foreach (var (b, t) in new[] { (HName, "名前"), (HSeen, "見たところ"), (HDate, "更新日時"), (HSize, "サイズ") })
            b.Content = t + ((string)b.Tag == Store.S.Sort ? Store.S.Desc == true ? "  ▼" : "  ▲" : "");
        MarkPlace();

        var dirs = q != "" && _dir == Nav.Pc ? _dirs.Where(d => Library.Hit(d.Label, q)).ToList() : _dirs;
        var files = Library.Sort(_files);
        var rows = Library.Sort(dirs).Cast<Card>().Concat(files).ToList();
        double at = Sv?.VerticalOffset ?? 0;
        _drawing = true;
        List.ItemsSource = rows;
        List.SelectedItem = _sel == null ? null : rows.FirstOrDefault(x => Nav.Same(x.Path, _sel));
        _drawing = false;
        Sv?.ScrollToVerticalOffset(at);

        Msg.Text = _loading ? "" : _error ?? (rows.Count > 0 || _dir == Nav.Pc && q == "" ? "" : q != "" ? $"「{q}」が名前に入っている動画はありません。" : "このフォルダには、フォルダも動画もありません。");
        Status.Text = (_loading ? (q == "" ? "読んでいます…" : "探しています…")
            : string.Join(" ・ ", new[] { dirs.Count > 0 ? (_dir == Nav.Pc ? "ドライブ " : "フォルダ ") + dirs.Count : "", files.Count > 0 ? $"動画 {files.Count} 本（{Fmt.Size(files.Sum(x => x.Size))}）" + (q != "" && files.Count >= Library.FindMax ? " 多いので、ここまで" : "") : "" }.Where(x => x != "")))
            + "　　Windows版 v" + typeof(App).Assembly.GetName().Version!.ToString(3);
    }

    /// <summary>選んでいる行を見えるようにして、矢印キーで動けるようにする。</summary>
    void FocusList() => Dispatcher.BeginInvoke(() =>
    {
        if (_player != null || Search.IsKeyboardFocused || Where.Editing) return;
        if (List.SelectedItem is { } x)
        {
            List.ScrollIntoView(x);
            List.UpdateLayout();
            if (List.ItemContainerGenerator.ContainerFromItem(x) is ListBoxItem i) { i.Focus(); return; }
        }
        List.Focus();
    }, DispatcherPriority.Loaded);

    void List_Selected(object s, SelectionChangedEventArgs e) { if (!_drawing) _sel = (List.SelectedItem as Card)?.Path; }

    public void ShowToast(string t, double sec = 4)
    {
        if (_player != null) { _player.Flash(t, sec); return; }
        ToastText.Text = t;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(sec);
        _toastTimer.Start();
    }

    // ---------------------------------------------------------------- 一覧のボタン

    void Row_Open(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || (DateTime.UtcNow - _movedAt).TotalMilliseconds < 450) return;
        e.Handled = true;
        OpenRow((Card)((FrameworkElement)sender).DataContext);
    }

    void OpenRow(Card c)
    {
        if (c is VideoItem v) PlayFromList(v); else Go(c.Path);
    }

    void PlayFromList(VideoItem v, bool fromStart = false) =>
        Play(v, Search.Text.Trim() == "" ? Library.Sort(_files) : Siblings(v), fromStart);

    /// <summary>場所から再生する（最近見た動画など）。</summary>
    public bool PlayPath(string path)
    {
        try { if (File.Exists(path)) { var v = VideoItem.FromFile(path); Play(v, Siblings(v)); return true; } }
        catch (IOException x) { Store.Log("play " + path + ": " + x.Message); }
        ShowToast("見つかりません。動かしたか、消したか、ドライブがつながっていないかもしれません。");
        return false;
    }

    void Place_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { DataContext: Place p }) return;
        if (p.IsFile) PlayPath(p.Path); else Go(p.Path);
    }
    void Place_Right(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not Place p || p.Path == Nav.Pc) return;
        e.Handled = true;
        var m = new ContextMenu { PlacementTarget = Places, Placement = PlacementMode.MousePoint };
        void Add(string t, Action a) { var i = new MenuItem { Header = t }; i.Click += (_, _) => a(); m.Items.Add(i); }
        Add(p.IsFile ? "エクスプローラーで場所を開く" : "エクスプローラーで開く", () => Explore(p.Path, p.IsFile));
        if (p.Mine) Add("よく使う場所からはずす（フォルダも動画も消えません）", () => Star(p.Path));
        m.IsOpen = true;
    }

    /// <summary>場所の欄に打ちこまれたとき。再生中にフォルダが入ったら、左の一覧で出す。</summary>
    public void EnterPath(string text)
    {
        if (text.Trim() == "") { if (_player == null) Go(Nav.Pc); return; }
        var t = Nav.Clean(text);
        if (t == null) ShowToast("場所は、D:\\動画 のように、はじめから全部入れてください。");
        else if (File.Exists(t)) { if (!Nav.Same(t, _player?.VideoPath)) OpenPaths(new[] { t }); }
        else if (!Directory.Exists(t)) ShowToast($"「{t}」は見つかりません。");
        else if (_player != null) _player.SideAt(t);
        else Go(t);
    }

    /// <summary>同じフォルダの動画（前・次の動画に使う）。</summary>
    static List<VideoItem> Siblings(VideoItem v)
    {
        var (_, l, _) = Library.Read(Path.GetDirectoryName(v.Path)!);
        return l.Any(x => Nav.Same(x.Path, v.Path)) ? Library.Sort(l) : new() { v };
    }

    void Row_Right(object sender, MouseButtonEventArgs e) { e.Handled = true; CardMenu((FrameworkElement)sender); }

    void CardMenu(FrameworkElement at)
    {
        var m = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.MousePoint };
        void Add(string t, Action a) { var i = new MenuItem { Header = t }; i.Click += (_, _) => a(); m.Items.Add(i); }
        if (at.DataContext is FolderItem f)
        {
            Add("開く", () => Go(f.Path));
            Add("エクスプローラーで開く", () => Explore(f.Path, false));
            if (_dir != Nav.Pc) Add(IsStar(f.Path) ? "よく使う場所からはずす" : "よく使う場所に入れる", () => Star(f.Path));
        }
        else if (at.DataContext is VideoItem v)
        {
            var r = v.Rec;
            Add("再生する", () => PlayFromList(v));
            if (v.Watching) Add("はじめから再生する", () => PlayFromList(v, true));
            if (r is not { Done: true }) Add("見終わりにする", () => { var x = Store.Rec(v); x.Done = true; x.Pos = 0; Store.Save(); Render(); });
            if (v.Watching || r is { Done: true }) Add("まだ見ていないことにする", () => { var x = Store.Rec(v); x.Done = false; x.Pos = 0; Store.Save(); Render(); });
            Add("エクスプローラーで場所を開く", () => Explore(v.Path, true));
        }
        m.IsOpen = true;
    }

    void Explore(string p, bool select)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", select ? $"/select,\"{p}\"" : $"\"{p}\"") { UseShellExecute = true }); }
        catch (Exception x) { ShowToast("開けませんでした：" + x.Message); }
    }

    void Blank_Down(object s, MouseButtonEventArgs e) => Browser.Focus();
    void Explore_Click(object s, RoutedEventArgs e) => Explore(_dir, false);
    void Back_Click(object s, RoutedEventArgs e) => Back();
    void Up_Click(object s, RoutedEventArgs e) => Up();
    void Fwd_Click(object s, RoutedEventArgs e) => Fwd();
    void Back() { if (Search.Text != "") Search.Text = ""; else if (_back.Count > 0) { _fwd.Push(_dir); Go(_back.Pop(), true); } }
    void Fwd() { if (_fwd.Count > 0) { _back.Push(_dir); Go(_fwd.Pop(), true); } }
    void Up() { if (Nav.Parent(_dir) is { } p) Go(p, false, _dir); }
    void Refresh() { _ = LoadPlaces(); Reload(); }

    void Col_Click(object s, RoutedEventArgs e)
    {
        var k = (string)((FrameworkElement)s).Tag;
        Library.SortBy(k, k == Store.S.Sort ? Store.S.Desc != true : k != "name");
        Render();
        FocusList();
    }

    /// <summary>見た目を変える。</summary>
    public void SetLook(string key)
    {
        Store.S.Look = key;
        Store.Save();
        Look.Apply(key);
        LookBtn.Content = "見た目：" + Look.Now.Name;
        _player?.ApplyLook();
    }

    // ---- フォルダの画面の大きさ ----
    static readonly (string Name, double Z)[] Zooms = { ("最小", 0.7), ("小", 0.8), ("中", 0.9), ("大", 1.0) };
    static int ZoomIndex => Array.IndexOf(Zooms, Zooms.MinBy(x => Math.Abs(x.Z - Store.S.Zoom)));

    void SetZoom(double z, bool save = true)
    {
        Store.S.Zoom = z;
        if (save) Store.Save();
        Browser.LayoutTransform = new ScaleTransform(z, z);
        ZoomBtn.Content = "文字：" + Zooms[ZoomIndex].Name;
        FitBrowser();
    }

    void FitBrowser()
    {
        bool narrow = ActualWidth > 0 && ActualWidth / Store.S.Zoom < 720;
        Side.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        SearchBox.Width = narrow ? 130 : 230;
        Resources["ColDate"] = new GridLength(narrow ? 0 : 150);
        Resources["ColSize"] = new GridLength(narrow ? 0 : 84);
        HDate.Visibility = HSize.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
    }

    void Zoom_Click(object s, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = ZoomBtn, Placement = PlacementMode.Bottom };
        for (int n = 0; n < Zooms.Length; n++)
        {
            var z = Zooms[n];
            var i = new MenuItem { Header = z.Name, IsChecked = n == ZoomIndex };
            i.Click += (_, _) => SetZoom(z.Z);
            m.Items.Add(i);
        }
        m.IsOpen = true;
    }

    void Browser_Wheel(object s, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        int n = Math.Clamp(ZoomIndex + Math.Sign(e.Delta), 0, Zooms.Length - 1);
        if (n != ZoomIndex) SetZoom(Zooms[n].Z);
    }

    void Look_Click(object s, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = LookBtn, Placement = PlacementMode.Top };
        foreach (var k in Look.All)
        {
            var i = new MenuItem { Header = $"{k.Name}（{k.Note}）", IsChecked = k == Look.Now };
            i.Click += (_, _) => SetLook(k.Key);
            m.Items.Add(i);
        }
        m.IsOpen = true;
    }

    void Search_Changed(object s, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoaded) { _searchTimer.Stop(); _searchTimer.Start(); }
    }

    void Open_Click(object s, RoutedEventArgs e)
    {
        var d = new OpenFileDialog
        {
            Title = "再生する動画を選んでください", Multiselect = true,
            Filter = "動画と字幕|" + string.Join(";", Library.VideoExt.Concat(Library.SubExt).Select(x => "*" + x)) + "|すべてのファイル|*.*",
        };
        if (d.ShowDialog(this) == true) OpenPaths(d.FileNames);
    }

    // ---------------------------------------------------------------- 開く・再生する

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void OpenPaths(IEnumerable<string> paths)
    {
        try
        {
            var all = paths.ToList();
            var dirs = all.Where(Directory.Exists).ToList();
            var files = all.Where(File.Exists).ToList();
            var subs = files.Where(Library.IsSub).ToList();
            var vids = files.Except(subs).Where(f => new FileInfo(f).Length > 0).Select(VideoItem.FromFile).ToList();
            if (vids.Count > 0)
            {
                foreach (var x in subs) { var r = Store.Rec(vids[0]); if (!r.ExtSubs.Contains(x)) r.ExtSubs.Add(x); }
                Play(vids[0], vids.Count > 1 ? vids : Siblings(vids[0]));
            }
            else if (subs.Count > 0)
            {
                if (_player != null) _player.AddSubs(subs);
                else ShowToast("字幕だけでは再生できません。動画といっしょに選んでください。");
            }
            if (dirs.Count > 0 && vids.Count == 0 && _player == null) Go(Path.GetFullPath(dirs[0]));
            else if (vids.Count + subs.Count + dirs.Count == 0) ShowToast("開けるファイルがありません。");
        }
        catch (Exception x) { Store.Log(x.ToString()); ShowToast("開けませんでした：" + x.Message); }
    }

    public async void Play(VideoItem v, List<VideoItem> list, bool fromStart = false)
    {
        if (_opening)
        {
            // 再生の準備を待っている間に別の動画を開いたら、準備ができてからそちらを開く
            if (!Vlc.Ready.IsCompleted) _next = Nav.Same(_player?.VideoPath, v.Path) ? null : () => Play(v, list, fromStart);
            return;
        }
        _opening = true;
        try
        {
            if (!File.Exists(v.Path)) { ShowToast("動画のファイルが見つかりません。動かしたか、ドライブがつながっていないかもしれません。"); return; }
            _scroll[PageKey] = Sv?.VerticalOffset ?? 0;
            await _leaving;
            if (_player == null)
            {
                Browser.Visibility = Visibility.Collapsed;
                Toast.Visibility = Visibility.Collapsed;
                _player = new PlayerView(this);
                Root.Children.Add(_player);
            }
            await _player.Open(v, list, fromStart);
        }
        finally { _opening = false; }
        if (_next is { } next) { _next = null; if (!_closing) next(); }
    }
    Action? _next;

    public async Task BackToList(string? message = null)
    {
        if (_player == null) return;
        _next = null;
        // 再生を止めるのに少しかかることがあるので、先に一覧を見せて、片付けは裏でする
        var p = _player;
        _player = null;
        SetFull(false);
        SetMini(false);
        Title = "MediaPlayer";
        p.HideNow();
        _leaving = Finish(p);
        Browser.Visibility = Visibility.Visible;
        _movedAt = DateTime.UtcNow;
        // 見ていた動画のあるフォルダへもどり、その動画を選んでおく
        _sel = p.VideoPath;
        var at = Path.GetDirectoryName(p.VideoPath);
        if (at != null && !Nav.Same(at, _dir) && !(Search.Text != "" && _files.Any(f => Nav.Same(f.Path, _sel)))) Go(at, false, _sel);
        else Reload(null, true);
        _ = LoadPlaces();
        Activate();
        if (message != null) ShowToast(message, 7);
        await _leaving;
    }

    Task _leaving = Task.CompletedTask;
    async Task Finish(PlayerView p)
    {
        await p.CloseAsync();
        Root.Children.Remove(p);
    }

    public void OnDragOver(object s, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
    public void OnDrop(object s, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] f) { e.Handled = true; Dispatcher.BeginInvoke(() => OpenPaths(f)); }
    }

    // ---------------------------------------------------------------- キー

    public void OnKey(object sender, KeyEventArgs e)
    {
        if (_player != null) { _player.OnKey(e); return; }
        if (Where.Editing) return;
        var k = e.Key == Key.System ? e.SystemKey : e.Key;
        bool alt = Keyboard.Modifiers == ModifierKeys.Alt, ctrl = Keyboard.Modifiers == ModifierKeys.Control, inQ = Search.IsKeyboardFocused;
        e.Handled = true;
        if (k == Key.F5) Refresh();
        else if (alt && k == Key.Up) Up();
        else if (alt && k == Key.Left) Back();
        else if (alt && k == Key.Right) Fwd();
        else if (ctrl && k == Key.L) Where.Edit();
        else if (ctrl && k == Key.F) { Search.Focus(); Search.SelectAll(); }
        else if (ctrl && k == Key.O) Open_Click(this, e);
        else if (k == Key.Escape) { Search.Text = ""; Browser.Focus(); FocusList(); }
        else if (k == Key.Back && !inQ) Up();
        else if (k == Key.Return && !alt && List.Items.Count > 0) OpenRow((Card)(List.SelectedItem ?? List.Items[0]));
        else if (k is Key.Down or Key.Up && (inQ || List.SelectedItem == null) && List.Items.Count > 0)
        {
            if (List.SelectedItem == null) List.SelectedIndex = 0;
            Browser.Focus(); FocusList();
        }
        else e.Handled = false;
    }

    // ---------------------------------------------------------------- 見た動画の行き来（再生中の ← →）

    readonly List<string> _hist = new();
    int _histAt = -1;
    public string? HistBack => _histAt > 0 ? _hist[_histAt - 1] : null;
    public string? HistFwd => _histAt < _hist.Count - 1 ? _hist[_histAt + 1] : null;

    public void AddHist(string path)
    {
        if (_histAt >= 0 && Nav.Same(_hist[_histAt], path)) return;
        _hist.RemoveRange(_histAt + 1, _hist.Count - _histAt - 1);
        _hist.Add(path);
        if (_hist.Count > 50) _hist.RemoveAt(0);
        _histAt = _hist.Count - 1;
    }

    public void HistGo(int d)
    {
        int i = _histAt + d;
        if (_opening || i < 0 || i >= _hist.Count) return;
        if (!File.Exists(_hist[i]))
        {
            _hist.RemoveAt(i);
            if (d < 0) _histAt--;
            ShowToast("見つかりません。動かしたか、消したか、ドライブがつながっていないかもしれません。");
            _player?.ShowPath();
            return;
        }
        _histAt = i; // 先に動かしておくと、開いたときに新しい記録が増えない
        PlayPath(_hist[i]);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (_player == null && e.ChangedButton == MouseButton.XButton1) Back(); // マウスの「もどる」「進む」ボタン
        else if (_player == null && e.ChangedButton == MouseButton.XButton2) Fwd();
    }

    // ---------------------------------------------------------------- 全画面・小さい窓

    public bool Full { get; private set; }
    public bool Mini { get; private set; }
    bool _wasMax;
    Rect _before;

    public void SetFull(bool on)
    {
        if (on == Full) return;
        if (on) SetMini(false);
        Full = on;
        if (on)
        {
            _wasMax = WindowState == WindowState.Maximized;
            if (_wasMax) WindowState = WindowState.Normal; // 最大化のまま枠を消すと、タスクバーが残る
            _before = new Rect(Left, Top, Width, Height);
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            (Left, Top, Width, Height) = (_before.X, _before.Y, _before.Width, _before.Height);
            if (_wasMax) WindowState = WindowState.Maximized;
        }
    }

    /// <summary>ほかの窓より手前に出る、小さい窓。</summary>
    public void SetMini(bool on)
    {
        if (on == Mini) return;
        if (on) SetFull(false);
        Mini = on;
        Topmost = on;
        if (on)
        {
            _wasMax = WindowState == WindowState.Maximized;
            WindowState = WindowState.Normal;
            _before = new Rect(Left, Top, Width, Height);
            var a = SystemParameters.WorkArea;
            Width = 496; Height = 318;
            Left = a.Right - Width - 16; Top = a.Bottom - Height - 16;
        }
        else
        {
            (Left, Top, Width, Height) = (_before.X, _before.Y, _before.Width, _before.Height);
            if (_wasMax) WindowState = WindowState.Maximized;
        }
    }

    async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        App.StopListening();
        var s = Store.S;
        var b = Full || Mini ? _before : WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        s.Max = Full || Mini ? _wasMax : WindowState == WindowState.Maximized;
        if (!b.IsEmpty) (s.X, s.Y, s.W, s.H) = (b.X, b.Y, b.Width, b.Height);
        if (_player != null || !_leaving.IsCompleted)
        {
            // 再生を止めてから閉じる（見た位置もここで覚える）
            e.Cancel = true;
            _closing = true;
            Hide();
            if (_player != null) await _player.CloseAsync();
            await _leaving;
            Store.SaveNow();
            Close();
        }
    }
}
