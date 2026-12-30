package mp

import android.app.Dialog
import android.content.Context
import android.content.res.ColorStateList
import android.graphics.*
import android.graphics.drawable.*
import android.text.TextUtils
import android.view.*
import android.widget.*
import kotlin.math.*

const val MP = ViewGroup.LayoutParams.MATCH_PARENT
const val WC = ViewGroup.LayoutParams.WRAP_CONTENT
fun dp(x: Number) = (x.toFloat() * Look.dp1).roundToInt()
fun lp(w: Int, h: Int, weight: Float = 0f, l: Int = 0, t: Int = 0, r: Int = 0, b: Int = 0) = LinearLayout.LayoutParams(w, h, weight).apply { setMargins(dp(l), dp(t), dp(r), dp(b)) }
fun fl(w: Int, h: Int, g: Int = Gravity.TOP or Gravity.LEFT, l: Int = 0, t: Int = 0, r: Int = 0, b: Int = 0) = FrameLayout.LayoutParams(w, h, g).apply { setMargins(dp(l), dp(t), dp(r), dp(b)) }
fun View.pad(l: Int, t: Int, r: Int, b: Int) = setPadding(dp(l), dp(t), dp(r), dp(b))
var View.shown: Boolean get() = visibility == View.VISIBLE; set(v) { val x = if (v) View.VISIBLE else View.GONE; if (visibility != x) visibility = x }
/** 変わったときだけ書く（何度も描き直して電池を使わないように）。 */
fun TextView.put(t: String) { if (text.toString() != t) text = t }

fun Context.text(t: String, size: Float, color: Int, bold: Boolean = false, lines: Int = 0) = TextView(this).apply {
    text = t; textSize = size; setTextColor(color); includeFontPadding = false
    if (bold) typeface = Typeface.DEFAULT_BOLD
    if (lines > 0) { maxLines = lines; ellipsize = TextUtils.TruncateAt.END }
}
fun Context.row() = LinearLayout(this).apply { gravity = Gravity.CENTER_VERTICAL }
fun Context.col() = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }

/** 押すと光る背景。 */
fun press(l: Look, d: Drawable?, radius: FloatArray? = null): RippleDrawable =
    RippleDrawable(ColorStateList.valueOf(l.c("Text") and 0xFFFFFF or 0x40000000), d, GradientDrawable().apply { setColor(-1); if (radius != null) cornerRadii = radius })

/** ボタン。kind は背景の色の組（Btn・Pri・Act・Glass）。 */
class Btn(c: Context, val look: Look, icon: String?, label: String?, kind: String = "Btn", size: Float = 14f, h: Int = 42) : LinearLayout(c) {
    val icon = icon?.let { IconView(c, it, 0, 20f) }
    val label = label?.let { c.text(it, size, 0, lines = 1) /* 太字にすると、幅の計算がずれて最後の字が欠けることがある */ }
    var kind = ""; set(v) { if (field != v) { field = v; paint() } }
    init {
        gravity = Gravity.CENTER; isClickable = true; isFocusable = true
        minimumHeight = dp(h); minimumWidth = dp(h)
        this.icon?.let { addView(it) }
        this.label?.let { addView(it, lp(WC, WC, l = if (icon != null) 7 else 0)) }
        if (label != null) pad(14, 0, 14, 0)
        this.kind = kind
    }
    private fun paint() {
        val r = look.radius("RBtn", 1.25f)
        val (bg, line, fg) = when (kind) {
            "Pri" -> Triple("PriBg", "PriLine", "PriFg"); "Act" -> Triple("ActBg", null, "ActFg"); "Glass" -> Triple("GlassBg", "GlassLine", "Text")
            "Flat" -> Triple(null, null, "Text"); else -> Triple("BtnBg", "BtnLine", "Text")
        }
        background = press(look, bg?.let { look.bg(it, r, line) }, r)
        icon?.color = look.c(fg); label?.setTextColor(look.c(fg))
    }
    override fun setEnabled(e: Boolean) { super.setEnabled(e); alpha = if (e) 1f else 0.35f }
}

/** 1行の項目。右の印は、Boolean＝スイッチ、String＝いまの値、Drawable＝色の丸、Unit＝なし。 */
class Item(val icon: String, val text: String, val right: Any? = null, val act: () -> Unit)

/** 設定などの一覧の中身。並べ方は見た目ごとに変わる（Windows 版と同じ）。 */
class PanelUi(val c: Context, val k: Look, val box: LinearLayout) {
    fun section(title: String, vararg items: Item?) {
        val list = items.filterNotNull()
        if (k.ruled && box.childCount > 0) box.addView(View(c).apply { setBackgroundColor(k.c("MenuLine")) }, lp(MP, 1.coerceAtLeast(dp(1)), t = 6, b = 2))
        if (!k.grouped) box.addView(c.text(title, 12f, k.c("HeadFg"), true), lp(WC, WC, l = if (k.tiles) 2 else 12, t = if (k.drawer) 14 else 8, b = 6))
        if (k.tiles) {
            for (i in list.indices step 2) {
                val r = LinearLayout(c)
                r.addView(item(list[i], true), lp(0, MP, 1f))
                if (i + 1 < list.size) r.addView(item(list[i + 1], true), lp(0, MP, 1f, l = 7))
                box.addView(r, lp(MP, WC, b = 7))
            }
            return
        }
        val p = c.col()
        if (k.grouped) { p.background = k.bg("GrpBg", k.radius("RGrp")); p.clipToOutline = true }
        list.forEachIndexed { i, it ->
            if (k.grouped && i > 0) p.addView(View(c).apply { setBackgroundColor(k.c("MenuLine")); alpha = 0.5f }, lp(MP, max(1, dp(0.7f))))
            p.addView(item(it, false), lp(MP, WC))
        }
        box.addView(p, lp(MP, WC, b = if (k.grouped) 9 else 0))
    }

