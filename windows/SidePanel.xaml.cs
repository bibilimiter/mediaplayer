using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MediaPlayerWin;

/// <summary>
/// 再生中に左はしへ出る一覧。左＝場所とフォルダ（▸ で開ける）、右＝そのフォルダの中身。
/// 動画を1回押すと、再生画面のまま切りかわる。
/// </summary>
public partial class SidePanel : UserControl
{
    static readonly (string Key, string Label)[] Sorts = { ("name", "名前"), ("date", "日付"), ("size", "大きさ"), ("pos", "見た順") };

    MainWindow _win = null!;
    string? _cur;              // 出しているフォルダ
    string? _forVideo;         // どの動画のときに出した一覧か（変わったら、その動画のフォルダから出し直す）
    string _playing = "";
    readonly Stack<string> _back = new(), _fwd = new();
    readonly HashSet<string> _open = new(StringComparer.OrdinalIgnoreCase);                  // 開いているフォルダ
    readonly Dictionary<string, List<string>> _kids = new(StringComparer.OrdinalIgnoreCase); // その中のフォルダ
    List<FolderItem> _dirs = new();
    List<VideoItem> _files = new();
    int _gen;

    public SidePanel()
    {
        InitializeComponent();
        Visibility = Visibility.Collapsed;
    }

    public void Init(MainWindow w) => _win = w;
    public bool Shown => Visibility == Visibility.Visible;
    public bool Typing => Q.IsKeyboardFocused;
    /// <summary>場所の欄から出したときは、カーソルが一覧に入るまでは隠さない。</summary>
    public bool Pinned { get; set; }

    /// <summary>出す。dir が無ければ、再生している動画のフォルダか、前に出していた所。</summary>
    public async void Show(string playing, string? dir = null)
    {
        Visibility = Visibility.Visible;
        _playing = playing;
        bool same = Nav.Same(_forVideo, playing) && _cur != null;
        _forVideo = playing;
        _kids.Clear(); // 出すたびに読み直す
        Go(dir ?? (same ? _cur! : Nav.Parent(playing) ?? Nav.Pc), dir == null);
        await _win.LoadPlaces();
        if (Shown) DrawTree();
    }

    public void Hide()
    {
        if (!Shown) return;
        Visibility = Visibility.Collapsed;
        Pinned = false;
        Q.Text = "";
    }

    /// <summary>別の動画に切りかわったとき。</summary>
    public void Playing(string path)
    {
        if (Shown && _files.Any(f => Nav.Same(f.Path, path))) _forVideo = path; // 出しているフォルダのままにする
        _playing = path;
        foreach (var f in _files) f.On = Nav.Same(f.Path, path);
    }

    public void Fit(double zoom)
    {
        Body.LayoutTransform = new ScaleTransform(zoom, zoom);
        Body.Tag = Math.Min(230, Width / zoom * 0.36);
        Frame.CornerRadius = Look.Now.Drawer ? new CornerRadius(0) : (CornerRadius)FindResource("RMenu");
    }

    // ---------------------------------------------------------------- フォルダを読む

    async void Go(string dir, bool hist = false)
    {
        if (!hist && _cur != null && !Nav.Same(_cur, dir)) { _back.Push(_cur); _fwd.Clear(); }
        bool moved = !Nav.Same(_cur, dir);
        int gen = ++_gen;
        _cur = dir;
        if (moved) { Q.Text = ""; _dirs = new(); _files = new(); DrawFiles("読んでいます…"); }
        // 左の欄で、いまのフォルダまで開いておく
        var need = new List<string>();
        for (var p = Nav.Parent(dir); p != null && p != Nav.Pc; p = Nav.Parent(p)) _open.Add(p);
        foreach (var p in _open) if (!_kids.ContainsKey(p)) need.Add(p);
        DrawTree();
        var (r, kids) = await Task.Run(() => (_win.ReadDir(dir), need.Select(p => (p, Library.SubDirs(p))).ToList()));
        foreach (var (p, l) in kids) _kids[p] = l;
        if (gen != _gen) return;
        (_dirs, _files) = (r.Item1, r.Item2);
        DrawTree();
        DrawFiles(r.Item3);
        if (!moved) return;
        ShowRow(Tree, Tree.Items.OfType<Place>().LastOrDefault(x => x.On), false);
        ShowRow(Files, Files.Items.OfType<Card>().FirstOrDefault(x => x.On), true);
    }

    void DrawTree()
    {
        if (_cur == null) return;
        var set = _win.PlacesNow;
        var rows = new List<object> { new HeadRow("よく使う場所") };
        rows.AddRange(set.Quick.Select(p => Row(p.Name, p.Path, p.Icon, 0, false)));
        rows.Add(new HeadRow("PC"));
        void Walk(string name, string path, string icon, int level)
        {
            rows.Add(Row(name, path, icon, level, true));
            if (_open.Contains(path) && _kids.TryGetValue(path, out var l)) foreach (var k in l) Walk(Nav.Name(k), k, "dir", level + 1);
        }
        foreach (var d in set.Drives) Walk(d.Name, d.Path, d.Icon, 0);
        if (set.Recent.Count > 0) rows.Add(new HeadRow("最近見た動画"));
        rows.AddRange(set.Recent.Take(8).Select(p => new Place(p.Name, p.Path, p.Icon) { IsFile = true, Tree = true }));
        Keep(Tree, rows);

        Place Row(string name, string path, string icon, int level, bool fold) =>
            new(name, path, icon) { Tree = true, Level = level, CanFold = fold, Open = _open.Contains(path), On = Nav.Same(path, _cur) };
    }

