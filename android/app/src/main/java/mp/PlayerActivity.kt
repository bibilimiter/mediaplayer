package mp

import android.app.Activity
import android.app.PictureInPictureParams
import android.content.*
import android.content.pm.ActivityInfo
import android.content.res.Configuration
import android.database.Cursor
import android.graphics.*
import android.graphics.drawable.GradientDrawable
import android.media.*
import android.media.session.MediaSession
import android.media.session.PlaybackState
import android.net.Uri
import android.os.*
import android.provider.OpenableColumns
import android.system.Os
import android.util.Rational
import android.view.*
import android.widget.*
import org.videolan.libvlc.LibVLC
import org.videolan.libvlc.Media
import org.videolan.libvlc.MediaPlayer
import org.videolan.libvlc.interfaces.IMedia
import org.videolan.libvlc.util.VLCVideoLayout
import java.io.File
import java.text.SimpleDateFormat
import java.util.*
import kotlin.math.*

/** 再生画面。 */
class PlayerActivity : Activity() {
    companion object {
        private var next: Triple<VideoItem, List<VideoItem>, Boolean>? = null
        fun open(c: Context, v: VideoItem, list: List<VideoItem>, fromStart: Boolean) {
            next = Triple(v, list, fromStart)
            c.startActivity(Intent(c, PlayerActivity::class.java))
        }
        private val engine get() = Vlc.engine
    }

    private val main = Handler(Looper.getMainLooper())
    private var look = Look.now
    private var vlc: LibVLC? = null
    private var mp: MediaPlayer? = null
    private var media: Media? = null
    private var fd: ParcelFileDescriptor? = null
    private var preview: Previewer? = null
    private var item: VideoItem? = null
    private lateinit var rec: VideoRec
    private var list: List<VideoItem> = emptyList()
    private var disc = Disc.None

    private var gen = 0                 // 開き直すたびに増える（前の動画からの知らせを無視するため）
    private var startedAt = 0L
    private var started = false         // 絵か音が出はじめたか
    private var tracksSet = false
    private var resumed = false
    private var discResume = 0.0
    private var openedAt = 0L; private var lastSave = 0L; private var specAt = 0L; private var playedMs = 0L
    private var pos = 0.0; private var dur = 0.0
    private var seekTo = -1.0; private var seekAt = 0L   // 動かした直後に、つまみが元の場所へ跳ねないように
    private var menuOn = false          // いま DVD のメニューの画面か
    private var wantPlay = true         // 止めていないか（画面を離れて戻ったとき用）
    private var visible = false
    private var sleepAt = 0L; private var sleepEnd = false
    private var locked = false
    private var panel = ""
    private var turned = false          // ボタンで向きを変えたか
    private var fillScreen = false
    private var shotDone = false
    private var vw = 0; private var vh = 0; private var ratio = 0.0

    private lateinit var root: FrameLayout
    private lateinit var video: VLCVideoLayout
    private lateinit var touch: View
    private var ui = Ui()

    /** 画面の部品。見た目を変えると作り直す。 */
    private class Ui {
        lateinit var ctl: FrameLayout; lateinit var top: LinearLayout; lateinit var mid: LinearLayout; lateinit var dock: LinearLayout
        lateinit var title: TextView; lateinit var sub: Btn; lateinit var speed: Btn; lateinit var chap: Btn; lateinit var timer: Btn; lateinit var gear: Btn
        lateinit var play: IconView; var play2: IconView? = null
        lateinit var prev: Btn; lateinit var next: Btn
        lateinit var seek: SeekView; lateinit var now: TextView; lateinit var all: TextView; lateinit var end: TextView; lateinit var spec: TextView
        lateinit var mini: View; lateinit var flash: TextView; lateinit var loading: TextView; lateinit var side: TextView
        lateinit var bubble: LinearLayout; lateinit var bubbleImg: ImageView; lateinit var bubbleTime: TextView
        lateinit var panel: LinearLayout; lateinit var panelTitle: TextView; lateinit var panelBox: LinearLayout; lateinit var panelScroll: ScrollView
        lateinit var help: FrameLayout; lateinit var lock: FrameLayout; lateinit var lockIcon: LinearLayout
    }

    private lateinit var audio: AudioManager
    private lateinit var focus: AudioFocusRequest
    private lateinit var session: MediaSession
    private val noisy = object : BroadcastReceiver() { override fun onReceive(c: Context, i: Intent) { pause() } } // イヤホンが抜けたら止める