    private fun item(it: Item, tile: Boolean): View {
        val r = c.row()
        val rad = if (tile) k.radius("RItem") else k.radius("RItem")
        r.background = press(k, if (tile) k.bg("GrpBg", rad) else null, rad)
        r.minimumHeight = dp(if (tile) 58 else 48)
        if (tile) r.pad(11, 7, 10, 7) else r.pad(13, 6, 12, 6)
        r.addView(IconView(c, it.icon, k.c(if (tile || k.drawer) "Accent" else "Text"), 21f))
        r.addView(c.text(it.text, if (tile) 13f else 14.5f, k.c("Text")), lp(0, WC, 1f, l = if (tile) 9 else 13, r = 6))
        when (val x = it.right) {
            is Boolean -> r.addView(SwitchMark(c, x))
            is Unit -> { }
            else -> {
                if (x is Drawable) r.addView(View(c).apply { background = x }, lp(dp(17), dp(17)))
                if (x is String) r.addView(c.text(x, 13f, k.c("Sub"), lines = 1))
                r.addView(IconView(c, "right", k.c("Sub"), 14f), lp(WC, WC, l = 5))
            }
        }
        r.setOnClickListener { _ -> it.act() }
        return r
    }

    fun head(t: String) = box.addView(c.text(t, 13f, k.c("HeadFg")), lp(MP, WC, l = 2, t = 6, b = 8))

    fun btn(t: String, on: Boolean = false, act: () -> Unit) = Btn(c, k, null, t, if (on) "Pri" else "Btn").apply {
        label!!.maxLines = 3; setOnClickListener { act() }
        gravity = Gravity.CENTER_VERTICAL; pad(14, 9, 14, 9)
    }
    fun row(t: String, on: Boolean = false, act: () -> Unit) = box.addView(btn(t, on, act), lp(MP, WC, b = 8))

    class Cell(val text: String, val on: Boolean = false, val color: Int? = null, val act: () -> Unit)
    fun grid(cols: Int, cells: List<Cell>) {
        for (part in cells.chunked(cols)) {
            val r = LinearLayout(c)
            for (i in 0 until cols) {
                val x = part.getOrNull(i)
                val v: View = if (x == null) View(c) else btn(x.text, x.on, x.act).apply {
                    gravity = Gravity.CENTER; label!!.gravity = Gravity.CENTER; pad(3, 8, 3, 8)
                    if (x.color != null) {
                        orientation = LinearLayout.VERTICAL
                        addView(View(c).apply { background = GradientDrawable().apply { setColor(x.color); cornerRadius = dp(4).toFloat() } }, 0, lp(dp(54), dp(8), b = 6))
                    }
                }
                r.addView(v, lp(0, MP, 1f, l = if (i > 0) 7 else 0))
            }
            box.addView(r, lp(MP, WC, b = 7))
        }
    }

    /** 見た目を選ぶ所。 */
    fun looks(pick: (Look) -> Unit) {
        head("押すと、すぐ変わります。フォルダの画面も再生画面も変わります。")
        for (l in Look.all) {
            val on = l === k
            val r = c.row(); r.pad(10, 8, 12, 8)
            val rad = k.radius(if (k.grouped) "RGrp" else "RItem")
            r.background = press(k, if (on) k.bg("PriBg", rad, "PriLine") else k.bg("BtnBg", rad, "BtnLine"), rad)
            r.addView(FrameLayout(c).apply {
                background = l.bg("Bg", FloatArray(8) { dp(6).toFloat() }, "Hover")
                addView(View(c).apply { background = l.bg(if (l.tiles) "PriBg" else "Accent", FloatArray(8) { dp(3).toFloat() }) }, fl(MP, dp(5), Gravity.CENTER, l = 9, r = 9))
            }, lp(dp(58), dp(36), r = 12))
            val t = c.col()
            t.addView(c.text(l.name, 15f, k.c(if (on) "PriFg" else "Text"), true))
            t.addView(c.text(l.note, 12f, k.c(if (on) "PriFg" else "Sub")), lp(WC, WC, t = 3))
            r.addView(t, lp(0, WC, 1f))
            r.setOnClickListener { pick(l) }
            box.addView(r, lp(MP, WC, b = 8))
        }
    }

