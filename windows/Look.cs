using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace MediaPlayerWin;

/// <summary>見た目（色・角の丸み・並べ方）。App の Resources を入れかえるので、開いている画面にもすぐ出る。</summary>
public class Look
{
    public required string Key, Name, Note;
    public Dictionary<string, object> R = new();
    // 並べ方のちがい
    public bool Drawer;        // 設定（歯車）などを、右はしに上から下まで出す
    public bool Grouped;       // 項目を、ひとかたまりずつ囲む（見出しなし）
    public bool Ruled;         // かたまりの間に線を引く
    public bool Tiles;         // 項目を2列のタイルで並べる
    public bool LowPlay;       // 再生ボタンを、真ん中ではなく下の帯に置く
    public double MenuW = 348;
    public Thickness Dock, DockPad;
    public double DockMax = double.PositiveInfinity;

    public static Look Now { get; private set; } = null!;

    static Color C(string s) => (Color)ColorConverter.ConvertFromString(s);
    /// <summary>"#色" か "角度:#色,#色,…"（左から右が 0、上から下が 90）。</summary>
    static Brush B(string s)
    {
        Brush b;
        int i = s.IndexOf(':');
        if (i < 0) b = new SolidColorBrush(C(s));
        else
        {
            var cs = s[(i + 1)..].Split(',');
            b = new LinearGradientBrush(new GradientStopCollection(cs.Select((c, n) => new GradientStop(C(c), n / (double)(cs.Length - 1)))), double.Parse(s[..i]));
        }
        b.Freeze();
        return b;
    }

