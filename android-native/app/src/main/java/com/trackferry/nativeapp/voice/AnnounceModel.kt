package com.trackferry.nativeapp.voice

import android.content.Context
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.trackferry.nativeapp.TrackFerryApp
import com.trackferry.nativeapp.network.AdminApiHelper
import com.trackferry.nativeapp.stage.AuroraMood
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.sin

internal data class AnnounceSpeaker(val id: String, val name: String, val playing: Boolean, val stereo: Boolean)
internal data class AnnounceTargets(val speakers: List<AnnounceSpeaker>, val maxSeconds: Int, val unavailable: String)
internal data class AnnounceTarget(val id: String, val name: String, val state: String, val detail: String, val resumed: Boolean) {
    val says
        get() = when (state) {
            "waiting" -> "等待播放"
            "playing" -> "正在播"
            "done" -> if (resumed) "播完，接着放歌" else "播完了"
            "cancelled" -> "已停止"
            else -> "没播成"
        }
}
internal data class AnnounceJob(val id: String, val done: Boolean, val targets: List<AnnounceTarget>)

/** 上次的选择：记的是取消勾选的音箱，新添的音箱默认会播。音量 0 是跟随音箱。 */
internal data class AnnounceKept(val off: Set<String> = emptySet(), val volume: Int = 0, val chime: Boolean = true)

internal interface AnnounceServer {
    suspend fun targets(): AnnounceTargets
    suspend fun send(wav: ByteArray, speakers: List<AnnounceSpeaker>, volume: Int, chime: Boolean): AnnounceJob
    suspend fun state(id: String): AnnounceJob
    suspend fun stop(id: String): AnnounceJob
}

/** 打开着的麦克风。 */
internal interface Voice {
    val level: Float
    /** fresh：不要按下前缓着的那一小段（本机刚在外放音乐，里面录进了歌）。 */
    fun begin(fresh: Boolean = false)
    fun end(): ByteArray
    fun drop()
    fun close()
}

internal fun parseAnnounceTargets(o: JSONObject) = AnnounceTargets(
    (o.optJSONArray("speakers") ?: JSONArray()).let { a ->
        List(a.length()) { a.getJSONObject(it) }.map { AnnounceSpeaker(it.getString("id"), it.optString("name"), it.optBoolean("playing"), it.optBoolean("stereo")) }
    },
    o.optInt("max_seconds", 60),
    o.optString("unavailable"),
)

internal fun parseAnnounceJob(o: JSONObject) = AnnounceJob(
    o.getString("id"),
    o.optBoolean("done"),
    (o.optJSONArray("targets") ?: JSONArray()).let { a ->
        List(a.length()) { a.getJSONObject(it) }.map {
            AnnounceTarget(it.optString("device_id"), it.optString("name"), it.optString("state"), it.optString("detail"), it.optBoolean("resumed"))
        }
    },
)

private class LiveAnnounceServer(private val app: TrackFerryApp?) : AnnounceServer {
    private suspend fun ask(method: String, path: String) = AdminApiHelper.requestJson(app, method, path).getOrThrow()

    override suspend fun targets() = try {
        parseAnnounceTargets(ask("GET", "/api/announce"))
    } catch (e: Exception) {
        // 老版本服务器没有这个接口
        if (e is JSONException || e.message == "没有这个接口") AnnounceTargets(emptyList(), 0, "服务器还没有传声功能，更新服务器后再用") else throw e
    }

    override suspend fun send(wav: ByteArray, speakers: List<AnnounceSpeaker>, volume: Int, chime: Boolean): AnnounceJob {
        val query = speakers.joinToString("&") { "device=" + java.net.URLEncoder.encode(it.id, "UTF-8") }
        return parseAnnounceJob(AdminApiHelper.sendVoice(app, "/api/announce?$query&volume=$volume&chime=${if (chime) 1 else 0}", wav).getOrThrow())
    }

    override suspend fun state(id: String) = parseAnnounceJob(ask("GET", "/api/announce/$id"))
    override suspend fun stop(id: String) = parseAnnounceJob(ask("DELETE", "/api/announce/$id"))
}

/** 演示模式：虚构的音箱，按时间演一遍，不出声。 */
internal class DemoAnnounceServer : AnnounceServer {
    private var chosen = emptyList<AnnounceSpeaker>()
    private var steps = 0
    private var stopped = false
    private val speakers = listOf(AnnounceSpeaker("demo-1", "客厅小爱", true, false), AnnounceSpeaker("demo-2", "卧室小爱", false, false), AnnounceSpeaker("demo-3", "书房音箱", false, true))

    override suspend fun targets() = AnnounceTargets(speakers, 60, "")
    override suspend fun send(wav: ByteArray, speakers: List<AnnounceSpeaker>, volume: Int, chime: Boolean): AnnounceJob {
        chosen = speakers
        steps = 0
        stopped = false
        return now()
    }

