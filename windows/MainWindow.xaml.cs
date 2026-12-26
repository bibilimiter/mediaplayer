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
public record ContRow(List<VideoItem> Items);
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

    List<(string Path, DirNode? Node)> _roots = new();
    readonly Stack<string> _path = new();   // いま開いているフォルダ（空なら棚のいちばん上）
    readonly Dictionary<string, double> _scroll = new();
    readonly DispatcherTimer _toastTimer = new();
    readonly DispatcherTimer _layoutTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    PlayerView? _player;
    bool _scanning, _scanAgain, _opening, _closing;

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
        Ver.Text = "MediaPlayer Windows版 v" + typeof(App).Assembly.GetName().Version!.ToString(3);

        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        _layoutTimer.Tick += (_, _) => { _layoutTimer.Stop(); if (_player == null) Render(); };
        List.SizeChanged += (_, e) => { if (e.WidthChanged) { _layoutTimer.Stop(); _layoutTimer.Start(); } };
        PreviewKeyDown += OnKey;
        Drop += OnDrop;
        DragOver += OnDragOver;
        Closing += OnClosing;
        Loaded += (_, _) => { Render(); Rescan(); };
    }

    // ---------------------------------------------------------------- フォルダを読む

    async void Rescan()
    {
        if (_scanning) { _scanAgain = true; return; }
        _scanning = true;
        do
        {
            _scanAgain = false;
            UpdateStatus();
            var dirs = Store.S.Folders.ToList();
            _roots = await Task.Run(() => dirs.AsParallel().AsOrdered().Select(d => (d, Library.Scan(d))).ToList());
        } while (_scanAgain);
        _scanning = false;
        if (_player == null) Render();
    }

    DirNode? Cur => _path.Count == 0 ? null : _roots.Select(r => r.Node?.Find(_path.Peek())).FirstOrDefault(x => x != null);

    void UpdateStatus()
    {
        if (_scanning) { Status.Text = "フォルダを読んでいます…"; return; }
        var ns = _path.Count > 0 ? new[] { Cur } : _roots.Select(r => r.Node).ToArray();
        int n = ns.Sum(x => x?.Count ?? 0);
        Status.Text = n == 0 ? "" : $"動画 {n} 本 ・ 合わせて {Fmt.Size(ns.Sum(x => x?.TotalSize ?? 0))}";
    }

    // ---------------------------------------------------------------- 棚を描く

    ScrollViewer? Sv => List.Template?.FindName("Sv", List) as ScrollViewer;
    string PageKey => (_path.Count > 0 ? _path.Peek() : "") + "|" + Search.Text;

    void Render(bool keepScroll = true)
    {
        var s = Store.S;
        bool top = _path.Count == 0;
        string q = Search.Text.Trim();
        double off = keepScroll ? Sv?.VerticalOffset ?? 0 : _scroll.GetValueOrDefault(PageKey);

        FolderBar.Visibility = top ? Visibility.Collapsed : Visibility.Visible;
        if (!top)
        {
            FolderName.Text = _path.Peek();
            RemoveBtn.Visibility = _path.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        SortBtn.Content = Sorts.First(x => x.Key == s.Sort || x.Key == "name" && !Sorts.Any(y => y.Key == s.Sort)).Label + "  ▾";
        GridBtn.Background = (Brush)FindResource(s.ListView ? "Line" : "Accent");
        ListBtn.Background = (Brush)FindResource(s.ListView ? "Accent" : "Line");
        UpdateStatus();

        var rows = new List<object>();
        var cont = top && q == "" ? Continue() : new();
        bool none = s.Folders.Count == 0 && cont.Count == 0;
        Empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        Tools.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        AddBtn.Visibility = none ? Visibility.Hidden : Visibility.Visible;

        if (cont.Count > 0) { rows.Add(new HeadRow("続きを見る")); rows.Add(new ContRow(cont)); }

        var cards = new List<Card>();
        if (q != "")
        {
            var words = q.Split((char[])[' ', '　'], StringSplitOptions.RemoveEmptyEntries);
            var from = top ? _roots.Where(r => r.Node != null).SelectMany(r => r.Node!.All()) : Cur?.All() ?? [];
            cards.AddRange(Library.Sort(from.DistinctBy(v => v.Path).Where(v => words.All(w => v.FileName.Contains(w, StringComparison.CurrentCultureIgnoreCase))), s.Sort));
            rows.Add(new HeadRow($"「{q}」が名前に入っている動画：{cards.Count} 本"));
        }
        else if (top)
        {
            foreach (var p in s.Folders)
            {
                var r = _roots.FirstOrDefault(x => x.Path == p);
                if (r.Path == null && _scanning) continue;
                cards.Add(new FolderItem(p, r.Node));
            }
            if (s.Folders.Count > 0) rows.Add(new HeadRow("フォルダ"));
            else rows.Add(new HintRow("右上の「＋ フォルダを追加」を押すと、フォルダの中の動画がここに並びます。"));
        }
        else if (Cur is { } n)
        {
            var dirs = n.Dirs.Select(d => new FolderItem(d.Path, d));
            cards.AddRange(s.Sort switch
            {
                "new" => dirs.OrderByDescending(d => d.Node!.Newest),
                "size" => dirs.OrderByDescending(d => d.Node!.TotalSize),
                _ => dirs.OrderBy(d => d.Name, Natural.I),
            });
            cards.AddRange(Library.Sort(n.Files, s.Sort));
            if (cards.Count == 0) rows.Add(new HintRow("このフォルダには動画がありません。"));
        }
        else if (!_scanning) rows.Add(new HintRow("このフォルダは見つかりません。外付けのドライブや共有フォルダなら、つながっているか確かめて「更新」を押してください。"));

        if (s.ListView) rows.AddRange(cards.Select(c => new ListRow(c)));
        else
        {
            double w = Math.Max(200, List.ActualWidth - 14);
            int cols = Math.Max(1, (int)(w / 290));
            double cw = Math.Floor(w / cols) - 18;
            for (int i = 0; i < cards.Count; i += cols)
                rows.Add(new GridRow { Items = cards.GetRange(i, Math.Min(cols, cards.Count - i)), CardW = cw });
        }
        List.ItemsSource = rows;
        Dispatcher.BeginInvoke(() => Sv?.ScrollToVerticalOffset(off), DispatcherPriority.Loaded);
    }

    List<VideoItem> Continue() => Store.Data.Videos.Values
        .Where(r => !r.Done && r.Pos > 5 && r.At != default)
        .OrderByDescending(r => r.At).Take(24)
        .Where(r => File.Exists(r.Path)).Take(12)
        .Select(r => VideoItem.FromFile(r.Path)).ToList();

    void Go(Action change)
    {
        _scroll[PageKey] = Sv?.VerticalOffset ?? 0;
        change();
        Render(false);
    }

    public void ShowToast(string t, double sec = 4)
    {
        if (_player != null) { _player.Flash(t, sec); return; }
        ToastText.Text = t;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(sec);
        _toastTimer.Start();
    }

    // ---------------------------------------------------------------- 棚のボタン

    void Card_Click(object sender, RoutedEventArgs e)
    {
        if (e.Source != sender) return; // 中の「…」を押したとき
        var c = (Card)((FrameworkElement)sender).DataContext;
        if (c is FolderItem f)
        {
            if (f.Node == null) { ShowToast("このフォルダは見つかりません。つながっているか確かめて「更新」を押してください。"); return; }
            Go(() => { if (Search.Text != "") Search.Text = ""; _path.Push(f.Path); });
        }
        else PlayFromShelf((VideoItem)c);
    }

    void PlayFromShelf(VideoItem v, bool fromStart = false)
    {
        var list = _path.Count > 0 && Search.Text.Trim() == "" && Cur?.Files.Any(x => x.Path == v.Path) == true
            ? Library.Sort(Cur.Files, Store.S.Sort) : Siblings(v);
        Play(v, list, fromStart);
    }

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
            if (_path.Count == 0) Add("棚から外す（フォルダも動画も消えません）", () => RemoveFolder(f.Path));
        }
        else if (at.DataContext is VideoItem v)
        {
            var r = v.Rec;
            Add("再生する", () => PlayFromShelf(v));
            if (v.Watching) Add("はじめから再生する", () => PlayFromShelf(v, true));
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

    void Add_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "動画の入っているフォルダを選んでください", Multiselect = true };
        if (d.ShowDialog(this) == true) AddFolders(d.FolderNames);
    }

    void AddFolders(IEnumerable<string> dirs)
    {
        int n = 0;
        foreach (var d in dirs.Select(x => Path.GetFullPath(x)))
        {
            if (Store.S.Folders.Contains(d, StringComparer.OrdinalIgnoreCase)) { ShowToast("そのフォルダは、もう棚にあります。"); continue; }
            Store.S.Folders.Add(d); n++;
        }
        if (n == 0) return;
        Store.Save();
        _path.Clear();
        Rescan();
        Render(false);
    }

    void RemoveFolder(string p)
    {
        Store.S.Folders.RemoveAll(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase));
        _roots.RemoveAll(x => string.Equals(x.Path, p, StringComparison.OrdinalIgnoreCase));
        Store.Save();
        _path.Clear();
        Render(false);
        ShowToast("棚から外しました。フォルダも動画も、そのまま残っています。");
    }

    void Remove_Click(object s, RoutedEventArgs e) => RemoveFolder(_path.Last());
    void Explore_Click(object s, RoutedEventArgs e) => Explore(_path.Peek(), false);
    void Up_Click(object s, RoutedEventArgs e) => Up();
    void Up() { if (Search.Text != "") Search.Text = ""; else if (_path.Count > 0) Go(() => _path.Pop()); }
    void Refresh_Click(object s, RoutedEventArgs e) => Rescan();
    void Grid_Click(object s, RoutedEventArgs e) { Store.S.ListView = false; Store.Save(); Render(); }
    void List_Click(object s, RoutedEventArgs e) { Store.S.ListView = true; Store.Save(); Render(); }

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
        if (IsLoaded) { _layoutTimer.Stop(); _layoutTimer.Start(); }
    }

    void Cont_Wheel(object sender, MouseWheelEventArgs e)
    {
        var v = (ScrollViewer)sender;
        // Shift を押しながらなら横へ。ふつうのホイールは棚ぜんたいを縦に動かす
        if (Keyboard.Modifiers == ModifierKeys.Shift) v.ScrollToHorizontalOffset(v.HorizontalOffset - e.Delta);
        else Sv?.ScrollToVerticalOffset(Sv.VerticalOffset - e.Delta);
        e.Handled = true;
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
            if (dirs.Count > 0 && _player == null) AddFolders(dirs);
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
                Shelf.Visibility = Visibility.Collapsed;
                Toast.Visibility = Visibility.Collapsed;
                _player = new PlayerView(this);
                Root.Children.Add(_player);
            }
            await _player.Open(v, list, fromStart);
        }
        finally { _opening = false; }
    }

    public async Task BackToShelf(string? message = null)
    {
        if (_player == null) return;
        // 再生を止めるのに少しかかることがあるので、先に棚を見せて、片付けは裏でする
        var p = _player;
        _player = null;
        SetFull(false);
        SetMini(false);
        Title = "MediaPlayer";
        p.HideNow();
        _leaving = Finish(p);
        Shelf.Visibility = Visibility.Visible;
        Render(false);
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
        if (e.Key == Key.F5) { Rescan(); e.Handled = true; }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Search.Focus(); Search.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { Open_Click(this, e); e.Handled = true; }
        else if (e.Key == Key.Escape || e.Key == Key.Back && !Search.IsKeyboardFocused) { Up(); e.Handled = true; }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (_player == null && e.ChangedButton == MouseButton.XButton1) Up(); // マウスの「もどる」ボタン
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
