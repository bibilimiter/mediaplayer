package mp

import java.io.File
import java.nio.ByteBuffer
import java.nio.charset.Charset
import java.nio.charset.CodingErrorAction

/**
 * 字幕ファイル（.srt / .vtt / .ass）を自分で読む。録画（.ts）だけで使う。
 * VLC の部品は、.ts に字幕ファイルを付けると、絵と音が止まるか、字幕が出ないため。
 */
class Subs(val path: String) {
    private class Cue(val from: Double, val to: Double, val text: String)
    private val cues: List<Cue> = try { read(decode(File(path).readBytes())) } catch (x: Exception) { Store.log("subs: $x"); emptyList() }
    val empty get() = cues.isEmpty()

    fun at(t: Double): String = cues.filter { t >= it.from && t < it.to }.joinToString("\n") { it.text }

    private fun decode(b: ByteArray): String {
        fun has(vararg h: Int) = b.size >= h.size && h.indices.all { (b[it].toInt() and 255) == h[it] }
        if (has(0xff, 0xfe) || has(0xfe, 0xff)) return String(b, Charsets.UTF_16)
        return try {
            Charsets.UTF_8.newDecoder().onMalformedInput(CodingErrorAction.REPORT).decode(ByteBuffer.wrap(b)).toString().removePrefix("\uFEFF")
        } catch (_: java.nio.charset.CharacterCodingException) { String(b, Charset.forName("windows-31j")) }
    }

    private fun sec(s: String): Double = s.trim().replace(',', '.').split(':').fold(0.0) { a, x -> a * 60 + x.toDouble() }

    private fun read(s: String): List<Cue> {
        val out = ArrayList<Cue>()
        val lines = s.replace("\r\n", "\n").replace('\r', '\n').split('\n')
        if (path.substringAfterLast('.').lowercase() in setOf("ass", "ssa")) {
            for (l in lines) if (l.startsWith("Dialogue:")) {
                val p = l.substring(9).split(",", limit = 10)
                if (p.size == 10) add(out, p[1], p[2], p[9].replace(Regex("\\{[^}]*\\}"), "").replace("\\N", "\n").replace("\\n", "\n").replace("\\h", " "))
            }
        } else {
            var i = 0
            while (i < lines.size) {
                val m = time.find(lines[i++]) ?: continue
                val t = ArrayList<String>()
                while (i < lines.size && lines[i].isNotBlank()) t.add(lines[i++])
                add(out, m.groupValues[1], m.groupValues[2], t.joinToString("\n").replace(Regex("<[^>]*>|\\{\\\\[^}]*\\}"), "")
                    .replace("&lt;", "<").replace("&gt;", ">").replace("&nbsp;", " ").replace("&amp;", "&"))
            }
        }
        return out.sortedBy { it.from }
    }

    private fun add(out: ArrayList<Cue>, a: String, b: String, t: String) {
        try { if (t.isNotBlank()) out.add(Cue(sec(a), sec(b), t.trim())) } catch (_: NumberFormatException) { } // こわれた行はとばす
    }

    companion object {
        private val time = Regex("([\\d:]+[.,]\\d+)\\s*-->\\s*([\\d:]+[.,]\\d+)")
        fun readable(p: String) = p.substringAfterLast('.').lowercase() in setOf("srt", "vtt", "ass", "ssa")
        /** 自分で字幕を出す動画か。 */
        fun own(v: VideoItem) = v.uri == null && v.path.substringAfterLast('.').lowercase() in setOf("ts", "m2ts", "mts", "m2t")
    }
}
