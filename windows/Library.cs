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
    public virtual string Label => Name; // 一覧に出す名前
    public abstract string Info { get; }
    public abstract ImageSource? Thumb { get; }
    public virtual string Side1 => "";
    public virtual string Side2 => "";
    public virtual string LenText => "";
    public virtual string Tag => "";
    public virtual double Ratio => 0;
    public virtual bool IsFolder => false;
    public virtual string ListInfo => "";
    public Visibility ListInfoVis => ListInfo == "" ? Visibility.Collapsed : Visibility.Visible;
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
    public override string Label => FileName;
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
    public override string ListInfo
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
    public void SetThumb(ImageSource? img) { _thumb = img; Changed(nameof(Thumb), nameof(LenText), nameof(LenVis), nameof(ListInfo), nameof(ListInfoVis)); }
    public void Refresh() => Changed("");
}

public class FolderItem(string path) : Card
{
    public string Path => path;
    public DateTime MTime { get; } = Date(path);
    static DateTime Date(string p) { try { return Directory.GetLastWriteTime(p); } catch { return default; } }
    public override string Name => System.IO.Path.GetFileName(path);
    public override bool IsFolder => true;
    public override string Info => "フォルダ";
    public override string Side1 => "フォルダ";
    public override string Side2 => MTime.Year > 1700 ? Fmt.Date(MTime) : "";
    public override ImageSource? Thumb => null;
}

/// <summary>左の一覧に出す場所。</summary>
public class Place(string name, string path, string icon, bool mine = false) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name => name;
    public string Path => path;
    public string Icon => icon;
    public bool Mine => mine;
    public string? Tip => path.StartsWith('*') ? null : path;
    bool _on;
    public bool On { get => _on; set { if (_on != value) { _on = value; PropertyChanged?.Invoke(this, new(nameof(On))); } } }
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

    const FileAttributes Skip = FileAttributes.Hidden | FileAttributes.System;
    static readonly EnumerationOptions Here = new() { AttributesToSkip = Skip };
    // 奥まで探すときは、別の場所へのリンクに入らない（輪になっていると終わらなくなる）
    static readonly EnumerationOptions Deep = new() { AttributesToSkip = Skip | FileAttributes.ReparsePoint, IgnoreInaccessible = true, RecurseSubdirectories = true };
    public const int FindMax = 1000;

    static VideoItem? Item(FileInfo f)
    {
        try { return IsVideo(f.Name) && f.Length > 0 ? new VideoItem(f.FullName, f.Length, f.LastWriteTime) : null; }
        catch (IOException) { return null; } // 読んでいる間に動かされたとき
    }

    /// <summary>フォルダのすぐ下だけを読む。</summary>
    public static (List<string>, List<VideoItem>, string?) Read(string dir)
    {
        var dirs = new List<string>(); var files = new List<VideoItem>();
        try
        {
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Here))
                if (e is DirectoryInfo) dirs.Add(e.FullName);
                else if (Item((FileInfo)e) is { } v) files.Add(v);
            return (dirs, files, null);
        }
        catch (UnauthorizedAccessException) { return (dirs, files, "このフォルダは、Windows の決まりで開けません。"); }
        catch (Exception x)
        {
            Store.Log("read " + dir + ": " + x.Message);
            return (dirs, files, "このフォルダは見つかりません。外付けのドライブや共有フォルダなら、つながっているか確かめて「更新」を押してください。");
        }
    }

    static bool Hit(string name, string q) =>
        q.Split((char[])[' ', '　'], StringSplitOptions.RemoveEmptyEntries).All(w => name.Contains(w, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>フォルダの奥まで、名前で探す。</summary>
    public static (List<string>, List<VideoItem>, string?) Find(string dir, string q, CancellationToken ct)
    {
        var files = new List<VideoItem>();
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", Deep))
            {
                if (ct.IsCancellationRequested || files.Count >= FindMax) break;
                if (Hit(f.Name, q) && Item(f) is { } v) files.Add(v);
            }
        }
        catch (Exception x) { Store.Log("find " + dir + ": " + x.Message); return (new(), files, "途中で読めなくなりました。"); }
        return (new(), files, null);
    }

    /// <summary>最近見た順。もう無いファイルは出さない。</summary>
    public static (List<string>, List<VideoItem>, string?) Recent(List<VideoRec> seen, string q)
    {
        var l = new List<VideoItem>();
        foreach (var r in seen.Where(r => r.At != default && Hit(r.Name, q)).OrderByDescending(r => r.At).Take(60))
            try { if (File.Exists(r.Path)) l.Add(VideoItem.FromFile(r.Path)); } catch (IOException) { }
        return (new(), l, null);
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
