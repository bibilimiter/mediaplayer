package mp

import android.app.ActivityManager
import android.app.ApplicationExitInfo
import android.content.Context
import android.system.Os
import com.sun.jna.Library
import com.sun.jna.Native
import com.sun.jna.Pointer
import org.videolan.libvlc.LibVLC
import org.videolan.libvlc.MediaPlayer
import java.io.File
import java.io.RandomAccessFile

enum class Disc { None, Dvd, BluRay }

object Vlc {
    fun create(c: Context): LibVLC = LibVLC(c, arrayListOf(
        "--no-video-title-show", "--no-osd", "--no-snapshot-preview", "--no-stats", "--no-sub-autodetect-file", "--file-caching=600",
        "--subsdec-encoding=CP932",                // UTF-8 でない字幕は Shift_JIS として読む
        "--sub-text-scale=" + Store.s.subScale, "--freetype-font=MP Subtitle JP",
        "--deinterlace=-1",                        // テレビ録画などの、しま模様を自動で消す
        "--compressor-threshold=-24", "--compressor-ratio=5", "--compressor-knee=4", "--compressor-makeup-gain=11", "--compressor-attack=20", "--compressor-release=250",
    ).apply { if (File(Store.dir, "verbose").exists()) add("-vv") }) // 調べもの用：部品の記録を logcat に全部出す
        .also { Os.setenv("FONTCONFIG_FILE", fonts(c).path, true) } // libvlc が作るときに自分の設定を入れるので、そのあとで

    /**
     * 字幕の文字は、アプリに入れた日本語の1つだけを使わせる。
     * そのままだと Android の文字を全部（日本語は何万字×35通り）調べるので、最初の1本が始まるまで長くかかる。
     */
    private fun fonts(c: Context): File {
        val d = File(c.filesDir, "fonts").apply { mkdirs() }
        val f = File(d, "subtitle-jp.otf"); val conf = File(c.filesDir, "fonts.conf")
        if (!conf.exists()) {
            c.assets.open("subtitle-jp.otf").use { i -> f.outputStream().use { i.copyTo(it) } }
            val same = listOf("sans-serif", "sans", "serif", "monospace", "Arial", "Helvetica").joinToString("") { "<alias binding=\"same\"><family>$it</family><prefer><family>MP Subtitle JP</family></prefer></alias>" }
            conf.writeText("<?xml version=\"1.0\"?><!DOCTYPE fontconfig SYSTEM \"fonts.dtd\"><fontconfig><dir>${d.path}</dir><cachedir>${File(c.filesDir, "fontcache").path}</cachedir>$same</fontconfig>")
        }
        return conf
    }

    /** 部品を作る・止める・片付けるのは時間がかかることがあるので、裏で順に行う。 */
    val engine: java.util.concurrent.ExecutorService = java.util.concurrent.Executors.newSingleThreadExecutor { Thread(it, "engine") }
    @Volatile var fontsReady = false; private set
    private var warmed = false
    /** 字幕の文字の一覧を作っておく。入れて最初の1回だけ時間がかかり、しないと最初の動画がなかなか始まらない。 */
    fun warm(c: Context) {
        if (warmed) return
        warmed = true
        engine.execute {
            val t = System.currentTimeMillis()
            try { create(c.applicationContext).apply { buildFontCache(); release() } } catch (x: Throwable) { Store.log("fonts: $x") }
            fontsReady = true
            if (System.currentTimeMillis() - t > 2000) Store.log("fonts: ${System.currentTimeMillis() - t} ms")
        }
    }

    // Java の側に入口が無いものは、部品の中の関数を直接呼ぶ
    @Suppress("FunctionName")
    private interface C : Library {
        fun libvlc_audio_set_channel(mp: Pointer, ch: Int): Int
        fun vlc_list_children(o: Pointer): Pointer?
        fun vlc_list_release(l: Pointer)
        fun var_SetChecked(o: Pointer, name: String, type: Int, v: Pointer): Int
    }
    private val c by lazy { Native.load("vlc", C::class.java) }

    /** instance は、部品の中のプレイヤー本体（libvlc_media_player_t）の場所。 */
    private fun ptr(mp: MediaPlayer) = Pointer(mp.instance)

