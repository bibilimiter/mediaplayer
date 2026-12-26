using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace MediaPlayerWin;

public static class Fmt
{
    public static string Time(double sec)
    {
        if (double.IsNaN(sec) || sec < 0) sec = 0;
        var t = TimeSpan.FromSeconds(Math.Floor(sec));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
    public static string Size(long b) =>
        b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : b >= 1 << 20 ? $"{b / (double)(1 << 20):0} MB" : $"{Math.Max(1, b >> 10)} KB";
    public static string Date(DateTime d) => d.ToString("yyyy/MM/dd HH:mm");
    public static string Left(double sec)
    {
        int m = (int)Math.Ceiling(sec / 60);
        return m >= 60 ? $"{m / 60}時間{m % 60}分" : $"{m}分";
    }
}

public abstract class Card : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed(params string[] names) { foreach (var n in names) PropertyChanged?.Invoke(this, new(n)); }
    public abstract string Name { get; }
    public abstract string Info { get; }
    public abstract ImageSource? Thumb { get; }
    public virtual string Side1 => "";
    public virtual string Side2 => "";
    public virtual string LenText => "";
    public virtual string Tag => "";
    public virtual double Ratio => 0;
    public virtual bool IsFolder => false;
    public Visibility FolderVis => IsFolder ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FilmVis => IsFolder ? Visibility.Collapsed : Visibility.Visible;
    public Visibility LenVis => LenText == "" ? Visibility.Collapsed : Visibility.Visible;
    public Visibility TagVis => Tag == "" ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BarVis => Ratio > 0 ? Visibility.Visible : Visibility.Collapsed;
    public GridLength BarOn => new(Math.Clamp(Ratio, 0, 1), GridUnitType.Star);
    public GridLength BarOff => new(1 - Math.Clamp(Ratio, 0, 1), GridUnitType.Star);
    public double ThumbOpacity => IsFolder ? 0.3 : 1;
    public string Tip => this is VideoItem v ? v.Path : ((FolderItem)this).Path;
}

public class VideoItem : Card
{
    public string Path { get; }
    public string FileName { get; }
    public long Size { get; }
    public DateTime MTime { get; }
    public string Id { get; }
    ImageSource? _thumb;
    bool _asked;

    public VideoItem(string path, long size, DateTime mtime)
    {
        Path = path; FileName = System.IO.Path.GetFileName(path); Size = size; MTime = mtime;
        Id = Store.IdOf(FileName, size);
    }
    public static VideoItem FromFile(string path)
    {
        var f = new FileInfo(path);
        return new VideoItem(f.FullName, f.Length, f.LastWriteTime);
    }

    public VideoRec? Rec => Store.Find(Id);
    public override string Name => System.IO.Path.GetFileNameWithoutExtension(FileName);
    public bool Watching => Rec is { Done: false, Pos: > 5 };
    public override string Info
    {
        get
        {
            var r = Rec;
            return (Watching ? Fmt.Time(r!.Pos) + " から ・ " : "") + Fmt.Size(Size);
        }
    }
    public string ContInfo => Rec is { Dur: > 0 } r ? "あと " + Fmt.Time(Math.Max(0, r.Dur - r.Pos)) : "";
    public string ListInfo
    {
        get
        {
            var r = Rec;
            var a = new List<string>();
            if (r is { Dur: > 0 }) a.Add(Fmt.Time(r.Dur));
            if (Watching) a.Add(Fmt.Time(r!.Pos) + " まで見た");
            if (r is { Done: true }) a.Add("見終わり");
            return string.Join(" ・ ", a);
        }
    }
    public override string LenText => Rec is { Dur: > 0 } r ? Fmt.Time(r.Dur) : "";
    public override string Tag => Rec is { Done: true } ? "見終わり" : "";
    public override double Ratio => Watching && Rec is { Dur: > 0 } r ? r.Pos / r.Dur : 0;
    public override string Side1 => Fmt.Size(Size);
    public override string Side2 => Fmt.Date(MTime);
    /// <summary>画面に出たときに初めて読む。まだ絵が無ければ、裏で作るよう頼む。</summary>
    public override ImageSource? Thumb
    {
        get
        {
            if (_thumb == null && !_asked) { _asked = true; Thumbs.Ask(this); }
            return _thumb;
        }
    }
    public void SetThumb(ImageSource? img) { _thumb = img; Changed(nameof(Thumb), nameof(LenText), nameof(LenVis), nameof(ListInfo)); }
    public void Refresh() => Changed("");
}

