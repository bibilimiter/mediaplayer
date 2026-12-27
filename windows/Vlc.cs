using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace MediaPlayerWin;

public enum DiscKind { None, Dvd, BluRay }

public static class Vlc
{
    /// <summary>一覧の絵とプレビュー用。これを持ち続けることで、再生を始めるときの部品の読みこみも1回で済む。</summary>
    public static LibVLC Quiet { get; private set; } = null!;

    public static void Init()
    {
        Core.Initialize(Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64"));
        Quiet = new LibVLC("--no-audio", "--no-spu", "--no-osd", "--no-stats", "--avcodec-hw=none", "--no-sub-autodetect-file", "--no-video-title-show");
        Quiet.Log += (_, _) => { };
    }

    /// <summary>グラフィックボードを使わずに、CPU だけで再生するか。</summary>
    public static bool Software => Store.S.Software || Environment.GetEnvironmentVariable("MPW_SW") == "1";

    // 再生を始めてすぐ落ちたら、次に開いたときは CPU だけの再生に切りかえる（グラフィックの部品との相性への備え）
    static string Flag => Path.Combine(Store.Dir, "starting.flag");
    static bool _flag;
    static readonly bool Verbose = Environment.GetEnvironmentVariable("MPW_LOG") == "1"; // 調べもの用：再生の部品の記録を全部残す
    public static void Playing() { try { File.WriteAllText(Flag, DateTime.Now.ToString("s")); _flag = true; } catch { } }
    public static void PlayedOk() { if (!_flag) return; _flag = false; try { File.Delete(Flag); } catch { } }
    public static bool CrashedLastTime()
    {
        if (!File.Exists(Flag)) return false;
        try { File.Delete(Flag); } catch { }
        if (Software) return false;
        Store.S.Software = true;
        Store.Save();
        return true;
    }

    public static LibVLC ForPlayback()
    {
        var s = Store.S;
        var a = new List<string>
        {
            "--no-video-title-show", "--no-osd", "--no-snapshot-preview", "--no-stats", "--file-caching=600",
            "--subsdec-encoding=CP932",              // UTF-8 でない字幕は Shift_JIS として読む
            "--freetype-font=Yu Gothic UI", "--freetype-bold",
            "--sub-text-scale=" + s.SubScale,
        };
        a.AddRange(new[] { "--compressor-threshold=-24", "--compressor-ratio=5", "--compressor-knee=4", "--compressor-makeup-gain=11", "--compressor-attack=20", "--compressor-release=250" });
        var v = new LibVLC(a.ToArray());
        var seen = new HashSet<string>(); // 同じ文は1回だけ残す
        v.Log += (_, e) => { if (e.Level != LogLevel.Error && !Verbose) return; lock (seen) if (!seen.Add(e.Message)) return; Store.Log("vlc " + e.Module + ": " + e.Message); };
        return v;
    }

    [DllImport("libvlccore", CallingConvention = CallingConvention.Cdecl)] static extern int var_SetChecked(IntPtr obj, IntPtr name, int type, IntPtr value);
    [DllImport("libvlccore", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr vlc_list_children(IntPtr obj);
    [DllImport("libvlccore", CallingConvention = CallingConvention.Cdecl)] static extern void vlc_list_release(IntPtr list);

    /// <summary>
    /// 「小さな音を聞きやすく」のオン／オフ。libvlc には音の加工を入れる正式な入口が無い（起動の引数で指定しても効かない）ので、
    /// 中の「音を出す部品」を見つけて直接たのむ。libvlc 3.0 の作りに合わせているので、版を上げるときは確かめること。
    /// </summary>
    public static void Compressor(MediaPlayer mp, bool on)
    {
        IntPtr name = Marshal.StringToCoTaskMemUTF8("audio-filter"), val = Marshal.StringToCoTaskMemUTF8(on ? "compressor" : "");
        try
        {
            var list = vlc_list_children(mp.NativeReference); // { int 種類; int 数; void** 中身 }
            if (list == IntPtr.Zero) return;
            int n = Marshal.ReadInt32(list, 4);
            var items = Marshal.ReadIntPtr(list, 8);
            for (int i = 0; i < n; i++)
            {
                var o = Marshal.ReadIntPtr(items, i * 8);
                if (o != IntPtr.Zero && Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(o)) == "audio output") var_SetChecked(o, name, 0x0040, val);
            }
            vlc_list_release(list);
        }
        catch (Exception x) { Store.Log("compressor: " + x.Message); }
        finally { Marshal.FreeCoTaskMem(name); Marshal.FreeCoTaskMem(val); }
    }

    /// <summary>
    /// DVD のメニューへ、マウスの動きと押したことを伝える。x, y は動画の絵の中の位置（ドット）。
    /// これも libvlc に正式な入口が無いので、中の「映像を出す部品」に直接たのむ。
    /// </summary>
    public static void Mouse(MediaPlayer mp, int x, int y, bool click)
    {
        IntPtr name = Marshal.StringToCoTaskMemUTF8(click ? "mouse-clicked" : "mouse-moved");
        try { Send(mp.NativeReference, 0); }
        catch (Exception e) { Store.Log("mouse: " + e.Message); }
        finally { Marshal.FreeCoTaskMem(name); }

        void Send(IntPtr obj, int depth)
        {
            var list = vlc_list_children(obj);
            if (list == IntPtr.Zero) return;
            int n = Marshal.ReadInt32(list, 4);
            var items = Marshal.ReadIntPtr(list, 8);
            for (int i = 0; i < n; i++)
            {
                var o = Marshal.ReadIntPtr(items, i * 8);
                if (o == IntPtr.Zero) continue;
                if (Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(o)) == "video output") var_SetChecked(o, name, 0x00A0, (IntPtr)((long)y << 32 | (uint)x));
                else if (depth < 2) Send(o, depth + 1);
            }
            vlc_list_release(list);
        }
    }

    /// <summary>ISO の中身が DVD かブルーレイかを、はじめの方だけ読んで見分ける。</summary>
    public static DiscKind Disc(string path)
    {
        if (!path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase)) return DiscKind.None;
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var b = new byte[(int)Math.Min(f.Length, 6 << 20)];
            int n = f.ReadAtLeast(b, b.Length, false);
            var s = b.AsSpan(0, n);
            if (s.IndexOf("VIDEO_TS"u8) >= 0 || s.IndexOf(Encoding.BigEndianUnicode.GetBytes("VIDEO_TS")) >= 0) return DiscKind.Dvd;
            if (s.IndexOf("BDMV"u8) >= 0 || s.IndexOf(Encoding.BigEndianUnicode.GetBytes("BDMV")) >= 0) return DiscKind.BluRay;
            return f.Length > 9L << 30 ? DiscKind.BluRay : DiscKind.Dvd;
        }
        catch { return DiscKind.Dvd; }
    }

    public static Media Open(LibVLC v, string path)
    {
        // ISO もふつうのファイルとして渡す（dvd:// の形だと、日本語の名前で開けないことがある）
        return new Media(v, path, FromType.FromPath);
    }

    /// <summary>絵を入れる大きさ（縦横の比を保って w×h に収める）。</summary>
    public static (int, int) Fit(Media m, int w, int h)
    {
        double r = 16 / 9.0;
        foreach (var t in m.Tracks)
            if (t.TrackType == TrackType.Video && t.Data.Video.Width > 0 && t.Data.Video.Height > 0)
            {
                var x = t.Data.Video;
                double sar = x.SarNum > 0 && x.SarDen > 0 ? x.SarNum / (double)x.SarDen : 1;
                r = x.Width * sar / x.Height;
                if (x.Orientation is VideoOrientation.LeftTop or VideoOrientation.LeftBottom or VideoOrientation.RightTop or VideoOrientation.RightBottom) r = 1 / r;
                break;
            }
        r = Math.Clamp(r, 0.2, 5);
        return r >= w / (double)h ? (w, Math.Max(2, (int)(w / r) & ~1)) : (Math.Max(2, (int)(h * r) & ~1), h);
    }
}