    void DrawFiles(string? message = null)
    {
        if (_cur == null) return;
        Where.Text = _cur == Nav.Pc ? "PC" : _cur; Where.ToolTip = Where.Text;
        BackBtn.IsEnabled = _back.Count > 0; FwdBtn.IsEnabled = _fwd.Count > 0; UpBtn.IsEnabled = _cur != Nav.Pc;
        SortBtn.Content = Sorts.FirstOrDefault(x => x.Key == Store.S.Sort).Label ?? Sorts[0].Label;
        DirBtn.Content = Store.S.Desc == true ? "▼" : "▲";
        var q = Q.Text.Trim();
        var rows = Library.Sort(_dirs).Cast<Card>().Concat(Library.Sort(_files)).Where(x => q == "" || Library.Hit(x.Label, q)).ToList();
        foreach (var f in _files) f.On = Nav.Same(f.Path, _playing);
        Msg.Text = message ?? (rows.Count > 0 ? "" : q != "" ? "合うものはありません" : "フォルダも動画もありません");
        Keep(Files, rows);
    }

    static ScrollViewer? Sv(ItemsControl c) => c.Template?.FindName("Sv", c) as ScrollViewer;
    /// <summary>中身を入れかえても、見ていた所からずれないようにする。</summary>
    static void Keep(ItemsControl c, System.Collections.IEnumerable rows)
    {
        double at = Sv(c)?.VerticalOffset ?? 0;
        c.ItemsSource = rows;
        c.UpdateLayout();
        Sv(c)?.ScrollToVerticalOffset(at);
    }

    void ShowRow(ItemsControl c, object? item, bool middle) => Dispatcher.BeginInvoke(() =>
    {
        if (Sv(c) is not { } sv) return;
        int i = item == null ? -1 : c.Items.IndexOf(item);
        if (i < 0) { if (middle) sv.ScrollToTop(); return; }
        // 見出しの高さが少しちがうだけなので、行の割合で場所を決めれば足りる
        double y = sv.ExtentHeight * i / Math.Max(1, c.Items.Count), h = sv.ViewportHeight;
        if (middle || y < sv.VerticalOffset || y > sv.VerticalOffset + h - 40) sv.ScrollToVerticalOffset(y - h / 2);
    }, DispatcherPriority.Loaded);

    // ---------------------------------------------------------------- 押したとき

    async void Tree_Click(object s, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { DataContext: Place p } b) return;
        if (b.Tag as string == "fold")
        {
            if (!_open.Remove(p.Path))
            {
                _open.Add(p.Path);
                if (!_kids.ContainsKey(p.Path)) _kids[p.Path] = await Task.Run(() => Library.SubDirs(p.Path));
            }
            DrawTree();
        }
        else if (p.IsFile) _win.PlayPath(p.Path);
        else Go(p.Path);
    }

    void Files_Click(object s, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { DataContext: Card c }) return;
        if (c is FolderItem) Go(c.Path);
        else if (Nav.Same(c.Path, _playing)) Hide();
        else _win.Play((VideoItem)c, Library.Sort(_files));
    }

    void Back_Click(object s, RoutedEventArgs e) { if (_back.Count == 0) return; _fwd.Push(_cur!); Go(_back.Pop(), true); }
    void Fwd_Click(object s, RoutedEventArgs e) { if (_fwd.Count == 0) return; _back.Push(_cur!); Go(_fwd.Pop(), true); }
    void Up_Click(object s, RoutedEventArgs e) { if (Nav.Parent(_cur!) is { } p) Go(p); }
    void Sort_Click(object s, RoutedEventArgs e)
    {
        var k = Sorts[(Array.FindIndex(Sorts, x => x.Key == Store.S.Sort) + 1) % Sorts.Length].Key;
        Library.SortBy(k, k != "name");
        DrawFiles();
    }
    void Dir_Click(object s, RoutedEventArgs e) { Library.SortBy(Store.S.Sort, Store.S.Desc != true); DrawFiles(); }
    void Q_Changed(object s, TextChangedEventArgs e)
    {
        Hint.Visibility = Q.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        if (Shown) DrawFiles();
    }
}

/// <summary>前半を「…」でちぢめ、後半はいつも全部見せる1行の文字。</summary>
public class MidTrim : Panel
{
    readonly TextBlock _a = new() { TextTrimming = TextTrimming.CharacterEllipsis }, _b = new();
    public MidTrim() { Children.Add(_a); Children.Add(_b); }
    public static readonly DependencyProperty HeadProperty = DependencyProperty.Register(nameof(Head), typeof(string), typeof(MidTrim), new PropertyMetadata("", (d, e) => ((MidTrim)d)._a.Text = (string)e.NewValue));
    public static readonly DependencyProperty TailProperty = DependencyProperty.Register(nameof(Tail), typeof(string), typeof(MidTrim), new PropertyMetadata("", (d, e) => ((MidTrim)d)._b.Text = (string)e.NewValue));
    public string Head { get => (string)GetValue(HeadProperty); set => SetValue(HeadProperty, value); }
    public string Tail { get => (string)GetValue(TailProperty); set => SetValue(TailProperty, value); }
    protected override Size MeasureOverride(Size a)
    {
        _b.Measure(a);
        _a.Measure(new Size(Math.Max(0, a.Width - _b.DesiredSize.Width), a.Height));
        return new Size(_a.DesiredSize.Width + _b.DesiredSize.Width, Math.Max(_a.DesiredSize.Height, _b.DesiredSize.Height));
    }
    protected override Size ArrangeOverride(Size f)
    {
        double w = Math.Min(_a.DesiredSize.Width, Math.Max(0, f.Width - _b.DesiredSize.Width));
        _a.Arrange(new Rect(0, 0, w, f.Height));
        _b.Arrange(new Rect(w, 0, _b.DesiredSize.Width, f.Height));
        return f;
    }
}
