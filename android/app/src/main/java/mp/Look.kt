package mp

import android.content.Context
import android.graphics.*
import android.graphics.drawable.*
import android.view.View
import androidx.core.graphics.PathParser

/** 見た目（色・角の丸み・並べ方）。Windows 版の Look.cs と同じ値。 */
class Look(
    val key: String, val name: String, val note: String, brushes: String, radii: String,
    val drawer: Boolean = false,   // 設定などを、右はしに上から下まで出す
    val grouped: Boolean = false,  // 項目を、ひとかたまりずつ囲む（見出しなし）
    val ruled: Boolean = false,    // かたまりの間に線を引く
    val tiles: Boolean = false,    // 項目を2列のタイルで並べる
    val lowPlay: Boolean = false,  // 再生ボタンを、真ん中ではなく下の帯に置く
) {
    private val b = brushes.trim().split(Regex("\\s+")).associate { it.substringBefore('=') to it.substringAfter('=') }
    private val r = radii.split(' ').associate { it.substringBefore('=') to it.substringAfter('=').split(',').map(String::toFloat) }

    private fun colors(k: String) = b.getValue(k).substringAfter(':').split(',').map(Color::parseColor).toIntArray()
    fun c(k: String) = colors(k)[0]

    fun radius(k: String, scale: Float = 1f): FloatArray {
        val v = r.getValue(k)
        return FloatArray(8) { v[if (v.size == 1) 0 else it / 2] * dp1 * scale }
    }

    /** "#色" か "角度:#色,#色,…"（左から右が 0、上から下が 90）。 */
    fun bg(k: String, radius: FloatArray? = null, line: String? = null, lineW: Float = 1f): GradientDrawable {
        val cs = colors(k)
        val a = b.getValue(k).substringBefore(':', "0").toInt()
        val o = when (a) { 0 -> GradientDrawable.Orientation.LEFT_RIGHT; 90 -> GradientDrawable.Orientation.TOP_BOTTOM; else -> GradientDrawable.Orientation.TL_BR }
        return GradientDrawable(o, if (cs.size == 1) intArrayOf(cs[0], cs[0]) else cs).apply {
            if (radius != null) cornerRadii = radius
            if (line != null && Color.alpha(c(line)) > 0) setStroke(Math.max(1, (lineW * dp1).toInt()), c(line))
        }
    }

    companion object {
        var dp1 = 1f
        val now get() = all.firstOrNull { it.key == Store.s.look } ?: all[1]
        /** シークバーの色。選んでいなければ見た目に合わせる。 */
        fun bar(l: Look = now): GradientDrawable =
            if (Store.s.barColor == "") l.bg(if (l.tiles) "PriBg" else "Accent") else GradientDrawable().apply { setColor(Color.parseColor(Store.s.barColor)) }

        val all = listOf(
            Look("cinema", "シネマ", "黒と金", """
                Bg=#0B0A09 Panel=#1A1714 Line=#2F2A23 Hover=#5A5040 Text=#F4EFE6 Sub=#A59D8F Accent=#D9B36A Field=#14110E BtnBg=#1C1814 BtnLine=#3A342B BtnHi=#D9B36A
                PriBg=#00000000 PriFg=#D9B36A PriLine=#D9B36A ActBg=#33D9B36A ActFg=#D9B36A GlassBg=#59000000 GlassLine=#00FFFFFF MenuBg=0:#EB0B0A09,#FA0B0A09
                MenuLine=#55D9B36A HeadFg=#D9B36A GrpBg=#00000000 ItemHi=#22D9B36A DockBg=#00000000 DockLine=#00000000 RoundBg=#00000000 RoundLine=#00000000
                PlayBg=#59000000 PlayFg=#FFFFFF PlayLine=#FFFFFF HeadBar=#0B0A09 SideBg=#0B0A09 SideLine=#2A2620 SelBg=0:#33D9B36A,#00D9B36A SelFg=#D9B36A
                RowBg=#01000000 RowLine=#231F1A RowHi=0:#2ED9B36A,#00D9B36A FolderIc=#D9B36A FilmIc=#D9B36A FolderBox=#00000000 FilmBox=#00000000 TogOff=#45FFFFFF
                Knob=#FFFFFF
                """,
                "RBtn=2 RGlass=2 RMenu=0 RGrp=0 RItem=2 RDock=0 RSide=0 RRow=0 RSel=0 RField=2", drawer = true),
            Look("float", "フロート", "半透明の丸いパネル", """
                Bg=60:#1A2036,#10131F,#1D1A30 Panel=#262D42 Line=#3A4258 Hover=#5B6580 Text=#FFFFFF Sub=#B9C1D0 Accent=#5AA9FF Field=#1AFFFFFF BtnBg=#1AFFFFFF
                BtnLine=#1AFFFFFF BtnHi=#80FFFFFF PriBg=#FFFFFF PriFg=#111827 PriLine=#FFFFFF ActBg=#FFFFFF ActFg=#111827 GlassBg=#B81C2233 GlassLine=#26FFFFFF
                MenuBg=#E61C2233 MenuLine=#2EFFFFFF HeadFg=#B9C1D0 GrpBg=#12FFFFFF ItemHi=#1FFFFFFF DockBg=#D91C2233 DockLine=#26FFFFFF RoundBg=#B01C2233
                RoundLine=#26FFFFFF PlayBg=#FFFFFF PlayFg=#111827 PlayLine=#FFFFFF HeadBar=#00000000 SideBg=#0DFFFFFF SideLine=#00000000 SelBg=#22FFFFFF SelFg=#FFFFFF
                RowBg=#0DFFFFFF RowLine=#00000000 RowHi=#24FFFFFF FolderIc=#9ACCFF FilmIc=#CFB6FF FolderBox=#335AA9FF FilmBox=#30B48CFF TogOff=#2EFFFFFF Knob=#FFFFFF
                """,
                "RBtn=17 RGlass=21 RMenu=24 RGrp=16 RItem=0 RDock=26 RSide=22 RRow=16 RSel=13 RField=19", grouped = true),
            Look("win11", "Windows 11 風", "設定画面と同じ雰囲気", """
                Bg=#202020 Panel=#2C2C2C Line=#3D3D3D Hover=#5A5A5A Text=#FFFFFF Sub=#ADADAD Accent=#4CC2FF Field=#2D2D2D BtnBg=#0FFFFFFF BtnLine=#1CFFFFFF
                BtnHi=#60FFFFFF PriBg=#4CC2FF PriFg=#000000 PriLine=#4CC2FF ActBg=#30FFFFFF ActFg=#FFFFFF GlassBg=#CC2C2C2C GlassLine=#14FFFFFF MenuBg=#FA2C2C2C
                MenuLine=#1AFFFFFF HeadFg=#ADADAD GrpBg=#00000000 ItemHi=#14FFFFFF DockBg=#F2202020 DockLine=#14FFFFFF RoundBg=#00000000 RoundLine=#00000000
                PlayBg=#4CC2FF PlayFg=#111111 PlayLine=#4CC2FF HeadBar=#1A1A1A SideBg=#202020 SideLine=#0FFFFFFF SelBg=#14FFFFFF SelFg=#FFFFFF RowBg=#08FFFFFF
                RowLine=#00000000 RowHi=#17FFFFFF FolderIc=#FFD166 FilmIc=#4CC2FF FolderBox=#00000000 FilmBox=#00000000 TogOff=#45FFFFFF Knob=#FFFFFF
                """,
                "RBtn=5 RGlass=5 RMenu=8 RGrp=0 RItem=5 RDock=0 RSide=0 RRow=5 RSel=5 RField=5", ruled = true, lowPlay = true),
            Look("night", "ナイト", "紺に水色と紫の光", """
                Bg=60:#080C1C,#0B0F26,#1E1642 Panel=#0F1738 Line=#24346B Hover=#3F5AA8 Text=#EAF4FF Sub=#8FA3C8 Accent=#27D3FF Field=#111A3C BtnBg=#111A3C
                BtnLine=#4427D3FF BtnHi=#27D3FF PriBg=0:#27D3FF,#9A5BFF PriFg=#050A1C PriLine=#00000000 ActBg=0:#27D3FF,#9A5BFF ActFg=#050A1C GlassBg=#B30A1230
                GlassLine=#5527D3FF MenuBg=#F00A1130 MenuLine=#8827D3FF HeadFg=#27D3FF GrpBg=#16204A ItemHi=30:#5527D3FF,#669A5BFF DockBg=#00000000 DockLine=#00000000
                RoundBg=#00000000 RoundLine=#00000000 PlayBg=#CC0A1230 PlayFg=#EAF4FF PlayLine=#27D3FF HeadBar=#00000000 SideBg=#00000000 SideLine=#00000000
                SelBg=0:#4027D3FF,#309A5BFF SelFg=#EAF4FF RowBg=#101838 RowLine=#00000000 RowHi=0:#3327D3FF,#559A5BFF FolderIc=#27D3FF FilmIc=#B48CFF
                FolderBox=#00000000 FilmBox=#00000000 TogOff=#38FFFFFF Knob=#FFFFFF
                """,
                "RBtn=3,10,3,10 RGlass=4,12,4,12 RMenu=4,20,4,20 RGrp=3,11,3,11 RItem=3,11,3,11 RDock=0 RSide=0 RRow=3,14,3,14 RSel=3,12,3,12 RField=3,12,3,12", tiles = true),
        )
    }
}