/// <summary>画面に出さずに再生して、絵だけを取り出す。</summary>
public sealed class FrameGrabber : IDisposable
{
    public readonly MediaPlayer Player;
    readonly int _w, _h;
    readonly IntPtr _buf;
    readonly MediaPlayer.LibVLCVideoLockCb _lock;
    readonly MediaPlayer.LibVLCVideoDisplayCb _show;
    public int Frames;
    public event Action? Frame;

    public FrameGrabber(Media m, int maxW, int maxH)
    {
        (_w, _h) = Vlc.Fit(m, maxW, maxH);
        _buf = Marshal.AllocHGlobal(_w * _h * 4 + 64);
        Player = new MediaPlayer(Vlc.Quiet) { EnableHardwareDecoding = false };
        _lock = (_, planes) => { Marshal.WriteIntPtr(planes, _buf); return IntPtr.Zero; };
        _show = (_, _) => { Interlocked.Increment(ref Frames); Frame?.Invoke(); };
        Player.SetVideoFormat("RV32", (uint)_w, (uint)_h, (uint)(_w * 4));
        Player.SetVideoCallbacks(_lock, null, _show);
        Player.Media = m;
    }

    public BitmapSource Shot()
    {
        var b = BitmapSource.Create(_w, _h, 96, 96, PixelFormats.Bgr32, null, _buf, _w * _h * 4, _w * 4);
        b.Freeze();
        return b;
    }

