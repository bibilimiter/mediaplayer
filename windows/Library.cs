using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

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

/// <summary>一覧の1行（フォルダか動画）。</summary>
public abstract class Card(string path) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Path => path;
    public abstract string Label { get; }           // 一覧に出す名前
    public abstract string Icon { get; }            // SysIcon の Key
    public DateTime MTime { get; init; }
    public virtual long Size => 0;
    public virtual DateTime SeenAt => default;
    public virtual string Seen => "";               // どこまで見たか
    public virtual string SeenShort => "";
    public virtual bool Done => false;
    public virtual double Ratio => 0;
    public string DateText => MTime.Year > 1700 ? Fmt.Date(MTime) : "";
    public string SizeText => Size > 0 ? Fmt.Size(Size) : "";
    public Visibility BarVis => Ratio > 0 ? Visibility.Visible : Visibility.Collapsed;
    public GridLength BarOn => new(Math.Clamp(Ratio, 0, 1), GridUnitType.Star);
    public GridLength BarOff => new(1 - Math.Clamp(Ratio, 0, 1), GridUnitType.Star);
    public string Tip => string.Join("\n", new[] { path, string.Join("　", new[] { DateText, SizeText }.Where(x => x != "")) }.Where(x => x != ""));

    // 長い名前は、うしろの話数などが見えるように、まん中を「…」にする
    int Cut => Label.Length > 24 ? Label.Length - 12 - (char.IsLowSurrogate(Label[^12]) ? 1 : 0) : Label.Length;
    public string Head => Label[..Cut];
    public string Tail => Label[Cut..];

    bool _on;
    /// <summary>いま再生している動画か。</summary>
    public bool On { get => _on; set { if (_on != value) { _on = value; PropertyChanged?.Invoke(this, new(nameof(On))); } } }
}

public class VideoItem : Card
{
    public string FileName { get; }
    public override long Size { get; }
    public string Id { get; }

    public VideoItem(string path, long size, DateTime mtime) : base(path)
    {
        FileName = System.IO.Path.GetFileName(path); Size = size; MTime = mtime;
        Id = Store.IdOf(FileName, size);
    }
    public static VideoItem FromFile(string path)
    {
        var f = new FileInfo(path);
        return new VideoItem(f.FullName, f.Length, f.LastWriteTime);
    }

    public VideoRec? Rec => Store.Find(Id);
    public string Name => System.IO.Path.GetFileNameWithoutExtension(FileName);
    public override string Label => FileName;
    public override string Icon => Icons.Of(FileName);
    public bool Watching => Rec is { Done: false, Pos: > 5 };
    public override DateTime SeenAt => Rec?.At ?? default;
    public override bool Done => Rec is { Done: true };
    public override string Seen => Done ? "見終わり" : Watching ? Fmt.Time(Rec!.Pos) + (Rec.Dur > 0 ? " / " + Fmt.Time(Rec.Dur) : "") : "";
    public override string SeenShort => Done ? "見終わり" : !Watching ? "" : Rec!.Dur > 0 ? $"{Math.Clamp((int)(Rec.Pos * 100 / Rec.Dur), 1, 99)}%" : Fmt.Time(Rec.Pos);
    public override double Ratio => Watching && Rec is { Dur: > 0 } r ? r.Pos / r.Dur : 0;
}

public class FolderItem(string path, string? label = null, string icon = "dir") : Card(path)
{
    public override string Label => label ?? Nav.Name(Path);
    public override string Icon => icon;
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
    public static (List<FolderItem>, List<VideoItem>, string?) Read(string dir)
    {
        var dirs = new List<FolderItem>(); var files = new List<VideoItem>();
        try
        {
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Here))
                if (e is DirectoryInfo) dirs.Add(new FolderItem(e.FullName) { MTime = e.LastWriteTime });
                else if (Item((FileInfo)e) is { } v) files.Add(v);
            return (dirs, files, null);
        }
        catch (UnauthorizedAccessException) { return (dirs, files, "このフォルダは、Windows の決まりで開けません。"); }
        catch (Exception x)
        {
            Store.Log("read " + dir + ": " + x.Message);
            return (dirs, files, "このフォルダは見つかりません。外付けのドライブや共有フォルダなら、つながっているか確かめて、F5 キーを押してください。");
        }
    }

    public static bool Hit(string name, string q) =>
        q.Split((char[])[' ', '　'], StringSplitOptions.RemoveEmptyEntries).All(w => name.Contains(w, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>フォルダの奥まで、名前で探す。</summary>
    public static (List<FolderItem>, List<VideoItem>, string?) Find(string dir, string q, CancellationToken ct)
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

    /// <summary>中のフォルダの場所だけ（名前の順）。</summary>
    public static List<string> SubDirs(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateDirectories("*", Here).Select(d => d.FullName).OrderBy(Nav.Name, Natural.I).ToList(); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return new(); }
    }

    /// <summary>並べる項目：name＝名前、pos＝見た日時、date＝更新日時、size＝大きさ。同じものどうしは名前の順。</summary>
    public static List<T> Sort<T>(IEnumerable<T> v) where T : Card
    {
        string by = Store.S.Sort; bool desc = Store.S.Desc == true;
        if (by is not ("date" or "size" or "pos")) return (desc ? v.OrderByDescending(x => x.Label, Natural.I) : v.OrderBy(x => x.Label, Natural.I)).ToList();
        long Key(T x) => by switch { "date" => x.MTime.Ticks, "size" => x.Size, _ => x.SeenAt.Ticks };
        return (desc ? v.OrderByDescending(Key) : v.OrderBy(Key)).ThenBy(x => x.Label, Natural.I).ToList();
    }

    /// <summary>並べる項目を変える。はじめは、名前は小さい順、ほかは大きい（新しい）順。</summary>
    public static void SortBy(string by, bool desc) { Store.S.Sort = by; Store.S.Desc = desc; Store.Save(); }
}

/// <summary>エクスプローラーと同じ名前の順（2話 が 10話 より前）。</summary>
public class Natural : IComparer<string>
{
    public static readonly Natural I = new();
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrCmpLogicalW(string a, string b);
    public int Compare(string? a, string? b) => StrCmpLogicalW(a ?? "", b ?? "");
}