/** 線で描いた絵。Windows 版と同じ形。 */
object Icons {
    val paths = mapOf(
        "mark" to "M6,3 h12 v18 l-6,-4.5 L6,21 z",
        "clock" to "M12,7 v5 l3.5,2 M12,3 a9,9 0 1 0 0,18 a9,9 0 0 0 0,-18 z",
        "full" to "M4,9 V4 h5 M15,4 h5 v5 M20,15 v5 h-5 M9,20 H4 v-5",
        "mini" to "M3,5 h18 v14 H3 z M12,12 h7 v5 h-7 z",
        "next" to "M5,5 l9,7 -9,7 z M18,5 v14",
        "prev" to "M19,5 l-9,7 9,7 z M6,5 v14",
        "bar" to "M3,12 h18 M9,8.5 v7",
        "color" to "M12,3 a9,9 0 1 0 0,18 c1.6,0 2,-1 1.4,-2.2 c-0.7,-1.4 0.2,-2.8 1.8,-2.8 H18 a3,3 0 0 0 3,-3 c0,-5.5 -4,-10 -9,-10 z M7.5,11 h0.01 M10,7.2 h0.01 M14.5,7.2 h0.01",
        "look" to "M4,4 h7 v7 H4 z M13,4 h7 v7 h-7 z M4,13 h7 v7 H4 z M13,13 h7 v7 h-7 z",
        "shot" to "M4,7 h4 l1.5,-2.5 h5 L16,7 h4 v12 H4 z M12,16.2 a3.4,3.4 0 1 0 0,-6.8 a3.4,3.4 0 0 0 0,6.8 z",
        "chip" to "M7,7 h10 v10 H7 z M10,3 v4 M14,3 v4 M10,17 v4 M14,17 v4 M3,10 h4 M3,14 h4 M17,10 h4 M17,14 h4",
        "help" to "M12,3 a9,9 0 1 0 0,18 a9,9 0 0 0 0,-18 z M9.5,9.5 a2.5,2.5 0 1 1 3.5,2.3 c-0.7,0.3 -1,0.8 -1,1.7 M12,16.8 h0.01",
        "sub" to "M3,5 h18 v14 H3 z M6.5,12 h4 M13,12 h4.5 M6.5,15.5 h7 M16,15.5 h1.5",
        "speed" to "M4,17 a9,9 0 1 1 16,0 M12,14 l4,-5",
        "gear" to "M10.21,5.34 L10.42,2.53 L13.58,2.53 L13.79,5.34 L15.45,6.02 L17.57,4.18 L19.82,6.43 L17.98,8.55 L18.66,10.21 L21.47,10.42 L21.47,13.58 L18.66,13.79 L17.98,15.45 L19.82,17.57 L17.57,19.82 L15.45,17.98 L13.79,18.66 L13.58,21.47 L10.42,21.47 L10.21,18.66 L8.55,17.98 L6.43,19.82 L4.18,17.57 L6.02,15.45 L5.34,13.79 L2.53,13.58 L2.53,10.42 L5.34,10.21 L6.02,8.55 L4.18,6.43 L6.43,4.18 L8.55,6.02 z M12,8.9 a3.1,3.1 0 1 0 0,6.2 a3.1,3.1 0 0 0 0,-6.2 z",
        "chap" to "M8,6 h12 M8,12 h12 M8,18 h12 M4,6 h0.01 M4,12 h0.01 M4,18 h0.01",
        "vol" to "M4,9.5 v5 h3.5 L12,18.5 v-13 L7.5,9.5 z M15.5,9 a4,4 0 0 1 0,6 M18,6.5 a8,8 0 0 1 0,11",
        "mute" to "M4,9.5 v5 h3.5 L12,18.5 v-13 L7.5,9.5 z M15.5,9.5 l5,5 M20.5,9.5 l-5,5",
        "back" to "M15,5 l-7,7 7,7",
        "right" to "M9,5 l7,7 -7,7",
        "up" to "M12,19 V5 M6,11 l6,-6 6,6",
        "folder" to "M3,6 h6.5 l2,2.5 H21 V19 H3 z",
        "film" to "M4,5 h16 v14 H4 z M8,5 v14 M16,5 v14 M4,9.5 h4 M4,14.5 h4 M16,9.5 h4 M16,14.5 h4",
        "desk" to "M3,5 h18 v11 H3 z M9,20 h6 M12,16 v4",
        "down" to "M12,4 v11 M7,11 l5,5 5,-5 M5,20 h14",
        "drive" to "M3,13 h18 v6 H3 z M5.5,5 h13 L21,13 H3 z M17,16 h0.01",
        "search" to "M10.5,4 a6.5,6.5 0 1 0 0,13 a6.5,6.5 0 0 0 0,-13 z M15.5,15.5 L21,21",
        "b10" to "M5,9 a8,8 0 1 1 -1,4 M4.5,4.5 V9 H9",
        "f10" to "M19,9 a8,8 0 1 0 1,4 M19.5,4.5 V9 H15",
        "sound" to "M4,10 v4 M8,7 v10 M12,4 v16 M16,8 v8 M20,10.5 v3",
        "boost" to "M4,19 L20,19 20,5 z",
        "sort" to "M4,6 h16 M4,12 h11 M4,18 h6",
        "dots" to "M5,12 h0.01 M12,12 h0.01 M19,12 h0.01",
        "lock" to "M6,11 h12 v9 H6 z M8.5,11 V7.5 a3.5,3.5 0 0 1 7,0 V11",
        "turn" to "M8,3 h8 v18 H8 z M3,8 a12,12 0 0 0 0,8 M21,8 a12,12 0 0 1 0,8",
        "fit" to "M3,6 h18 v12 H3 z M9.5,12 H6 M7.7,10.2 L6,12 l1.7,1.8 M14.5,12 H18 M16.3,10.2 L18,12 l-1.7,1.8",
        "text" to "M4,18 L8.5,6 L13,18 M5.5,14 h6 M15,18 l3,-8 l3,8 M16,15.5 h4",
        "all" to "M4,6 h16 M4,12 h16 M4,18 h16",
        "close" to "M6,6 L18,18 M18,6 L6,18",
        "send" to "M12,15 V4 M8,8 l4,-4 4,4 M5,13 v7 h14 v-7",
    ).mapValues { PathParser.createPathFromPathData(it.value)!! }
    val fill = mapOf(
        "play" to "M7,4 L20,12 L7,20 z",
        "pause" to "M6.5,4.5 h3.8 v15 H6.5 z M13.7,4.5 h3.8 v15 H13.7 z",
    ).mapValues { PathParser.createPathFromPathData(it.value)!! }
}

