using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MediaPlayerWin;

/// <summary>場所（フォルダ）の名前の計算。</summary>
public static class Nav
{
    public const string Pc = "*pc"; // 「PC」（ドライブの一覧）の仮の場所

    public static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    public static bool IsRoot(string p) => p != Pc && Parent(p) == Pc;

    /// <summary>1つ上。ドライブの上は「PC」、その上は無い（null）。</summary>
    public static string? Parent(string p)
    {
        if (p == Pc) return null;
        try { return Path.GetDirectoryName(p.Length > 3 ? p.TrimEnd('\\') : p) ?? Pc; }
        catch (ArgumentException) { return Pc; }
    }

    public static string Name(string p)
    {
        if (p == Pc) return "PC";
        var n = Path.GetFileName(p.TrimEnd('\\'));
        return n == "" ? p.TrimEnd('\\') : n;
    }

    /// <summary>打ちこまれた場所を、きちんとした形に直す。はじめから全部書かれていなければ null。</summary>
    public static string? Clean(string t)
    {
        t = Environment.ExpandEnvironmentVariables(t.Trim().Trim('"')).Replace('/', '\\');
        if (t.Length == 2 && t[1] == ':') t += "\\";
        try { return Path.IsPathFullyQualified(t) ? Path.GetFullPath(t) : null; }
        catch (Exception x) when (x is ArgumentException or NotSupportedException or IOException) { return null; }
    }
}

/// <summary>左の欄の1行（場所か、最近見た動画）。</summary>
public class Place(string name, string path, string icon) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name => name;
    public string Path => path;
    public string Icon => icon;
    public bool Mine { get; init; }     // ☆ で入れたフォルダ
    public bool IsFile { get; init; }   // 最近見た動画
    public bool Tree { get; init; }     // 開いてたどれる一覧の中か（▸ の場所をあける）
    public bool CanFold { get; init; }
    public bool Open { get; init; }
    public int Level { get; init; }
    public string Fold => !CanFold ? "" : Open ? "▾" : "▸";
    public Visibility FoldVis => Tree ? Visibility.Visible : Visibility.Collapsed;
    public Thickness Indent => new(Level * 14, 0, 0, 0);
    public string? Tip => path == Nav.Pc ? null : path;
    bool _on;
    public bool On { get => _on; set { if (_on != value) { _on = value; PropertyChanged?.Invoke(this, new(nameof(On))); } } }
}

/// <summary>左の欄に出すもの：よく使う場所・ドライブ・最近見た動画。読むのに時間がかかることがあるので、裏で呼ぶ。</summary>
public record PlaceSet(List<Place> Quick, List<Place> Drives, List<Place> Recent)
{
    public static readonly PlaceSet Empty = new(new(), new(), new());

    public static PlaceSet Read(List<string> mine, List<VideoRec> seen)
    {
        var quick = new List<Place>();
        void Known(string name, string path) { if (path != "" && Directory.Exists(path)) quick.Add(new Place(name, path, "p:" + path)); }
        Known("デスクトップ", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Known("ダウンロード", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        Known("ビデオ", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        quick.AddRange(mine.Select(f => new Place(Nav.Name(f), f, "dir") { Mine = true }));

        var drives = new List<Place>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                var n = d.Name.TrimEnd('\\');
                drives.Add(new Place(d.VolumeLabel == "" ? $"ドライブ ({n})" : $"{d.VolumeLabel} ({n})", d.Name, "p:" + d.Name));
            }
            catch (Exception x) { Store.Log("drive " + d.Name + ": " + x.Message); }
        }

        var recent = seen.Where(r => r.At != default).OrderByDescending(r => r.At).Take(30).Where(r => File.Exists(r.Path)).Take(12)
            .Select(r => new Place(Path.GetFileNameWithoutExtension(r.Path), r.Path, Icons.Of(r.Path)) { IsFile = true }).ToList();
        return new(quick, drives, recent);
    }
}

/// <summary>
/// Windows のアイコン。"dir"＝フォルダ、"pc"＝PC、".mp4"＝その種類（関連付けたソフトの絵）、"p:場所"＝ドライブやデスクトップなど。
/// もらうのに時間がかかることがあるので裏で読み、読めたら描き直す。
/// </summary>
public static class Icons
{
    static readonly Dictionary<string, ImageSource?> Got = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, List<SysIcon>> Waiting = new(StringComparer.OrdinalIgnoreCase);

    public static string Of(string file) => Path.GetExtension(file).ToLowerInvariant();

    public static ImageSource? Get(string key, SysIcon who)
    {
        if (Got.TryGetValue(key, out var img)) return img;
        if (Waiting.TryGetValue(key, out var l)) { if (!l.Contains(who)) l.Add(who); return null; }
        Waiting[key] = new() { who };
        _ = Load(key);
        return null;
    }

    static async Task Load(string key)
    {
        ImageSource? img = null;
        try { img = await Task.Run(() => Read(key)); }
        catch (Exception x) { Store.Log("icon " + key + ": " + x.Message); }
        Got[key] = img;
        if (Waiting.Remove(key, out var l)) foreach (var x in l) x.InvalidateVisual();
    }

    static ImageSource? Read(string key)
    {
        IntPtr h;
        if (key == "pc")
        {
            var s = new StockInfo { cb = (uint)Marshal.SizeOf<StockInfo>() };
            if (SHGetStockIconInfo(94, 0x100, ref s) != 0) return null;
            h = s.hIcon;
        }
        else
        {
            var f = new FileInfoW();
            bool path = key.StartsWith("p:");
            // 0x100＝アイコン、0x10＝ファイルを見に行かず、名前だけで決める
            SHGetFileInfo(path ? key[2..] : "a" + key, key == "dir" ? 0x10u : 0x80u, ref f, (uint)Marshal.SizeOf<FileInfoW>(), path ? 0x100u : 0x110u);
            h = f.hIcon;
        }
        if (h == IntPtr.Zero) return null;
        try
        {
            var b = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, null);
            b.Freeze();
            return b;
        }
        finally { DestroyIcon(h); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileInfoW
    {
        public IntPtr hIcon; public int iIcon; public uint attr;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StockInfo
    {
        public uint cb; public IntPtr hIcon; public int sys; public int index;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string path;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")] static extern IntPtr SHGetFileInfo(string p, uint attr, ref FileInfoW s, uint cb, uint flags);
    [DllImport("shell32.dll")] static extern int SHGetStockIconInfo(int id, uint flags, ref StockInfo s);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
}

/// <summary>Windows のアイコンを出す。もらえないときは、線の絵で代わりをする。</summary>
public class SysIcon : FrameworkElement
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.Register(nameof(Key), typeof(string), typeof(SysIcon), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Key { get => (string)GetValue(KeyProperty); set => SetValue(KeyProperty, value); }
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(SysIcon),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

    const double Size = 20;
    public SysIcon()
    {
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }
    protected override Size MeasureOverride(Size a) => new(Size, Size);
    protected override void OnRender(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(Key)) return;
        if (Icons.Get(Key, this) is { } img) { dc.DrawImage(img, new Rect(0, 0, Size, Size)); return; }
        var kind = Key == "dir" ? "folder" : Key == "pc" ? "desk" : Key.StartsWith("p:") ? (Nav.IsRoot(Key[2..]) ? "drive" : "folder") : "film";
        LineIcon.Draw(dc, kind, Size, (Brush)GetValue(ForegroundProperty));
    }
}
