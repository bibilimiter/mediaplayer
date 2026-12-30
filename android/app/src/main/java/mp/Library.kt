package mp

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.icu.text.RuleBasedCollator
import android.media.MediaMetadataRetriever
import android.os.Environment
import android.os.Handler
import android.os.Looper
import android.util.LruCache
import java.io.File
import java.text.SimpleDateFormat
import java.util.*
import java.util.concurrent.*
import kotlin.math.*

object Fmt {
    fun time(sec: Double): String {
        val t = if (sec.isNaN() || sec < 0) 0 else sec.toLong()
        return if (t >= 3600) "%d:%02d:%02d".format(t / 3600, t / 60 % 60, t % 60) else "%d:%02d".format(t / 60, t % 60)
    }
    fun size(b: Long) = when {
        b >= 1L shl 30 -> "%.1f GB".format(b / (1L shl 30).toDouble())
        b >= 1 shl 20 -> "%.0f MB".format(b / (1 shl 20).toDouble())
        else -> "${max(1, b shr 10)} KB"
    }
    fun date(ms: Long): String = SimpleDateFormat("yyyy/MM/dd HH:mm", Locale.US).format(Date(ms))
    fun left(sec: Double): String { val m = ceil(sec / 60).toInt(); return if (m >= 60) "${m / 60}時間${m % 60}分" else "${m}分" }
}

sealed class Entry { abstract val name: String; abstract val path: String; abstract val mtime: Long }
class FolderItem(override val path: String, override val mtime: Long) : Entry() { override val name = File(path).name }
class VideoItem(override val path: String, val size: Long, override val mtime: Long, val fileName: String = File(path).name, val uri: android.net.Uri? = null) : Entry() {
    override val name = fileName.substringBeforeLast('.')
    val id = Store.idOf(fileName, size)
    val rec get() = Store.find(id)
    companion object { fun of(f: File) = VideoItem(f.path, f.length(), f.lastModified()) }
}

class Listing(val dirs: List<FolderItem>, val files: List<VideoItem>, val error: String? = null)

object Library {
    val videoExt = setOf("mp4", "m4v", "mov", "mkv", "webm", "avi", "wmv", "asf", "ts", "m2ts", "mts", "m2t", "mpg", "mpeg", "m2v", "vob",
        "flv", "f4v", "ogv", "ogm", "3gp", "3g2", "divx", "rm", "rmvb", "dv", "mxf", "iso")
    val subExt = setOf("srt", "vtt", "ass", "ssa", "sub", "idx", "sup")
    fun isVideo(n: String) = n.substringAfterLast('.', "").lowercase() in videoExt
    fun isSub(n: String) = n.substringAfterLast('.', "").lowercase() in subExt
    /** 動画と同じ名前の字幕（「名前.srt」「名前.ja.srt」など）。idx と sub の組は idx だけ。 */
    fun subsOf(video: String): List<String> {
        val f = File(video); val base = f.name.substringBeforeLast('.').lowercase()
        val l = (f.parentFile?.listFiles() ?: emptyArray()).filter { isSub(it.name) && it.name.lowercase().startsWith("$base.") }.map { it.path }.sortedBy { it.length }
        return l.filter { !it.endsWith(".sub", true) || l.none { x -> x.equals(it.dropLast(3) + "idx", true) } }
    }
    const val FIND_MAX = 2000
    val root: File get() = Environment.getExternalStorageDirectory()

    /** フォルダのすぐ下だけを読む。 */
    fun read(dir: String): Listing {
        val l = File(dir).listFiles() ?: return Listing(emptyList(), emptyList(), "このフォルダは開けません。Android の決まりで見えない場所か、なくなったフォルダです。")
        val vis = l.filter { !it.name.startsWith(".") }
        return Listing(vis.filter { it.isDirectory }.map { FolderItem(it.path, it.lastModified()) },
            vis.filter { isVideo(it.name) && it.isFile && it.length() > 0 }.map(VideoItem::of))
    }

    /** フォルダの奥まで、名前で探す（q が空なら全部）。 */
    fun find(dirs: List<String>, q: String, stop: () -> Boolean): Listing {
        val words = q.split(' ', '　').filter { it != "" }
        val out = ArrayList<VideoItem>()
        val todo = ArrayDeque(dirs.map(::File))
        while (todo.isNotEmpty() && out.size < FIND_MAX && !stop()) {
            val d = todo.removeFirst()
            for (f in d.listFiles() ?: continue) {
                if (f.name.startsWith(".")) continue
                if (f.isDirectory) { if (!(f.name == "Android" && File(f, "data").exists())) todo.add(f) }
                else if (isVideo(f.name) && words.all { f.name.contains(it, true) } && f.length() > 0) out.add(VideoItem.of(f))
            }
        }
        return Listing(emptyList(), out)
    }

    fun recent(paths: List<String>, q: String): Listing {
        val words = q.split(' ', '　').filter { it != "" }
        return Listing(emptyList(), paths.map(::File).filter { f -> words.all { f.name.contains(it, true) } && f.isFile }.distinct().take(60).map(VideoItem::of))
    }