    companion object {
        val barColors = listOf("白" to "#FFFFFF", "赤" to "#EF4444", "オレンジ" to "#F97316", "黄" to "#FACC15", "黄緑" to "#A3E635", "緑" to "#22C55E",
            "水色" to "#22D3EE", "青" to "#3B82F6", "紫" to "#A855F7", "ピンク" to "#F472B6", "金" to "#D4AF37", "灰" to "#9CA3AF")
    }
    fun barColors(done: () -> Unit) {
        head("押すと、すぐ変わります。")
        fun set(v: String) { Store.s.barColor = v; Store.save(); done() }
        row("見た目に合わせる", Store.s.barColor == "") { set("") }
        grid(3, barColors.map { (n, v) -> Cell(n, Store.s.barColor == v, Color.parseColor(v)) { set(v) } })
    }
}

fun dot() = Look.bar().apply { shape = GradientDrawable.OVAL; setStroke(dp(1), Look.now.c("Sub")) }

/** 下から出る一覧（フォルダの画面で使う）。 */
class Sheet(val c: Context, title: String, build: PanelUi.(Sheet) -> Unit) {
    val dialog = Dialog(c, android.R.style.Theme_Material_NoActionBar)
    init {
        val k = Look.now
        val outer = c.col()
        val r = k.radius("RMenu", 1.1f)
        outer.background = k.bg("Panel", floatArrayOf(r[0], r[1], r[2], r[3], 0f, 0f, 0f, 0f), "MenuLine")
        outer.addView(c.text(title, 17f, k.c("Text"), true, 2), lp(MP, WC, l = 20, t = 18, r = 20, b = 8))
        val box = c.col(); box.pad(14, 2, 14, 12)
        PanelUi(c, k, box).build(this)
        outer.addView(ScrollView(c).apply { addView(box) }, lp(MP, WC, 1f))
        val back = FrameLayout(c)
        back.setOnClickListener { close() }
        outer.isClickable = true
        back.addView(outer, fl(min(dp(560), c.resources.displayMetrics.widthPixels), WC, Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL))
        back.setOnApplyWindowInsetsListener { _, i ->
            val b = i.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout())
            (outer.layoutParams as FrameLayout.LayoutParams).topMargin = b.top + dp(40)
            outer.setPadding(0, 0, 0, b.bottom)
            outer.requestLayout()
            WindowInsets.CONSUMED
        }
        dialog.setContentView(back)
        dialog.window!!.apply {
            setBackgroundDrawable(ColorDrawable(0x99000000.toInt())); setLayout(MP, MP)
            setWindowAnimations(android.R.style.Animation_InputMethod)
        }
        dialog.show()
    }
    fun close() = dialog.dismiss()
}

/** 位置を動かすバー。 */
class SeekView(c: Context) : View(c) {
    var dur = 0.0; var pos = 0.0; var marks = emptyList<Double>()
    var fill: GradientDrawable = Look.bar(); var knob = -1; var track = 0x55FFFFFF
    var onDrag: ((Double, Float) -> Unit)? = null
    var onEnd: ((Double, Boolean) -> Unit)? = null
    var dragging = false; private set
    private val p = Paint(Paint.ANTI_ALIAS_FLAG)
    private val pad = dp(10)
    init { contentDescription = "再生位置" }
    fun set(p: Double, d: Double) { if (p != pos || d != dur) { pos = p; dur = d; invalidate() } }
    override fun onMeasure(w: Int, h: Int) = setMeasuredDimension(MeasureSpec.getSize(w), dp(40))
    override fun onDraw(c: Canvas) {
        val y = height / 2; val h = dp(if (dragging) 3 else 2); val w = width - 2 * pad
        val r = if (dur > 0) (pos / dur).coerceIn(0.0, 1.0) else 0.0
        val x = pad + (w * r).toInt()
        p.color = track; c.drawRoundRect(pad.toFloat(), (y - h).toFloat(), (pad + w).toFloat(), (y + h).toFloat(), h.toFloat(), h.toFloat(), p)
        fill.cornerRadius = h.toFloat(); fill.setBounds(pad, y - h, max(x, pad + 1), y + h); fill.draw(c)
        p.color = 0xFFFBBF24.toInt()
        if (dur > 0) for (m in marks) { val mx = pad + (w * m / dur).toFloat(); c.drawRect(mx - dp(1), (y - dp(7)).toFloat(), mx + dp(1), (y + dp(7)).toFloat(), p) }
        p.color = knob; c.drawCircle(x.toFloat(), y.toFloat(), dp(if (dragging) 10 else 7).toFloat(), p)
    }
    @Suppress("ClickableViewAccessibility")
    override fun onTouchEvent(e: MotionEvent): Boolean {
        if (dur <= 0) return true
        val t = dur * ((e.x - pad) / (width - 2 * pad)).coerceIn(0f, 1f)
        when (e.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_MOVE -> { dragging = true; parent.requestDisallowInterceptTouchEvent(true); set(t, dur); onDrag?.invoke(t, e.x) }
            MotionEvent.ACTION_UP -> { dragging = false; onEnd?.invoke(t, true); invalidate() }
            MotionEvent.ACTION_CANCEL -> { dragging = false; onEnd?.invoke(t, false); invalidate() }
        }
        return true
    }
}
