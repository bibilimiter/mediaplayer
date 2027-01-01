using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;
using LibVLCSharp.Shared.Structures;
using Path = System.IO.Path;

namespace MediaPlayerWin;

public partial class PlayerView : UserControl
{
    readonly MainWindow _win;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(2.8) };
    readonly DispatcherTimer _flash = new();
    readonly DispatcherTimer _click = new() { Interval = TimeSpan.FromMilliseconds(260) };

    LibVLC? _vlc;
    MediaPlayer? _mp;
    Previewer? _preview;
    VideoItem _item = null!;
    VideoRec _rec = null!;
    List<VideoItem> _list = new();
    DiscKind _disc;
    int _gen;                 // 開き直すたびに増える（前の動画からの知らせを無視するため）
    bool _started;            // 絵か音が出はじめたか
    bool _tracksSet, _resumed;
    double _discResume;
    DateTime _openedAt, _lastSave;
    double _dur, _pos;
    double _seekTo = -1; DateTime _seekAt;   // 動かした直後に、つまみが元の場所へ跳ねないようにする
    bool _drag, _volDrag, _muted, _closed;
    DateTime _sleepAt; bool _sleepEnd;
    readonly DateTime _shownAt = DateTime.UtcNow;
    public string VideoPath => _item.Path;
    string _panel = "";
    Window? _overWin;

    public PlayerView(MainWindow w)
    {
        InitializeComponent();
        _win = w;
        Side.Init(w);
        ApplyLook();
        Where.DirClicked += SideAt;
        Where.FileClicked += () => SideAt(Nav.Parent(_item.Path)!);
        Where.Entered += w.EnterPath;
        Where.StarClicked += () => w.Star(Nav.Parent(_item.Path)!);
        Where.EditEnded += () => { Over.Focus(); ShowCtl(); };
        _sideIn.Tick += (_, _) => { _sideIn.Stop(); SideShow(); };
        _sideOut.Tick += (_, _) => { _sideOut.Stop(); SideHide(); };
        Over.MouseLeave += (_, _) => _sideIn.Stop();
        _tick.Tick += (_, _) => Tick();
        _hide.Tick += (_, _) => HideCtl();
        _flash.Tick += (_, _) => { _flash.Stop(); Mark.Visibility = Visibility.Collapsed; };
        _click.Tick += (_, _) => { _click.Stop(); CheckMenu(); if (_menu) return; _clicked = true; Toggle(); };

        Over.MouseMove += Over_Move;
        Over.MouseLeftButtonDown += Over_Down;
        Over.MouseWheel += (_, e) => { if (Panel.IsMouseOver || Side.IsMouseOver) return; Volume(Store.S.Volume + (e.Delta > 0 ? 5 : -5)); e.Handled = true; };
        Over.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.XButton1) _ = Leave(); };
        Over.MouseRightButtonUp += (_, e) => { if (!Panel.IsMouseOver && !Side.IsMouseOver) More_Click(this, e); };
        Over.Loaded += (_, _) =>
        {
            // 動画の上の画面は別の窓として重なっているので、キーはこちらでも受けとる
            var o = Window.GetWindow(Over);
            if (o == null || o == _win || o == _overWin) return;
            _overWin = o;
            o.PreviewKeyDown += _win.OnKey;
        };
        Over.DragOver += _win.OnDragOver;
        Over.Drop += _win.OnDrop;
        Over.SizeChanged += (_, _) => { DrawPos(); DrawMarks(); Fit(); };
        Seek.SizeChanged += (_, _) => { DrawPos(); DrawMarks(); };
        Seek.MouseLeftButtonDown += (_, e) => { _drag = true; Seek.CaptureMouse(); SeekMove(e); e.Handled = true; };
        Seek.MouseMove += (_, e) => SeekMove(e);
        Seek.MouseLeave += (_, _) => { if (!_drag) Prev.Visibility = Visibility.Collapsed; };
        Seek.MouseLeftButtonUp += (_, e) =>
        {
            if (!_drag) return;
            _drag = false; Seek.ReleaseMouseCapture(); e.Handled = true;
            SeekTo(SeekSec(e));
            if (!Seek.IsMouseOver) Prev.Visibility = Visibility.Collapsed;
        };
        Seek.LostMouseCapture += (_, _) => _drag = false;
        VolBar.MouseLeftButtonDown += (_, e) => { _volDrag = true; VolBar.CaptureMouse(); VolMove(e); e.Handled = true; };
        VolBar.MouseMove += (_, e) => { if (_volDrag) VolMove(e); };
        VolBar.MouseLeftButtonUp += (_, e) => { _volDrag = false; VolBar.ReleaseMouseCapture(); e.Handled = true; };
        VolBar.LostMouseCapture += (_, _) => _volDrag = false;
        BuildHelp();
    }

    static Geometry Geo(string k) => (Geometry)Application.Current.FindResource(k);
    static Brush Br(string k) => (Brush)Application.Current.FindResource(k);

    // ---------------------------------------------------------------- 開く・閉じる

    public async Task Open(VideoItem v, List<VideoItem> list, bool fromStart)
    {
        SavePos();
        _item = v; _list = list;
        _rec = Store.Rec(v);
        ClosePanel();
        double at = !fromStart && !_rec.Done && _rec.Pos > 5 ? _rec.Pos : 0;
        await Start(at);
        if (_closed || _item != v) return;
        _win.AddHist(v.Path);
        ShowPath();
        Side.Playing(v.Path);
        _win.Title = v.Name + " - MediaPlayer";
        int i = _list.FindIndex(x => x.Path == v.Path);
        PrevBtn.IsEnabled = i > 0; NextBtn.IsEnabled = i >= 0 && i < _list.Count - 1;
        PrevBtn.ToolTip = i > 0 ? "前の動画（P）：" + _list[i - 1].Name : null;
        NextBtn.ToolTip = NextBtn.IsEnabled ? "次の動画（N）：" + _list[i + 1].Name : null;
        _preview?.Dispose();
        _preview = _disc == DiscKind.None ? new Previewer(v.Path, b => Dispatcher.BeginInvoke(() => PrevImg.Source = b)) : null;
        PrevImg.Source = null;
        PrevImg.Visibility = _preview != null ? Visibility.Visible : Visibility.Collapsed;
        DrawMarks();
        ShowCtl();
        if (at > 0) Flash("続きから　" + Fmt.Time(at));
        if (!Store.S.HelpShown) { Store.S.HelpShown = true; Store.Save(); Help.Visibility = Visibility.Visible; }
    }

    /// <summary>いまの動画を at 秒から始める。字幕の大きさなど、始めるときにしか決められない設定を変えたときも使う。</summary>
    async Task Start(double at, bool paused = false)
    {
        int gen = ++_gen;
        _tick.Stop();
        await StopEngine();
        if (_closed || gen != _gen) return;
        Loading.Visibility = Visibility.Visible;
        LoadingText.Text = "読みこみ中…";
        _started = _tracksSet = _resumed = false; _unmute = 5; SpecText.Text = ""; _specAt = default;
        _discResume = 0;
        _pos = at; _dur = _rec.Dur; _seekTo = -1;
        _openedAt = _lastSave = DateTime.UtcNow;
        var path = _item.Path;
        _disc = await Task.Run(() => Vlc.Disc(path));
        if (_closed || gen != _gen) return;
        if (!Vlc.Ready.IsCompleted) LoadingText.Text = "再生の準備をしています…"; // アプリを開いた直後だけ
        if (!await Vlc.Ready || _closed || gen != _gen) return;
        LoadingText.Text = "読みこみ中…";
        _openedAt = _lastSave = DateTime.UtcNow;

        Vlc.Playing();
        _vlc = Vlc.ForPlayback();
        var mp = _mp = new MediaPlayer(_vlc) { EnableHardwareDecoding = !Vlc.Software, EnableMouseInput = false, EnableKeyInput = false };
        if (Store.S.Comp) Vlc.Compressor(mp, true);
        View.MediaPlayer = mp;
        mp.EndReached += (_, _) => Dispatcher.BeginInvoke(() => { if (gen == _gen) Ended(); });
        mp.EncounteredError += (_, _) => Dispatcher.BeginInvoke(() => { if (gen == _gen) Failed(); });
        mp.Playing += (_, _) => Dispatcher.BeginInvoke(() => { if (gen == _gen) ApplyAudio(); });

        using var m = Vlc.Open(_vlc, path);
        if (at > 0)
        {
            if (_disc == DiscKind.None) m.AddOption(":start-time=" + at.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            else _discResume = at;
        }
        if (paused && _disc == DiscKind.None) m.AddOption(":start-paused");
        foreach (var s in _rec.ExtSubs.Where(File.Exists)) m.AddSlave(MediaSlaveType.Subtitle, 4, new Uri(s).AbsoluteUri);
        if (!mp.Play(m)) { Failed(); return; }
        if (_rec.Speed != 1) mp.SetRate((float)_rec.Speed);
        SpeedLabel();
        VolLabel();
        KeepAwake(true);
        _tick.Start();
    }

    async Task StopEngine()
    {
        var mp = _mp; var vlc = _vlc;
        _mp = null; _vlc = null;
        if (mp == null) return;
        // UI の側で待つと固まることがあるので、裏で止める
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var t = Task.Run(() => mp.Stop());
        if (await Task.WhenAny(t, Task.Delay(5000)) != t) { Store.Log("stop: timeout"); View.MediaPlayer = null; return; }
        if (sw.ElapsedMilliseconds > 1500) Store.Log($"stop: {sw.ElapsedMilliseconds} ms");
        Vlc.PlayedOk();
        View.MediaPlayer = null;
        _ = Task.Run(() => { try { mp.Dispose(); vlc?.Dispose(); } catch (Exception x) { Store.Log("dispose: " + x.Message); } });
    }

    /// <summary>一覧へもどるとき、すぐに画面から消す（位置は CloseAsync の前に覚える）。</summary>
    public void HideNow()
    {
        SavePos();
        // Mute は使わない。Windows がアプリの「消音」として覚えてしまい、次の動画から音が出なくなる
        _mp?.SetPause(true);
        Visibility = Visibility.Collapsed;
        if (_overWin != null) _overWin.Visibility = Visibility.Collapsed;
    }

    public async Task CloseAsync()
    {
        if (_closed) return;
        SavePos();
        _closed = true;
        _gen++;
        foreach (var t in new[] { _tick, _hide, _flash, _click, _sideIn, _sideOut }) t.Stop();
        _preview?.Dispose();
        KeepAwake(false);
        Cursor = Over.Cursor = null;
        await StopEngine();
        if (_overWin != null) _overWin.PreviewKeyDown -= _win.OnKey;
        View.Dispose();
        Store.Save();
    }

    Task Leave(string? message = null) => _win.BackToList(message);

    void Failed()
    {
        _gen++;
        _ = Leave("この動画は再生できませんでした：" + _item.FileName +
            (_disc == DiscKind.BluRay ? "\nブルーレイの ISO は、コピーガードが付いたままだと再生できません。"
             : _disc == DiscKind.Dvd ? "\nDVD の ISO として開けませんでした。" : "\nファイルがこわれているか、対応していない形式です。"));
    }

    void Ended()
    {
        if (!_started && (DateTime.UtcNow - _openedAt).TotalSeconds < 15 && _pos < 1) { Failed(); return; }
        _rec.Done = true; _rec.Pos = 0; _rec.At = DateTime.Now;
        Store.Save();
        _pos = 0; _dur = 0; // このあとの SavePos で上書きしない
        bool sleep = _sleepEnd;
        _sleepEnd = false;
        if (!sleep && Store.S.AutoNext && NextBtn.IsEnabled) { Step(1); return; }
        _ = Leave(sleep ? "タイマーで止めました。" : null);
    }

    void SavePos()
    {
        if (_mp == null || !_started || _dur <= 0 || _pos <= 0) return;
        if (_disc != DiscKind.None && (InMenu() || _dur < 60)) return;
        if (_disc != DiscKind.None && !_resumed && _discResume > 0) return;
        _rec.Pos = _pos; _rec.Dur = _dur; _rec.At = DateTime.Now;
        _rec.Done = _pos >= _dur - 3;
        if (_rec.Done) _rec.Pos = 0;
        if (_disc != DiscKind.None) _rec.Title = _mp.Title;
        Store.Save();
    }

    // ---------------------------------------------------------------- 0.2 秒ごとの見回り

    void Tick()
    {
        CheckMenu();
        var mp = _mp;
        if (mp == null) return;
        long len = mp.Length, t = mp.Time;
        if (len > 0) _dur = len / 1000.0;
        if (!_started && (t > 0 && mp.IsPlaying || mp.State == VLCState.Paused))
        {
            _started = true;
            Loading.Visibility = Visibility.Collapsed;
            ApplyAudio();
            DrawMarks();
        }
        if (!_started && (DateTime.UtcNow - _openedAt).TotalSeconds > 8) LoadingText.Text = "読みこみに時間がかかっています…";
        ChapBtn.Visibility = _started && (mp.ChapterCount > 1 || mp.TitleCount > 1) ? Visibility.Visible : Visibility.Collapsed;
        if (_started && (DateTime.UtcNow - _openedAt).TotalSeconds > 5) Vlc.PlayedOk();
        if (_started && !_resumed && _discResume > 0) ResumeDisc(mp);
        if (_started) { Unmute(mp); DrawSpec(mp); }
        if (!_tracksSet && _started) ApplyTracks();

        if (t >= 0)
        {
            double p = t / 1000.0;
            if (_seekTo >= 0 && Math.Abs(p - _seekTo) > 3 && (DateTime.UtcNow - _seekAt).TotalSeconds < 2) p = _seekTo;
            else _seekTo = -1;
            _pos = p;
        }
        if (!_drag) DrawPos();
        bool playing = mp.State is VLCState.Playing or VLCState.Buffering or VLCState.Opening;
        PlayIcon.Data = PlayIcon2.Data = Geo(playing ? "IcPause" : "IcPlay");
        PlayIcon.Margin = new Thickness(playing ? 0 : 6, 0, 0, 0);
        PlayIcon2.Margin = new Thickness(playing ? 0 : 3, 0, 0, 0);
        KeepAwake(playing);
        if (playing && (DateTime.UtcNow - _lastSave).TotalSeconds > 5) { _lastSave = DateTime.UtcNow; SavePos(); }

        if (_sleepAt != default)
        {
            var left = _sleepAt - DateTime.Now;
            if (left <= TimeSpan.Zero) { _sleepAt = default; mp.SetPause(true); SavePos(); ShowCtl(); Flash("タイマーで止めました"); }
            else TimerBtn.Content = "あと " + Fmt.Left(left.TotalSeconds);
        }
        TimerBtn.Visibility = _sleepAt != default || _sleepEnd ? Visibility.Visible : Visibility.Collapsed;
        if (_sleepEnd) TimerBtn.Content = "終わりで止める";
    }

    void ResumeDisc(MediaPlayer mp)
    {
        // DVD は、まずメニューが動きだしてから、前に見ていたタイトルの場所へ移る
        double since = (DateTime.UtcNow - _openedAt).TotalSeconds;
        if (_rec.Title >= 0 && mp.Title != _rec.Title) { if (since > 0.8) mp.Title = _rec.Title; if (since < 10) return; }
        if (_dur < _discResume && since < 10) return;
        _resumed = true;
        if (_dur > _discResume) SeekTo(_discResume);
    }

    void ApplyTracks()
    {
        var mp = _mp!;
        double since = (DateTime.UtcNow - _openedAt).TotalSeconds;
        var au = mp.AudioTrackDescription; var su = mp.SpuDescription;
        bool wait = _rec.Audio >= au.Length || _rec.Spu >= su.Length;
        if (wait && since < 6) return; // 字幕などは少しおくれて見つかる
        _tracksSet = true;
        if (_rec.Audio is { } a && a < au.Length && au[a].Id != mp.AudioTrack) mp.SetAudioTrack(au[a].Id);
        if (_rec.Spu is { } s && s < su.Length && su[s].Id != mp.Spu) mp.SetSpu(su[s].Id);
        if (_rec.SpuDelay != 0) mp.SetSpuDelay((long)(_rec.SpuDelay * 1e6));
        if (_rec.Channel != 0) mp.SetChannel((AudioOutputChannel)_rec.Channel);
    }

    DateTime _specAt;
    /// <summary>下に出す、動画の解像度や形式。音声の切りかえや DVD のタイトルで変わるので、1秒ごとに見直す。</summary>
    void DrawSpec(MediaPlayer mp)
    {
        if ((DateTime.UtcNow - _specAt).TotalSeconds < 1) return;
        _specAt = DateTime.UtcNow;
        try
        {
            var a = new List<string>();
            var tracks = mp.Media?.Tracks ?? Array.Empty<MediaTrack>();
            uint w = 0, h = 0;
            mp.Size(0, ref w, ref h);
            // DVD はタイトルが変わるたびに後ろへ足されていくので、うしろから見る
            int vi = Array.FindLastIndex(tracks, t => t.TrackType == TrackType.Video && t.Data.Video.Width == w);
            if (vi < 0) vi = Array.FindLastIndex(tracks, t => t.TrackType == TrackType.Video);
            if ((w == 0 || h == 0) && vi >= 0) (w, h) = (tracks[vi].Data.Video.Width, tracks[vi].Data.Video.Height);
            if (w > 0 && h > 0) a.Add($"{w}×{h}");
            if (vi >= 0)
            {
                var v = tracks[vi].Data.Video;
                a.Add(Codec(mp, tracks[vi]));
                if (v.FrameRateNum > 0 && v.FrameRateDen > 0) a.Add($"{Math.Round(v.FrameRateNum / (double)v.FrameRateDen, 2):0.##} fps");
            }
            // 番号の付け方が、再生中の音声とファイルの情報とで違うことがあるので、何番目かで合わせる
            var ids = mp.AudioTrackDescription.Where(d => d.Id != -1).Select(d => d.Id).ToList();
            var audio = Enumerable.Range(0, tracks.Length).Where(i => tracks[i].TrackType == TrackType.Audio).ToList();
            int nth = ids.IndexOf(mp.AudioTrack);
            int at = nth < 0 ? -1 : nth + Math.Max(0, audio.Count - ids.Count);
            int ai = at >= 0 && at < audio.Count ? audio[at] : -1;
            if (ai >= 0)
            {
                var x = tracks[ai].Data.Audio;
                string ch = x.Channels switch { 0 => "", 1 => " モノラル", 2 => " ステレオ", 6 => " 5.1ch", 8 => " 7.1ch", var n => $" {n}ch" };
                a.Add("音声 " + Codec(mp, tracks[ai]) + ch + (x.Rate > 0 ? $" {x.Rate / 1000.0:0.#} kHz" : ""));
            }
            SpecText.Text = string.Join(" ・ ", a.Where(t => t != ""));
        }
        catch (Exception x) { Store.Log("spec: " + x.Message); _specAt = DateTime.MaxValue; }
    }

    static string Codec(MediaPlayer mp, MediaTrack t)
    {
        var c = new string(BitConverter.GetBytes(t.Codec).Select(b => (char)b).ToArray()).Trim(' ', '\0').ToLowerInvariant();
        return c switch
        {
            "h264" or "avc1" => "H.264", "hevc" or "hvc1" or "hev1" => "H.265", "av01" => "AV1", "vp80" or "vp8" => "VP8", "vp90" or "vp9" => "VP9",
            "mpgv" or "mp2v" or "mpg2" => "MPEG-2", "mp1v" or "mpg1" => "MPEG-1", "mp4v" or "xvid" or "divx" or "dx50" => "MPEG-4",
            "wmv1" => "WMV7", "wmv2" => "WMV8", "wmv3" => "WMV9", "wvc1" or "vc-1" => "VC-1",
            "mp4a" => "AAC", "a52" or "ac-3" => "AC-3", "eac3" or "ec-3" => "E-AC-3", "dts" => "DTS", "mlp" => "MLP", "trhd" => "TrueHD",
            "mpga" => "MP2", "mp3" => "MP3", "flac" => "FLAC", "opus" => "Opus", "vorb" => "Vorbis", "wma1" or "wma2" or "wma" or "wmap" or "wmal" => "WMA",
            "lpcm" or "s16l" or "s24l" or "araw" or "bpcm" => "PCM",
            _ => c.ToUpperInvariant(),
        };
    }

    int _unmute; // Windows 側の消音を外す残り回数
    /// <summary>
    /// 音が出はじめた所で、Windows の音量ミキサーに残っている消音（1.2.0 までの不具合など）を外す。
    /// 音の出口ができる前は効かないので、できてから何度か行う。そのあとは、使う人がミキサーで消しても触らない。
    /// </summary>
    void Unmute(MediaPlayer mp)
    {
        if (_unmute <= 0 || mp.Volume < 0) return;
        _unmute--;
        mp.Mute = false;
        ApplyAudio();
    }

    void ApplyAudio()
    {
        if (_mp == null) return;
        _mp.Volume = _muted ? 0 : Store.S.Volume;
    }

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint f);
    bool _awake;
    void KeepAwake(bool on)
    {
        if (on == _awake) return;
        _awake = on;
        SetThreadExecutionState(on ? 0x80000003u : 0x80000000u); // 見ている間は、画面が消えたりスリープしたりしない
    }

    // ---------------------------------------------------------------- 描く

    void DrawPos(double? show = null)
    {
        double p = show ?? _pos, r = _dur > 0 ? Math.Clamp(p / _dur, 0, 1) : 0, w = Seek.ActualWidth;
        SeekFill.Width = w * r;
        Canvas.SetLeft(Knob, w * r - 9);
        MiniFill.Width = Over.ActualWidth * r;
        TimeNow.Text = Fmt.Time(p);
        TimeAll.Text = Fmt.Time(_dur);
        if (_dur > 0)
        {
            double left = Math.Max(0, _dur - p) / _rec.Speed;
            EndInfo.Text = $"あと {Fmt.Left(left)}・{DateTime.Now.AddSeconds(left):H:mm} に終わる";
        }
        else EndInfo.Text = "";
    }

    void DrawMarks()
    {
        Marks.Children.Clear();
        if (_dur <= 0 || _rec == null) return;
        foreach (var t in _rec.Marks)
        {
            var r = new Rectangle { Width = 3, Height = 12, Fill = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)) };
            Canvas.SetLeft(r, Seek.ActualWidth * t / _dur - 1.5); Canvas.SetTop(r, 11);
            Marks.Children.Add(r);
        }
    }

    void MidVis() => Mid.Visibility = _menu || Side.Shown || Look.Now.LowPlay && LowRow.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>見た目ごとにちがう並べ方を当てる。色と丸みは Resources が受け持つ。</summary>
    public void ApplyLook()
    {
        var k = Look.Now;
        LowCore.Visibility = k.LowPlay ? Visibility.Visible : Visibility.Collapsed;
        ShadeLow.Visibility = k.LowPlay ? Visibility.Collapsed : Visibility.Visible;
        BottomBar.Padding = k.DockPad; BottomBar.MaxWidth = k.DockMax;
        BottomBar.BorderThickness = k.LowPlay ? new Thickness(0, 1, 0, 0) : new Thickness(k.Grouped ? 1 : 0);
        PanelTitle.Visibility = PanelLine.Visibility = k.Drawer ? Visibility.Visible : Visibility.Collapsed;
        PanelBody.Margin = k.Drawer ? new Thickness(22, 8, 14, 10) : new Thickness(12, 8, 4, 4);
        Panel.VerticalAlignment = k.Drawer ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        Panel.BorderThickness = k.Drawer ? new Thickness(1, 0, 0, 0) : new Thickness(1);
        Panel.Margin = k.Drawer ? new Thickness(0) : new Thickness(0, 66, 20, 112);
        Fit();
    }

    /// <summary>窓が小さいときは、ボタンを減らして重ならないようにする。</summary>
    void Fit()
    {
        double w = Over.ActualWidth, h = Over.ActualHeight;
        double k = Math.Clamp(Math.Min(w / 760, h / 460), 0.5, 1);
        Mid.LayoutTransform = k < 1 ? new ScaleTransform(k, k) : Transform.Identity;
        var look = Look.Now;
        double side = look.Drawer && Panel.Visibility == Visibility.Visible && w > 900 ? look.MenuW : 0; // 右はしの一覧に、下のバーがかくれないように
        Panel.Width = Math.Min(look.MenuW, Math.Max(240, w - 24));
        var d = look.Dock;
        BottomBar.Margin = new Thickness(w < 1000 ? Math.Min(d.Left, 16) : d.Left, 0, (w < 1000 ? Math.Min(d.Right, 16) : d.Right) + side, d.Bottom);
        Mid.Margin = new Thickness(0, 0, side, 0);
        TopRight.Visibility = side > 0 ? Visibility.Hidden : Visibility.Visible;
        SpecText.Visibility = w - side < 700 ? Visibility.Collapsed : Visibility.Visible;
        LowRow.Visibility = h < 330 ? Visibility.Collapsed : Visibility.Visible;
        MidVis(); // 小さい窓では下の再生ボタンがなくなるので、真ん中に出す
        Where.Visibility = w < 620 ? Visibility.Hidden : Visibility.Visible;
        TopBar.LayoutTransform = w < 620 ? new ScaleTransform(0.85, 0.85) : Transform.Identity;
        FitSide();
        Mark.Margin = new Thickness(20, h < 400 ? 50 : 150, 20, 0);
    }

    // ---------------------------------------------------------------- 左はしの一覧と、場所の欄

    readonly DispatcherTimer _sideIn = new() { Interval = TimeSpan.FromMilliseconds(120) };  // 通りすぎただけでは出さない
    readonly DispatcherTimer _sideOut = new() { Interval = TimeSpan.FromMilliseconds(300) };

    public void ShowPath()
    {
        var dir = Nav.Parent(_item.Path)!;
        Where.Set(dir, _item.Path, _win.IsStar(dir));
        HistBackBtn.IsEnabled = _win.HistBack != null; HistFwdBtn.IsEnabled = _win.HistFwd != null;
        HistBackBtn.ToolTip = "前に見ていた動画へもどる（Alt と ←）" + (_win.HistBack is { } b ? "：" + Nav.Name(b) : "");
        HistFwdBtn.ToolTip = "次の動画へ進む（Alt と →）" + (_win.HistFwd is { } f ? "：" + Nav.Name(f) : "");
    }

    /// <summary>よく使う場所が変わった。</summary>
    public void PlacesChanged() { ShowPath(); if (Side.Shown) Side.Show(_item.Path); }

    /// <summary>上と下のバーの間に収める。</summary>
    void FitSide()
    {
        double w = Over.ActualWidth, h = Over.ActualHeight;
        if (w <= 0) return;
        bool edge = Look.Now.Drawer;
        double top = 14 + 38 * (w < 620 ? 0.85 : 1) + 10, low = BottomBar.ActualHeight + BottomBar.Margin.Bottom + 6;
        if (h - top - low < 200) low = 8;
        Side.Margin = new Thickness(edge ? 0 : 8, top, 0, low);
        Side.Width = Math.Min(640, Math.Max(300, w * 0.7));
        Side.Fit(Store.S.Zoom);
    }

    void SideShow()
    {
        if (Side.Shown || _menu || _win.Mini || Mouse.LeftButton == MouseButtonState.Pressed || Help.Visibility == Visibility.Visible || Panel.Visibility == Visibility.Visible || Where.Editing) return;
        SideOpen(null);
    }

    /// <summary>左の一覧を、このフォルダで出す。</summary>
    public void SideAt(string dir) { Side.Pinned = true; SideOpen(dir); }

    void SideOpen(string? dir)
    {
        _sideOut.Stop();
        if (Panel.Visibility == Visibility.Visible) ClosePanel();
        ShowCtl();
        Over.UpdateLayout();
        FitSide();
        Side.Show(_item.Path, dir);
        MidVis(); // 一覧と重なるので、真ん中のボタンはしまう
    }

    void SideHide()
    {
        _sideIn.Stop(); _sideOut.Stop();
        if (!Side.Shown) return;
        if (Side.Typing) Over.Focus();
        Side.Hide();
        MidVis();
        ShowCtl();
    }

    /// <summary>カーソルが左はしに来たら出し、一覧から離れたら隠す。</summary>
    void SideMouse(Point p)
    {
        if (!Side.Shown)
        {
            if (p.X <= 60 && !TopBar.IsMouseOver && !BottomBar.IsMouseOver) { if (!_sideIn.IsEnabled) _sideIn.Start(); }
            else _sideIn.Stop();
            return;
        }
        if (Side.IsMouseOver) Side.Pinned = false;
        if (!Side.Pinned && !Side.Typing && p.X > Side.Margin.Left + Side.ActualWidth + 30) { if (!_sideOut.IsEnabled) _sideOut.Start(); }
        else _sideOut.Stop();
    }

    void HistBack_Click(object s, RoutedEventArgs e) => _win.HistGo(-1);
    void HistFwd_Click(object s, RoutedEventArgs e) => _win.HistGo(1);

    Point _lastMouse;
    void Over_Move(object s, MouseEventArgs e)
    {
        var p = e.GetPosition(Over);
        if ((p - _lastMouse).Length < 3) return; // 窓が動いただけでも呼ばれるため
        _lastMouse = p;
        SideMouse(p);
        if (Side.IsMouseOver) { ShowCtl(); return; }
        if (_disc == DiscKind.Dvd) MenuMouse(p, false);
        // メニューの上では、ボタンが項目をかくさないよう、上のはしに寄せたときだけ出す
        if (_menu && !_drag && !_volDrag && p.Y > 50 && !TopBar.IsMouseOver && !BottomBar.IsMouseOver) { Over.Cursor = null; return; }
        ShowCtl();
    }

    /// <summary>画面の上の位置を、動画の絵の中の位置に直して DVD のメニューに伝える。</summary>
    void MenuMouse(Point p, bool click)
    {
        var mp = _mp;
        uint w = 0, h = 0;
        if (mp == null || !mp.Size(0, ref w, ref h) || w == 0 || h == 0) return;
        double ratio = 0;
        foreach (var t in mp.Media?.Tracks ?? Array.Empty<MediaTrack>())
            if (t.TrackType == TrackType.Video && t.Data.Video.Width == w && t.Data.Video.SarNum > 0 && t.Data.Video.SarDen > 0)
                ratio = w * (double)t.Data.Video.SarNum / t.Data.Video.SarDen / h;
        if (ratio <= 0) ratio = w / (double)h;
        double W = Over.ActualWidth, H = Over.ActualHeight, vw = Math.Min(W, H * ratio), vh = vw / ratio;
        double x = (p.X - (W - vw) / 2) / vw, y = (p.Y - (H - vh) / 2) / vh;
        if (x < 0 || y < 0 || x >= 1 || y >= 1) return;
        Vlc.Mouse(mp, (int)(x * w), (int)(y * h), click);
    }

    bool _menu; // いま DVD のメニューの画面か（Tick で調べる）
    void CheckMenu()
    {
        bool m = InMenu();
        if (m == _menu) return;
        _menu = m;
        MidVis();
        if (m) { HideCtl(true); Flash("マウスか、矢印キーと Enter で選べます", 3); }
    }

    void ShowCtl()
    {
        Ctl.Visibility = Visibility.Visible;
        MiniBar.Visibility = Visibility.Collapsed;
        Over.Cursor = null;
        _hide.Stop(); _hide.Start();
    }

    void HideCtl(bool force = false)
    {
        if (_drag || _volDrag || Side.Shown || Where.Editing || Panel.Visibility == Visibility.Visible || Help.Visibility == Visibility.Visible) return;
        if (!force && (TopBar.IsMouseOver || BottomBar.IsMouseOver)) return;
        if (!force && _mp is { IsPlaying: false }) return;
        _hide.Stop();
        Ctl.Visibility = Visibility.Collapsed;
        Prev.Visibility = Visibility.Collapsed;
        MiniBar.Visibility = Store.S.MiniBar ? Visibility.Visible : Visibility.Collapsed;
        Over.Cursor = _menu ? null : Cursors.None;
    }

    public void Flash(string t, double sec = 1.4)
    {
        MarkText.Text = t;
        Mark.Visibility = Visibility.Visible;
        _flash.Stop(); _flash.Interval = TimeSpan.FromSeconds(sec); _flash.Start();
    }

    // ---------------------------------------------------------------- マウス

    bool _clicked; // いまのクリックで、再生・一時停止を切りかえたか
    void Over_Down(object s, MouseButtonEventArgs e)
    {
        if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < 600) return; // 一覧でダブルクリックしたときの2回目
        if (Help.Visibility == Visibility.Visible) return;
        if (Panel.Visibility == Visibility.Visible) { if (!Panel.IsMouseOver) ClosePanel(); return; }
        if (Where.Editing) { if (!Where.IsMouseOver) Over.Focus(); return; }
        if (Side.Shown) { if (!Side.IsMouseOver && !TopBar.IsMouseOver && !BottomBar.IsMouseOver) SideHide(); return; }
        // メニューと見分けられないディスクもあるので、押したことは DVD ならいつでも伝える（項目が無ければ何も起きない）
        if (_disc == DiscKind.Dvd && !TopBar.IsMouseOver && !BottomBar.IsMouseOver) MenuMouse(e.GetPosition(Over), true);
        if (_menu || BottomBar.IsMouseOver || TopBar.IsMouseOver) return; // 下のバーの、ボタンの間を押しても止めない
        if (e.ClickCount == 2)
        {
            _click.Stop();
            if (_clicked) { _clicked = false; Toggle(); } // ゆっくりのダブルクリックで、1回目がもう効いていたら元にもどす
            _win.SetFull(!_win.Full);
            return;
        }
        if (e.ClickCount == 1) { _clicked = false; _click.Stop(); _click.Start(); }
    }

    double SeekSec(MouseEventArgs e) => _dur * Math.Clamp(e.GetPosition(Seek).X / Math.Max(1, Seek.ActualWidth), 0, 1);

    void SeekMove(MouseEventArgs e)
    {
        if (_dur <= 0) return;
        double t = SeekSec(e);
        PrevTime.Text = Fmt.Time(t);
        Prev.Visibility = Visibility.Visible;
        Prev.UpdateLayout();
        var p = Seek.TranslatePoint(new Point(Seek.ActualWidth * t / _dur, 0), Ctl);
        Canvas.SetLeft(Prev, Math.Clamp(p.X - Prev.ActualWidth / 2, 6, Math.Max(6, Ctl.ActualWidth - Prev.ActualWidth - 6)));
        Canvas.SetTop(Prev, p.Y - Prev.ActualHeight - 4);
        _preview?.Seek(t);
        if (_drag) DrawPos(t);
    }

    void VolMove(MouseEventArgs e)
    {
        double r = Math.Clamp(e.GetPosition(VolBar).X / VolBar.ActualWidth, 0, 1);
        Volume((int)Math.Round(r * VolMax / 5.0) * 5);
    }

    // ---------------------------------------------------------------- 動かす

    void SeekTo(double sec)
    {
        if (_mp == null || _dur <= 0) return;
        sec = Math.Clamp(sec, 0, Math.Max(0, _dur - 0.5));
        _seekTo = _pos = sec; _seekAt = DateTime.UtcNow;
        _mp.Time = (long)(sec * 1000);
        DrawPos();
    }

    int _skipSum; DateTime _skipAt;
    void Skip(int sec)
    {
        if ((DateTime.UtcNow - _skipAt).TotalSeconds > 1 || Math.Sign(_skipSum) != Math.Sign(sec)) _skipSum = 0;
        _skipSum += sec; _skipAt = DateTime.UtcNow;
        SeekTo(_pos + sec);
        Flash(sec > 0 ? $"{_skipSum}秒 すすむ" : $"{-_skipSum}秒 もどる", 0.9);
    }

    void Toggle()
    {
        if (_mp == null) return;
        bool p = _mp.IsPlaying;
        _mp.SetPause(p);
        if (p) SavePos();
        ShowCtl();
    }

    int VolMax => Store.S.Boost ? 200 : 100;
    void Volume(int v)
    {
        int old = Store.S.Volume;
        v = Math.Clamp(v, 0, VolMax);
        if (old < 100 && v > 100) v = 100; // 100% で一度止まる
        Store.S.Volume = v; _muted = false;
        Store.Save();
        ApplyAudio(); VolLabel();
        Flash($"音量 {v}%", 0.9);
    }
    void VolLabel()
    {
        int v = _muted ? 0 : Store.S.Volume;
        VolText.Text = _muted ? "消音" : v + "%";
        VolFill.Width = VolBar.Width * Math.Min(1.0, v / (double)VolMax);
        VolFill.Fill = v > 100 ? new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)) : Brushes.White;
        VolIcon.Kind = v == 0 ? "mute" : "vol";
    }
    void Mute() { _muted = !_muted; ApplyAudio(); VolLabel(); Flash(_muted ? "音を消しました" : "音を出しました", 0.9); }

    void Speed(double v)
    {
        v = Math.Round(Math.Clamp(v, 0.5, 2.0), 1);
        _rec.Speed = v; Store.Save();
        _mp?.SetRate((float)v);
        SpeedLabel();
        Flash($"速さ {v:0.0}", 0.9);
    }
    void SpeedLabel() => SpeedText.Text = $"{_rec.Speed:0.0}";

    void Step(int d)
    {
        int i = _list.FindIndex(x => x.Path == _item.Path) + d;
        if (i >= 0 && i < _list.Count) _win.Play(_list[i], _list);
        else Flash(d > 0 ? "この次の動画はありません" : "この前の動画はありません");
    }

    bool InMenu()
    {
        var mp = _mp;
        if (mp == null || _disc == DiscKind.None) return false;
        try
        {
            var t = Titles.Of(mp);
            int i = mp.Title;
            return i >= 0 && i < t.Length && t[i].Menu;
        }
        catch { return false; }
    }

    public void OnKey(KeyEventArgs e)
    {
        var k = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key; // 日本語入力がオンでも効くように
        if (Where.Editing) return;
        if (Side.Typing) { if (e.Key == Key.Escape) { e.Handled = true; SideHide(); } return; }
        if (e.Key == Key.System && k is Key.Left or Key.Right && Keyboard.Modifiers == ModifierKeys.Alt) { e.Handled = true; if (!e.IsRepeat) _win.HistGo(k == Key.Left ? -1 : 1); return; }
        if (e.Key == Key.System && k != Key.Return) return;
        e.Handled = true;
        if (k == Key.L && Keyboard.Modifiers == ModifierKeys.Control) { SideHide(); ShowCtl(); Where.Edit(); return; }
        if (Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = false; return; } // Ctrl＋F などで全画面にならないように
        if (Help.Visibility == Visibility.Visible) { if (k is Key.Escape or Key.Return or Key.Space) Help.Visibility = Visibility.Collapsed; return; }
        if (InMenu())
        {
            NavigationMode? n = k switch
            {
                Key.Up => NavigationMode.Up, Key.Down => NavigationMode.Down, Key.Left => NavigationMode.Left, Key.Right => NavigationMode.Right,
                Key.Return => NavigationMode.Activate, _ => null,
            };
            if (n != null) { _mp!.Navigate((uint)n); return; }
        }
        bool shift = Keyboard.Modifiers == ModifierKeys.Shift;
        switch (k)
        {
            case Key.Space: case Key.K: case Key.MediaPlayPause: if (!e.IsRepeat) Toggle(); break;
            case Key.Left: Skip(shift ? -60 : -10); break;
            case Key.Right: Skip(shift ? 60 : 10); break;
            case Key.Up: Volume(Store.S.Volume + 5); break;
            case Key.Down: Volume(Store.S.Volume - 5); break;
            case Key.M: Mute(); break;
            case Key.F: case Key.F11: case Key.Return: if (!e.IsRepeat) _win.SetFull(!_win.Full); break;
            case Key.N: case Key.MediaNextTrack: if (!e.IsRepeat) Step(1); break;
            case Key.P: case Key.MediaPreviousTrack: if (!e.IsRepeat) Step(-1); break;
            case Key.B: AddMark(); break;
            case Key.C: Shot(); break;
            case Key.OemPeriod: _mp?.NextFrame(); break;
            case Key.D: case Key.OemCloseBrackets: Speed(_rec.Speed + 0.1); break;
            case Key.S: case Key.OemOpenBrackets: Speed(_rec.Speed - 0.1); break;
            case Key.R: Speed(1.0); break;
            case Key.Escape:
                if (Side.Shown) SideHide();
                else if (Panel.Visibility == Visibility.Visible) ClosePanel();
                else if (_win.Full) _win.SetFull(false);
                else if (_win.Mini) _win.SetMini(false);
                else _ = Leave();
                break;
            default: e.Handled = false; break;
        }
    }

    void Back_Click(object s, RoutedEventArgs e) => _ = Leave();
    void Play_Click(object s, RoutedEventArgs e) => Toggle();
    void Back10_Click(object s, RoutedEventArgs e) => Skip(-10);
    void Fwd10_Click(object s, RoutedEventArgs e) => Skip(10);
    void Full_Click(object s, RoutedEventArgs e) => _win.SetFull(!_win.Full);
    void Prev_Click(object s, RoutedEventArgs e) => Step(-1);
    void Next_Click(object s, RoutedEventArgs e) => Step(1);
    void Mute_Click(object s, RoutedEventArgs e) => Mute();
    void Speed_Reset(object s, MouseButtonEventArgs e) { e.Handled = true; Speed(1.0); if (_panel == "speed") SpeedPanel(); }
    void HelpClose_Click(object s, RoutedEventArgs e) { Help.Visibility = Visibility.Collapsed; ShowCtl(); }

    // ---------------------------------------------------------------- 右上の一覧

    void ClosePanel() { Panel.Visibility = Visibility.Collapsed; _panel = ""; PanelState(); ShowCtl(); }
    void TogglePanel(string name, Action build)
    {
        if (_panel == name) { ClosePanel(); return; }
        build();
    }
    void Begin(string name)
    {
        SideHide();
        _panel = name;
        PanelBody.Children.Clear();
        Panel.Visibility = Visibility.Visible;
        PanelTitle.Text = name switch { "sub" => "字幕・音声", "speed" => "再生の速さ", "chap" => "チャプター", "bar" => "シークバーの色", "look" => "見た目", "mark" => "しおり", "timer" => "スリープタイマー", _ => "設定" };
        PanelState();
        ShowCtl();
    }
    void PanelState()
    {
        Ui.SetOn(SubBtn, _panel == "sub"); Ui.SetOn(SpeedBtn, _panel == "speed"); Ui.SetOn(ChapBtn, _panel == "chap");
        Ui.SetOn(MoreBtn, _panel is "more" or "bar" or "look" or "mark" or "timer");
        Fit();
    }

    /// <summary>1行の項目。右の印は、bool＝スイッチ、string＝いまの値、Brush＝色の丸、char＝キー。</summary>
    record Item(string Icon, string Text, Action Act, object? Right = null);

    void Section(string title, params Item[] items)
    {
        var k = Look.Now;
        if (k.Ruled && PanelBody.Children.Count > 0) PanelBody.Children.Add(new Border { Height = 1, Background = Br("MenuLine"), Margin = new Thickness(-6, 6, 2, 2) });
        if (!k.Grouped) PanelBody.Children.Add(new TextBlock { Text = title, Foreground = Br("HeadFg"), FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(k.Tiles ? 2 : 12, k.Drawer ? 14 : 6, 8, 5) });
        if (k.Tiles)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 8, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < items.Length; i++)
            {
                if (i % 2 == 0) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                bool wide = i == items.Length - 1 && i % 2 == 0;
                var b = ItemBtn(items[i], true, wide);
                b.Margin = new Thickness(i % 2 == 0 ? 0 : 3.5, 0, i % 2 == 0 && !wide ? 3.5 : 0, 7);
                b.MinHeight = wide ? 44 : 60;
                Grid.SetRow(b, i / 2); Grid.SetColumn(b, i % 2); if (wide) Grid.SetColumnSpan(b, 2);
                g.Children.Add(b);
            }
            PanelBody.Children.Add(g);
            return;
        }
        var p = new StackPanel();
        for (int i = 0; i < items.Length; i++)
        {
            if (k.Grouped && i > 0) p.Children.Add(new Border { Height = 1, Background = Br("MenuLine"), Opacity = 0.5 });
            var b = ItemBtn(items[i], false);
            if (k.Grouped) Ui.SetRadius(b, new CornerRadius(i == 0 ? 16 : 0, i == 0 ? 16 : 0, i == items.Length - 1 ? 16 : 0, i == items.Length - 1 ? 16 : 0));
            p.Children.Add(b);
        }
        PanelBody.Children.Add(new Border { Child = p, Background = Br("GrpBg"), CornerRadius = (CornerRadius)FindResource("RGrp"), Margin = new Thickness(0, 0, 8, k.Grouped ? 9 : 0) });
    }

    Button ItemBtn(Item it, bool tile, bool wide = false)
    {
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 0, 0) };
        TextBlock T(string t) => new() { Text = t, Foreground = Br("Sub"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        if (it.Right is bool on) right.Children.Add(new SwitchMark(on));
        else if (it.Right is char c) right.Children.Add(new Border { BorderBrush = Br("Sub"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 0, 6, 1), Child = T(c.ToString()) });
        else
        {
            if (it.Right is Brush b) right.Children.Add(new Ellipse { Width = 16, Height = 16, Fill = b, Stroke = Br("Sub"), StrokeThickness = 1 });
            if (it.Right is string s) right.Children.Add(T(s));
            right.Children.Add(new LineIcon { Kind = "right", Size = 14, Foreground = Br("Sub"), Margin = new Thickness(6, 0, 0, 0) });
        }
        var icon = new LineIcon { Kind = it.Icon, Margin = new Thickness(0, 0, tile ? 9 : 13, 0) };
        if (tile || Look.Now.Drawer) icon.Foreground = Br("Accent");
        var text = new TextBlock { Text = it.Text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = tile ? 13 : 14 };
        var d = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(right, tile && !wide && it.Text.Length > 6 ? Dock.Bottom : Dock.Right);
        d.Children.Add(icon); d.Children.Add(right); d.Children.Add(text);
        var r = new Button { Style = (Style)FindResource("Item"), Content = d };
        if (tile) { r.Background = Br("GrpBg"); r.Padding = new Thickness(11, 7, 9, 7); }
        r.Click += (_, e) => { e.Handled = true; it.Act(); };
        return r;
    }

    void Head(string t) => PanelBody.Children.Add(new TextBlock { Text = t, Foreground = Br("HeadFg"), FontSize = 13, Margin = new Thickness(0, 4, 8, 8), TextWrapping = TextWrapping.Wrap });
    Button Btn(string t, Action a, bool on = false)
    {
        var b = new Button
        {
            Style = (Style)FindResource(on ? "Primary" : "Btn"), Margin = new Thickness(0, 0, 8, 8), HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap },
        };
        b.Click += (_, e) => { e.Handled = true; a(); };
        return b;
    }
    void Row(string t, Action a, bool on = false) => PanelBody.Children.Add(Btn(t, a, on));
    void GridOf(int cols, params (string T, Action A, bool On)[] xs)
    {
        var g = new System.Windows.Controls.Primitives.UniformGrid { Columns = cols, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var (t, a, on) in xs)
        {
            var b = Btn(t, a, on);
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.Padding = new Thickness(4, 8, 4, 8);
            ((TextBlock)b.Content).TextAlignment = TextAlignment.Center;
            g.Children.Add(b);
        }
        PanelBody.Children.Add(g);
    }

    void Speed_Click(object s, RoutedEventArgs e) => TogglePanel("speed", SpeedPanel);
    void SpeedPanel()
    {
        Begin("speed");
        Head("再生の速さ（この動画だけに覚えます）");
        Head("キー：S で 0.1 遅く、D で 0.1 速く、R で 1.0 にもどす");
        GridOf(4, Enumerable.Range(5, 16).Select(i => i / 10.0).Select(v => ($"{v:0.0}", (Action)(() => { Speed(v); SpeedPanel(); }), Math.Abs(v - _rec.Speed) < 0.01)).ToArray());
    }

    static readonly (string, string)[] Langs =
    {
        ("Japanese", "日本語"), ("English", "英語"), ("Chinese", "中国語"), ("Korean", "韓国語"), ("French", "フランス語"), ("German", "ドイツ語"),
        ("Spanish", "スペイン語"), ("Italian", "イタリア語"), ("Portuguese", "ポルトガル語"), ("Russian", "ロシア語"), ("Thai", "タイ語"),
    };
    static string TrackName(TrackDescription d, string word, int n)
    {
        var t = d.Name ?? "";
        foreach (var (a, b) in Langs) t = t.Replace(a, b);
        t = System.Text.RegularExpressions.Regex.Replace(t, @"^(Track|トラック)\s*\d+", "").Trim(' ', '-', '[', ']');
        return t == "" ? $"{word} {n}" : $"{n}. {t}";
    }

    void Sub_Click(object s, RoutedEventArgs e) => TogglePanel("sub", SubPanel);
    void SubPanel()
    {
        var mp = _mp;
        if (mp == null) return;
        Begin("sub");
        var su = mp.SpuDescription; int cur = mp.Spu;
        Head("字幕");
        if (su.Length == 0) Row("字幕なし", () => { }, true);
        for (int i = 0; i < su.Length; i++)
        {
            int ix = i; var d = su[i];
            Row(d.Id == -1 ? "字幕なし" : TrackName(d, "字幕", i), () => { _rec.Spu = ix; Store.Save(); _mp?.SetSpu(d.Id); Later(SubPanel); }, d.Id == cur);
        }
        Row("＋ 字幕ファイルを足す（.srt / .vtt / .ass など）", PickSub);
        Head("字幕の大きさ（文字の字幕だけ）");
        GridOf(3, new[] { ("小", 75), ("中", 100), ("大", 140) }.Select(x => (x.Item1, (Action)(() => Reopen(() => Store.S.SubScale = x.Item2)), Store.S.SubScale == x.Item2)).ToArray());
        if (su.Length > 1)
        {
            Head($"字幕のずれ直し　{_rec.SpuDelay:+0.0;-0.0;0.0} 秒");
            void D(double v) { _rec.SpuDelay = v == 0 ? 0 : Math.Round(_rec.SpuDelay + v, 1); Store.Save(); _mp?.SetSpuDelay((long)(_rec.SpuDelay * 1e6)); SubPanel(); }
            GridOf(4, ("はやく\n1秒", () => D(-1), false), ("はやく\n0.1秒", () => D(-0.1), false), ("おそく\n0.1秒", () => D(0.1), false), ("おそく\n1秒", () => D(1), false));
            if (_rec.SpuDelay != 0) Row("ずれを 0 にもどす", () => D(0));
        }

        var au = mp.AudioTrackDescription; int ac = mp.AudioTrack;
        if (au.Length > 2)
        {
            Head("音声");
            for (int i = 0; i < au.Length; i++)
            {
                int ix = i; var d = au[i];
                if (d.Id == -1) continue;
                Row(TrackName(d, "音声", i), () => { _rec.Audio = ix; Store.Save(); _mp?.SetAudioTrack(d.Id); Later(SubPanel); }, d.Id == ac);
            }
        }
        Head("二か国語放送（左右に別の言葉が入っているとき）");
        GridOf(3, new[] { ("ふつう", 0), ("主音声", 3), ("副音声", 4) }.Select(x => (x.Item1, (Action)(() =>
        {
            _rec.Channel = x.Item2; Store.Save(); _mp?.SetChannel((AudioOutputChannel)(x.Item2 == 0 ? 1 : x.Item2)); SubPanel();
        }), _rec.Channel == x.Item2)).ToArray());
        Section("音", new("sound", "小さな音を聞きやすく", () => { Store.S.Comp = !Store.S.Comp; Store.Save(); if (_mp != null) Vlc.Compressor(_mp, Store.S.Comp); SubPanel(); }, Store.S.Comp),
            new("boost", "音量を 200% まで上げられるように", () =>
        {
            Store.S.Boost = !Store.S.Boost;
            if (!Store.S.Boost && Store.S.Volume > 100) Store.S.Volume = 100;
            Store.Save(); ApplyAudio(); VolLabel(); SubPanel();
        }, Store.S.Boost));
    }

    void Later(Action a)
    {
        var p = _panel;
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        t.Tick += (_, _) => { t.Stop(); if (_panel == p && !_closed) a(); };
        t.Start();
    }

    async void Reopen(Action change)
    {
        change();
        Store.Save();
        if (_disc != DiscKind.None) { SubPanel(); Flash("次に開いたときから変わります"); return; }
        SavePos();
        bool paused = _mp?.State == VLCState.Paused;
        await Start(_pos, paused);
        if (!_closed) SubPanel();
    }

    void PickSub()
    {
        var d = new Microsoft.Win32.OpenFileDialog
        {
            Title = "字幕のファイルを選んでください", InitialDirectory = Path.GetDirectoryName(_item.Path), Multiselect = true,
            Filter = "字幕|" + string.Join(";", Library.SubExt.Select(x => "*" + x)) + "|すべてのファイル|*.*",
        };
        if (d.ShowDialog(_win) == true) AddSubs(d.FileNames);
    }

    public void AddSubs(IEnumerable<string> files)
    {
        foreach (var f in files)
        {
            if (!_rec.ExtSubs.Contains(f)) _rec.ExtSubs.Add(f);
            _mp?.AddSlave(MediaSlaveType.Subtitle, new Uri(f).AbsoluteUri, true);
        }
        Flash("字幕を付けました");
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (_mp == null || _closed) return;
            int i = Array.FindIndex(_mp.SpuDescription, x => x.Id == _mp.Spu);
            if (i > 0) { _rec.Spu = i; Store.Save(); }
            if (_panel == "sub") SubPanel();
        };
        t.Start();
    }

    void Chap_Click(object s, RoutedEventArgs e) => TogglePanel("chap", ChapPanel);
    void ChapPanel()
    {
        var mp = _mp;
        if (mp == null) return;
        Begin("chap");
        if (_disc == DiscKind.Dvd) { Row("DVD のメニューを出す", () => { _mp?.Navigate((uint)NavigationMode.Popup); var i = Array.FindIndex(Titles.Of(mp), x => x.Menu); if (i >= 0) mp.Title = i; ClosePanel(); Flash("マウスか、矢印キーと Enter で選べます", 3); }); }
        var ts = Titles.Of(mp);
        if (ts.Length > 1)
        {
            Head("タイトル");
            for (int i = 0; i < ts.Length; i++)
            {
                int ix = i;
                if (ts[i].Menu || ts[i].Sec is > 0 and < 10) continue;
                Row($"タイトル {i}　{Fmt.Time(ts[i].Sec)}", () => { mp.Title = ix; ClosePanel(); }, mp.Title == i);
            }
        }
        var cs = mp.FullChapterDescriptions(-1);
        if (cs.Length > 1)
        {
            Head("チャプター");
            for (int i = 0; i < cs.Length; i++)
            {
                int ix = i;
                var n = cs[i].Name;
                Row($"{Fmt.Time(cs[i].TimeOffset / 1000.0)}　{(string.IsNullOrWhiteSpace(n) ? "チャプター " + (i + 1) : n)}", () => { mp.Chapter = ix; ClosePanel(); }, mp.Chapter == i);
            }
        }
    }

    void More_Click(object s, RoutedEventArgs e) => TogglePanel("more", MorePanel);
    void MorePanel()
    {
        Begin("more");
        var S = Store.S;
        Section("場面",
            new("mark", "しおり", MarkPanel, _rec.Marks.Count > 0 ? _rec.Marks.Count + "個" : null),
            new("shot", "いまの場面を画像でしまう", () => { ClosePanel(); Shot(); }, 'C'),
            new("clock", "スリープタイマー", TimerPanel, _sleepEnd ? "この動画の終わり" : _sleepAt != default ? "あと " + Fmt.Left((_sleepAt - DateTime.Now).TotalSeconds) : "なし"));
        Section("画面",
            new("full", "全画面", () => { ClosePanel(); _win.SetFull(!_win.Full); }, _win.Full),
            new("mini", "小さい窓で見る", () => { ClosePanel(); _win.SetMini(!_win.Mini); }, _win.Mini),
            new("bar", "下の進み具合バー", () => { S.MiniBar = !S.MiniBar; Store.Save(); MorePanel(); }, S.MiniBar),
            new("color", "シークバーの色", BarPanel, Br("Bar")),
            new("look", "見た目", LookPanel, Look.Now.Name));
        Section("再生",
            new("next", "次の動画を続けて再生", () => { S.AutoNext = !S.AutoNext; Store.Save(); MorePanel(); }, S.AutoNext),
            new("chip", "グラフィックボードで軽く再生", () =>
            {
                S.Software = !S.Software; Store.Save();
                bool paused = _mp?.State == VLCState.Paused;
                ClosePanel(); SavePos();
                _ = Start(_pos, paused);
            }, !Vlc.Software),
            new("help", "操作の説明", () => { ClosePanel(); Help.Visibility = Visibility.Visible; }));
    }

    static readonly (string Name, string Color)[] BarColors =
    {
        ("白", "#FFFFFF"), ("赤", "#EF4444"), ("オレンジ", "#F97316"), ("黄", "#FACC15"), ("黄緑", "#A3E635"), ("緑", "#22C55E"),
        ("水色", "#22D3EE"), ("青", "#3B82F6"), ("紫", "#A855F7"), ("ピンク", "#F472B6"), ("金", "#D4AF37"), ("灰", "#9CA3AF"),
    };
    void LookPanel()
    {
        Begin("look");
        Head("押すと、すぐ変わります。フォルダの画面も変わります。");
        foreach (var k in Look.All)
        {
            var b = Btn("", () => { _win.SetLook(k.Key); LookPanel(); }, k == Look.Now);
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var p = new DockPanel();
            var sw = new Border { Width = 58, Height = 34, CornerRadius = new CornerRadius(6), Background = (Brush)k.R["Bg"], BorderBrush = (Brush)k.R["Hover"], BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 12, 0),
                Child = new Border { Height = 5, Margin = new Thickness(9, 0, 9, 0), CornerRadius = new CornerRadius(2.5), Background = (Brush)k.R[k.Tiles ? "PriBg" : "Accent"] } };
            DockPanel.SetDock(sw, Dock.Left);
            p.Children.Add(sw);
            var t = new StackPanel();
            t.Children.Add(new TextBlock { Text = k.Name, FontWeight = FontWeights.SemiBold });
            t.Children.Add(new TextBlock { Text = k.Note, FontSize = 12, Opacity = 0.75 });
            p.Children.Add(t);
            b.Content = p;
            PanelBody.Children.Add(b);
        }
        Row("‹ 設定にもどる", MorePanel);
    }

    void BarPanel()
    {
        Begin("bar");
        Head("押すと、すぐ変わります。");
        Row("見た目に合わせる", () => { Store.S.BarColor = ""; Store.Save(); App.SetBar(""); BarPanel(); }, Store.S.BarColor == "");
        GridOf(3, BarColors.Select(c => (c.Name, (Action)(() => { Store.S.BarColor = c.Color; Store.Save(); App.SetBar(c.Color); BarPanel(); }), Store.S.BarColor == c.Color)).ToArray());
        // 名前だけでは分かりにくいので、色の見本を付ける
        var g = (System.Windows.Controls.Primitives.UniformGrid)PanelBody.Children[^1];
        for (int i = 0; i < BarColors.Length; i++)
        {
            var b = (Button)g.Children[i];
            var t = (TextBlock)b.Content;
            b.Content = null;
            var p = new StackPanel();
            p.Children.Add(new Rectangle { Width = 60, Height = 8, RadiusX = 4, RadiusY = 4, Margin = new Thickness(0, 0, 0, 5), Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(BarColors[i].Color)) });
            p.Children.Add(t);
            b.Content = p;
        }
        Row("‹ 設定にもどる", MorePanel);
    }

    void AddMark()
    {
        if (_dur <= 0 || _disc != DiscKind.None) { Flash("ここでは、しおりを付けられません"); return; }
        double t = Math.Floor(_pos);
        if (!_rec.Marks.Contains(t)) { _rec.Marks.Add(t); _rec.Marks.Sort(); Store.Save(); }
        DrawMarks();
        Flash("しおりを付けました　" + Fmt.Time(t));
    }

    void MarkPanel()
    {
        Begin("mark");
        Head("しおり");
        Row("＋ いまの場面に しおりを付ける（B）", () => { AddMark(); MarkPanel(); }, true);
        if (_rec.Marks.Count == 0) Head("まだありません。");
        foreach (var t in _rec.Marks.ToList())
        {
            var p = new DockPanel();
            var x = Btn("外す", () => { _rec.Marks.Remove(t); Store.Save(); DrawMarks(); MarkPanel(); });
            DockPanel.SetDock(x, Dock.Right);
            p.Children.Add(x);
            p.Children.Add(Btn(Fmt.Time(t), () => { SeekTo(t); ClosePanel(); }));
            PanelBody.Children.Add(p);
        }
    }

    void Timer_Click(object s, RoutedEventArgs e) => TogglePanel("timer", TimerPanel);
    void TimerPanel()
    {
        Begin("timer");
        Head("スリープタイマー（時間がきたら止める）");
        GridOf(3, new[] { 15, 30, 45, 60, 75, 90 }.Select(m => ($"{m}分", (Action)(() => { _sleepAt = DateTime.Now.AddMinutes(m); _sleepEnd = false; ClosePanel(); Flash($"{m}分後に止めます"); }), false)).ToArray());
        Row("この動画の終わりで止める", () => { _sleepEnd = true; _sleepAt = default; ClosePanel(); Flash("この動画の終わりで止めます"); }, _sleepEnd);
        if (_sleepEnd || _sleepAt != default) Row("タイマーをやめる", () => { _sleepEnd = false; _sleepAt = default; ClosePanel(); Flash("タイマーをやめました"); });
    }

    void Shot()
    {
        if (_mp == null || !_started) return;
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "MediaPlayer");
            Directory.CreateDirectory(dir);
            var f = Path.Combine(dir, $"{_item.Name}_{Fmt.Time(_pos).Replace(':', '-')}_{DateTime.Now:HHmmss}.png");
            Flash(_mp.TakeSnapshot(0, f, 0, 0) ? "画像をしまいました\nピクチャ → MediaPlayer" : "画像をしまえませんでした", 2.5);
        }
        catch (Exception x) { Store.Log("shot: " + x.Message); Flash("画像をしまえませんでした", 2.5); }
    }

    void BuildHelp()
    {
        var xs = new[]
        {
            ("マウスを動かす", "ボタンが出る（しばらくすると消える）"), ("画面をクリック", "再生／一時停止"), ("ダブルクリック・F", "全画面／元にもどす"),
            ("スペース", "再生／一時停止"), ("← →", "10秒もどる／すすむ（Shift といっしょで1分）"), ("ホイール・↑ ↓", "音量"), ("M", "音を消す／出す"),
            ("S ・ D", "速さを 0.1 ずつ遅く・速く（[ ・ ] でも）"), ("R", "速さを 1.0 にもどす"), ("N　P", "次の動画／前の動画"), ("B", "しおりを付ける"), ("C", "いまの場面を画像でしまう"), ("左はしに寄せる", "フォルダと動画の一覧が出る"), ("Alt と ← →", "前に見ていた動画へ／次へ"), ("Ctrl と L", "場所を打ちこむ"), ("Esc", "全画面をやめる／一覧にもどる"),
        };
        foreach (var (a, b) in xs)
        {
            int r = HelpGrid.RowDefinitions.Count;
            HelpGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = a, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 18, 4) };
            var t = new TextBlock { Text = b, Margin = new Thickness(0, 4, 0, 4), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(l, r); Grid.SetRow(t, r); Grid.SetColumn(t, 1);
            HelpGrid.Children.Add(l); HelpGrid.Children.Add(t);
        }
    }
}