    /** 2話 が 10話 より前に来る、名前の順。 */
    private val col = (RuleBasedCollator.getInstance(Locale.JAPAN) as RuleBasedCollator).apply { numericCollation = true }
    val byName = Comparator<String> { a, b -> synchronized(col) { col.compare(a, b) } }

    fun sort(v: List<VideoItem>, how: String): List<VideoItem> = when (how) {
        "new" -> v.sortedByDescending { it.mtime }
        "recent" -> v.sortedWith(compareByDescending<VideoItem> { it.rec?.at ?: 0 }.thenBy(byName) { it.fileName })
        "size" -> v.sortedByDescending { it.size }
        else -> v.sortedWith(compareBy(byName) { it.fileName })
    }

    fun siblings(v: VideoItem): List<VideoItem> = if (v.uri != null) listOf(v) else sort(read(File(v.path).parent ?: "/").files, "name").ifEmpty { listOf(v) }
}

/** 一覧の絵。Android の部品で読めない形式（AVI・ISO など）は、一度再生すると絵が入る。 */
object Thumbs {
    private val mem = object : LruCache<String, Bitmap>(24 shl 20) { override fun sizeOf(k: String, b: Bitmap) = b.byteCount }
    private val pool = ThreadPoolExecutor(1, 1, 1, TimeUnit.MINUTES, LinkedBlockingDeque()) { r -> Thread(r, "thumbs").apply { priority = Thread.MIN_PRIORITY } }
    private val failed = Collections.synchronizedSet(HashSet<String>())
    private val asked = HashSet<String>()
    private val main = Handler(Looper.getMainLooper())
    @Volatile var paused = false
    var onReady: ((String) -> Unit)? = null

    fun file(id: String) = File(Store.thumbDir, "$id.jpg")
    fun get(v: VideoItem): Bitmap? {
        mem.get(v.id)?.let { return it }
        if (v.id !in failed && asked.add(v.id)) pool.execute { work(v) }
        return null
    }

    private fun work(v: VideoItem) {
        try {
            val f = file(v.id)
            if (!f.exists()) { while (paused) Thread.sleep(300); make(v) }
            val b = if (f.exists()) BitmapFactory.decodeFile(f.path) else null
            if (b == null) failed.add(v.id)
            main.post { asked.remove(v.id); if (b != null) { mem.put(v.id, b); onReady?.invoke(v.id) } }
        } catch (x: Throwable) { failed.add(v.id); Store.log("thumb ${v.fileName}: $x"); main.post { asked.remove(v.id) } }
    }

    private fun make(v: VideoItem) {
        if (v.path.endsWith(".iso", true)) return
        val r = MediaMetadataRetriever()
        try {
            r.setDataSource(v.path)
            val dur = (r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull() ?: 0) / 1000.0
            var best: Bitmap? = null; var light = -1.0
            // 始まりはまっ黒なことが多いので、少し進んだ所の絵を使う
            for (p in listOf(0.1, 0.25, 0.5)) {
                val b = r.getScaledFrameAtTime((dur * p * 1e6).toLong(), MediaMetadataRetriever.OPTION_CLOSEST_SYNC, 480, 270) ?: continue
                val l = light(b)
                if (l > light) { best = b; light = l }
                if (light > 24) break
            }
            best?.let { write(v.id, it) }
            if (dur > 0) main.post { val x = Store.rec(v); if (x.dur <= 0) { x.dur = dur; Store.save() } }
        } finally { r.release() }
    }

    fun light(b: Bitmap): Double {
        var s = 0L; var n = 0
        for (y in 0 until b.height step 9) for (x in 0 until b.width step 9) { s += b.getPixel(x, y) shr 8 and 255; n++ }
        return s / max(1, n).toDouble()
    }
    fun write(id: String, b: Bitmap) {
        val t = File(Store.thumbDir, "$id.tmp")
        t.outputStream().use { b.compress(Bitmap.CompressFormat.JPEG, 82, it) }
        t.renameTo(file(id))
        failed.remove(id)
    }
}

/** 位置を動かしている間に出す、その場面の小さな絵。 */
class Previewer(private val path: String, private val show: (Bitmap) -> Unit) {
    private val lock = Object()
    private var want = -1.0
    private var end = false
    private val main = Handler(Looper.getMainLooper())
    init { Thread(::work, "preview").start() }
    fun seek(sec: Double) = synchronized(lock) { want = sec; lock.notify() }
    fun close() = synchronized(lock) { end = true; lock.notify() }
    private fun work() {
        var r: MediaMetadataRetriever? = null
        try {
            while (true) {
                val w = synchronized(lock) { while (want < 0 && !end) lock.wait(); if (end) return; want.also { want = -1.0 } }
                val m = r ?: MediaMetadataRetriever().also { it.setDataSource(path); r = it }
                m.getScaledFrameAtTime((w * 1e6).toLong(), MediaMetadataRetriever.OPTION_CLOSEST_SYNC, 320, 180)?.let { main.post { show(it) } }
            }
        } catch (x: Throwable) { Store.log("preview: $x") } finally { r?.release() }
    }
}
