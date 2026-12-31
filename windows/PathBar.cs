using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MediaPlayerWin;

/// <summary>
/// 上の「場所の欄」。フォルダの名前と、見ている動画のファイル名を並べる。
/// 名前を押すとその場所、何もない所を押すと場所を打ちこめる。☆ でよく使う場所に入れる。
/// </summary>
public class PathBar : Border
{
    public event Action<string>? DirClicked;  // フォルダの名前を押した
    public event Action? FileClicked;         // ファイル名を押した
    public event Action<string>? Entered;     // 打ちこんで Enter を押した
    public event Action? StarClicked;
    public event Action? EditEnded;           // 打ちこみが終わった（キーを元の画面にもどすため）

    readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Grid _host = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Cursor = Cursors.IBeam, ClipToBounds = true, ToolTip = "何もない所を押すと、場所を打ちこめます（Ctrl と L）" };
    readonly TextBox _in = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(8, 0, 4, 0), VerticalContentAlignment = VerticalAlignment.Center, FontSize = 15, Visibility = Visibility.Collapsed };
    readonly Button _star;
    readonly List<(Button Crumb, TextBlock Gt, string Dir)> _dirs = new();
    Button? _more, _fileBtn; TextBlock? _moreGt;
    string _dir = "", _shown = "";
    string? _file;

    public PathBar()
    {
        Height = 38; BorderThickness = new Thickness(1);
        _star = Flat("☆"); _star.FontSize = 17; _star.Width = 36;
        _star.Click += (_, _) => StarClicked?.Invoke();
        _in.SetResourceReference(Control.ForegroundProperty, "Text");
        _in.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Text");
        _in.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Return or Key.Escape)) return;
            e.Handled = true;
            var t = _in.Text;
            End();
            if (e.Key == Key.Return) Entered?.Invoke(t);
        };
        _in.LostKeyboardFocus += (_, _) => End();
        var d = new DockPanel();
        DockPanel.SetDock(_star, Dock.Right);
        d.Children.Add(_star);
        var g = new Grid();
        _host.Children.Add(_row);
        g.Children.Add(_host); g.Children.Add(_in);
        d.Children.Add(g);
        Child = d;
        _host.MouseLeftButtonDown += (_, e) => { e.Handled = true; Edit(); };
        _host.SizeChanged += (_, _) => Fold();
    }

    static Button Flat(string text) => new()
    {
        Style = (Style)Application.Current.FindResource("Flat"), MinHeight = 28, Padding = new Thickness(6, 2, 6, 2), FontSize = 15,
        Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
    };
    static TextBlock Gt()
    {
        var t = new TextBlock { Text = "›", FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 1, 2), IsHitTestVisible = false };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
        return t;
    }

    /// <summary>file があるときは再生中の画面用で、「PC」は出さない。</summary>
    public void Set(string dir, string? file, bool star)
    {
        _dir = dir; _file = file;
        ((TextBlock)_star.Content).Text = star ? "★" : "☆";
        _star.ToolTip = $"「{Nav.Name(dir)}」を、よく使う場所" + (star ? "からはずす" : "に入れる");
        _star.Visibility = dir == Nav.Pc ? Visibility.Collapsed : Visibility.Visible;
        if (_shown == dir + "|" + file) return;
        _shown = dir + "|" + file;
        _row.Children.Clear(); _dirs.Clear();
        _more = Flat("…"); _moreGt = Gt();
        _more.Click += (s, _) => DirClicked?.Invoke((string)((Button)s).Tag);
        _row.Children.Add(_more); _row.Children.Add(_moreGt);
        var parts = new List<string>();
        for (string? p = dir; p != null && (file == null || p != Nav.Pc); p = Nav.Parent(p)) parts.Insert(0, p);
        foreach (var p in parts)
        {
            var b = Flat(Nav.Name(p)); b.ToolTip = p == Nav.Pc ? null : p;
            b.Click += (_, _) => DirClicked?.Invoke(p);
            var gt = Gt();
            _dirs.Add((b, gt, p));
            _row.Children.Add(b); _row.Children.Add(gt);
        }
        _fileBtn = null;
        if (file != null)
        {
            _fileBtn = Flat(System.IO.Path.GetFileName(file)); _fileBtn.ToolTip = file; _fileBtn.FontWeight = FontWeights.SemiBold;
            _fileBtn.Click += (_, _) => FileClicked?.Invoke();
            _row.Children.Add(_fileBtn);
        }
        else if (_dirs.Count > 0) _dirs[^1].Gt.Visibility = Visibility.Collapsed;
        Fold();
    }

    /// <summary>入りきらないときは、上のフォルダから「…」にまとめる。</summary>
    void Fold()
    {
        if (_more == null || _host.ActualWidth <= 0) return;
        double room = _host.ActualWidth - 6;
        var last = _fileBtn ?? _dirs.LastOrDefault().Crumb;
        if (last == null) return;
        last.MaxWidth = double.PositiveInfinity;
        double W(UIElement e) { e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return e.DesiredSize.Width; }
        _more.Visibility = _moreGt!.Visibility = Visibility.Visible;
        double more = W(_more) + W(_moreGt);
        foreach (var d in _dirs) { d.Crumb.Visibility = Visibility.Visible; if (d.Crumb != last) d.Gt.Visibility = Visibility.Visible; }
        double sum = _row.Children.Cast<UIElement>().Where(x => x != _more && x != _moreGt && x.Visibility == Visibility.Visible).Sum(W);
        bool folded = false;
        foreach (var d in _dirs)
        {
            if (sum + (folded ? more : 0) <= room || d.Crumb == last) break;
            sum -= W(d.Crumb) + W(d.Gt);
            d.Crumb.Visibility = d.Gt.Visibility = Visibility.Collapsed;
            _more.Tag = _more.ToolTip = d.Dir;
            folded = true;
        }
        if (!folded) _more.Visibility = _moreGt.Visibility = Visibility.Collapsed;
        double over = sum + (folded ? more : 0) - room;
        if (over > 0) last.MaxWidth = Math.Max(40, W(last) - over);
    }

    public bool Editing => _in.Visibility == Visibility.Visible;

    public void Edit()
    {
        if (Editing) return;
        _in.Text = _file ?? (_dir == Nav.Pc ? "" : _dir);
        _in.Visibility = Visibility.Visible;
        _host.Visibility = Visibility.Hidden;
        Window.GetWindow(this)?.Activate();
        _in.Focus();
        _in.SelectAll();
    }

    void End()
    {
        if (!Editing) return;
        _in.Visibility = Visibility.Collapsed;
        _host.Visibility = Visibility.Visible;
        EditEnded?.Invoke();
    }
}