class IconView(c: Context, kind: String, color: Int, val size: Float = 22f) : View(c) {
    var kind = kind; set(v) { if (field != v) { field = v; invalidate() } }
    var color = color; set(v) { if (field != v) { field = v; invalidate() } }
    private val p = Paint(Paint.ANTI_ALIAS_FLAG).apply { strokeCap = Paint.Cap.ROUND; strokeJoin = Paint.Join.ROUND }

    override fun onMeasure(w: Int, h: Int) { val s = (size * Look.dp1).toInt(); setMeasuredDimension(resolveSize(s, w), resolveSize(s, h)) }
    override fun onDraw(c: Canvas) {
        val k = size * Look.dp1 / 24
        c.translate((width - 24 * k) / 2, (height - 24 * k) / 2)
        c.scale(k, k)
        p.color = color
        Icons.fill[kind]?.let { p.style = Paint.Style.FILL; c.drawPath(it, p); return }
        p.style = Paint.Style.STROKE
        p.strokeWidth = if (kind == "dots") 3f else if (kind == "all") 2.2f else 1.7f
        Icons.paths[kind]?.let { c.drawPath(it, p) }
        if (kind == "b10" || kind == "f10") {
            p.style = Paint.Style.FILL; p.textSize = 6.5f; p.textAlign = Paint.Align.CENTER; p.typeface = Typeface.DEFAULT_BOLD
            c.drawText("10", 12f, 15.6f, p)
        }
    }
}

/** オン・オフのスイッチの絵（押すのは行全体）。 */
class SwitchMark(c: Context, val on: Boolean) : View(c) {
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    override fun onMeasure(w: Int, h: Int) = setMeasuredDimension((40 * Look.dp1).toInt(), (22 * Look.dp1).toInt())
    override fun onDraw(c: Canvas) {
        c.scale(Look.dp1, Look.dp1)
        p.color = Look.now.c(if (on) "Accent" else "TogOff"); c.drawRoundRect(0f, 0f, 40f, 22f, 11f, 11f, p)
        p.color = Look.now.c("Knob"); c.drawCircle(if (on) 29f else 11f, 11f, 7.5f, p)
    }
}