    static Look Make(string key, string name, string note, string brushes, string radii, Action<Look> more)
    {
        var l = new Look { Key = key, Name = name, Note = note };
        foreach (var x in brushes.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)) { var p = x.Split('=', 2); l.R[p[0]] = B(p[1]); }
        foreach (var x in radii.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = x.Split('='); var n = p[1].Split(',').Select(double.Parse).ToArray();
            l.R[p[0]] = n.Length == 1 ? new CornerRadius(n[0]) : new CornerRadius(n[0], n[1], n[2], n[3]);
        }
        l.R["TSide"] = new Thickness(0, 0, 1, 0); l.R["MSide"] = new Thickness(0);
        l.R["TRow"] = new Thickness(0, 0, 0, 1); l.R["MRow"] = new Thickness(0, 0, 14, 0);
        l.R["TSel"] = new Thickness(0);
        more(l);
        return l;
    }

    public static readonly Look[] All =
    {
        Make("cinema", "シネマ", "黒と金", """
            Bg=#0B0A09 Panel=#1A1714 Line=#2F2A23 Hover=#5A5040 Text=#F4EFE6 Sub=#A59D8F Accent=#D9B36A Field=#14110E
            BtnBg=#1C1814 BtnLine=#3A342B BtnHi=#D9B36A PriBg=#00000000 PriFg=#D9B36A PriLine=#D9B36A ActBg=#33D9B36A ActFg=#D9B36A
            GlassBg=#59000000 GlassLine=#00FFFFFF MenuBg=0:#EB0B0A09,#FA0B0A09 MenuLine=#55D9B36A HeadFg=#D9B36A GrpBg=#00000000 ItemHi=#22D9B36A
            DockBg=#00000000 DockLine=#00000000 RoundBg=#00000000 RoundLine=#00000000 PlayBg=#59000000 PlayFg=#FFFFFF PlayLine=#FFFFFF
            HeadBar=#0B0A09 SideBg=#0B0A09 SideLine=#2A2620 SelBg=0:#33D9B36A,#00D9B36A SelFg=#D9B36A RowBg=#01000000 RowLine=#231F1A RowHi=0:#2ED9B36A,#00D9B36A
            FolderIc=#D9B36A TogOff=#45FFFFFF Knob=#FFFFFF
            """, "RBtn=2 RGlass=2 RMenu=0 RGrp=0 RItem=2 RDock=0 RSide=0 RRow=0 RSel=0 RField=2",
            l => { l.Drawer = true; l.MenuW = 372; l.Dock = new(24, 0, 24, 12); l.DockPad = new(0); l.R["TSel"] = new Thickness(2, 0, 0, 0); }),

        Make("float", "フロート", "半透明の丸いパネル", """
            Bg=60:#1A2036,#10131F,#1D1A30 Panel=#262D42 Line=#3A4258 Hover=#5B6580 Text=#FFFFFF Sub=#B9C1D0 Accent=#5AA9FF Field=#1AFFFFFF
            BtnBg=#1AFFFFFF BtnLine=#1AFFFFFF BtnHi=#80FFFFFF PriBg=#FFFFFF PriFg=#111827 PriLine=#FFFFFF ActBg=#FFFFFF ActFg=#111827
            GlassBg=#B81C2233 GlassLine=#26FFFFFF MenuBg=#E61C2233 MenuLine=#2EFFFFFF HeadFg=#B9C1D0 GrpBg=#12FFFFFF ItemHi=#1FFFFFFF
            DockBg=#D91C2233 DockLine=#26FFFFFF RoundBg=#B01C2233 RoundLine=#26FFFFFF PlayBg=#FFFFFF PlayFg=#111827 PlayLine=#FFFFFF
            HeadBar=#00000000 SideBg=#0DFFFFFF SideLine=#00000000 SelBg=#22FFFFFF SelFg=#FFFFFF RowBg=#0DFFFFFF RowLine=#00000000 RowHi=#24FFFFFF
            FolderIc=#9ACCFF TogOff=#2EFFFFFF Knob=#FFFFFF
            """, "RBtn=17 RGlass=21 RMenu=24 RGrp=16 RItem=0 RDock=26 RSide=22 RRow=16 RSel=13 RField=19",
            l => { l.Grouped = true; l.Dock = new(120, 0, 120, 18); l.DockPad = new(20, 8, 20, 8); l.DockMax = 1400; l.R["TSide"] = new Thickness(0); l.R["MSide"] = new Thickness(18, 4, 0, 18); l.R["TRow"] = new Thickness(0); l.R["MRow"] = new Thickness(0, 0, 14, 2); }),

        Make("win11", "Windows 11 風", "設定画面と同じ雰囲気", """
            Bg=#202020 Panel=#2C2C2C Line=#3D3D3D Hover=#5A5A5A Text=#FFFFFF Sub=#ADADAD Accent=#4CC2FF Field=#2D2D2D
            BtnBg=#0FFFFFFF BtnLine=#1CFFFFFF BtnHi=#60FFFFFF PriBg=#4CC2FF PriFg=#000000 PriLine=#4CC2FF ActBg=#30FFFFFF ActFg=#FFFFFF
            GlassBg=#CC2C2C2C GlassLine=#14FFFFFF MenuBg=#FA2C2C2C MenuLine=#1AFFFFFF HeadFg=#ADADAD GrpBg=#00000000 ItemHi=#14FFFFFF
            DockBg=#F2202020 DockLine=#14FFFFFF RoundBg=#00000000 RoundLine=#00000000 PlayBg=#4CC2FF PlayFg=#111111 PlayLine=#4CC2FF
            HeadBar=#1A1A1A SideBg=#202020 SideLine=#0FFFFFFF SelBg=#14FFFFFF SelFg=#FFFFFF RowBg=#08FFFFFF RowLine=#00000000 RowHi=#17FFFFFF
            FolderIc=#FFD166 TogOff=#45FFFFFF Knob=#FFFFFF
            """, "RBtn=5 RGlass=5 RMenu=8 RGrp=0 RItem=5 RDock=0 RSide=0 RRow=5 RSel=5 RField=5",
            l => { l.Ruled = true; l.LowPlay = true; l.Dock = new(0); l.DockPad = new(20, 6, 20, 8); l.R["TRow"] = new Thickness(0); l.R["MRow"] = new Thickness(0, 0, 14, 1); l.R["TSel"] = new Thickness(3, 0, 0, 0); }),

        Make("night", "ナイト", "紺に水色と紫の光", """
            Bg=60:#080C1C,#0B0F26,#1E1642 Panel=#0F1738 Line=#24346B Hover=#3F5AA8 Text=#EAF4FF Sub=#8FA3C8 Accent=#27D3FF Field=#111A3C
            BtnBg=#111A3C BtnLine=#4427D3FF BtnHi=#27D3FF PriBg=0:#27D3FF,#9A5BFF PriFg=#050A1C PriLine=#00000000 ActBg=0:#27D3FF,#9A5BFF ActFg=#050A1C
            GlassBg=#B30A1230 GlassLine=#5527D3FF MenuBg=#F00A1130 MenuLine=#8827D3FF HeadFg=#27D3FF GrpBg=#16204A ItemHi=30:#5527D3FF,#669A5BFF
            DockBg=#00000000 DockLine=#00000000 RoundBg=#00000000 RoundLine=#00000000 PlayBg=#CC0A1230 PlayFg=#EAF4FF PlayLine=#27D3FF
            HeadBar=#00000000 SideBg=#00000000 SideLine=#00000000 SelBg=0:#4027D3FF,#309A5BFF SelFg=#EAF4FF RowBg=#101838 RowLine=#00000000 RowHi=0:#3327D3FF,#559A5BFF
            FolderIc=#27D3FF TogOff=#38FFFFFF Knob=#FFFFFF
            """, "RBtn=3,10,3,10 RGlass=4,12,4,12 RMenu=4,20,4,20 RGrp=3,11,3,11 RItem=3,11,3,11 RDock=0 RSide=0 RRow=3,14,3,14 RSel=3,12,3,12 RField=3,12,3,12",
            l => { l.Tiles = true; l.MenuW = 384; l.Dock = new(24, 0, 24, 12); l.DockPad = new(0); l.R["TRow"] = new Thickness(0); l.R["MRow"] = new Thickness(0, 0, 14, 3); }),
    };

    public static void Apply(string key)
    {
        Now = All.FirstOrDefault(x => x.Key == key) ?? All[1];
        foreach (var (k, v) in Now.R) Application.Current.Resources[k] = v;
        App.SetBar(Store.S.BarColor);
    }
}