public class FolderItem : Card
{
    public string Path { get; }
    public DirNode? Node { get; }
    readonly string _name;
    readonly VideoItem? _first;
    public FolderItem(string path, DirNode? node, string? name = null)
    {
        Path = path; Node = node;
        _name = name ?? new DirectoryInfo(path).Name;
        _first = node?.All().FirstOrDefault();
        if (_first != null) _first.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Thumb)) Changed(nameof(Thumb)); };
    }
    public override string Name => _name;
    public override bool IsFolder => true;
    public override string Info => Node == null ? "見つかりません（つながっていないかもしれません）" : $"フォルダ ・ {Node.Count} 本";
    public string ListInfo => Info;
    public override string Side1 => Node == null ? "" : Fmt.Size(Node.TotalSize);
    public override string Side2 => Node is { Count: > 0 } ? Fmt.Date(Node.Newest) : "";
    public override ImageSource? Thumb => _first?.Thumb;
}

/// <summary>PC のフォルダを読んだもの。</summary>
public class DirNode
{
    public string Path = "";
    public List<DirNode> Dirs = new();
    public List<VideoItem> Files = new();
    public int Count;
    public long TotalSize;
    public DateTime Newest;
    public IEnumerable<VideoItem> All() => Files.Concat(Dirs.SelectMany(d => d.All()));
    public DirNode? Find(string path) =>
        string.Equals(Path, path, StringComparison.OrdinalIgnoreCase) ? this : Dirs.Select(d => d.Find(path)).FirstOrDefault(x => x != null);
}

public static class Library
{
    public static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".asf", ".ts", ".m2ts", ".mts", ".m2t", ".mpg", ".mpeg", ".m2v", ".vob",
        ".flv", ".f4v", ".ogv", ".ogm", ".3gp", ".3g2", ".divx", ".rm", ".rmvb", ".dv", ".mxf", ".iso",
    };
    public static readonly HashSet<string> SubExt = new(StringComparer.OrdinalIgnoreCase) { ".srt", ".vtt", ".ass", ".ssa", ".sub", ".idx", ".sup" };
    public static bool IsVideo(string p) => VideoExt.Contains(System.IO.Path.GetExtension(p));
    public static bool IsSub(string p) => SubExt.Contains(System.IO.Path.GetExtension(p));

    static readonly EnumerationOptions EO = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };

    public static DirNode? Scan(string path, int depth = 0)
    {
        if (!Directory.Exists(path)) return null;
        var n = new DirNode { Path = path };
        try
        {
            foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos("*", EO))
            {
                if (e is DirectoryInfo d)
                {
                    if (depth > 12 || d.LinkTarget != null) continue; // 輪になったリンクで終わらなくなるのを防ぐ
                    var c = Scan(d.FullName, depth + 1);
                    if (c is { Count: > 0 }) n.Dirs.Add(c);
                }
                else if (e is FileInfo f && IsVideo(f.Name) && f.Length > 0)
                    n.Files.Add(new VideoItem(f.FullName, f.Length, f.LastWriteTime));
            }
        }
        catch (Exception x) { Store.Log("scan " + path + ": " + x.Message); }
        n.Count = n.Files.Count + n.Dirs.Sum(d => d.Count);
        n.TotalSize = n.Files.Sum(f => f.Size) + n.Dirs.Sum(d => d.TotalSize);
        n.Newest = n.Files.Select(f => f.MTime).Concat(n.Dirs.Select(d => d.Newest)).DefaultIfEmpty().Max();
        return n;
    }

    public static List<VideoItem> Sort(IEnumerable<VideoItem> v, string how) => (how switch
    {
        "new" => v.OrderByDescending(x => x.MTime),
        "recent" => v.OrderByDescending(x => x.Rec?.At ?? default).ThenBy(x => x.FileName, Natural.I),
        "size" => v.OrderByDescending(x => x.Size),
        _ => v.OrderBy(x => x.FileName, Natural.I),
    }).ToList();
}

/// <summary>エクスプローラーと同じ名前の順（2話 が 10話 より前）。</summary>
public class Natural : IComparer<string>
{
    public static readonly Natural I = new();
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrCmpLogicalW(string a, string b);
    public int Compare(string? a, string? b) => StrCmpLogicalW(a ?? "", b ?? "");
}
