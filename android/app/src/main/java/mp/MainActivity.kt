package mp

import android.app.Activity
import android.content.Intent
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.*
import android.os.storage.StorageManager
import android.provider.Settings
import android.text.Editable
import android.text.TextWatcher
import android.view.*
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputMethodManager
import android.widget.*
import androidx.recyclerview.widget.*
import java.io.File
import kotlin.math.max

/** フォルダをたどって動画を選ぶ画面。 */
class MainActivity : Activity() {
    companion object {
        const val RECENT = "*recent"   // 「最近見た」の仮の場所
        const val ALL = "*all"         // 「すべての動画」の仮の場所
        val sorts = listOf("name" to "名前の順", "new" to "新しい順（ファイルの日時）", "recent" to "最近見た順", "size" to "大きい順")
        val zooms = listOf("最小" to 0.8, "小" to 0.9, "中" to 1.0, "大" to 1.2)
        /** 再生画面から一覧へ伝えたいこと。 */
        var message: String? = null
    }

    private val main = Handler(Looper.getMainLooper())
    private var look = Look.now
    private var dir = ""
    private val back = ArrayDeque<String>()
    private val scroll = HashMap<String, Parcelable?>()
    private var data = Listing(emptyList(), emptyList())
    private var shown: List<VideoItem> = emptyList()
    private var loading = false
    @Volatile private var gen = 0
    private var hadAccess = false

