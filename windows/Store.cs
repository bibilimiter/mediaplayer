using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows.Threading;

namespace MediaPlayerWin;

/// <summary>動画ごとに覚えること。動画ファイルそのものには何も書きこまない。</summary>
public class VideoRec
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public double Pos { get; set; }      // 見た位置（秒）
    public double Dur { get; set; }      // 長さ（秒）
    public DateTime At { get; set; }     // 最後に見た時刻（まだ見ていなければ既定値）
    public bool Done { get; set; }
    public double Speed { get; set; } = 1.0;
    public int? Audio { get; set; }      // 音声の何番目か
    public int? Spu { get; set; }        // 字幕の何番目か（0 = 字幕なし）
    public int Channel { get; set; }     // 二か国語の音：0=ふつう 3=左だけ 4=右だけ
    public double SpuDelay { get; set; } // 字幕のずれ（秒）
    public int Title { get; set; } = -1; // DVD・ブルーレイのタイトル番号
    public List<string> ExtSubs { get; set; } = new();
    public List<double> Marks { get; set; } = new();
}

public class Settings
{
    public List<string> Folders { get; set; } = new();
    public string Sort { get; set; } = "name";
    public bool? Desc { get; set; }          // 逆の順か（1.4 までの記録には無い）
    public string LastDir { get; set; } = ""; // 最後に開いていたフォルダ
    public int Volume { get; set; } = 100;
    public bool Boost { get; set; }
    public bool Comp { get; set; }
    public int SubScale { get; set; } = 100;
    public double Zoom { get; set; } = 0.8;          // フォルダの画面の大きさ
    public bool MiniBar { get; set; } = true;
    public string BarColor { get; set; } = "";       // シークバーの色（空なら見た目に合わせる）
    public string Look { get; set; } = "float";      // 見た目（Look.cs）
    public bool AutoNext { get; set; }
    public bool Software { get; set; }
    public bool HelpShown { get; set; }
    public double W { get; set; } = 1280;
    public double H { get; set; } = 800;
    public double X { get; set; } = double.NaN;
    public double Y { get; set; } = double.NaN;
    public bool Max { get; set; }
}

public class Data
{
    public Settings Settings { get; set; } = new();
    public Dictionary<string, VideoRec> Videos { get; set; } = new();
}

public static class Store
{
    public static readonly string Dir = Environment.GetEnvironmentVariable("MPW_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MediaPlayerWin");
    public static string LogPath => Path.Combine(Dir, "log.txt");
    static string FilePath => Path.Combine(Dir, "data.json");
    static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };
    static DispatcherTimer? _timer;
    static bool _loaded; // 読む前に書くと、記録を空で上書きしてしまう

    public static Data Data { get; private set; } = new();
    public static Settings S => Data.Settings;

    public static void Load()
    {
        Directory.CreateDirectory(Dir);
        _loaded = true;
        foreach (var p in new[] { FilePath, FilePath + ".bak" })
        {
            if (!File.Exists(p)) continue;
            try
            {
                Data = JsonSerializer.Deserialize<Data>(File.ReadAllText(p), Opt) ?? new();
                if (S.Desc == null) // 1.4 までの並べ方を引きつぐ
                {
                    S.Sort = S.Sort switch { "new" => "date", "recent" => "pos", "size" => "size", _ => "name" };
                    S.Desc = S.Sort != "name";
                }
                return;
            }
            catch (Exception x)
            {
                Log("load " + p + ": " + x.Message);
                // こわれた記録は消さずに、別名で残しておく
                try { File.Move(p, p + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); } catch { }
            }
        }
    }

    /// <summary>少し待ってからまとめて書く。</summary>
    public static void Save()
    {
        if (_timer == null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) => { _timer.Stop(); SaveNow(); };
        }
        if (!_timer.IsEnabled) _timer.Start();
    }

    public static void SaveNow()
    {
        if (!_loaded) return;
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Opt));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, FilePath + ".bak");
            else File.Move(tmp, FilePath);
        }
        catch (Exception x) { Log("save: " + x.Message); }
    }

    /// <summary>名前と大きさが同じなら同じ動画とみなす（別のフォルダへ移しても続きから見られる）。</summary>
    public static string IdOf(string name, long size) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(name.ToLowerInvariant() + "|" + size)))[..20];

    public static VideoRec? Find(string id) => Data.Videos.GetValueOrDefault(id);

    public static VideoRec Rec(VideoItem v)
    {
        if (!Data.Videos.TryGetValue(v.Id, out var r)) Data.Videos[v.Id] = r = new VideoRec();
        r.Name = v.FileName; r.Path = v.Path; r.Size = v.Size;
        return r;
    }

    static readonly object LogLock = new();
    public static void Log(string s)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(Dir);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 1_000_000) File.Move(LogPath, LogPath + ".old", true);
                File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {s}\n");
            }
        }
        catch { }
    }
}