    // ---------------------------------------------------------------- 画面の出入り

    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        volumeControlStream = AudioManager.STREAM_MUSIC
        audio = getSystemService(AudioManager::class.java)
        focus = AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN)
            .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_MOVIE).build())
            .setOnAudioFocusChangeListener({ if (it == AudioManager.AUDIOFOCUS_LOSS || it == AudioManager.AUDIOFOCUS_LOSS_TRANSIENT) pause() }, main).build()
        session = MediaSession(this, "MediaPlayer").apply {
            setCallback(object : MediaSession.Callback() {
                override fun onPlay() = resume()
                override fun onPause() = pause()
                override fun onStop() = pause()
                override fun onSeekTo(p: Long) = seekTo(p / 1000.0)
                override fun onSkipToNext() = step(1)
                override fun onSkipToPrevious() = step(-1)
                override fun onFastForward() = skip(10)
                override fun onRewind() = skip(-10)
            }, main)
        }
        registerReceiver(noisy, IntentFilter(AudioManager.ACTION_AUDIO_BECOMING_NOISY), RECEIVER_EXPORTED)

        root = FrameLayout(this).apply { setBackgroundColor(Color.BLACK) }
        video = VLCVideoLayout(this)
        root.addView(video, fl(MP, MP))
        touch = Touch(this)
        root.addView(touch, fl(MP, MP))
        setContentView(root)
        window.setDecorFitsSystemWindows(false)
        bars(false)
        root.setOnApplyWindowInsetsListener { _, i -> insets(i); i }
        if (Build.VERSION.SDK_INT >= 33) onBackInvokedDispatcher.registerOnBackInvokedCallback(0) { goBack() }
        buildUi()
        Vlc.warm(this)
        if (!take(intent)) { finish(); return }
    }

    override fun onNewIntent(i: Intent) { super.onNewIntent(i); setIntent(i); if (take(i) && visible) begin() }

    /** 何を再生するかを受けとる。 */
    private fun take(i: Intent): Boolean {
        val n = next; next = null
        val uri = i.data
        val (v, l, fromStart) = when {
            n != null -> n
            uri != null -> { val v = fromUri(uri) ?: run { MainActivity.message = "この動画を開けませんでした。"; Toast.makeText(this, "この動画を開けませんでした。", Toast.LENGTH_LONG).show(); return false }; Triple(v, Library.siblings(v), false) }
            item != null -> return false
            else -> return false
        }
        savePos()
        setItem(v, l, fromStart)
        return true
    }

    private var startAt = 0.0
    private fun setItem(v: VideoItem, l: List<VideoItem>, fromStart: Boolean) {
        item = v; list = l; rec = Store.rec(v)
        startAt = if (!fromStart && rec.watching) rec.pos else 0.0
        wantPlay = true; turned = false; fillScreen = false; shotDone = Thumbs.file(v.id).exists()
        vw = 0; vh = 0
        closePanel()
        turn(rec.tall)
        preview?.close()
        preview = if (v.uri == null && !v.path.endsWith(".iso", true)) Previewer(v.path) { ui.bubbleImg.setImageBitmap(it); ui.bubbleImg.shown = true; placeBubble() } else null
        ui.bubbleImg.setImageBitmap(null); ui.bubbleImg.shown = false
        labels()
    }

    /** ほかのアプリから渡された動画。元のファイルの場所が分かれば、そのまま開く（続きや字幕も使える）。 */
    private fun fromUri(u: Uri): VideoItem? = try {
        if (u.scheme == "file") VideoItem.of(File(u.path!!)).takeIf { it.size > 0 }
        else contentResolver.openFileDescriptor(u, "r")!!.use { p ->
            val f = try { File(Os.readlink("/proc/self/fd/${p.fd}")) } catch (_: Exception) { null }
            val real = f?.let { x -> File(x.path.replace(Regex("^/mnt/user/\\d+/emulated/|^/data/media/"), "/storage/emulated/")) }
            if (real != null && real.path.startsWith("/storage/") && real.canRead() && real.length() > 0) VideoItem.of(real)
            else {
                var name = "動画"; var size = p.statSize
                contentResolver.query(u, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c: Cursor ->
                    if (c.moveToFirst()) { name = c.getString(0) ?: name; if (!c.isNull(1)) size = c.getLong(1) }
                }
                VideoItem("", size, 0, name, u)
            }
        }
    } catch (x: Exception) { Store.log("uri: $x"); null }

    override fun onStart() {
        super.onStart()
        visible = true
        if (item == null) return
        if (look !== Look.now) buildUi()
        begin()
    }

    private fun begin() {
        Thumbs.paused = true
        audio.requestAudioFocus(focus)
        session.isActive = true
        val at = startAt
        start(at, !wantPlay)
        if (at > 0 && wantPlay) flash("続きから　" + Fmt.time(at))
        showCtl()
        if (!Store.s.helpShown) { Store.s.helpShown = true; Store.save(); ui.help.shown = true }
    }

    /** ほかのアプリに移ったら止める。戻ったら、同じ場所から（止まったまま）続ける。 */
    override fun onStop() {
        super.onStop()
        visible = false
        savePos()
        startAt = if (dur > 0 && pos >= dur - 3) 0.0 else pos
        wantPlay = false
        stopEngine()
        session.isActive = false
        audio.abandonAudioFocusRequest(focus)
        Thumbs.paused = false
        Store.saveNow()
    }

    override fun onDestroy() {
        main.removeCallbacksAndMessages(null)
        preview?.close()
        session.release()
        unregisterReceiver(noisy)
        super.onDestroy()
    }

    private fun leave(message: String? = null) {
        savePos()
        if (message != null) MainActivity.message = message
        // 「アプリで開く」から来たときは、一覧ではなく元のアプリへもどる
        if (message != null && isTaskRoot) Toast.makeText(this, message, Toast.LENGTH_LONG).show()
        finish()
    }

    private fun goBack() {
        when {
            locked -> flash("画面ロック中です。鍵のマークを長押しで外せます", 2.0)
            ui.help.shown -> ui.help.shown = false
            panel != "" -> closePanel()
            else -> leave()
        }
    }
    @Deprecated("Android 12 まで用") override fun onBackPressed() = goBack()

    private fun bars(show: Boolean) {
        val c = window.insetsController ?: return
        c.systemBarsBehavior = WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        if (show) c.show(WindowInsets.Type.systemBars()) else c.hide(WindowInsets.Type.systemBars())
    }

    private fun turn(tall: Boolean) {
        if (turned) return
        requestedOrientation = if (!Store.s.autoTurn) ActivityInfo.SCREEN_ORIENTATION_FULL_USER
            else if (tall) ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT else ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
    }

    override fun onConfigurationChanged(c: Configuration) {
        super.onConfigurationChanged(c)
        bars(false)
        buildUi()
        mp?.updateVideoSurfaces()
    }

    // ---------------------------------------------------------------- 開く・止める

    /** いまの動画を at 秒から始める。始めるときにしか決められない設定（字幕の大きさなど）を変えたときも使う。 */
    private fun start(at: Double, paused: Boolean) {
        val v = item ?: return
        stopEngine()
        val g = ++gen
        started = false; tracksSet = false; resumed = false; discResume = 0.0; specAt = 0; menuOn = false; playedMs = 0
        pos = at; dur = rec.dur; seekTo = -1.0
        openedAt = now(); lastSave = openedAt
        ui.loading.text = if (Vlc.fontsReady) "読みこみ中…" else "はじめの準備をしています…"; ui.loading.shown = true; ui.spec.text = ""; side = null; ui.side.shown = false; lastT = -1
        drawPos()
        engine.execute {
            // 前の再生が片付いてから、次を作る
            val d = if (v.uri == null) Vlc.disc(v.path) else Disc.None
            val lib = try { Vlc.create(applicationContext) } catch (x: Throwable) { Store.log("vlc: $x"); null }
            main.post {
                if (g != gen || !visible) { lib?.let { engine.execute { it.release() } }; return@post }
                if (lib == null) { failed(); return@post }
                disc = d; openedAt = now(); ui.loading.text = "読みこみ中…"; launch(lib, v, at, paused, g)
            }
        }
    }

    private fun launch(lib: LibVLC, v: VideoItem, at: Double, paused: Boolean, g: Int) {
        Vlc.playing()
        vlc = lib
        val p = MediaPlayer(lib); mp = p
        p.attachViews(video, null, true, false)
        p.videoScale = if (fillScreen) MediaPlayer.ScaleType.SURFACE_FIT_SCREEN else MediaPlayer.ScaleType.SURFACE_BEST_FIT
        p.setEventListener { e ->
            if (g == gen) when (e.type) {
                MediaPlayer.Event.EndReached -> main.post { if (g == gen) ended() }
                MediaPlayer.Event.EncounteredError -> main.post { if (g == gen) failed() }
                MediaPlayer.Event.Playing -> applyAudio()
            }
        }
        val m = try {
            if (v.uri != null) { fd = contentResolver.openFileDescriptor(v.uri, "r"); Media(lib, fd!!.fileDescriptor) } else Media(lib, v.path)
        } catch (x: Exception) { Store.log("open: $x"); failed(); return }
        media = m
        m.setHWDecoderEnabled(!Store.s.software, false)
        if (at > 0) { if (disc == Disc.None) m.addOption(":start-time=" + "%.1f".format(Locale.US, at)) else discResume = at }
        if (paused && disc == Disc.None) m.addOption(":start-paused")
        p.media = m
        p.play()
        if (Store.s.comp) Vlc.compressor(p, true)
        if (rec.speed != 1.0) p.rate = rec.speed.toFloat()
        main.post(tick)
    }

    private fun stopEngine() {
        gen++
        main.removeCallbacks(tick)
        val p = mp; val l = vlc; val m = media; val f = fd
        mp = null; vlc = null; media = null; fd = null
        keepOn(false)
        if (p == null) return
        p.setEventListener(null)
        engine.execute { val t = now(); p.stop(); if (now() - t > 1500) Store.log("stop: ${now() - t} ms") }
        p.detachViews()
        engine.execute { m?.release(); p.release(); l?.release(); f?.close(); Vlc.playedOk() }
    }

    private fun failed() {
        val n = item?.fileName ?: ""
        Store.log("failed: ${n.substringAfterLast('.')} started=$started")
        Vlc.playedOk(); gen++
        leave("この動画は再生できませんでした：$n\n" + when (disc) {
            Disc.BluRay -> "ブルーレイの ISO は、コピーガードが付いたままだと再生できません。"
            Disc.Dvd -> "DVD の ISO として開けませんでした。"
            else -> "ファイルがこわれているか、対応していない形式です。"
        })
    }

    private fun ended() {
        if (!started && now() - openedAt < 15000 && pos < 1) { failed(); return }
        rec.done = true; rec.pos = 0.0; rec.at = System.currentTimeMillis(); Store.save()
        pos = 0.0; dur = 0.0 // このあとの savePos で上書きしない
        val sleep = sleepEnd; sleepEnd = false
        if (!sleep && Store.s.autoNext && index() in 0 until list.size - 1) { step(1); return }
        leave(if (sleep) "タイマーで止めました。" else null)
    }

    private fun savePos() {
        if (mp == null || !started || dur <= 0 || pos <= 0) return
        if (disc != Disc.None && (inMenu() || dur < 60 || !resumed && discResume > 0)) return
        rec.pos = pos; rec.dur = dur; rec.at = System.currentTimeMillis()
        rec.done = pos >= dur - 3
        if (rec.done) rec.pos = 0.0
        if (disc != Disc.None) rec.title = mp!!.title
        Store.save()
    }

    // ---------------------------------------------------------------- 0.2 秒ごとの見回り

    private fun now() = SystemClock.elapsedRealtime()
    private val tick = object : Runnable { override fun run() { watch(); if (mp != null) main.postDelayed(this, 200) } }

    private fun watch() {
        val p = mp ?: return
        checkMenu()
        val len = p.length; val t = p.time; val st = p.playerState
        if (len > 0) dur = len / 1000.0
        val since = now() - openedAt
        if (!started && (t > 0 && p.isPlaying || st == IMedia.State.Paused)) {
            started = true; startedAt = now()
            ui.loading.shown = false
            addSubs(p)
            applyAudio(); marks()
        }
        if (!started && since > 8000) ui.loading.put("読みこみに時間がかかっています…")
        if (started && since > 5000) Vlc.playedOk()
        if (started && !resumed && discResume > 0) resumeDisc(p)
        if (started) spec(p)
        if (started && !tracksSet) applyTracks(p)
        if (t >= 0) {
            var x = t / 1000.0
            if (seekTo >= 0 && abs(x - seekTo) > 3 && now() - seekAt < 2000) x = seekTo else seekTo = -1.0
            if (started || x > 0) pos = x
        }
        if (!ui.seek.dragging) drawPos()
        val playing = st == IMedia.State.Playing || st == IMedia.State.Opening
        playIcon(playing); keepOn(playing); publish(playing)
        if (started) drawSide(t, playing)
        if (playing && now() - lastSave > 5000) { lastSave = now(); savePos() }
        if (playing && started) { playedMs += 200; if (!shotDone && playedMs > 20000 && !menuOn) keepThumb() }
        if (sleepAt > 0) {
            val left = (sleepAt - now()) / 1000.0
            if (left <= 0) { sleepAt = 0; pause(); showCtl(); flash("タイマーで止めました") } else ui.timer.label!!.put("あと " + Fmt.left(left))
        } else if (sleepEnd) ui.timer.label!!.put("終わりで止める")
        ui.timer.shown = sleepAt > 0 || sleepEnd
        ui.chap.shown = started && (disc != Disc.None || chapters(p).size > 1)
    }

    private var chapCache: Pair<Int, Array<MediaPlayer.Chapter>>? = null
    private fun chapters(p: MediaPlayer): Array<MediaPlayer.Chapter> {
        chapCache?.let { if (it.first == gen && (it.second.size > 1 || now() - openedAt > 6000) && disc == Disc.None) return it.second }
        return (p.getChapters(-1) ?: emptyArray()).also { chapCache = gen to it }
    }

    private fun resumeDisc(p: MediaPlayer) {
        // DVD は、まずメニューが動きだしてから、前に見ていたタイトルの場所へ移る
        val since = now() - openedAt
        if (rec.title >= 0 && p.title != rec.title) { if (since > 800) p.title = rec.title; if (since < 10000) return }
        if (dur < discResume && since < 10000) return
        resumed = true
        if (dur > discResume) seekTo(discResume)
    }

    /**
     * 動画と同じ名前の字幕ファイルと、前に足した字幕を付ける。
     * 部品まかせにしないのは、日本語の名前を見分けられず、別の動画の字幕まで付いてしまうため。
     */
    private fun addSubs(p: MediaPlayer) {
        val v = item ?: return
        if (v.uri != null || disc != Disc.None) return
        if (Subs.own(v)) { loadSide(); return }
        val near = Library.subsOf(v.path)
        (near + rec.extSubs.filter { File(it).exists() }).distinct().forEachIndexed { i, s ->
            p.addSlave(IMedia.Slave.Type.Subtitle, Uri.fromFile(File(s)), rec.spu < 0 && i == 0)
        }
    }

    private var side: Subs? = null
    private var lastT = -1L; private var lastTAt = 0L
    private fun sides(): List<String> { val v = item ?: return emptyList(); return (Library.subsOf(v.path) + rec.extSubs.filter { File(it).exists() }).distinct().filter(Subs::readable) }
    private fun loadSide() {
        val f = when (rec.side) { "-" -> null; "" -> sides().firstOrNull(); else -> rec.side.takeIf { File(it).exists() } }
        side = f?.let { Subs(it) }
        ui.side.textSize = 21f * Store.s.subScale / 100
    }
    /** 部品が知らせる時刻はとびとびなので、間は時計でおぎなう。 */
    private fun drawSide(t: Long, playing: Boolean) {
        val s = side ?: run { ui.side.shown = false; return }
        if (t != lastT) { lastT = t; lastTAt = now() }
        val x = t / 1000.0 + if (playing) minOf(now() - lastTAt, 500) / 1000.0 * rec.speed + 0.1 else 0.0
        val c = s.at(x - rec.spuDelay)
        ui.side.put(c); ui.side.shown = c != ""
    }

    private fun applyTracks(p: MediaPlayer) {
        val au = p.audioTracks ?: emptyArray(); val su = p.spuTracks ?: emptyArray()
        if ((rec.audio >= au.size || rec.spu >= su.size) && now() - startedAt < 4000) return // 字幕などは少しおくれて見つかる
        tracksSet = true
        au.getOrNull(rec.audio)?.let { if (it.id != p.audioTrack) p.audioTrack = it.id }
        su.getOrNull(rec.spu)?.let { if (it.id != p.spuTrack) p.spuTrack = it.id }
        if (rec.spuDelay != 0.0) p.spuDelay = (rec.spuDelay * 1e6).toLong()
        if (rec.channel != 0) Vlc.channel(p, rec.channel)
    }

    /** 下に出す、解像度や形式。音声の切りかえなどで変わるので、ときどき見直す。 */
    private fun spec(p: MediaPlayer) {
        if (now() - specAt < 1500) return
        specAt = now()
        try {
            val a = ArrayList<String>()
            p.currentVideoTrack?.let { v ->
                if (v.width > 0 && v.height > 0) {
                    val side = v.orientation >= 4 // スマホで縦に撮った動画など、横だおしで入っているもの
                    val w = if (side) v.height else v.width; val h = if (side) v.width else v.height
                    a.add("$w×$h")
                    val sar = if (v.sarNum > 0 && v.sarDen > 0) v.sarNum / v.sarDen.toDouble() else 1.0
                    ratio = if (side) w / (h * sar) else w * sar / h
                    if (w != vw || h != vh) { vw = w; vh = h; val tall = ratio < 1; if (disc == Disc.None && rec.tall != tall) { rec.tall = tall; Store.save() }; turn(tall && disc == Disc.None); pipParams() }
                }
                a.add(Vlc.codec(v.fourcc))
                if (v.frameRateNum > 0 && v.frameRateDen > 0) a.add("%.2f".format(v.frameRateNum / v.frameRateDen.toDouble()).trimEnd('0').trimEnd('.') + " fps")
            }
            val m = media
            if (m != null) {
                // 番号の付け方が、再生中の音声とファイルの情報とで違うことがあるので、何番目かで合わせる
                val ids = (p.audioTracks ?: emptyArray()).filter { it.id != -1 }.map { it.id }
                val au = (0 until m.trackCount).mapNotNull { m.getTrack(it) as? IMedia.AudioTrack }
                val n = ids.indexOf(p.audioTrack)
                if (n >= 0) au.getOrNull(n + max(0, au.size - ids.size))?.let { x ->
                    val ch = when (x.channels) { 0 -> ""; 1 -> " モノラル"; 2 -> " ステレオ"; 6 -> " 5.1ch"; 8 -> " 7.1ch"; else -> " ${x.channels}ch" }
                    a.add("音声 " + Vlc.codec(x.fourcc) + ch)
                }
            }
            ui.spec.put(a.joinToString(" ・ "))
        } catch (x: Exception) { Store.log("spec: $x"); specAt = Long.MAX_VALUE / 2 }
    }

    private var awake = false
    private fun keepOn(on: Boolean) {
        if (on == awake) return
        awake = on
        if (on) window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) else window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
    }

    private var pub = ""
    /** 小さい窓やイヤホンのボタンで動かせるように、いまの様子を Android に知らせる。 */
    private fun publish(playing: Boolean) {
        val k = "$playing${(pos / 5).toInt()}${dur.toInt()}${rec.speed}$gen"
        if (k == pub) return
        pub = k
        session.setPlaybackState(PlaybackState.Builder()
            .setActions(PlaybackState.ACTION_PLAY or PlaybackState.ACTION_PAUSE or PlaybackState.ACTION_PLAY_PAUSE or PlaybackState.ACTION_SEEK_TO or PlaybackState.ACTION_FAST_FORWARD or PlaybackState.ACTION_REWIND
                or (if (index() < list.size - 1) PlaybackState.ACTION_SKIP_TO_NEXT else 0) or (if (index() > 0) PlaybackState.ACTION_SKIP_TO_PREVIOUS else 0))
            .setState(if (playing) PlaybackState.STATE_PLAYING else PlaybackState.STATE_PAUSED, (pos * 1000).toLong(), rec.speed.toFloat()).build())
        session.setMetadata(MediaMetadata.Builder().putString(MediaMetadata.METADATA_KEY_TITLE, item?.name).putLong(MediaMetadata.METADATA_KEY_DURATION, (dur * 1000).toLong()).build())
    }

    // ---------------------------------------------------------------- 動かす

    private fun index() = list.indexOfFirst { it.id == item?.id && it.path == item?.path }

    private fun seekTo(sec: Double) {
        val p = mp ?: return
        if (dur <= 0) return
        val s = sec.coerceIn(0.0, max(0.0, dur - 0.5))
        seekTo = s; pos = s; seekAt = now()
        p.time = (s * 1000).toLong()
        drawPos()
    }

    private var skipSum = 0; private var skipAt = 0L
    private fun skip(sec: Int) {
        if (now() - skipAt > 1000 || skipSum.sign != sec.sign) skipSum = 0
        skipSum += sec; skipAt = now()
        seekTo(pos + sec)
        flash(if (sec > 0) "${skipSum}秒 すすむ" else "${-skipSum}秒 もどる", 0.9)
    }

    private fun toggle() { if (mp?.isPlaying == true) pause() else resume(); showCtl() }
    private fun pause() { wantPlay = false; mp?.let { if (it.isPlaying) it.pause() }; savePos() }
    private fun resume() { wantPlay = true; audio.requestAudioFocus(focus); mp?.play() }

    private fun step(d: Int) {
        val i = index() + d
        if (i !in list.indices || index() < 0) { flash(if (d > 0) "この次の動画はありません" else "この前の動画はありません"); return }
        val v = list[i]
        if (!File(v.path).exists()) { flash("動画のファイルが見つかりません"); return }
        savePos(); setItem(v, list, false)
        begin()
    }

    private fun speed(v: Double) {
        rec.speed = (v.coerceIn(0.5, 2.0) * 10).roundToInt() / 10.0; Store.save()
        mp?.rate = rec.speed.toFloat()
        labels(); flash("速さ ${rec.speed}", 0.9)
    }

    private fun applyAudio() { mp?.volume = max(100, if (Store.s.boost) Store.s.volume else 100) }

    /** なぞる量（画面の高さの何割か）で音量を動かす。100% をこえる分は、設定でオンにしたときだけ。 */
    private var volF = 0f
    private fun volStart() { volF = if (Store.s.boost && Store.s.volume > 100) Store.s.volume.toFloat() else 100f * audio.getStreamVolume(AudioManager.STREAM_MUSIC) / audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC) }
    private fun volBy(d: Float) {
        val old = volF
        volF = (volF + d).coerceIn(0f, if (Store.s.boost) 200f else 100f)
        if (old <= 100 && volF > 100 && !volPast) volF = 100f // 100% で一度止まる
        val mx = audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC)
        val want = (min(volF, 100f) / 100 * mx).roundToInt()
        if (want != audio.getStreamVolume(AudioManager.STREAM_MUSIC)) try { audio.setStreamVolume(AudioManager.STREAM_MUSIC, want, 0) } catch (x: SecurityException) { Store.log("volume: $x") }
        val b = max(100, volF.roundToInt())
        if (Store.s.volume != b) { Store.s.volume = b; Store.save(); applyAudio() }
        flash("音量 ${volF.roundToInt()}%", 0.9)
    }
    private var volPast = false // なぞり始めたときに、もう 100% だったか

    override fun onKeyDown(k: Int, e: KeyEvent): Boolean {
        val s = Store.s
        if (s.boost && k == KeyEvent.KEYCODE_VOLUME_DOWN && s.volume > 100) { volStart(); volBy(-10f); return true }
        if (s.boost && k == KeyEvent.KEYCODE_VOLUME_UP && audio.getStreamVolume(AudioManager.STREAM_MUSIC) == audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC)) { volStart(); volPast = true; volBy(10f); return true }
        when (k) {
            KeyEvent.KEYCODE_SPACE, KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE, KeyEvent.KEYCODE_HEADSETHOOK -> { toggle(); return true }
            KeyEvent.KEYCODE_MEDIA_PLAY -> { resume(); return true }
            KeyEvent.KEYCODE_MEDIA_PAUSE -> { pause(); return true }
            KeyEvent.KEYCODE_MEDIA_NEXT -> { step(1); return true }
            KeyEvent.KEYCODE_MEDIA_PREVIOUS -> { step(-1); return true }
            KeyEvent.KEYCODE_DPAD_LEFT -> { skip(-10); return true }
            KeyEvent.KEYCODE_DPAD_RIGHT -> { skip(10); return true }
        }
        return super.onKeyDown(k, e)
    }

    private fun setFill(on: Boolean) {
        fillScreen = on
        mp?.videoScale = if (on) MediaPlayer.ScaleType.SURFACE_FIT_SCREEN else MediaPlayer.ScaleType.SURFACE_BEST_FIT
        flash(if (on) "画面いっぱい（はしは切れます）" else "全体を表示", 1.2)
    }

    // ---------------------------------------------------------------- DVD のメニュー

    private fun inMenu(): Boolean {
        val p = mp ?: return false
        if (disc == Disc.None) return false
        return try { p.titles?.getOrNull(p.title)?.isMenu == true } catch (_: Exception) { false }
    }
    private fun checkMenu() {
        val m = inMenu()
        if (m == menuOn) return
        menuOn = m
        ui.mid.shown = !m && !look.lowPlay
        if (m) { hideCtl(true); flash("メニューの項目を、指で押して選べます", 3.0) }
    }

    /** 押した場所を、動画の絵の中の位置に直して DVD のメニューに伝える。 */
    private fun menuTap(x: Float, y: Float) {
        val s = surface() ?: return
        val a = IntArray(2); s.getLocationInWindow(a)
        // 画面の上の位置のまま渡す（絵の中の位置への直しは、部品がする）
        val px = (x - a[0]).toInt(); val py = (y - a[1]).toInt()
        if (px !in 0 until s.width || py !in 0 until s.height) return
        mp?.vlcVout?.apply { sendMouseEvent(MotionEvent.ACTION_MOVE, 0, px, py); sendMouseEvent(MotionEvent.ACTION_DOWN, 0, px, py); sendMouseEvent(MotionEvent.ACTION_UP, 0, px, py) }
    }
    private fun surface(): SurfaceView? = video.findViewById(org.videolan.R.id.surface_video)

    // ---------------------------------------------------------------- 画像

    private fun grab(w: Int, h: Int, done: (Bitmap?) -> Unit) {
        val s = surface()?.holder?.surface
        if (s == null || !s.isValid || w <= 0 || h <= 0) { done(null); return }
        val b = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
        try { PixelCopy.request(s, b, { r -> done(if (r == PixelCopy.SUCCESS) b else { Store.log("copy: $r"); null }) }, main) }
        catch (x: Exception) { Store.log("copy: $x"); done(null) }
    }

    /** 一覧の絵をまだ作れていない動画（AVI・ISO など）は、見ている場面を絵にする。 */
    private fun keepThumb() {
        shotDone = true
        val v = item ?: return
        grab(480, 270) { b -> if (b != null && Thumbs.light(b) > 24 && !Thumbs.file(v.id).exists()) engine.execute { Thumbs.write(v.id, b) } else if (b != null) { shotDone = Thumbs.file(v.id).exists(); playedMs = 5000 } }
    }

    private fun shot() {
        if (!started || vh <= 0) { flash("画像をしまえませんでした"); return }
        val name = "${item!!.name}_${Fmt.time(pos).replace(':', '-')}_${SimpleDateFormat("HHmmss", Locale.US).format(Date())}.png".replace(Regex("[\\\\/:*?\"<>|]"), "_")
        grab((vh * (if (ratio > 0) ratio else vw / vh.toDouble())).roundToInt(), vh) { b ->
            if (b == null) { flash("画像をしまえませんでした", 2.0); return@grab }
            engine.execute {
                val ok = try {
                    val d = File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_PICTURES), "MediaPlayer").apply { mkdirs() }
                    val f = File(d, name)
                    f.outputStream().use { b.compress(Bitmap.CompressFormat.PNG, 100, it) }
                    MediaScannerConnection.scanFile(applicationContext, arrayOf(f.path), null, null)
                    true
                } catch (x: Exception) { Store.log("shot: $x"); false }
                main.post { flash(if (ok) "画像をしまいました\nPictures → MediaPlayer" else "画像をしまえませんでした", 2.5) }
            }
        }
    }

    // ---------------------------------------------------------------- 小さい窓

    private fun pipBuilder() = PictureInPictureParams.Builder().apply {
        val r = if (ratio > 0) ratio.coerceIn(0.42, 2.38) else 16 / 9.0
        setAspectRatio(Rational((r * 1000).roundToInt(), 1000))
        surface()?.let { val x = Rect(); if (it.getGlobalVisibleRect(x)) setSourceRectHint(x) }
    }
    private fun pipParams() { try { setPictureInPictureParams(pipBuilder().build()) } catch (_: Exception) { } }
    private fun pip() {
        closePanel(); hideCtl(true); ui.mini.shown = false
        try { if (!enterPictureInPictureMode(pipBuilder().build())) flash("小さい窓にできませんでした") } catch (x: Exception) { Store.log("pip: $x"); flash("小さい窓にできませんでした") }
    }
    override fun onPictureInPictureModeChanged(on: Boolean, c: Configuration) {
        super.onPictureInPictureModeChanged(on, c)
        ui.ctl.shown = false; ui.mini.shown = !on && Store.s.miniBar; ui.flash.shown = false; ui.help.shown = false
        if (!on) { bars(false); if (visible) showCtl() }
    }

    // ---------------------------------------------------------------- 指の操作

    private inner class Touch(c: Context) : View(c) {
        private var x0 = 0f; private var y0 = 0f; private var last = 0f; private var t0 = 0L
        private var mode = 0 // 0=まだ 1=音量 2=明るさ 3=2本指 4=無効
        private var span0 = 0f; private var pinched = false; private var moved2 = false
        private var tapAt = 0L; private var tapSide = 0; private var tapRun = false
        private val hideLater = Runnable { hideCtl(true) }
        init { contentDescription = "動画" }

        private fun span(e: MotionEvent) = hypot(e.getX(0) - e.getX(1), e.getY(0) - e.getY(1))

        @Suppress("ClickableViewAccessibility")
        override fun onTouchEvent(e: MotionEvent): Boolean {
            when (e.actionMasked) {
                MotionEvent.ACTION_DOWN -> {
                    x0 = e.x; y0 = e.y; last = e.y; t0 = now(); mode = 0; pinched = false; moved2 = false
                    if (y0 < dp(36) || y0 > height - dp(36)) mode = 4 // 上下のはしは、Android の操作（通知・ホーム）に使う
                }
                MotionEvent.ACTION_POINTER_DOWN -> if (e.pointerCount == 2 && mode in listOf(0, 4)) { mode = 3; span0 = span(e) } else if (e.pointerCount > 2) moved2 = true
                MotionEvent.ACTION_MOVE -> when (mode) {
                    3 -> if (e.pointerCount >= 2 && !pinched) {
                        val d = span(e) - span0
                        if (abs(d) > dp(16)) moved2 = true
                        if (abs(d) > dp(50)) { pinched = true; if (disc == Disc.None || !menuOn) setFill(d > 0) }
                    }
                    0 -> if (abs(e.y - y0) > dp(20) && abs(e.y - y0) > 1.5 * abs(e.x - x0)) {
                        mode = if (x0 > width / 2) 1 else 2; last = e.y
                        if (mode == 1) { volStart(); volPast = volF >= 100 } else lightStart()
                    } else if (abs(e.x - x0) > dp(20)) mode = 4
                    1 -> { volBy((last - e.y) / height * 130); last = e.y }
                    2 -> { lightBy((last - e.y) / height * 1.3f); last = e.y }
                }
                MotionEvent.ACTION_UP -> {
                    val quick = now() - t0 < 400
                    if (mode == 3) { if (quick && !moved2) { toggle(); flash(if (wantPlay) "再生" else "一時停止", 0.7) } }
                    else if ((mode == 0 || mode == 4 && abs(e.x - x0) < dp(12) && abs(e.y - y0) < dp(12)) && quick) tap(e.x, e.y)
                }
            }
            return true
        }

        private fun tap(x: Float, y: Float) {
            if (ui.panel.shown) { closePanel(); return }
            if (disc == Disc.Dvd) { menuTap(x, y); if (menuOn) { if (y < height * 0.12f) showCtl(); return } }
            val side = if (x < width / 2) -1 else 1
            val again = now() - tapAt < 320 && side == tapSide
            tapAt = now(); tapSide = side
            main.removeCallbacks(hideLater)
            if (again) { skip(10 * side); tapRun = true; return }
            tapRun = false
            if (ui.ctl.shown) main.postDelayed(hideLater, 320) else showCtl()
        }
    }

    private var lightF = 0f
    private fun lightStart() {
        val b = window.attributes.screenBrightness
        lightF = if (b >= 0) b else sqrt(try { android.provider.Settings.System.getInt(contentResolver, android.provider.Settings.System.SCREEN_BRIGHTNESS) / 255f } catch (_: Exception) { 0.25f })
    }
    private fun lightBy(d: Float) {
        lightF = (lightF + d).coerceIn(0.01f, 1f)
        window.attributes = window.attributes.apply { screenBrightness = lightF }
        flash("明るさ ${(lightF * 100).roundToInt()}%", 0.9)
    }

    // ---------------------------------------------------------------- 画面を組み立てる

    private var ins = Rect()
    private fun insets(i: WindowInsets) {
        val c = i.getInsets(WindowInsets.Type.displayCutout())
        ins = Rect(c.left, c.top, c.right, c.bottom)
        place()
    }

    private fun buildUi() {
        val wasShown = ui.runCatching { ctl.shown }.getOrDefault(true)
        val loading = ui.runCatching { loading.shown }.getOrDefault(true)
        val specText = ui.runCatching { spec.text }.getOrDefault("")
        val img = ui.runCatching { bubbleImg.drawable }.getOrNull()
        val help = ui.runCatching { help.shown }.getOrDefault(false)
        val open = panel; panel = ""
        look = Look.now
        val k = look; val u = Ui(); ui = u
        while (root.childCount > 2) root.removeViewAt(2)
        val wide = resources.configuration.let { it.screenWidthDp > it.screenHeightDp }

        u.ctl = FrameLayout(this)
        fun shade(o: GradientDrawable.Orientation) = View(this).apply { background = GradientDrawable(o, intArrayOf(0xB0000000.toInt(), 0)) }
        u.ctl.addView(shade(GradientDrawable.Orientation.TOP_BOTTOM), fl(MP, dp(110), Gravity.TOP))
        if (!k.lowPlay) u.ctl.addView(shade(GradientDrawable.Orientation.BOTTOM_TOP), fl(MP, dp(150), Gravity.BOTTOM))

        // 上
        u.top = row()
        u.top.addView(Btn(this, k, "back", null, "Glass").apply { contentDescription = "一覧にもどる"; setOnClickListener { leave() } })
        u.title = text("", 15f, k.c("Text"), true, if (wide) 1 else 2).apply { setShadowLayer(4f, 0f, 1f, 0x99000000.toInt()) }
        u.top.addView(u.title, lp(0, WC, 1f, l = 11, r = 8))
        fun add(b: Btn, d: String, a: () -> Unit) = b.also { it.contentDescription = d; it.setOnClickListener { a() }; u.top.addView(it, lp(WC, WC, l = 7)) }
        u.timer = add(Btn(this, k, "clock", "", "Pri", 13f), "スリープタイマー") { toggle("timer", ::timerPanel) }
        if (!wide) u.timer.label!!.shown = false // たての画面では狭いので、印だけ
        u.timer.shown = false
        u.chap = add(Btn(this, k, "chap", null, "Glass"), "チャプター") { toggle("chap", ::chapPanel) }
        u.sub = add(Btn(this, k, "sub", if (wide) "字幕・音声" else null, "Glass", 13f), "字幕・音声") { toggle("sub", ::subPanel) }
        u.speed = add(Btn(this, k, if (wide) "speed" else null, "1.0", "Glass", 13f), "再生の速さ") { toggle("speed", ::speedPanel) }
        u.speed.setOnLongClickListener { speed(1.0); if (panel == "speed") speedPanel(); true }
        u.gear = add(Btn(this, k, "gear", null, "Glass"), "設定") { toggle("more", ::morePanel) }
        u.ctl.addView(u.top, fl(MP, WC, Gravity.TOP))

        // 真ん中
        fun round(icon: String, box: Int, size: Float, main: Boolean, d: String, a: () -> Unit): Pair<FrameLayout, IconView> {
            val r = FloatArray(8) { dp(box).toFloat() }
            val v = IconView(this, icon, k.c(if (main) "PlayFg" else "Text"), size)
            val f = FrameLayout(this).apply {
                background = press(k, k.bg(if (main) "PlayBg" else "RoundBg", r, if (main) "PlayLine" else "RoundLine", if (main) 1.5f else 1f), r)
                contentDescription = d; addView(v, fl(WC, WC, Gravity.CENTER)); setOnClickListener { a() }
                layoutParams = lp(dp(box), dp(box))
            }
            return f to v
        }
        u.mid = row().apply { gravity = Gravity.CENTER }
        u.mid.addView(round("b10", 58, 34f, false, "10秒もどる") { skip(-10); showCtl() }.first)
        val pl = round("pause", 78, 38f, true, "再生・一時停止") { toggle() }
        u.play = pl.second
        u.mid.addView(pl.first, (pl.first.layoutParams as LinearLayout.LayoutParams).apply { leftMargin = dp(if (wide) 46 else 30); rightMargin = dp(if (wide) 46 else 30) })
        u.mid.addView(round("f10", 58, 34f, false, "10秒すすむ") { skip(10); showCtl() }.first)
        u.mid.shown = !k.lowPlay && !menuOn
        u.ctl.addView(u.mid, fl(MP, WC, Gravity.CENTER))

        // 下
        u.dock = col().apply { isClickable = true; background = k.bg("DockBg", k.radius("RDock"), if (k.grouped) "DockLine" else null) }
        val a = row()
        u.now = text("0:00", 13f, k.c("Text")); u.all = text("0:00", 13f, k.c("Text"))
        u.seek = SeekView(this).apply {
            knob = k.c("Knob")
            onDrag = { t, x -> u.now.text = Fmt.time(t); u.bubbleTime.text = Fmt.time(t); bubbleX = x; u.bubble.shown = true; placeBubble(); preview?.seek(t); main.removeCallbacks(autoHide) }
            onEnd = { t, ok -> u.bubble.shown = false; if (ok) seekTo(t); showCtl() }
        }
        a.addView(u.now); a.addView(u.seek, lp(0, WC, 1f, l = 2, r = 2)); a.addView(u.all)
        u.dock.addView(a)
        val b = row()
        fun small(icon: String, d: String, act: () -> Unit) = Btn(this, k, icon, null, "Flat", h = 40).apply { contentDescription = d; setOnClickListener { act() }; b.addView(this) }
        u.prev = small("prev", "前の動画") { step(-1) }
        if (k.lowPlay) {
            small("b10", "10秒もどる") { skip(-10); showCtl() }
            val p2 = round("pause", 46, 22f, true, "再生・一時停止") { toggle() }; u.play2 = p2.second
            b.addView(p2.first, (p2.first.layoutParams as LinearLayout.LayoutParams).apply { leftMargin = dp(6); rightMargin = dp(6) })
            small("f10", "10秒すすむ") { skip(10); showCtl() }
        }
        u.next = small("next", "次の動画") { step(1) }
        val info = col()
        u.end = text("", 11.5f, k.c("Text"), lines = 1); u.spec = text(specText.toString(), 11f, k.c("Sub"), lines = 1)
        info.addView(u.end); info.addView(u.spec, lp(MP, WC, t = 3))
        b.addView(info, lp(0, WC, 1f, l = 8, r = 6))
        small("lock", "画面ロック") { lock(true) }
        small("fit", "画面いっぱい") { setFill(!fillScreen); showCtl() }
        small("turn", "画面の向きを変える") {
            turned = true
            requestedOrientation = if (wide) ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT else ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        }
        u.dock.addView(b)
        u.ctl.addView(u.dock, fl(MP, WC, Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL))
        u.side = text("", 21f * Store.s.subScale / 100, -1).apply {
            gravity = Gravity.CENTER; shown = false; isSingleLine = false; maxLines = 6; setShadowLayer(dp(3).toFloat(), 0f, 0f, 0xFF000000.toInt())
            typeface = try { android.graphics.Typeface.createFromAsset(assets, "subtitle-jp.otf") } catch (_: RuntimeException) { null }
        }
        root.addView(u.side, fl(MP, WC, Gravity.BOTTOM, l = 40, r = 40, b = 26))
        root.addView(u.ctl, fl(MP, MP))

        // 位置を動かしている間の絵
        u.bubble = col().apply { gravity = Gravity.CENTER_HORIZONTAL; background = k.bg("Panel", FloatArray(8) { dp(8).toFloat() }, "MenuLine"); pad(4, 4, 4, 4); shown = false }
        u.bubbleImg = ImageView(this).apply { adjustViewBounds = true; maxHeight = dp(110); maxWidth = dp(196); setImageDrawable(img); shown = img != null }
        u.bubbleTime = text("", 15f, k.c("Text"), true)
        u.bubble.addView(u.bubbleImg, lp(WC, WC)); u.bubble.addView(u.bubbleTime, lp(WC, WC, t = 5, b = 3, l = 8, r = 8))
        root.addView(u.bubble, fl(WC, WC, Gravity.BOTTOM or Gravity.LEFT))

        // 下の進み具合バー
        u.mini = object : View(this) {
            private val bar = Look.bar()
            override fun onDraw(c: Canvas) { if (dur > 0) { c.drawColor(0x40FFFFFF); bar.setBounds(0, 0, (width * (pos / dur).coerceIn(0.0, 1.0)).toInt(), height); bar.draw(c) } }
        }
        root.addView(u.mini, fl(MP, dp(3), Gravity.BOTTOM))

        u.loading = text("読みこみ中…", 15f, -1).apply { background = GradientDrawable().apply { setColor(0x99000000.toInt()); cornerRadius = dp(10).toFloat() }; pad(16, 10, 16, 10); shown = loading }
        root.addView(u.loading, fl(WC, WC, Gravity.CENTER, t = 84))
        u.flash = text("", 16f, -1).apply { gravity = Gravity.CENTER; background = GradientDrawable().apply { setColor(0xB3000000.toInt()); cornerRadius = dp(12).toFloat() }; pad(18, 11, 18, 11); shown = false }
        root.addView(u.flash, fl(WC, WC, Gravity.TOP or Gravity.CENTER_HORIZONTAL, l = 24, t = 76, r = 24))

        // 右の一覧
        u.panel = col().apply { isClickable = true; shown = false; clipToOutline = !k.drawer }
        u.panelTitle = text("", 18f, k.c("Text"), true)
        u.panelBox = col()
        u.panelScroll = ScrollView(this).apply { addView(u.panelBox); isVerticalScrollBarEnabled = true }
        u.panel.addView(u.panelTitle, lp(MP, WC, l = 20, t = 18, r = 20, b = 6))
        if (k.drawer) u.panel.addView(View(this).apply { setBackgroundColor(k.c("MenuLine")) }, lp(MP, dp(1), l = 20, r = 20, t = 4))
        u.panel.addView(u.panelScroll, lp(MP, WC, 1f))
        u.panelBox.pad(12, 8, 12, 12)
        root.addView(u.panel)

        buildHelp(); buildLock()
        u.help.shown = help
        place(); labels(); marks(); drawPos()
        u.ctl.shown = wasShown && !locked && !isInPictureInPictureMode
        u.mini.shown = !u.ctl.shown && Store.s.miniBar && !isInPictureInPictureMode
        when (open) { "more" -> morePanel(); "sub" -> subPanel(); "speed" -> speedPanel(); "chap" -> chapPanel(); "look" -> lookPanel(); "bar" -> barPanel(); "mark" -> markPanel(); "timer" -> timerPanel() }
    }

    /** カメラの穴や画面の角をさけて並べる。 */
    private fun place() {
        val u = ui; val k = look
        if (!u.runCatching { panel; true }.getOrDefault(false)) return
        val wide = resources.configuration.let { it.screenWidthDp > it.screenHeightDp }
        val l = ins.left + dp(if (wide) 18 else 10); val r = ins.right + dp(if (wide) 18 else 10)
        val t = max(ins.top, dp(if (wide) 0 else 10)) + dp(10); val b = ins.bottom + dp(if (wide) 8 else 22)
        u.top.setPadding(l, t, r, 0)
        (u.dock.layoutParams as FrameLayout.LayoutParams).apply {
            if (k.lowPlay) { setMargins(0, 0, 0, 0); u.dock.setPadding(l, dp(2), r, b) }
            else if (k.grouped) { val m = if (wide) dp(34) else 0; setMargins(l + m, 0, r + m, b); u.dock.setPadding(dp(16), dp(2), dp(12), dp(4)) }
            else { setMargins(l, 0, r, b); u.dock.setPadding(0, 0, 0, 0) }
        }
        u.dock.requestLayout()
        val sw = resources.displayMetrics.widthPixels
        val rad = k.radius("RMenu")
        if (wide) {
            u.panel.layoutParams = FrameLayout.LayoutParams(min(dp(if (k.tiles) 372 else 350), sw - dp(40)), if (k.drawer) MP else WC, Gravity.RIGHT or Gravity.TOP).apply { if (!k.drawer) setMargins(0, t + dp(50), r, dp(14)) }
            u.panel.background = k.bg("MenuBg", if (k.drawer) null else rad, "MenuLine")
            u.panel.setPadding(0, 0, if (k.drawer) ins.right else 0, 0)
        } else {
            u.panel.layoutParams = FrameLayout.LayoutParams(MP, WC, Gravity.BOTTOM).apply { topMargin = t + dp(120) }
            u.panel.background = k.bg("MenuBg", floatArrayOf(rad[0], rad[1], rad[2], rad[3], 0f, 0f, 0f, 0f), "MenuLine")
            u.panel.setPadding(0, 0, 0, dp(20))
        }
        u.panelTitle.shown = k.drawer || !wide
    }

    private var bubbleX = 0f
    private fun placeBubble() {
        val u = ui
        u.bubble.measure(View.MeasureSpec.UNSPECIFIED, View.MeasureSpec.UNSPECIFIED)
        val a = IntArray(2); u.seek.getLocationInWindow(a)
        val w = u.bubble.measuredWidth
        (u.bubble.layoutParams as FrameLayout.LayoutParams).apply {
            leftMargin = (a[0] + bubbleX - w / 2).toInt().coerceIn(dp(8), max(dp(8), root.width - w - dp(8)))
            bottomMargin = root.height - a[1] + dp(2)
        }
        u.bubble.requestLayout()
    }

    private fun labels() {
        ui.title.text = item?.name ?: ""
        if (item == null) return
        ui.speed.label?.text = rec.speed.toString()
        val i = index()
        ui.prev.isEnabled = i > 0; ui.next.isEnabled = i >= 0 && i < list.size - 1
    }
    private fun marks() { if (item != null) { ui.seek.marks = rec.marks; ui.seek.invalidate() } }

    private fun drawPos() {
        val u = ui
        u.seek.set(pos, dur); u.now.put(Fmt.time(pos)); u.all.put(Fmt.time(dur))
        if (u.mini.shown) u.mini.invalidate()
        if (dur > 0 && item != null) {
            val left = max(0.0, dur - pos) / rec.speed
            u.end.put("あと ${Fmt.left(left)}・" + SimpleDateFormat("H:mm", Locale.US).format(Date(System.currentTimeMillis() + (left * 1000).toLong())) + " に終わる")
        } else u.end.put("")
    }
    private fun playIcon(on: Boolean) { val k = if (on) "pause" else "play"; ui.play.kind = k; ui.play2?.kind = k }

    private val autoHide = Runnable { if (started && mp?.isPlaying == true) hideCtl() else showCtl() }
    private fun showCtl() {
        if (locked || isInPictureInPictureMode) return
        ui.ctl.shown = true; ui.mini.shown = false
        main.removeCallbacks(autoHide); main.postDelayed(autoHide, 3500)
    }
    private fun hideCtl(force: Boolean = false) {
        main.removeCallbacks(autoHide)
        if (ui.seek.dragging || ui.panel.shown || ui.help.shown) { if (!force) main.postDelayed(autoHide, 3500); return }
        ui.ctl.shown = false; ui.bubble.shown = false
        ui.mini.shown = Store.s.miniBar && !isInPictureInPictureMode
    }

    private val unflash = Runnable { ui.flash.shown = false }
    private fun flash(t: String, sec: Double = 1.4) {
        if (isInPictureInPictureMode) return
        ui.flash.text = t; ui.flash.shown = true
        main.removeCallbacks(unflash); main.postDelayed(unflash, (sec * 1000).toLong())
    }

    // ---- 画面ロック ----
    private fun buildLock() {
        val u = ui
        u.lock = FrameLayout(this).apply { isClickable = true; defaultFocusHighlightEnabled = false; shown = locked }
        u.lockIcon = row().apply {
            background = press(look, GradientDrawable().apply { setColor(0xB3000000.toInt()); cornerRadius = dp(30).toFloat() }); pad(20, 14, 22, 14); shown = false
            addView(IconView(context, "lock", -1, 24f)); addView(text("長押しで外す", 15f, -1), lp(WC, WC, l = 10))
            setOnLongClickListener { lock(false); true }
        }
        u.lock.addView(u.lockIcon, fl(WC, WC, Gravity.CENTER))
        u.lock.setOnClickListener { u.lockIcon.shown = true; main.removeCallbacks(hideLock); main.postDelayed(hideLock, 3000) }
        root.addView(u.lock, fl(MP, MP))
    }
    private val hideLock = Runnable { ui.lockIcon.shown = false }
    private fun lock(on: Boolean) {
        closePanel(); locked = on
        ui.lock.shown = on; ui.lockIcon.shown = false
        if (on) { hideCtl(true); flash("画面ロック中（画面を押して、鍵を長押しで外せます）", 2.5) } else { showCtl(); flash("ロックを外しました") }
    }

    private fun buildHelp() {
        val u = ui; val k = look
        u.help = FrameLayout(this).apply { setBackgroundColor(0xB3000000.toInt()); isClickable = true; shown = false }
        val c = col().apply { background = k.bg("Panel", k.radius("RMenu"), "MenuLine"); pad(22, 20, 22, 18); isClickable = true }
        c.addView(text("操作の説明", 18f, k.c("Text"), true), lp(WC, WC, b = 12))
        val g = col()
        for ((a, b) in listOf("1回押す" to "ボタンを出す／かくす", "左・右を2回押す" to "10秒もどる／すすむ（続けて押すと、さらに10秒）", "2本の指で押す" to "再生／一時停止",
            "右を上下になぞる" to "音量", "左を上下になぞる" to "画面の明るさ", "2本の指を広げる" to "画面いっぱい（とじると元にもどる）", "速さを長押し" to "速さを 1.0 にもどす", "Android の「もどる」" to "一覧にもどる（続きは覚えます）")) {
            val r = LinearLayout(this)
            r.addView(text(a, 14f, k.c("Accent"), true), lp(dp(132), WC)); r.addView(text(b, 14f, k.c("Text")), lp(0, WC, 1f))
            g.addView(r, lp(MP, WC, b = 10))
        }
        c.addView(ScrollView(this).apply { addView(g) }, lp(MP, WC, 1f))
        c.addView(Btn(this, k, null, "とじる", "Pri", 15f).apply { setOnClickListener { u.help.shown = false; showCtl() } }, lp(MP, WC, t = 6))
        u.help.addView(c, fl(min(dp(460), resources.displayMetrics.widthPixels - dp(28)), WC, Gravity.CENTER, t = 14, b = 14))
        root.addView(u.help, fl(MP, MP))
    }

    // ---------------------------------------------------------------- 一覧（字幕・速さ・設定など）

    private fun closePanel() { if (ui.panel.shown) { ui.panel.shown = false; showCtl() }; panel = ""; panelState() }
    private fun toggle(name: String, build: () -> Unit) { if (panel == name) closePanel() else build() }
    private fun panelState() {
        ui.sub.kind = if (panel == "sub") "Act" else "Glass"; ui.speed.kind = if (panel == "speed") "Act" else "Glass"; ui.chap.kind = if (panel == "chap") "Act" else "Glass"
        ui.gear.kind = if (panel in listOf("more", "bar", "look", "mark", "timer")) "Act" else "Glass"
        ui.mid.shown = panel == "" && !menuOn && !look.lowPlay
    }
    private fun begin(name: String, title: String): PanelUi {
        val same = panel == name; val y = ui.panelScroll.scrollY
        panel = name
        showCtl()
        ui.panelBox.removeAllViews(); ui.panelTitle.text = title; ui.panel.shown = true
        ui.panelScroll.post { ui.panelScroll.scrollTo(0, if (same) y else 0) }
        panelState()
        return PanelUi(this, look, ui.panelBox)
    }

    private fun speedPanel() { begin("speed", "再生の速さ").apply {
        head("この動画だけに覚えます。上の「速さ」を長押しすると 1.0 にもどります。")
        grid(4, (5..20).map { it / 10.0 }.map { v -> PanelUi.Cell(v.toString(), abs(v - rec.speed) < 0.01) { speed(v); speedPanel() } })
    } }

    private val langs = listOf("Japanese" to "日本語", "English" to "英語", "Chinese" to "中国語", "Korean" to "韓国語", "French" to "フランス語", "German" to "ドイツ語",
        "Spanish" to "スペイン語", "Italian" to "イタリア語", "Portuguese" to "ポルトガル語", "Russian" to "ロシア語", "Thai" to "タイ語")
    private fun trackName(n: String?, word: String, i: Int): String {
        var t = n ?: ""
        for ((a, b) in langs) t = t.replace(a, b)
        t = t.replace(Regex("^(Track|トラック)\\s*\\d+"), "").trim(' ', '-', '[', ']')
        return if (t == "") "$word $i" else "$i. $t"
    }

    private fun subPanel() {
        val p = mp ?: return
        begin("sub", "字幕・音声").apply {
            val su = p.spuTracks ?: emptyArray(); val cur = p.spuTrack
            head("字幕")
            val own = item?.let(Subs::own) == true; val ext = if (own) sides() else emptyList()
            if (own && ext.isNotEmpty()) {
                fun pick(x: String) { rec.side = x; Store.save(); loadSide(); subPanel() }
                row("字幕なし", side == null) { pick("-") }
                for (x in ext) row(File(x).name, side?.path == x) { pick(x) }
            } else if (su.isEmpty()) row("字幕なし", true) { }
            su.forEachIndexed { i, d -> row(if (d.id == -1) "字幕なし" else trackName(d.name, "字幕", i), d.id == cur) { rec.spu = i; Store.save(); mp?.spuTrack = d.id; later("sub", ::subPanel) } }
            if (item?.uri == null) row("＋ 字幕ファイルを足す（.srt / .vtt / .ass など）") { subFiles() }
            head("字幕の大きさ（文字の字幕だけ）")
            grid(3, listOf("小" to 75, "中" to 100, "大" to 140).map { (n, z) -> PanelUi.Cell(n, Store.s.subScale == z) { reopen { Store.s.subScale = z } } })
            if (su.size > 1 || side != null) {
                head("字幕のずれ直し　${if (rec.spuDelay == 0.0) "0.0" else "%+.1f".format(rec.spuDelay)} 秒")
                fun d(v: Double) { rec.spuDelay = if (v == 0.0) 0.0 else ((rec.spuDelay + v) * 10).roundToInt() / 10.0; Store.save(); mp?.spuDelay = (rec.spuDelay * 1e6).toLong(); subPanel() }
                grid(4, listOf("はやく\n1秒" to -1.0, "はやく\n0.1秒" to -0.1, "おそく\n0.1秒" to 0.1, "おそく\n1秒" to 1.0).map { (n, v) -> PanelUi.Cell(n) { d(v) } })
                if (rec.spuDelay != 0.0) row("ずれを 0 にもどす") { d(0.0) }
            }
            val au = p.audioTracks ?: emptyArray(); val ac = p.audioTrack
            if (au.size > 2) {
                head("音声")
                au.forEachIndexed { i, d -> if (d.id != -1) row(trackName(d.name, "音声", i), d.id == ac) { rec.audio = i; Store.save(); mp?.audioTrack = d.id; later("sub", ::subPanel) } }
            }
            head("二か国語放送（左右に別の言葉が入っているとき）")
            grid(3, listOf("ふつう" to 0, "主音声" to 3, "副音声" to 4).map { (n, v) -> PanelUi.Cell(n, rec.channel == v) { rec.channel = v; Store.save(); mp?.let { Vlc.channel(it, v) }; subPanel() } })
            section("音",
                Item("sound", "小さな音を聞きやすく", Store.s.comp) { Store.s.comp = !Store.s.comp; Store.save(); mp?.let { Vlc.compressor(it, Store.s.comp) }; subPanel() },
                Item("boost", "音量を 200% まで上げられるように", Store.s.boost) { Store.s.boost = !Store.s.boost; if (!Store.s.boost) Store.s.volume = 100; Store.save(); applyAudio(); subPanel() })
        }
    }

    private fun later(name: String, a: () -> Unit) { main.postDelayed({ if (panel == name) a() }, 300) }

    private fun reopen(change: () -> Unit) {
        change(); Store.save()
        if (disc != Disc.None) { subPanel(); flash("次に開いたときから変わります"); return }
        savePos()
        start(pos, mp?.isPlaying != true)
        main.postDelayed({ if (panel == "sub") subPanel() }, 1200)
    }

    /** 動画と同じフォルダにある字幕ファイルから選ぶ。 */
    private fun subFiles() { begin("sub", "字幕ファイルを足す").apply {
        val d = File(item!!.path).parentFile
        val base = item!!.name
        val fs = (d?.listFiles() ?: emptyArray()).filter { Library.isSub(it.name) && (!Subs.own(item!!) || Subs.readable(it.name)) }.sortedWith(compareByDescending<File> { it.name.startsWith(base) }.thenBy(Library.byName) { it.name })
        head(if (fs.isEmpty()) "動画と同じフォルダに、字幕ファイルがありません。\n字幕ファイルを動画と同じフォルダに置いてください。" else "動画と同じフォルダにある字幕です。")
        for (f in fs) row(f.name, f.path in rec.extSubs) {
            if (f.path !in rec.extSubs) rec.extSubs = rec.extSubs + f.path
            Store.save()
            if (Subs.own(item!!)) {
                rec.side = f.path; Store.save(); loadSide(); flash(if (side?.empty == true) "この字幕は読めませんでした" else "字幕を付けました"); subPanel(); return@row
            }
            mp?.addSlave(IMedia.Slave.Type.Subtitle, Uri.fromFile(f), true)
            flash("字幕を付けました")
            main.postDelayed({ val p = mp; if (p != null) { val i = p.spuTracks?.indexOfFirst { it.id == p.spuTrack } ?: -1; if (i > 0) { rec.spu = i; Store.save() }; if (panel == "sub") subPanel() } }, 1000)
        }
        row("‹ もどる") { subPanel() }
    } }

    private fun chapPanel() {
        val p = mp ?: return
        begin("chap", "チャプター").apply {
            val ts = p.titles ?: emptyArray()
            if (disc == Disc.Dvd) row("DVD のメニューを出す") { val i = ts.indexOfFirst { it.isMenu }; if (i >= 0) mp?.title = i; closePanel() }
            if (ts.size > 1) {
                head("タイトル")
                ts.forEachIndexed { i, t -> if (!t.isMenu && t.duration !in 1 until 10000) row("タイトル $i　${Fmt.time(t.duration / 1000.0)}", p.title == i) { mp?.title = i; closePanel() } }
            }
            val cs = p.getChapters(-1) ?: emptyArray()
            if (cs.size > 1) {
                head("チャプター")
                cs.forEachIndexed { i, c -> row("${Fmt.time(c.timeOffset / 1000.0)}　${if (c.name.isNullOrBlank()) "チャプター ${i + 1}" else c.name}", p.chapter == i) { mp?.chapter = i; closePanel() } }
            }
        }
    }

    private fun morePanel() { begin("more", "設定").apply {
        val s = Store.s
        fun flip(set: () -> Unit) { set(); Store.save(); morePanel() }
        section("場面",
            Item("mark", "しおり", if (rec.marks.isEmpty()) "なし" else "${rec.marks.size}個") { markPanel() },
            Item("shot", "いまの場面を画像でしまう", Unit) { closePanel(); shot() },
            Item("clock", "スリープタイマー", if (sleepEnd) "終わりで" else if (sleepAt > 0) "あと " + Fmt.left((sleepAt - now()) / 1000.0) else "なし") { timerPanel() })
        section("画面",
            Item("fit", "画面いっぱい", fillScreen) { closePanel(); setFill(!fillScreen) },
            Item("mini", "小さい窓で見る", Unit) { pip() },
            Item("lock", "画面ロック", Unit) { lock(true) },
            Item("turn", "向きを動画に合わせる", s.autoTurn) { flip { s.autoTurn = !s.autoTurn; turned = false }; turn(rec.tall) },
            Item("bar", "下の進み具合バー", s.miniBar) { flip { s.miniBar = !s.miniBar } },
            Item("color", "シークバーの色", dot()) { barPanel() },
            Item("look", "見た目", Look.now.name) { lookPanel() })
        section("再生",
            Item("next", "次の動画を続けて再生", s.autoNext) { flip { s.autoNext = !s.autoNext } },
            Item("chip", "映像の回路で軽く再生", !s.software) { s.software = !s.software; Store.save(); closePanel(); savePos(); start(pos, mp?.isPlaying != true) },
            Item("help", "操作の説明") { closePanel(); ui.help.shown = true })
    } }

    private fun lookPanel() { begin("look", "見た目").apply { looks { Store.s.look = it.key; Store.save(); panel = "look"; buildUi() }; row("‹ 設定にもどる") { morePanel() } } }
    private fun barPanel() { begin("bar", "シークバーの色").apply { barColors { panel = "bar"; buildUi() }; row("‹ 設定にもどる") { morePanel() } } }

    private fun markPanel() { begin("mark", "しおり").apply {
        row("＋ いまの場面に しおりを付ける", true) {
            if (dur <= 0 || disc != Disc.None) flash("ここでは、しおりを付けられません")
            else { val t = floor(pos); if (t !in rec.marks) { rec.marks = (rec.marks + t).sorted(); Store.save() }; marks(); flash("しおりを付けました　" + Fmt.time(t)); markPanel() }
        }
        if (rec.marks.isEmpty()) head("まだありません。")
        for (t in rec.marks) {
            val r = LinearLayout(this@PlayerActivity)
            r.addView(btn(Fmt.time(t)) { seekTo(t); closePanel() }, lp(0, WC, 1f))
            r.addView(btn("外す") { rec.marks = rec.marks - t; Store.save(); marks(); markPanel() }, lp(WC, WC, l = 7))
            box.addView(r, lp(MP, WC, b = 7))
        }
    } }

    private fun timerPanel() { begin("timer", "スリープタイマー").apply {
        head("時間がきたら止めます。")
        grid(3, listOf(15, 30, 45, 60, 75, 90).map { m -> PanelUi.Cell("${m}分") { sleepAt = now() + m * 60000L; sleepEnd = false; closePanel(); flash("${m}分後に止めます") } })
        row("この動画の終わりで止める", sleepEnd) { sleepEnd = true; sleepAt = 0; closePanel(); flash("この動画の終わりで止めます") }
        if (sleepEnd || sleepAt > 0) row("タイマーをやめる") { sleepEnd = false; sleepAt = 0; closePanel(); flash("タイマーをやめました") }
    } }
}