    private lateinit var root: FrameLayout
    private lateinit var title: TextView
    private lateinit var status: TextView
    private lateinit var places: LinearLayout
    private lateinit var search: EditText
    private lateinit var list: RecyclerView
    private lateinit var hint: TextView
    private lateinit var backBtn: Btn
    private lateinit var viewBtn: Btn
    private val adapter = Rows()

    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        root = FrameLayout(this)
        setContentView(root)
        root.setOnApplyWindowInsetsListener { _, i ->
            val x = i.getInsets(WindowInsets.Type.systemBars() or WindowInsets.Type.displayCutout() or WindowInsets.Type.ime())
            root.setPadding(x.left, x.top, x.right, x.bottom); WindowInsets.CONSUMED
        }
        onBackInvokedDispatcherCompat()
        dir = b?.getString("dir") ?: Store.s.lastDir.ifEmpty { ALL }
        if (dir != ALL && dir != RECENT && !File(dir).isDirectory) dir = ALL
        Thumbs.onReady = { id -> shown.indexOfFirst { it.id == id }.let { if (it >= 0) adapter.notifyItemChanged(it + data.dirs.size) } }
        build()
        Vlc.warm(this)
        if (Vlc.crashed) { Vlc.crashed = false; toast("前に再生中に止まったので、映像の回路を使わない再生に切りかえました。再生画面の歯車（設定）でもどせます。") }
    }

    override fun onSaveInstanceState(o: Bundle) { super.onSaveInstanceState(o); o.putString("dir", dir) }

    override fun onStart() {
        super.onStart()
        if (look !== Look.now) build()
        val ok = Environment.isExternalStorageManager()
        if (ok != hadAccess) { hadAccess = ok; build() }
        if (ok) reload(true)
        message?.let { toast(it); message = null }
    }
    override fun onStop() { super.onStop(); Store.saveNow() }
    override fun onDestroy() { if (isFinishing) Thumbs.onReady = null; gen++; super.onDestroy() }

    override fun onConfigurationChanged(c: android.content.res.Configuration) { super.onConfigurationChanged(c); if (hadAccess) { layoutList(); render() } }

    private fun toast(t: String) = Toast.makeText(this, t, Toast.LENGTH_LONG).show()

    // ---------------------------------------------------------------- 画面を組み立てる

    private fun build() {
        look = Look.now
        val k = look
        val q = if (::search.isInitialized) search.text.toString() else ""
        root.removeAllViews()
        root.background = k.bg("Bg")
        window.decorView.background = k.bg("Bg")
        if (!Environment.isExternalStorageManager()) { askAccess(); return }
        val z = Store.s.zoom.toFloat()

        val head = row().apply { pad(10, 8, 10, 4) }
        backBtn = Btn(this, k, "back", null).apply { contentDescription = "もどる"; setOnClickListener { goBack() } }
        head.addView(backBtn)
        val t = col()
        title = text("", 20f, k.c("Text"), true, 1); status = text("", 12f, k.c("Sub"), lines = 1)
        t.addView(title); t.addView(status, lp(MP, WC, t = 4))
        head.addView(t, lp(0, WC, 1f, l = 12, r = 8))
        head.addView(Btn(this, k, "gear", null).apply { contentDescription = "設定"; setOnClickListener { settings() } })

        val tools = row().apply { pad(10, 4, 10, 6) }
        val box = row().apply { background = k.bg("Field", k.radius("RField", 1.2f), "Line"); pad(12, 0, 4, 0) }
        box.addView(IconView(this, "search", k.c("Sub"), 18f))
        search = EditText(this).apply {
            hint = "名前で探す"; setHintTextColor(k.c("Sub")); setTextColor(k.c("Text")); textSize = 15f; background = null
            isSingleLine = true; imeOptions = EditorInfo.IME_ACTION_SEARCH; setText(q); pad(9, 0, 4, 0)
            addTextChangedListener(object : TextWatcher {
                override fun beforeTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) { }
                override fun onTextChanged(s: CharSequence?, a: Int, b: Int, c: Int) { }
                override fun afterTextChanged(s: Editable?) { main.removeCallbacks(find); main.postDelayed(find, 350) }
            })
            setOnEditorActionListener { _, _, _ -> leaveSearch(); true }
        }
        box.addView(search, lp(0, dp(42), 1f))
        tools.addView(box, lp(0, dp(42), 1f))
        tools.addView(Btn(this, k, "down", null).apply { contentDescription = "並べ方"; setOnClickListener { sortSheet() } }.also { it.icon!!.kind = "sort" }, lp(WC, WC, l = 7))
        viewBtn = Btn(this, k, "look", null).apply {
            contentDescription = "絵と一覧を切りかえる"
            setOnClickListener { Store.s.pictures = !Store.s.pictures; Store.save(); layoutList(); render() }
        }
        tools.addView(viewBtn, lp(WC, WC, l = 7))

        places = row().apply { pad(10, 2, 10, 6) }
        list = RecyclerView(this).apply { itemAnimator = null; clipToPadding = false; pad(10, 2, 10, 20) }
        if (k.drawer) list.addItemDecoration(object : RecyclerView.ItemDecoration() { // シネマは、行の間に細い線
            private val p = android.graphics.Paint().apply { color = k.c("RowLine") }
            override fun onDraw(c: android.graphics.Canvas, v: RecyclerView, s: RecyclerView.State) {
                if (!Store.s.pictures) for (i in 0 until v.childCount) v.getChildAt(i).let { c.drawRect(it.left.toFloat(), it.bottom - dp(1f).toFloat(), it.right.toFloat(), it.bottom.toFloat(), p) }
            }
        })
        list.adapter = adapter
        hint = text("", 14f, k.c("Sub")).apply { pad(24, 30, 24, 0); gravity = Gravity.CENTER_HORIZONTAL; setLineSpacing(0f, 1.3f) }

        val c = col()
        c.addView(head); c.addView(tools)
        c.addView(HorizontalScrollView(this).apply { isHorizontalScrollBarEnabled = false; addView(places) }, lp(MP, WC))
        if (k.ruled || k.drawer) c.addView(View(this).apply { setBackgroundColor(k.c("Line")) }, lp(MP, dp(1)))
        val f = FrameLayout(this)
        f.addView(list, fl(MP, MP)); f.addView(hint, fl(MP, WC))
        c.addView(f, lp(MP, 0, 1f))
        root.addView(c, fl(MP, MP))
        adapter.zoom = z
        layoutList(); loadPlaces(); render()
    }

    /** はじめの1回だけ：フォルダを見てよいかを、Android の設定で許してもらう。 */
    private fun askAccess() {
        val k = look
        val c = col().apply { gravity = Gravity.CENTER_HORIZONTAL; pad(28, 0, 28, 0) }
        c.addView(IconView(this, "folder", k.c("Accent"), 64f))
        c.addView(text("動画のフォルダを見る許可をください", 20f, k.c("Text"), true).apply { gravity = Gravity.CENTER }, lp(MP, WC, t = 18))
        c.addView(text("下のボタンを押すと、Android の設定が開きます。\n「すべてのファイルの管理権を付与」をオンにして、もどってください。\n\nこのアプリが動画を消したり書きかえたりすることはありません。インターネットにもつなぎません。", 14f, k.c("Sub")).apply { setLineSpacing(0f, 1.35f) }, lp(MP, WC, t = 14, b = 22))
        c.addView(Btn(this, k, null, "設定を開く", "Pri", 16f, 50).apply { setOnClickListener {
            try { startActivity(Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, Uri.parse("package:$packageName"))) }
            catch (_: Exception) { startActivity(Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION)) }
        } }, lp(MP, WC))
        root.addView(c, fl(MP, WC, Gravity.CENTER))
    }

    private fun loadPlaces() {
        places.removeAllViews()
        fun add(name: String, path: String, icon: String, mine: Boolean = false) {
            val b = Btn(this, look, icon, name, if (path == dir) "Act" else "Btn", 13.5f, 38)
            b.setOnClickListener { go(path) }
            if (mine) b.setOnLongClickListener { unpin(path); true }
            places.addView(b, lp(WC, dp(38), r = 7))
        }
        add("すべての動画", ALL, "all")
        add("最近見た", RECENT, "clock")
        for (f in Store.s.folders) add(File(f).name, f, "mark", true)
        for (v in volumes()) add(v.first, v.second, "drive")
        for ((n, d) in listOf("ダウンロード" to Environment.DIRECTORY_DOWNLOADS, "Movies" to Environment.DIRECTORY_MOVIES, "カメラ" to Environment.DIRECTORY_DCIM))
            File(Library.root, d).let { if (it.isDirectory) add(n, it.path, if (d == Environment.DIRECTORY_DCIM) "shot" else if (d == Environment.DIRECTORY_DOWNLOADS) "down" else "film") }
    }

    private fun volumes(): List<Pair<String, String>> = getSystemService(StorageManager::class.java).storageVolumes.mapNotNull { v ->
        val d = v.directory ?: return@mapNotNull null
        (if (v.isPrimary) "スマホの中" else v.getDescription(this) ?: "外のメモリ") to d.path
    }

    private fun unpin(p: String) { Sheet(this, File(p).name) { s ->
        row("登録をやめる（フォルダも動画も消えません）") { s.close(); Store.s.folders = Store.s.folders - p; Store.save(); loadPlaces() }
    } }

    // ---------------------------------------------------------------- フォルダを読む

    private val query get() = search.text.toString().trim()
    private val pageKey get() = "$dir|$query"
    private val find = Runnable { reload(false) }

    private fun go(to: String, remember: Boolean = true) {
        keepScroll()
        if (remember && to != dir) back.addLast(dir)
        dir = to
        if (search.text.isNotEmpty()) search.setText("")
        main.removeCallbacks(find)
        leaveSearch()
        if (to != RECENT) { Store.s.lastDir = to; Store.save() }
        data = Listing(emptyList(), emptyList())
        loadPlaces(); reload(false)
    }
    private fun keepScroll() { scroll[pageKey] = list.layoutManager?.onSaveInstanceState() }
    private fun leaveSearch() { search.clearFocus(); getSystemService(InputMethodManager::class.java).hideSoftInputFromWindow(root.windowToken, 0) }

    private fun parentOf(d: String): String? = if (d == ALL || d == RECENT || volumes().any { it.second == d }) null else File(d).parent

    private fun goBack() {
        when {
            search.text.isNotEmpty() -> { search.setText(""); leaveSearch() }
            back.isNotEmpty() -> go(back.removeLast(), false)
            parentOf(dir) != null -> go(parentOf(dir)!!, false)
            dir != ALL -> go(ALL, false)
            else -> finish()
        }
    }
    private fun onBackInvokedDispatcherCompat() {
        if (Build.VERSION.SDK_INT >= 33) onBackInvokedDispatcher.registerOnBackInvokedCallback(0) { if (hadAccess) goBack() else finish() }
    }
    @Deprecated("Android 12 まで用") override fun onBackPressed() { if (hadAccess) goBack() else finish() }

    private fun reload(keep: Boolean) {
        val g = ++gen
        val d = dir; val q = query
        loading = true
        if (!keep) render()
        val seen = if (d == RECENT) Store.seen().map { it.path } else emptyList()
        val vols = volumes().map { it.second }
        Thread({
            val r = try {
                when { d == RECENT -> Library.recent(seen, q); d == ALL -> Library.find(vols, q) { g != gen }; q != "" -> Library.find(listOf(d), q) { g != gen }; else -> Library.read(d) }
            } catch (x: Exception) { Store.log("read $d: $x"); Listing(emptyList(), emptyList(), "途中で読めなくなりました。") }
            main.post { if (g == gen) { loading = false; data = r; render(); if (!keep) scroll[pageKey]?.let { list.layoutManager?.onRestoreInstanceState(it) } ?: list.scrollToPosition(0) } }
        }, "read").start()
    }

    private fun render() {
        if (!::title.isInitialized) return
        val s = Store.s
        title.text = when (dir) { ALL -> "すべての動画"; RECENT -> "最近見た動画"; else -> volumes().firstOrNull { it.second == dir }?.first ?: File(dir).name }
        backBtn.isEnabled = search.text.isNotEmpty() || back.isNotEmpty() || parentOf(dir) != null || dir != ALL
        viewBtn.icon!!.kind = if (s.pictures) "all" else "look"
        val dirs = if (s.sort == "new") data.dirs.sortedByDescending { it.mtime } else data.dirs.sortedWith(compareBy(Library.byName) { it.name })
        shown = if (dir == RECENT) data.files else Library.sort(data.files, s.sort)
        status.text = if (loading && data.files.isEmpty()) (if (query == "") "読んでいます…" else "探しています…") else listOfNotNull(
            if (dirs.isNotEmpty()) "フォルダ ${dirs.size}" else null,
            if (shown.isNotEmpty()) "動画 ${shown.size} 本（${Fmt.size(shown.sumOf { it.size })}）" + (if (shown.size >= Library.FIND_MAX) " 多いので、ここまで" else "") else null).joinToString(" ・ ")
        adapter.rows = dirs + shown
        adapter.notifyDataSetChanged()
        hint.text = when {
            loading -> ""
            data.error != null -> data.error
            adapter.rows.isNotEmpty() -> ""
            query != "" -> "「$query」が名前に入っている動画はありません。"
            dir == RECENT -> "まだ見た動画がありません。"
            dir == ALL -> "このスマホの中に、動画が見つかりません。\n\nPC とケーブルでつなぎ、動画を「Movies」か「Download」のフォルダに写すと、ここに出ます。"
            else -> "このフォルダには、フォルダも動画もありません。"
        }
        hint.shown = hint.text.isNotEmpty()
    }

    private fun layoutList() {
        val w = resources.configuration.screenWidthDp
        list.layoutManager = if (Store.s.pictures) GridLayoutManager(this, max(1, (w / (185 * Store.s.zoom)).toInt())) else LinearLayoutManager(this)
        adapter.zoom = Store.s.zoom.toFloat()
        list.recycledViewPool.clear()
        list.adapter = adapter
    }

    private fun play(v: VideoItem, fromStart: Boolean = false) {
        keepScroll(); leaveSearch()
        PlayerActivity.open(this, v, if (dir == RECENT) Library.siblings(v) else shown, fromStart)
    }

    // ---------------------------------------------------------------- 一覧の行

    private inner class Holder(v: View) : RecyclerView.ViewHolder(v) {
        lateinit var icon: IconView; lateinit var iconBox: FrameLayout; lateinit var name: TextView; lateinit var info: TextView
        lateinit var bar: ProgressLine; var pic: ImageView? = null; var len: TextView? = null; lateinit var dots: View
    }

    private inner class Rows : RecyclerView.Adapter<Holder>() {
        var rows: List<Entry> = emptyList()
        var zoom = 1f
        override fun getItemCount() = rows.size
        override fun getItemViewType(p: Int) = if (Store.s.pictures) 1 else 0

        override fun onCreateViewHolder(p: ViewGroup, type: Int): Holder {
            val k = look; val c = this@MainActivity
            fun z(x: Number) = dp(x.toFloat() * zoom)
            val rad = k.radius("RRow")
            val o: LinearLayout
            val h: Holder
            if (type == 1) {
                o = col(); h = Holder(o)
                val f = FrameLayout(c).apply { background = k.bg("Panel", rad); clipToOutline = true }
                h.icon = IconView(c, "film", 0, 34f); f.addView(h.icon, fl(WC, WC, Gravity.CENTER))
                h.pic = ImageView(c).apply { scaleType = ImageView.ScaleType.CENTER_CROP }; f.addView(h.pic, fl(MP, MP))
                h.len = text("", 11f * zoom, -1, true).apply { background = GradientDrawable().apply { setColor(0xB0000000.toInt()); cornerRadius = dp(4).toFloat() }; pad(5, 3, 5, 3) }
                f.addView(h.len, fl(WC, WC, Gravity.BOTTOM or Gravity.RIGHT, r = 6, b = 8))
                h.bar = ProgressLine(c); f.addView(h.bar, fl(MP, dp(4), Gravity.BOTTOM))
                val w = object : FrameLayout(c) { override fun onMeasure(a: Int, b: Int) = super.onMeasure(a, MeasureSpec.makeMeasureSpec(MeasureSpec.getSize(a) * 9 / 16, MeasureSpec.EXACTLY)) }
                w.addView(f, fl(MP, MP)); o.addView(w, lp(MP, WC))
                h.iconBox = f
                val r = row(); val t = col()
                h.name = text("", 13.5f * zoom, k.c("Text"), lines = 2); h.info = text("", 11.5f * zoom, k.c("Sub"), lines = 1)
                t.addView(h.name); t.addView(h.info, lp(MP, WC, t = 3)); r.addView(t, lp(0, WC, 1f))
                h.dots = dots(); r.addView(h.dots, lp(dp(34), dp(40)))
                o.addView(r, lp(MP, WC, l = 3, t = 6))
                o.layoutParams = GridLayoutManager.LayoutParams(MP, WC).apply { setMargins(dp(5), dp(4), dp(5), dp(10)) }
                o.background = press(k, null, rad)
            } else {
                o = row(); h = Holder(o)
                o.background = press(k, k.bg("RowBg", rad), rad); o.pad(10, 0, 2, 0); o.minimumHeight = z(60)
                h.iconBox = FrameLayout(c); h.icon = IconView(c, "film", 0, 21f * zoom)
                h.iconBox.addView(h.icon, fl(WC, WC, Gravity.CENTER)); o.addView(h.iconBox, lp(z(34), z(34), r = 11))
                val t = col(); t.pad(0, 9, 0, 9)
                h.name = text("", 14.5f * zoom, k.c("Text"), lines = 2); h.info = text("", 11.5f * zoom, k.c("Sub"), lines = 1)
                h.bar = ProgressLine(c)
                t.addView(h.name); t.addView(h.info, lp(MP, WC, t = 4)); t.addView(h.bar, lp(MP, dp(3), t = 6))
                o.addView(t, lp(0, WC, 1f)); h.dots = dots(); o.addView(h.dots, lp(dp(42), z(56)))
                o.layoutParams = RecyclerView.LayoutParams(MP, WC).apply { bottomMargin = if (k.drawer) 0 else dp(if (k.ruled) 3 else 6) }
            }
            o.setOnClickListener { rows.getOrNull(h.bindingAdapterPosition)?.let { if (it is FolderItem) go(it.path) else play(it as VideoItem) } }
            val menu = { rows.getOrNull(h.bindingAdapterPosition)?.let(::menu); Unit }
            o.setOnLongClickListener { menu(); true }
            h.dots.setOnClickListener { menu() }
            return h
        }

        private fun dots() = FrameLayout(this@MainActivity).apply {
            addView(IconView(context, "dots", look.c("Sub"), 20f), fl(WC, WC, Gravity.CENTER)); background = press(look, null, look.radius("RItem")); contentDescription = "メニュー"
        }

        override fun onBindViewHolder(h: Holder, p: Int) {
            val e = rows[p]; val k = look
            val folder = e is FolderItem
            h.icon.kind = if (folder) "folder" else "film"
            h.icon.color = k.c(if (folder) "FolderIc" else "FilmIc")
            if (h.pic == null) h.iconBox.background = k.bg(if (folder) "FolderBox" else "FilmBox", k.radius("RRow", 0.6f))
            if (e is VideoItem) {
                val r = e.rec
                h.name.text = if (h.pic == null) e.fileName else e.name
                val seen = when { r == null -> null; r.done -> "見終わり"; r.watching -> Fmt.time(r.pos) + " まで見た"; else -> null }
                val len = if (r != null && r.dur > 0) Fmt.time(r.dur) else null
                h.info.text = (if (h.pic == null) listOfNotNull(seen, len, Fmt.size(e.size), Fmt.date(e.mtime)) else listOfNotNull(seen, Fmt.size(e.size))).joinToString(" ・ ")
                val ratio = if (r != null && r.watching && r.dur > 0) (r.pos / r.dur).toFloat() else 0f
                h.bar.set(ratio); h.bar.shown = ratio > 0
                h.pic?.setImageBitmap(Thumbs.get(e)); h.len?.let { it.text = len ?: ""; it.shown = len != null }
                h.itemView.contentDescription = null
            } else {
                h.name.text = e.name; h.info.text = if (e.mtime > 0) Fmt.date(e.mtime) else "フォルダ"; h.bar.shown = false
                h.pic?.setImageBitmap(null); h.len?.shown = false
            }
        }
    }

    private inner class ProgressLine(c: android.content.Context) : View(c) {
        private var r = 0f; private val bar = Look.bar()
        private val p = android.graphics.Paint().apply { color = 0x30FFFFFF }
        fun set(x: Float) { r = x; invalidate() }
        override fun onDraw(c: android.graphics.Canvas) {
            c.drawRect(0f, 0f, width.toFloat(), height.toFloat(), p)
            bar.setBounds(0, 0, (width * r).toInt(), height); bar.draw(c)
        }
    }

    private fun menu(e: Entry) {
        Sheet(this, if (e is VideoItem) e.fileName else e.name) { s ->
            fun item(icon: String, t: String, a: () -> Unit) = Item(icon, t, Unit) { s.close(); a() }
            if (e is FolderItem) {
                section("フォルダ", item("folder", "開く") { go(e.path) },
                    if (e.path in Store.s.folders) item("mark", "上の並びから外す") { Store.s.folders = Store.s.folders - e.path; Store.save(); loadPlaces() }
                    else item("mark", "上の並びに登録する") { Store.s.folders = Store.s.folders + e.path; Store.save(); loadPlaces() })
            } else if (e is VideoItem) {
                val r = e.rec
                section("動画", item("play", "再生する") { play(e) },
                    if (r?.watching == true) item("b10", "はじめから再生する") { play(e, true) } else null,
                    if (r?.done != true) item("mark", "見終わりにする") { Store.rec(e).apply { done = true; pos = 0.0 }; Store.save(); render() } else null,
                    if (r?.watching == true || r?.done == true) item("clock", "まだ見ていないことにする") { Store.rec(e).apply { done = false; pos = 0.0 }; Store.save(); render() } else null,
                    if (File(e.path).parent != dir) item("folder", "この動画のフォルダを開く") { File(e.path).parent?.let { go(it) } } else null)
                head("場所：" + (File(e.path).parent ?: "").replace(Library.root.path, "スマホの中"))
            }
        }
    }

    // ---------------------------------------------------------------- 設定

    private fun sortSheet() { Sheet(this, "並べ方") { s -> for ((key, n) in sorts) row(n, Store.s.sort == key) { s.close(); Store.s.sort = key; Store.save(); render(); list.scrollToPosition(0) } } }

    private fun settings() { Sheet(this, "設定") { s ->
        section("画面",
            Item("look", "見た目", Look.now.name) { s.close(); lookSheet() },
            Item("color", "シークバーの色", dot()) { s.close(); barSheet() },
            Item("text", "一覧の文字の大きさ", zooms.minBy { Math.abs(it.second - Store.s.zoom) }.first) { s.close(); zoomSheet() })
        section("そのほか",
            Item("help", "うまく動かないときの記録を送る") { s.close(); sendLog() })
        head("MediaPlayer Android版 v" + packageManager.getPackageInfo(packageName, 0).versionName + "\nGPL-2.0-or-later ・ 再生の部品：VLC（VideoLAN）")
    } }
    private fun lookSheet() { Sheet(this, "見た目") { s -> looks { s.close(); Store.s.look = it.key; Store.save(); build(); lookSheet() } } }
    private fun barSheet() { Sheet(this, "シークバーの色") { s -> barColors { s.close(); layoutList(); barSheet() } } }
    private fun zoomSheet() { Sheet(this, "一覧の文字の大きさ") { s -> for ((n, z) in zooms) row(n, Math.abs(Store.s.zoom - z) < 0.01) { s.close(); Store.s.zoom = z; Store.save(); layoutList() } } }

    private fun sendLog() {
        val t = try { Store.logFile.readText().takeLast(20000) } catch (_: Exception) { "" }
        startActivity(Intent.createChooser(Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, "${Build.MODEL} / Android ${Build.VERSION.RELEASE}\n" + t.ifEmpty { "記録はありません" }), "記録を送る"))
    }
}
