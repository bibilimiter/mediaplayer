using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;

namespace MediaPlayerWin;

public partial class App : Application
{
    const string Key = "MediaPlayerWin.v1";
    Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--make-cache"]) { Shutdown(Vlc.MakeCache() ? 0 : 1); return; } // 組み立てのときだけ使う
        // 吹き出しが、開いたまま残らないようにする
        System.Windows.Controls.ToolTipService.ShowDurationProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(4000));
        // 2つめを開いたときは、先に開いている方に動画を渡して終わる（記録の取り合いを防ぐ）
        if (!First(e.Args)) { Shutdown(); return; }
        _ = Task.Run(Listen); // 準備に十数秒かかることがあるので、待ち受けは先に始める
        DispatcherUnhandledException += (_, x) =>
        {
            Store.Log(x.Exception.ToString());
            MessageBox.Show("うまく動かない所がありました。\n" + x.Exception.Message + "\n\n記録：" + Store.LogPath, "MediaPlayer");
            x.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => Store.Log(x.ExceptionObject.ToString() ?? "");
        TaskScheduler.UnobservedTaskException += (_, x) => { Store.Log(x.Exception.ToString()); x.SetObserved(); };

        Store.Load();
        Look.Apply(Store.S.Look);
        var w = new MainWindow();
        MainWindow = w;
        // 画面が出てから、再生の部品の準備を裏で始める（同時に始めると、画面の方も遅くなる）
        w.ContentRendered += (_, _) =>
        {
            Store.Log($"start: 画面が出るまで {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms");
            _ = Prepare();
        };
        w.Show();
        if (Vlc.CrashedLastTime()) w.ShowToast("前に再生中に止まったので、グラフィックボードを使わない再生に切りかえました。\n再生画面の歯車（設定）でもどせます。", 10);
        if (e.Args.Length > 0) w.OpenPaths(e.Args);
    }

    async Task Prepare()
    {
        if (await Vlc.Ready) return;
        MessageBox.Show("再生の部品（libvlc フォルダ）が見つかりません。\nzip の中身を、フォルダごと全部取り出してから開いてください。", "MediaPlayer");
        Shutdown();
    }

    /// <summary>シークバーの色を変える（開いている画面にもすぐ出る）。</summary>
    public static void SetBar(string color)
    {
        if (color == "") { Current.Resources["Bar"] = Look.Now.R[Look.Now.Tiles ? "PriBg" : "Accent"]; return; } // 見た目に合わせる
        try { Current.Resources["Bar"] = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color)); }
        catch (FormatException) { }
    }

    /// <summary>
    /// 先に開いているものがあれば動画を渡して false、無ければ自分が「先の方」になって true。
    /// 先の方がちょうど閉じている途中なら、閉じ終わるのを待って自分が開く。
    /// </summary>
    bool First(string[] args)
    {
        _mutex = new Mutex(false, Key);
        var until = DateTime.UtcNow.AddSeconds(30);
        do
        {
            try { if (_mutex.WaitOne(100)) return true; }
            catch (AbandonedMutexException) { return true; } // 先の方が終わった（このとき自分のものになっている）
            try
            {
                using var p = new NamedPipeClientStream(".", Key, PipeDirection.Out);
                p.Connect(200);
                p.Write(Encoding.UTF8.GetBytes(string.Join("\n", args.Select(Path.GetFullPath))));
                return false;
            }
            catch (Exception x) when (x is TimeoutException or IOException) { }
        } while (DateTime.UtcNow < until);
        Store.Log("send: 先に開いているものから返事がありません");
        MessageBox.Show("先に開いている MediaPlayer から返事がありません。\n少し待ってから、もう一度開いてください。", "MediaPlayer");
        return false;
    }

    static readonly CancellationTokenSource Quit = new();
    /// <summary>閉じはじめたら、もう受けとらない（受けとっても開けないため）。</summary>
    public static void StopListening() => Quit.Cancel();

    async Task Listen()
    {
        while (!Quit.IsCancellationRequested)
        {
            try
            {
                using var s = new NamedPipeServerStream(Key, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await s.WaitForConnectionAsync(Quit.Token);
                using var r = new StreamReader(s, Encoding.UTF8);
                var t = await r.ReadToEndAsync();
                // 画面の準備ができてから順に行われる
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (MainWindow is not MainWindow w) return;
                    w.BringToFront();
                    if (t.Length > 0) w.OpenPaths(t.Split('\n'));
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception x) { Store.Log("listen: " + x.Message); await Task.Delay(500); }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Store.SaveNow();
        base.OnExit(e);
    }
}
