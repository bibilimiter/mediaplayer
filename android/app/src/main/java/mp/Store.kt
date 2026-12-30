package mp

import android.app.Application
import android.os.Handler
import android.os.Looper
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.security.MessageDigest
import java.text.SimpleDateFormat
import java.util.*
import java.util.concurrent.Executors

/** 動画ごとに覚えること。動画ファイルそのものには何も書きこまない。 */
class VideoRec(val j: JSONObject = JSONObject()) {
    var name: String; get() = j.optString("name"); set(v) { j.put("name", v) }
    var path: String; get() = j.optString("path"); set(v) { j.put("path", v) }
    var size: Long; get() = j.optLong("size"); set(v) { j.put("size", v) }
    var pos: Double; get() = j.optDouble("pos", 0.0); set(v) { j.put("pos", v) }     // 見た位置（秒）
    var dur: Double; get() = j.optDouble("dur", 0.0); set(v) { j.put("dur", v) }     // 長さ（秒）
    var at: Long; get() = j.optLong("at"); set(v) { j.put("at", v) }                 // 最後に見た時刻（0 = まだ見ていない）
    var done: Boolean; get() = j.optBoolean("done"); set(v) { j.put("done", v) }
    var speed: Double; get() = j.optDouble("speed", 1.0); set(v) { j.put("speed", v) }
    var audio: Int; get() = j.optInt("audio", -1); set(v) { j.put("audio", v) }      // 音声の何番目か（-1 = 選んでいない）
    var spu: Int; get() = j.optInt("spu", -1); set(v) { j.put("spu", v) }            // 字幕の何番目か（0 = 字幕なし）
    var channel: Int; get() = j.optInt("channel"); set(v) { j.put("channel", v) }    // 二か国語：0=ふつう 3=左だけ 4=右だけ
    var spuDelay: Double; get() = j.optDouble("spuDelay", 0.0); set(v) { j.put("spuDelay", v) }
    var title: Int; get() = j.optInt("title", -1); set(v) { j.put("title", v) }      // DVD・ブルーレイのタイトル番号
    var tall: Boolean; get() = j.optBoolean("tall"); set(v) { j.put("tall", v) }     // たて長の動画か
    var extSubs: List<String>; get() = j.optJSONArray("extSubs").list { it.toString() }; set(v) { j.put("extSubs", JSONArray(v)) }
    var side: String; get() = j.optString("side"); set(v) { j.put("side", v) }          // 録画（.ts）に付ける字幕ファイル（"" = 選んでいない、"-" = なし）
    var marks: List<Double>; get() = j.optJSONArray("marks").list { (it as Number).toDouble() }; set(v) { j.put("marks", JSONArray(v)) }
    val watching get() = !done && pos > 5
}

private fun <T> JSONArray?.list(f: (Any) -> T): List<T> = if (this == null) emptyList() else (0 until length()).map { f(get(it)) }

class Settings(val j: JSONObject = JSONObject()) {
    var folders: List<String>; get() = j.optJSONArray("folders").list { it.toString() }; set(v) { j.put("folders", JSONArray(v)) }
    var sort: String; get() = j.optString("sort", "name"); set(v) { j.put("sort", v) }
    var pictures: Boolean; get() = j.optBoolean("pictures"); set(v) { j.put("pictures", v) }
    var lastDir: String; get() = j.optString("lastDir"); set(v) { j.put("lastDir", v) }
    var volume: Int; get() = j.optInt("volume", 100); set(v) { j.put("volume", v) }           // 100 をこえた分だけ、アプリの中で大きくする
    var boost: Boolean; get() = j.optBoolean("boost"); set(v) { j.put("boost", v) }
    var comp: Boolean; get() = j.optBoolean("comp"); set(v) { j.put("comp", v) }
    var subScale: Int; get() = j.optInt("subScale", 100); set(v) { j.put("subScale", v) }
    var zoom: Double; get() = j.optDouble("zoom", 1.0); set(v) { j.put("zoom", v) }
    var miniBar: Boolean; get() = j.optBoolean("miniBar", true); set(v) { j.put("miniBar", v) }
    var barColor: String; get() = j.optString("barColor"); set(v) { j.put("barColor", v) }
    var look: String; get() = j.optString("look", "float"); set(v) { j.put("look", v) }
    var autoNext: Boolean; get() = j.optBoolean("autoNext"); set(v) { j.put("autoNext", v) }
    var software: Boolean; get() = j.optBoolean("software"); set(v) { j.put("software", v) }
    var autoTurn: Boolean; get() = j.optBoolean("autoTurn", true); set(v) { j.put("autoTurn", v) } // 向きを動画に合わせる
    var helpShown: Boolean; get() = j.optBoolean("helpShown"); set(v) { j.put("helpShown", v) }
}