    override suspend fun state(id: String) = now().also { steps++ }
    override suspend fun stop(id: String): AnnounceJob {
        stopped = true
        return now()
    }

    private fun now() = AnnounceJob("demo", stopped || steps > 8, chosen.map {
        AnnounceTarget(it.id, it.name, if (stopped) "cancelled" else if (steps > 8) "done" else if (steps > 1) "playing" else "waiting", "", it.playing)
    })
}

internal fun announceServer(app: TrackFerryApp?): AnnounceServer = if (AdminApiHelper.isLive(app)) LiveAnnounceServer(app) else DemoAnnounceServer()

internal fun loadAnnounceKept(context: Context): AnnounceKept = context.getSharedPreferences("announce", Context.MODE_PRIVATE).let {
    AnnounceKept(it.getStringSet("off", null).orEmpty().toSet(), it.getInt("volume", 0), it.getBoolean("chime", true))
}

internal fun saveAnnounceKept(context: Context, k: AnnounceKept) =
    context.getSharedPreferences("announce", Context.MODE_PRIVATE).edit().putStringSet("off", k.off).putInt("volume", k.volume).putBoolean("chime", k.chime).apply()

/** 传声面板的全部状态，规则与网页 `Announce.tsx` 一致：按住录，松手发，上滑取消。 */
internal class AnnounceModel(
    private val scope: CoroutineScope,
    private val server: AnnounceServer,
    kept: AnnounceKept,
    private val keep: (AnnounceKept) -> Unit,
    /** 暂停或接着放这台手机自己的音乐；返回原来是不是在放。 */
    private val pauseOwn: () -> Boolean = { false },
    private val resumeOwn: () -> Unit = {},
    private val tick: (strong: Boolean) -> Unit = {},
    private val clock: () -> Long = System::currentTimeMillis,
    /** 编码和上传在哪做；测试里换成测试调度器。 */
    private val work: CoroutineDispatcher = Dispatchers.IO,
) {
    enum class Phase { Idle, Live, Sending }
    enum class Trouble(val title: String, val says: String) {
        Denied("没有麦克风权限", "允许使用麦克风才能录音。"),
        Busy("麦克风被占用了", "关掉正在通话或录音的应用，再试一次。"),
    }

    var list by mutableStateOf<AnnounceTargets?>(null)
        private set
    var own by mutableStateOf(kept)
        private set
    var phase by mutableStateOf(Phase.Idle)
        private set
    var away by mutableStateOf(false)
        private set
    private var sending: Voice? = null
    private var rounds = 0
    var job by mutableStateOf<AnnounceJob?>(null)
        private set
    var trouble by mutableStateOf<Trouble?>(null)
    var bad by mutableStateOf(false)
        private set
    private var said by mutableStateOf<String?>(null)
    private var left by mutableIntStateOf(0)
    var voice by mutableStateOf<Voice?>(null)
        private set
    private var pressedAt: Long? = null
    private var paused = false
    private var ticker: Job? = null
    private var watcher: Job? = null

    val speakers get() = list?.speakers.orEmpty()
    val on get() = speakers.filter { it.id !in own.off }
    val playing get() = job?.done == false
    val idle get() = phase == Phase.Idle
    private val most get() = list?.maxSeconds?.takeIf { it > 0 } ?: 60

    val mood
        get() = when {
            phase == Phase.Live -> if (away) AuroraMood.Cancel else AuroraMood.Live
            trouble != null && !playing -> AuroraMood.Off
            phase == Phase.Sending || playing -> AuroraMood.Live
            else -> AuroraMood.Idle
        }

    fun level() = if (phase == Phase.Live) voice?.level ?: 0f else 0.28f + 0.16f * sin(clock() % 1_000_000 / 260f)

    val line: String
        get() {
            val j = job
            return when {
                phase == Phase.Live -> if (away) "松手取消" else if (left <= 10) "还能说 ${max(0, left)} 秒" else max(0, most - left).let { "正在听 ${it / 60}:${(it % 60).toString().padStart(2, '0')}" }
                phase == Phase.Sending -> "正在发到音箱…"
                playing -> if (j!!.targets.any { it.state == "playing" }) "正在音箱上播" else "音箱正在准备"
                j != null -> when {
                    j.targets.all { it.state == "failed" } -> "没播成"
                    j.targets.any { it.state == "failed" } -> "有音箱没播成"
                    j.targets.all { it.state == "cancelled" } -> "已停止"
                    else -> "播完了"
                }
                trouble != null -> trouble!!.title
                voice == null -> "正在打开麦克风"
                else -> "按住说话"
            }
        }

    private val broken get() = job?.takeIf { it.done }?.targets?.firstOrNull { it.state == "failed" && it.detail.isNotBlank() }
    val warns get() = idle && (bad || broken != null)

    val under: String
        get() = when {
            phase == Phase.Live -> if (away) "移回来继续录" else "松手发送，上滑取消"
            phase == Phase.Sending || playing -> ""
            said == null && broken != null -> "${broken!!.name}：${broken!!.detail}"
            trouble != null -> trouble!!.says
            said != null -> said!!
            job != null -> "按住可以再说一段"
            on.isEmpty() -> ""
            on.size == 1 -> "会在「${on[0].name}」上播"
            on.size == speakers.size -> "会在全部 ${on.size} 台音箱上播"
            else -> "会在 ${on.size} 台音箱上播"
        }

    private fun say(text: String?, isBad: Boolean = false) {
        said = text
        bad = isBad
    }

    fun set(next: AnnounceKept) {
        own = next
        keep(next)
    }

    fun flip(id: String) = set(own.copy(off = if (id in own.off) own.off - id else own.off + id))
    fun flipAll() = set(own.copy(off = if (on.size == speakers.size) speakers.map { it.id }.toSet() else emptySet()))

    fun show(targets: AnnounceTargets) {
        list = targets
        if (!usable) shut(trouble)
    }

    /** 音箱能收传声：这时才去要麦克风，不能传声时麦克风的灯不亮。 */
    val usable get() = list?.unavailable?.isEmpty() == true

    fun load() {
        scope.launch { runCatching { server.targets() }.onSuccess(::show).onFailure { say(it.message, true) } }
    }

    fun opened(v: Voice) {
        voice = v
        trouble = null
        if (!bad) say(null)
    }

    /** 麦克风被系统收走，或面板不在前台了。 */
    fun shut(why: Trouble? = null) {
        giveUp()
        voice?.let { if (it !== sending) it.close() }
        voice = null
        trouble = why
    }

    fun begin() {
        if (pressedAt != null || !idle) return
        val v = voice
        if (v == null) {
            if (trouble == null) say("正在打开麦克风，稍等")
            return
        }
        if (on.isEmpty()) return say("先选至少一台音箱", true)
        pressedAt = clock()
        paused = pauseOwn()
        v.begin(fresh = paused)
        tick(true)
        say(null) // 上一段的停止按钮留着，等新的一段真发出去才换
        away = false
        left = most
        phase = Phase.Live
        ticker = scope.launch {
            while (true) {
                delay(100)
                val at = pressedAt ?: break
                val rest = most - (clock() - at) / 1000f
                left = ceil(rest).toInt()
                if (rest <= 0) { finish(); break }
            }
        }
    }

    fun move(isAway: Boolean) {
        if (pressedAt == null || isAway == away) return
        away = isAway
        tick(false)
    }

    fun finish(drop: Boolean = false) {
        val at = pressedAt ?: return
        val v = voice ?: return
        if (drop || away) {
            giveUp()
            tick(false)
            return say("已取消，按住可以重录")
        }
        if (clock() - at < 350) {
            giveUp()
            return say("按住不放，说完再松手")
        }
        pressedAt = null
        phase = Phase.Sending
        tick(false)
        val to = on
        sending = v
        val round = ++rounds
        // 松手就算发出：面板关掉、退到后台也照样发完，本机音乐一定接着放
        scope.launch {
            try {
                withContext(NonCancellable) {
                    delay(140) // 最后一个字的尾音
                    val wav = withContext(work) { v.end() }
                    if (v !== voice) v.close() // 面板已关：录好的声音在手里，麦克风这就放开
                    goOn()
                    runCatching { withContext(work) { server.send(wav, to, own.volume, own.chime) } }
                        .onSuccess { if (round == rounds) { job = it; watch(it.id) } }
                        .onFailure { if (round == rounds) say(it.message, true) }
                }
            } finally {
                goOn()
                if (sending === v) sending = null
                if (v !== voice) v.close() // 发送中面板关了：发完再放麦克风
                if (round == rounds) phase = Phase.Idle
            }
        }
    }

    fun stop() {
        val id = job?.id ?: return
        scope.launch { runCatching { server.stop(id) }.onSuccess { if (job?.id == id) job = it } }
    }

    private fun giveUp() {
        if (pressedAt == null) return
        pressedAt = null
        voice?.drop()
        phase = Phase.Idle
        away = false
        goOn()
    }

    private fun goOn() {
        if (paused) resumeOwn()
        paused = false
    }

    private fun watch(id: String) {
        watcher?.cancel()
        watcher = scope.launch {
            var missed = 0
            while (playing) {
                delay(if (missed == 0) 450L else 900L)
                runCatching { server.state(id) }.onSuccess { missed = 0; if (playing && job?.id == id) job = it }.onFailure {
                    if (++missed > 8) {
                        job = null
                        say("不知道后来播得怎么样了", true)
                    }
                }
            }
        }
    }
}