/// <summary>ボタンの形を見た目ごとに変えるための、付けたしの設定。</summary>
public static class Ui
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached("Radius", typeof(CornerRadius), typeof(Ui), new PropertyMetadata(new CornerRadius(8)));
    public static CornerRadius GetRadius(DependencyObject o) => (CornerRadius)o.GetValue(RadiusProperty);
    public static void SetRadius(DependencyObject o, CornerRadius v) => o.SetValue(RadiusProperty, v);
    /// <summary>選ばれているか（一覧を開いている、いまの並べ方、など）。</summary>
    public static readonly DependencyProperty OnProperty = DependencyProperty.RegisterAttached("On", typeof(bool), typeof(Ui), new PropertyMetadata(false));
    public static bool GetOn(DependencyObject o) => (bool)o.GetValue(OnProperty);
    public static void SetOn(DependencyObject o, bool v) => o.SetValue(OnProperty, v);
}

/// <summary>線で描いた絵。色はまわりの文字と同じになる。</summary>
public class LineIcon : FrameworkElement
{
    static readonly Dictionary<string, Geometry> Shapes = new Dictionary<string, string>
    {
        ["mark"] = "M6,3 h12 v18 l-6,-4.5 L6,21 z",
        ["clock"] = "M12,7 v5 l3.5,2 M12,3 a9,9 0 1 0 0,18 a9,9 0 0 0 0,-18 z",
        ["full"] = "M4,9 V4 h5 M15,4 h5 v5 M20,15 v5 h-5 M9,20 H4 v-5",
        ["mini"] = "M3,5 h18 v14 H3 z M12,12 h7 v5 h-7 z",
        ["next"] = "M5,5 l9,7 -9,7 z M18,5 v14",
        ["prev"] = "M19,5 l-9,7 9,7 z M6,5 v14",
        ["bar"] = "M3,12 h18 M9,8.5 v7",
        ["color"] = "M12,3 a9,9 0 1 0 0,18 c1.6,0 2,-1 1.4,-2.2 c-0.7,-1.4 0.2,-2.8 1.8,-2.8 H18 a3,3 0 0 0 3,-3 c0,-5.5 -4,-10 -9,-10 z M7.5,11 h0.01 M10,7.2 h0.01 M14.5,7.2 h0.01",
        ["look"] = "M4,4 h7 v7 H4 z M13,4 h7 v7 h-7 z M4,13 h7 v7 H4 z M13,13 h7 v7 h-7 z",
        ["shot"] = "M4,7 h4 l1.5,-2.5 h5 L16,7 h4 v12 H4 z M12,16.2 a3.4,3.4 0 1 0 0,-6.8 a3.4,3.4 0 0 0 0,6.8 z",
        ["chip"] = "M7,7 h10 v10 H7 z M10,3 v4 M14,3 v4 M10,17 v4 M14,17 v4 M3,10 h4 M3,14 h4 M17,10 h4 M17,14 h4",
        ["help"] = "M12,3 a9,9 0 1 0 0,18 a9,9 0 0 0 0,-18 z M9.5,9.5 a2.5,2.5 0 1 1 3.5,2.3 c-0.7,0.3 -1,0.8 -1,1.7 M12,16.8 h0.01",
        ["sub"] = "M3,5 h18 v14 H3 z M6.5,12 h4 M13,12 h4.5 M6.5,15.5 h7 M16,15.5 h1.5",
        ["speed"] = "M4,17 a9,9 0 1 1 16,0 M12,14 l4,-5",
        ["gear"] = "M10.21,5.34 L10.42,2.53 L13.58,2.53 L13.79,5.34 L15.45,6.02 L17.57,4.18 L19.82,6.43 L17.98,8.55 L18.66,10.21 L21.47,10.42 L21.47,13.58 L18.66,13.79 L17.98,15.45 L19.82,17.57 L17.57,19.82 L15.45,17.98 L13.79,18.66 L13.58,21.47 L10.42,21.47 L10.21,18.66 L8.55,17.98 L6.43,19.82 L4.18,17.57 L6.02,15.45 L5.34,13.79 L2.53,13.58 L2.53,10.42 L5.34,10.21 L6.02,8.55 L4.18,6.43 L6.43,4.18 L8.55,6.02 z M12,8.9 a3.1,3.1 0 1 0 0,6.2 a3.1,3.1 0 0 0 0,-6.2 z",
        ["chap"] = "M8,6 h12 M8,12 h12 M8,18 h12 M4,6 h0.01 M4,12 h0.01 M4,18 h0.01",
        ["vol"] = "M4,9.5 v5 h3.5 L12,18.5 v-13 L7.5,9.5 z M15.5,9 a4,4 0 0 1 0,6 M18,6.5 a8,8 0 0 1 0,11",
        ["mute"] = "M4,9.5 v5 h3.5 L12,18.5 v-13 L7.5,9.5 z M15.5,9.5 l5,5 M20.5,9.5 l-5,5",
        ["back"] = "M15,5 l-7,7 7,7",
        ["right"] = "M9,5 l7,7 -7,7",
        ["left2"] = "M19,12 H5 M11,18 l-6,-6 6,-6",
        ["right2"] = "M5,12 h14 M13,6 l6,6 -6,6",
        ["up"] = "M12,19 V5 M6,11 l6,-6 6,6",
        ["folder"] = "M3,6 h6.5 l2,2.5 H21 V19 H3 z",
        ["film"] = "M4,5 h16 v14 H4 z M8,5 v14 M16,5 v14 M4,9.5 h4 M4,14.5 h4 M16,9.5 h4 M16,14.5 h4",
        ["desk"] = "M3,5 h18 v11 H3 z M9,20 h6 M12,16 v4",
        ["down"] = "M12,4 v11 M7,11 l5,5 5,-5 M5,20 h14",
        ["drive"] = "M3,13 h18 v6 H3 z M5.5,5 h13 L21,13 H3 z M17,16 h0.01",
        ["search"] = "M10.5,4 a6.5,6.5 0 1 0 0,13 a6.5,6.5 0 0 0 0,-13 z M15.5,15.5 L21,21",
        ["b10"] = "M5,9 a8,8 0 1 1 -1,4 M4.5,4.5 V9 H9",
        ["f10"] = "M19,9 a8,8 0 1 0 1,4 M19.5,4.5 V9 H15",
        ["sound"] = "M4,10 v4 M8,7 v10 M12,4 v16 M16,8 v8 M20,10.5 v3",
        ["boost"] = "M4,19 L20,19 20,5 z",
    }.ToDictionary(x => x.Key, x => { var g = Geometry.Parse(x.Value); g.Freeze(); return g; });

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(LineIcon), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(LineIcon), new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(LineIcon),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));
    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public LineIcon() { IsHitTestVisible = false; HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center; }
    protected override System.Windows.Size MeasureOverride(System.Windows.Size a) => new(Size, Size);
    protected override void OnRender(DrawingContext dc)
    {
        Draw(dc, Kind, Size, Foreground);
    }
    public static void Draw(DrawingContext dc, string kind, double size, Brush color)
    {
        if (!Shapes.TryGetValue(kind, out var g)) return;
        dc.PushTransform(new ScaleTransform(size / 24, size / 24));
        dc.DrawGeometry(null, new Pen(color, 1.7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, g);
        dc.Pop();
    }
}

/// <summary>オン・オフのスイッチの絵（押すのは行全体）。</summary>
public class SwitchMark : FrameworkElement
{
    readonly bool _on;
    public SwitchMark(bool on) { _on = on; IsHitTestVisible = false; VerticalAlignment = VerticalAlignment.Center; }
    static Brush Br(string k) => (Brush)Application.Current.FindResource(k);
    protected override Size MeasureOverride(Size a) => new(36, 20);
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRoundedRectangle(Br(_on ? "Accent" : "TogOff"), null, new Rect(0, 0, 36, 20), 10, 10);
        dc.DrawEllipse(Br("Knob"), null, new Point(_on ? 26 : 10, 10), 7, 7);
    }
}
