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
        // 吹き出しが、開いたまま残らないようにする
        System.Windows.Controls.ToolTipService.ShowDurationProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(4000));
        // 2つめを開いたときは、先に開いている方に動画を渡して終わる（記録の取り合いを防ぐ）
        _mutex = new Mutex(true, Key, out bool first);
        if (!first)
        {
            SendToFirst(e.Args);
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, x) =>
        {
            Store.Log(x.Exception.ToString());
            MessageBox.Show("うまく動かない所がありました。\n" + x.Exception.Message + "\n\n記録：" + Store.LogPath, "MediaPlayer");
            x.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => Store.Log(x.ExceptionObject.ToString() ?? "");
        TaskScheduler.UnobservedTaskException += (_, x) => { Store.Log(x.Exception.ToString()); x.SetObserved(); };

        Store.Load();
        SetBar(Store.S.BarColor);
        try { Vlc.Init(); }
        catch (Exception x)
        {
            Store.Log(x.ToString());
            MessageBox.Show("再生の部品（libvlc フォルダ）が見つかりません。\nzip の中身を、フォルダごと全部取り出してから開いてください。", "MediaPlayer");
            Shutdown();
            return;
        }
        var w = new MainWindow();
        MainWindow = w;
        w.Show();
        _ = Listen(w);
        if (Vlc.CrashedLastTime()) w.ShowToast("前に再生中に止まったので、グラフィックボードを使わない再生に切りかえました。\n再生画面の「その他」でもどせます。", 10);
        if (e.Args.Length > 0) w.OpenPaths(e.Args);
    }

    /// <summary>シークバーの色を変える（開いている画面にもすぐ出る）。</summary>
    public static void SetBar(string color)
    {
        try { Current.Resources["Bar"] = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color)); }
        catch (FormatException) { }
    }

    static void SendToFirst(string[] args)
    {
        try
        {
            using var p = new NamedPipeClientStream(".", Key, PipeDirection.Out);
            p.Connect(2000);
            p.Write(Encoding.UTF8.GetBytes(string.Join("\n", args.Select(Path.GetFullPath))));
        }
        catch (Exception x) { Store.Log("send: " + x.Message); }
    }

    static async Task Listen(MainWindow w)
    {
        while (true)
        {
            try
            {
                using var s = new NamedPipeServerStream(Key, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await s.WaitForConnectionAsync();
                using var r = new StreamReader(s, Encoding.UTF8);
                var t = await r.ReadToEndAsync();
                w.BringToFront();
                if (t.Length > 0) w.OpenPaths(t.Split('\n'));
            }
            catch (Exception x) { Store.Log("listen: " + x.Message); await Task.Delay(2000); }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Store.SaveNow();
        base.OnExit(e);
    }
}