    /** 二か国語放送：1=ふつう 3=左だけ（主音声） 4=右だけ（副音声） */
    fun channel(mp: MediaPlayer, ch: Int) { try { c.libvlc_audio_set_channel(ptr(mp), if (ch == 0) 1 else ch) } catch (x: Throwable) { Store.log("channel: $x") } }

    /** 「小さな音を聞きやすく」。Windows 版と同じやり方（libvlc 3.0 の作りに合わせている）。 */
    fun compressor(mp: MediaPlayer, on: Boolean) {
        try {
            val list = c.vlc_list_children(ptr(mp)) ?: return
            val n = list.getInt(4)
            val items = list.getPointer(8)
            val v = com.sun.jna.Memory(16).apply { setString(0, if (on) "compressor" else "") }
            for (i in 0 until n) {
                val o = items.getPointer(i * 8L) ?: continue
                if (o.getPointer(0)?.getString(0) == "audio output") c.var_SetChecked(o, "audio-filter", 0x0040, v)
            }
            c.vlc_list_release(list)
        } catch (x: Throwable) { Store.log("compressor: $x") }
    }

    /** ISO の中身が DVD かブルーレイかを、はじめの方だけ読んで見分ける。 */
    fun disc(path: String): Disc {
        if (!path.endsWith(".iso", true)) return Disc.None
        return try {
            RandomAccessFile(path, "r").use { f ->
                val b = ByteArray(minOf(f.length(), 6L shl 20).toInt()); f.readFully(b)
                val s = String(b, Charsets.ISO_8859_1)
                fun has(t: String) = s.contains(t) || s.contains(t.map { "\u0000$it" }.joinToString(""))
                when { has("VIDEO_TS") -> Disc.Dvd; has("BDMV") -> Disc.BluRay; f.length() > 9L shl 30 -> Disc.BluRay; else -> Disc.Dvd }
            }
        } catch (_: Exception) { Disc.Dvd }
    }

    // 再生を始めてすぐ落ちたら、次は映像の回路を使わない再生に切りかえる
    private val flag get() = File(Store.dir, "starting.flag")
    private var on = false
    var crashed = false
    fun playing() { try { flag.writeText("1"); on = true } catch (_: Exception) { } }
    fun playedOk() { if (on) { on = false; flag.delete() } }
    fun checkLastCrash(c: Context) {
        if (!flag.exists()) return
        flag.delete()
        val why = c.getSystemService(ActivityManager::class.java).getHistoricalProcessExitReasons(null, 0, 1).firstOrNull() ?: return
        if (why.reason != ApplicationExitInfo.REASON_CRASH_NATIVE) return
        Store.log("last crash: ${why.description}")
        if (Store.s.software) return
        Store.s.software = true; Store.save(); crashed = true
    }

    /** 形式の4文字を、ふつうの名前に直す。 */
    fun codec(fourcc: Int): String {
        val c = String(CharArray(4) { (fourcc shr it * 8 and 255).toChar() }).trim(' ', '\u0000').lowercase()
        return when (c) {
            "h264", "avc1" -> "H.264"; "hevc", "hvc1", "hev1" -> "H.265"; "av01" -> "AV1"; "vp80", "vp8" -> "VP8"; "vp90", "vp9" -> "VP9"
            "mpgv", "mp2v", "mpg2" -> "MPEG-2"; "mp1v", "mpg1" -> "MPEG-1"; "mp4v", "xvid", "divx", "dx50" -> "MPEG-4"
            "wmv1" -> "WMV7"; "wmv2" -> "WMV8"; "wmv3" -> "WMV9"; "wvc1", "vc-1" -> "VC-1"
            "mp4a", "adts" -> "AAC"; "a52", "ac-3" -> "AC-3"; "eac3", "ec-3" -> "E-AC-3"; "dts" -> "DTS"; "mlp" -> "MLP"; "trhd" -> "TrueHD"
            "mpga" -> "MP2"; "mp3" -> "MP3"; "flac" -> "FLAC"; "opus" -> "Opus"; "vorb" -> "Vorbis"; "wma1", "wma2", "wma", "wmap", "wmal" -> "WMA"
            "lpcm", "s16l", "s24l", "araw", "bpcm" -> "PCM"
            else -> c.uppercase()
        }
    }
}