    /// <summary>絵の明るさ（0〜255）。まっ暗な場面をさけるために使う。</summary>
    public double Light()
    {
        long s = 0; int n = 0;
        for (int i = 0; i < _w * _h; i += 37) { s += Marshal.ReadByte(_buf, i * 4 + 1); n++; }
        return s / (double)Math.Max(1, n);
    }

    public void Dispose()
    {
        Player.Stop();
        Player.Dispose();
        Marshal.FreeHGlobal(_buf);
    }
}

/// <summary>一覧の絵。画面に出た動画の分だけ、裏で1本ずつ作って、しまっておく。</summary>
public static class Thumbs
{
    static readonly LinkedList<VideoItem> Queue = new();
    static readonly SemaphoreSlim Wake = new(0);
    static readonly HashSet<string> Failed = new();
    static bool _started;
    /// <summary>動画を見ている間は、じゃまをしないように止めておく。</summary>
    public static volatile bool Paused;

    public static string FileOf(string id) => Path.Combine(Store.ThumbDir, id + ".jpg");

    public static void Ask(VideoItem v)
    {
        if (!_started)
        {
            _started = true;
            new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "thumbs" }.Start();
        }
        lock (Queue) Queue.AddFirst(v); // いま見えているものを先に
        Wake.Release();
    }

    static void Work()
    {
        while (true)
        {
            Wake.Wait();
            VideoItem v;
            lock (Queue) { v = Queue.First!.Value; Queue.RemoveFirst(); }
            try
            {
                var f = FileOf(v.Id);
                if (!File.Exists(f))
                {
                    if (Failed.Contains(v.Id)) continue;
                    while (Paused) Thread.Sleep(300);
                    Make(v, f);
                }
                if (File.Exists(f)) Show(v, f);
            }
            catch (Exception x) { Failed.Add(v.Id); Store.Log("thumb " + v.Path + ": " + x.Message); }
        }
    }

    static void Show(VideoItem v, string f)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        b.UriSource = new Uri(f);
        b.EndInit();
        b.Freeze();
        Application.Current?.Dispatcher.BeginInvoke(() => v.SetThumb(b));
    }

    static void Make(VideoItem v, string file)
    {
        var disc = Vlc.Disc(v.Path);
        using var m = Vlc.Open(Vlc.Quiet, v.Path);
        if (disc == DiscKind.None) m.Parse(MediaParseOptions.ParseLocal, 8000).Wait(9000);
        double dur = m.Duration > 0 ? m.Duration / 1000.0 : 0;
        using var g = new FrameGrabber(m, 480, 270);
        BitmapSource? best = null;
        double light = -1;
        g.Player.Play();
        if (!Until(() => g.Frames > 0 || g.Player.State is VLCState.Error or VLCState.Ended, 12000) || g.Frames == 0)
        {
            Failed.Add(v.Id);
            return;
        }
        if (dur <= 0) { Until(() => g.Player.Length > 0, 1500); dur = Math.Max(0, g.Player.Length / 1000.0); }
        best = g.Shot(); light = g.Light();
        // 始まりはまっ黒なことが多いので、少し進んだ所の絵を使う
        foreach (var p in new[] { 0.1, 0.25, 0.5 })
        {
            if (dur < 4) break;
            int n = g.Frames;
            g.Player.Time = (long)(dur * p * 1000);
            if (!Until(() => g.Player.Time >= dur * p * 1000 - 3000 && g.Frames > n + 4, 5000)) continue;
            double l = g.Light();
            if (l > light || p == 0.1) { best = g.Shot(); light = l; }
            if (light > 24) break;
        }
        var e = new JpegBitmapEncoder { QualityLevel = 82 };
        e.Frames.Add(BitmapFrame.Create(best));
        using (var o = File.Create(file + ".tmp")) e.Save(o);
        File.Move(file + ".tmp", file, true);
        if (dur > 0)
            Application.Current?.Dispatcher.Invoke(() =>
            {
                var r = Store.Rec(v);
                if (r.Dur <= 0) { r.Dur = dur; Store.Save(); }
            });
    }

    static bool Until(Func<bool> f, int ms)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end) { if (f()) return true; Thread.Sleep(15); }
        return f();
    }

    /// <summary>再生中の場面を一覧の絵にしたいときなどに、作り直した絵を読み直す。</summary>
    public static void Reload(VideoItem v) { if (File.Exists(FileOf(v.Id))) Show(v, FileOf(v.Id)); }
}