/** 記録。読み書きは画面の側（メインスレッド）だけから行う。 */
object Store {
    lateinit var dir: File
    val thumbDir get() = File(dir, "thumbs").apply { mkdirs() }
    private val file get() = File(dir, "data.json")
    private val bak get() = File(dir, "data.json.bak")
    var s = Settings(); private set
    private val videos = HashMap<String, VideoRec>()
    private val main = Handler(Looper.getMainLooper())
    private val writer = Executors.newSingleThreadExecutor()
    private var waiting = false

    fun load() {
        for (f in listOf(file, bak)) {
            if (!f.exists()) continue
            try {
                val j = JSONObject(f.readText())
                s = Settings(j.getJSONObject("settings"))
                val v = j.getJSONObject("videos")
                for (k in v.keys()) videos[k] = VideoRec(v.getJSONObject(k))
                return
            } catch (x: Exception) {
                log("load ${f.name}: $x")
                f.renameTo(File(dir, f.name + ".broken-" + System.currentTimeMillis())) // こわれた記録は消さずに残す
                videos.clear(); s = Settings()
            }
        }
    }

    /** 少し待ってからまとめて書く。 */
    fun save() { if (!waiting) { waiting = true; main.postDelayed(::saveNow, 1000) } }

    fun saveNow() {
        waiting = false
        main.removeCallbacks(::saveNow)
        val t = JSONObject().put("settings", s.j).put("videos", JSONObject().also { o -> videos.forEach { (k, v) -> o.put(k, v.j) } }).toString()
        writer.execute {
            try {
                val tmp = File(dir, "data.json.tmp")
                tmp.outputStream().use { it.write(t.toByteArray()); it.fd.sync() }
                if (file.exists()) file.renameTo(bak)
                tmp.renameTo(file)
            } catch (x: Exception) { log("save: $x") }
        }
    }

    /** 名前と大きさが同じなら同じ動画とみなす（別のフォルダへ移しても続きから見られる）。 */
    fun idOf(name: String, size: Long): String =
        MessageDigest.getInstance("SHA-1").digest("${name.lowercase()}|$size".toByteArray()).take(10).joinToString("") { "%02x".format(it) }

    fun find(id: String) = videos[id]
    fun rec(v: VideoItem) = videos.getOrPut(v.id) { VideoRec() }.also { it.name = v.fileName; it.path = v.path; it.size = v.size }
    fun seen() = videos.values.filter { it.at > 0 }.sortedByDescending { it.at }

    val logFile get() = File(dir, "log.txt")
    @Synchronized fun log(t: String) {
        android.util.Log.i("MPA", t)
        try {
            if (logFile.length() > 500_000) logFile.renameTo(File(dir, "log.txt.old"))
            logFile.appendText(SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.US).format(Date()) + " $t\n")
        } catch (_: Exception) { }
    }
}

class App : Application() {
    override fun onCreate() {
        super.onCreate()
        Store.dir = filesDir
        Look.dp1 = resources.displayMetrics.density
        val old = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { t, x -> Store.log(android.util.Log.getStackTraceString(x)); old?.uncaughtException(t, x) }
        Store.load()
        Vlc.checkLastCrash(this)
    }
}
