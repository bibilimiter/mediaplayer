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
public record HintRow(string Text);
public record ColsRow;
public record ListRow(Card Item);
public class GridRow
{
    public required List<Card> Items { get; init; }
    public double CardW { get; init; }
    public double CardH => CardW * 9 / 16;
}

public partial class MainWindow : Window
{
    static readonly (string Key, string Label)[] Sorts =
        { ("name", "名前の順"), ("new", "新しい順（ファイルの日時）"), ("recent", "最近見た順"), ("size", "大きい順") };

    const string Recent = "*recent";            // 「最近見た動画」の仮の場所
    string _dir = "";                           // いま開いているフォルダ
    readonly Stack<string> _back = new();       // 「戻る」で戻るフォルダ
    List<string> _dirs = new();                 // 中のフォルダ
    List<VideoItem> _files = new();             // 中の動画（探しているときは、見つかった動画）
    string? _error;
    CancellationTokenSource _load = new();
    DateTime _movedAt;                          // 画面が変わった時刻（ダブルクリックの2回目を拾わないため）
    readonly Dictionary<string, double> _scroll = new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer _toastTimer = new();
    readonly DispatcherTimer _layoutTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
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
        Ver.Text = "Windows版 v" + typeof(App).Assembly.GetName().Version!.ToString(3);

        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        _layoutTimer.Tick += (_, _) => { _layoutTimer.Stop(); if (_player == null) Render(); };
        List.SizeChanged += (_, e) => { if (e.WidthChanged) { _layoutTimer.Stop(); _layoutTimer.Start(); } };
        SizeChanged += (_, _) => FitBrowser();
        SetZoom(Store.S.Zoom, false);
        PreviewKeyDown += OnKey;
        Drop += OnDrop;
        DragOver += OnDragOver;
        Closing += OnClosing;
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); Reload(); };
        Loaded += (_, _) => { LoadPlaces(); if (_dir == "") Go(FirstDir(), false); };
    }

    // ---------------------------------------------------------------- フォルダを読む

    static string FirstDir()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return Store.S.LastDir != "" ? Store.S.LastDir : Store.S.Folders.FirstOrDefault() ?? (videos != "" ? videos : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    /// <summary>フォルダを開く。</summary>
    void Go(string dir, bool remember = true)
    {
        _scroll[PageKey] = Sv?.VerticalOffset ?? 0;
        if (remember && _dir != "" && !Same(_dir, dir)) _back.Push(_dir);
        _dir = dir;
        _movedAt = DateTime.UtcNow;
        if (dir != Recent) { Store.S.LastDir = dir; Store.Save(); }
        if (Search.Text != "") { Search.Text = ""; _searchTimer.Stop(); }
        Browser.Focus(); // 場所や探す欄にカーソルが残ると、キーが効かなくなる
        _dirs = new(); _files = new();
        Reload(false);
    }

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>いまのフォルダ（または探した結果）を、裏で読み直す。</summary>
    async void Reload(bool keepScroll = true)
    {
        _load.Cancel();
        var ct = (_load = new()).Token;
        string dir = _dir, q = Search.Text.Trim();
        _loading = true; _error = null;
        Render(keepScroll);
        var seen = dir == Recent ? Store.Data.Videos.Values.ToList() : null;
        var r = await Task.Run(() =>
            seen != null ? Library.Recent(seen, q) : q != "" ? Library.Find(dir, q, ct) : Library.Read(dir));
        if (ct.IsCancellationRequested) return;
        _loading = false;
        (_dirs, _files, _error) = r;
        if (_player == null) Render(keepScroll);
    }

    /// <summary>左の「場所」。ドライブを調べるのは時間がかかることがあるので、裏でする。</summary>
    async void LoadPlaces()
    {
        var mine = Store.S.Folders.ToList();
        var rows = await Task.Run(() =>
        {
            var l = new List<object> { new Place("最近見た動画", Recent, "clock") };
            void Known(string name, string path, string icon) { if (path != "" && Directory.Exists(path)) l.Add(new Place(name, path, icon)); }
            Known("デスクトップ", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "desk");
            Known("ダウンロード", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "down");
            Known("ビデオ", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "film");
            l.Add(new HeadRow("PC"));
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    var n = d.Name.TrimEnd('\\');
                    l.Add(new Place(d.VolumeLabel == "" ? n : $"{d.VolumeLabel} ({n})", d.Name, "drive"));
                }
                catch (Exception x) { Store.Log("drive " + d.Name + ": " + x.Message); }
            }
            if (mine.Count > 0) l.Add(new HeadRow("登録したフォルダ"));
            foreach (var f in mine)
            {
                var n = Path.GetFileName(f.TrimEnd('\\'));
                l.Add(new Place(n == "" ? f : n, f, "folder", true));
            }
            return l;
        });
        Places.ItemsSource = rows;
        MarkPlace();
    }

    void MarkPlace()
    {
        foreach (var x in Places.Items.OfType<Place>()) x.On = Same(x.Path, _dir);
    }

    // ---------------------------------------------------------------- 一覧を描く

    ScrollViewer? Sv => List.Template?.FindName("Sv", List) as ScrollViewer;
    string PageKey => _dir + "|" + Search.Text;

    void Render(bool keepScroll = true)
    {
        var s = Store.S;
        string q = Search.Text.Trim();
        double off = keepScroll ? Sv?.VerticalOffset ?? 0 : _scroll.GetValueOrDefault(PageKey);
        bool recent = _dir == Recent;

        if (!PathBox.IsKeyboardFocused) PathBox.Text = recent ? "最近見た動画" : _dir;
        BackBtn.IsEnabled = _back.Count > 0;
        UpBtn.IsEnabled = !recent && ParentOf(_dir) != null;
        ExploreBtn.IsEnabled = !recent;
        PinBtn.Visibility = recent || s.Folders.Contains(_dir, StringComparer.OrdinalIgnoreCase) ? Visibility.Collapsed : Visibility.Visible;
        SortBtn.Visibility = recent ? Visibility.Collapsed : Visibility.Visible;
        SortBtn.Content = Sorts.First(x => x.Key == s.Sort || x.Key == "name" && !Sorts.Any(y => y.Key == s.Sort)).Label + "  ▾";
        Ui.SetOn(GridBtn, s.Pictures); Ui.SetOn(ListBtn, !s.Pictures);
        var name = Path.GetFileName(_dir.TrimEnd('\\'));
        DirTitle.Text = recent ? "最近見た動画" : name == "" ? _dir : name;
        MarkPlace();

        var files = recent ? _files : Library.Sort(_files, s.Sort);
        var dirs = _dirs.Select(d => new FolderItem(d)).ToList();
        dirs = (s.Sort == "new" ? dirs.OrderByDescending(d => d.MTime) : dirs.OrderBy(d => d.Name, Natural.I)).ToList();
        var cards = dirs.Cast<Card>().Concat(files).ToList();

        Status.Text = _loading ? (q == "" ? "読んでいます…" : "探しています…")
            : string.Join(" ・ ", new[] { dirs.Count > 0 ? $"フォルダ {dirs.Count}" : "", files.Count > 0 ? $"動画 {files.Count} 本（{Fmt.Size(files.Sum(x => x.Size))}）" : "" }.Where(x => x != ""));

        var rows = new List<object>();
        if (_error != null) rows.Add(new HintRow(_error));
        if (!_loading && q != "") rows.Add(new HeadRow(files.Count == 0 ? $"「{q}」が名前に入っている動画はありません" :
            $"「{q}」が名前に入っている動画：{files.Count} 本" + (files.Count >= Library.FindMax ? "（多いので、ここまで）" : "")));
        else if (!_loading && _error == null && files.Count == 0)
            rows.Add(new HintRow(recent ? "まだ見た動画がありません。" : dirs.Count == 0 ? "このフォルダには、フォルダも動画もありません。" : "このフォルダに動画はありません。下のフォルダを開いてください。"));

        if (!s.Pictures && !recent && cards.Count > 0) rows.Add(new ColsRow());
        if (!s.Pictures) rows.AddRange(cards.Select(c => new ListRow(c)));
        else
        {
            double w = Math.Max(200, List.ActualWidth - 14);
            int cols = Math.Max(1, (int)(w / 230));
            double cw = Math.Floor(w / cols) - 18;
            for (int i = 0; i < cards.Count; i += cols)
                rows.Add(new GridRow { Items = cards.GetRange(i, Math.Min(cols, cards.Count - i)), CardW = cw });
        }
        List.ItemsSource = rows;
        Dispatcher.BeginInvoke(() => Sv?.ScrollToVerticalOffset(off), DispatcherPriority.Loaded);
    }

    static string? ParentOf(string dir) { try { return Path.GetDirectoryName(dir.Length > 3 ? dir.TrimEnd('\\') : dir); } catch { return null; } }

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

    void Card_Click(object sender, RoutedEventArgs e)
    {
        if (e.Source != sender) return; // 中の「…」を押したとき
        // エクスプローラーのくせでダブルクリックしても、2回目でさらに奥へ入らないようにする
        if ((DateTime.UtcNow - _movedAt).TotalMilliseconds < 450) return;
        var c = (Card)((FrameworkElement)sender).DataContext;
        if (c is FolderItem f) Go(f.Path);
        else PlayFromList((VideoItem)c);
    }

    void PlayFromList(VideoItem v, bool fromStart = false) =>
        Play(v, _dir != Recent && Search.Text.Trim() == "" ? Library.Sort(_files, Store.S.Sort) : Siblings(v), fromStart);

    void Place_Click(object sender, RoutedEventArgs e) => Go(((Place)((FrameworkElement)sender).DataContext).Path);
    void Place_Right(object sender, MouseButtonEventArgs e)
    {
        var p = (Place)((FrameworkElement)sender).DataContext;
        if (!p.Mine) return;
        e.Handled = true;
        var m = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.MousePoint };
        var i = new MenuItem { Header = "登録をやめる（フォルダも動画も消えません）" };
        i.Click += (_, _) => { Store.S.Folders.RemoveAll(x => Same(x, p.Path)); Store.Save(); LoadPlaces(); Render(); };
        m.Items.Add(i);
        m.IsOpen = true;
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (Store.S.Folders.Contains(_dir, StringComparer.OrdinalIgnoreCase)) return;
        Store.S.Folders.Add(_dir);
        Store.Save();
        LoadPlaces();
        Render();
        ShowToast("左の「登録したフォルダ」に加えました。右クリックで外せます。");
    }

    void Path_Key(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; Browser.Focus(); Render(); return; }
        if (e.Key != Key.Return) return;
        e.Handled = true;
        var t = Environment.ExpandEnvironmentVariables(PathBox.Text.Trim().Trim('"'));
        if (t == "") return;
        Browser.Focus();
        if (File.Exists(t)) OpenPaths(new[] { t });
        else if (Path.IsPathFullyQualified(t)) Go(Path.GetFullPath(t));
        else { ShowToast("場所は、D:\\動画 のように、はじめから全部入れてください。"); Render(); }
    }
    void Path_Focus(object sender, KeyboardFocusChangedEventArgs e) => Dispatcher.BeginInvoke(PathBox.SelectAll);

    static List<VideoItem> Siblings(VideoItem v)
    {
        try
        {
            return Library.Sort(new DirectoryInfo(Path.GetDirectoryName(v.Path)!).EnumerateFiles().Where(f => Library.IsVideo(f.Name) && f.Length > 0)
                .Select(f => new VideoItem(f.FullName, f.Length, f.LastWriteTime)), "name");
        }
        catch { return new() { v }; }
    }

    void Dots_Click(object sender, RoutedEventArgs e) { e.Handled = true; CardMenu((FrameworkElement)sender); }
    void Card_Right(object sender, MouseButtonEventArgs e) { e.Handled = true; CardMenu((FrameworkElement)sender); }

    void CardMenu(FrameworkElement at)
    {
        var m = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.MousePoint };
        void Add(string t, Action a) { var i = new MenuItem { Header = t }; i.Click += (_, _) => a(); m.Items.Add(i); }
        if (at.DataContext is FolderItem f)
        {
            Add("エクスプローラーで開く", () => Explore(f.Path, false));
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
    void Back() { if (Search.Text != "") Search.Text = ""; else if (_back.Count > 0) Go(_back.Pop(), false); }
    void Up() { if (_dir != Recent && ParentOf(_dir) is { } p) Go(p); }
    void Refresh_Click(object s, RoutedEventArgs e) => Refresh();
    void Refresh() { LoadPlaces(); Reload(); }
    void Grid_Click(object s, RoutedEventArgs e) { Store.S.Pictures = true; Store.Save(); Render(); }
    void List_Click(object s, RoutedEventArgs e) { Store.S.Pictures = false; Store.Save(); Render(); }

    void Col_Click(object s, RoutedEventArgs e) { Store.S.Sort = (string)((FrameworkElement)s).Tag; Store.Save(); Render(); }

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
        SearchBox.Width = narrow ? 120 : 210;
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

    void Sort_Click(object s, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = SortBtn, Placement = PlacementMode.Bottom };
        foreach (var (k, l) in Sorts)
        {
            var i = new MenuItem { Header = l, IsChecked = Store.S.Sort == k };
            i.Click += (_, _) => { Store.S.Sort = k; Store.Save(); Render(); };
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
        if (_opening) return;
        _opening = true;
        try
        {
            if (!File.Exists(v.Path)) { ShowToast("動画のファイルが見つかりません。動かしたか、ドライブがつながっていないかもしれません。"); return; }
            _scroll[PageKey] = Sv?.VerticalOffset ?? 0;
            Thumbs.Paused = true;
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
    }

    public async Task BackToList(string? message = null)
    {
        if (_player == null) return;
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
        // 関連付けなどで別のフォルダの動画を見ていたら、そのフォルダを開いて戻る
        var at = Path.GetDirectoryName(p.VideoPath);
        if (at != null && Search.Text == "" && _dir != Recent && !Same(at, _dir)) Go(at, _dir != "");
        else Reload(false);
        Activate();
        if (message != null) ShowToast(message, 7);
        await _leaving;
    }

    Task _leaving = Task.CompletedTask;
    async Task Finish(PlayerView p)
    {
        await p.CloseAsync();
        Root.Children.Remove(p);
        if (_player == null) Thumbs.Paused = false;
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
        if (PathBox.IsKeyboardFocused) return;
        if (e.Key == Key.F5) { Refresh(); e.Handled = true; }
        else if (e.Key == Key.System && e.SystemKey == Key.Up) { Up(); e.Handled = true; }
        else if (e.Key == Key.System && e.SystemKey == Key.Left) { Back(); e.Handled = true; }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Search.Focus(); Search.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { Open_Click(this, e); e.Handled = true; }
        else if (e.Key == Key.Escape) { Search.Text = ""; e.Handled = true; }
        else if (e.Key == Key.Back && !Search.IsKeyboardFocused) { Back(); e.Handled = true; }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (_player == null && e.ChangedButton == MouseButton.XButton1) Back(); // マウスの「もどる」ボタン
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