/// <summary>シークバーの上に出す、その場面の小さな絵。</summary>
public sealed class Previewer : IDisposable
{
    readonly string _path;
    readonly Action<BitmapSource> _show;
    readonly Thread _t;
    readonly AutoResetEvent _wake = new(false);
    double _want = -1;
    volatile bool _end;

    public Previewer(string path, Action<BitmapSource> show)
    {
        _path = path; _show = show;
        _t = new Thread(Work) { IsBackground = true, Name = "preview" };
        _t.Start();
    }
    public void Seek(double sec) { Volatile.Write(ref _want, sec); _wake.Set(); }

    void Work()
    {
        try
        {
            _wake.WaitOne();
            if (_end) return;
            using var m = new Media(Vlc.Quiet, _path, FromType.FromPath);
            m.Parse(MediaParseOptions.ParseLocal, 5000).Wait(6000);
            m.AddOption(":input-fast-seek");
            using var g = new FrameGrabber(m, 240, 135);
            g.Player.Play();
            Until(() => g.Frames > 0, 5000);
            while (!_end)
            {
                double w = Volatile.Read(ref _want);
                if (w >= 0)
                {
                    int n = g.Frames;
                    if (g.Player.State is VLCState.Ended or VLCState.Stopped) { g.Player.Stop(); g.Player.Play(); Until(() => g.Player.IsPlaying, 2000); }
                    g.Player.SetPause(false);
                    g.Player.Time = (long)(w * 1000);
                    Until(() => _end || Volatile.Read(ref _want) != w || (g.Frames > n + 1 && Math.Abs(g.Player.Time - w * 1000) < 6000), 2500);
                    if (Volatile.Read(ref _want) != w) { if (g.Frames > n + 1) _show(g.Shot()); continue; }
                    if (g.Frames > n) _show(g.Shot());
                    g.Player.SetPause(true);
                }
                _wake.WaitOne();
            }
        }
        catch (Exception x) { Store.Log("preview: " + x.Message); }
    }
    static void Until(Func<bool> f, int ms)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end && !f()) Thread.Sleep(10);
    }
    public void Dispose() { _end = true; _wake.Set(); }
}

public record struct DiscTitle(double Sec, string Name, bool Menu);

/// <summary>LibVLCSharp に無い呼び出し（DVD・ブルーレイのタイトル一覧）。</summary>
public static class Titles
{
    [StructLayout(LayoutKind.Sequential)] struct Native { public long Duration; public IntPtr Name; public uint Flags; }
    [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)] static extern int libvlc_media_player_get_full_title_descriptions(IntPtr mp, out IntPtr titles);
    [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)] static extern void libvlc_title_descriptions_release(IntPtr titles, uint n);

    public static DiscTitle[] Of(MediaPlayer mp)
    {
        int n = libvlc_media_player_get_full_title_descriptions(mp.NativeReference, out var p);
        if (n <= 0) return [];
        var a = new DiscTitle[n];
        for (int i = 0; i < n; i++)
        {
            var t = Marshal.PtrToStructure<Native>(Marshal.ReadIntPtr(p, i * IntPtr.Size));
            a[i] = new(t.Duration / 1000.0, Marshal.PtrToStringUTF8(t.Name) ?? "", (t.Flags & 1) != 0);
        }
        libvlc_title_descriptions_release(p, (uint)n);
        return a;
    }
}
