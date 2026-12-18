package com.trackferry.tv

import kotlinx.coroutines.launch
import kotlinx.coroutines.Dispatchers
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import android.widget.Toast
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.ui.text.font.FontFamily
import kotlinx.coroutines.delay
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.focusProperties
import androidx.compose.foundation.focusGroup
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.tv.material3.Text

@Composable
internal fun StagePanel(modifier: Modifier = Modifier, padding: Dp = 14.dp, content: @Composable BoxScope.() -> Unit) {
    val shape = RoundedCornerShape(19.dp)
    Box(modifier.clip(shape).background(Brush.verticalGradient(listOf(Color(0x29E3F5FA), Color(0x25233642), Color(0x45283949))))
        .border(1.dp, Brush.verticalGradient(listOf(Color(0x60BDEDF4), Color(0x247CACC3), Color(0x37DDA18D))), shape)
        .padding(padding), content = content)
}

private enum class Item { Server, Favorites, Sound, HomeQuality, AwayQuality, Screen, Update, About }

/**
 * 设置：左边一列设置项，各自写着现在的值；右边是光标所在那一项的选项，用中的打勾。
 * 像电视系统自己的设置，按右进选项，按左回列表。
 */
@OptIn(androidx.compose.ui.ExperimentalComposeUiApi::class)
@Composable
internal fun TvMineScreen(nas: NasConnection, shelf: Shelf?, busy: Boolean, gutter: Dp, short: Boolean,
                          open: (Collection) -> Unit, settings: () -> Unit) {
    val context = LocalContext.current
    val favorites = shelf?.collections?.firstOrNull { it.source == "favorites" }
    val link = nas.link
    val version = remember(context) { TvUpdate.installed(context) }
    val sound by SoundSettings.preset.collectAsState()
    val awake by ScreenSettings.awake.collectAsState()
    val step by TvUpdate.step.collectAsState()
    var shown by remember { mutableStateOf(Item.Server) }
    val first = remember { FocusRequester() }
    val current = remember { FocusRequester() }
    LaunchedEffect(Unit) { withFrameNanos {}; runCatching { first.requestFocus() } }
    LaunchedEffect(nas) {
        val now = TvUpdate.step.value
        if (now is TvUpdate.Step.Idle || now is TvUpdate.Step.Current || now is TvUpdate.Step.Failed) TvUpdate.launch { TvUpdate.check(context, nas) }
    }
    // Back from the system screen that allows installing: carry on by itself.
    LaunchedEffect(step is TvUpdate.Step.Permission) {
        while (TvUpdate.step.value is TvUpdate.Step.Permission) { delay(1_000); TvUpdate.launch { TvUpdate.resume(context, nas) } }
    }
    val both = link.hasBothRoutes
    val items = buildList {
        add(Item.Server); add(Item.Favorites); add(Item.Sound); add(Item.HomeQuality)
        if (both) add(Item.AwayQuality)
        add(Item.Screen); add(Item.Update); add(Item.About)
    }
    fun value(item: Item): String = when (item) {
        Item.Server -> if (link.server.web) "在外" else "在家直连"
        Item.Favorites -> favorites?.let { "${it.count} 首" } ?: if (busy) "读取中" else ""
        Item.Sound -> eqPreset(sound).label
        Item.HomeQuality -> qualityName(if (both) link.homeKbps else link.activeKbps)
        Item.AwayQuality -> qualityName(link.awayKbps)
        Item.Screen -> if (awake) "播放时不进" else "按系统设置"
        Item.Update -> when (val s = step) {
            is TvUpdate.Step.Available -> "有新版 ${s.version}"
            is TvUpdate.Step.Current -> "已是最新"
            is TvUpdate.Step.Failed -> "没检查成"
            TvUpdate.Step.Idle, TvUpdate.Step.Checking -> "检查中"
            else -> "更新中"
        }
        Item.About -> version
    }
    fun title(item: Item): String = when (item) {
        Item.Server -> link.server.name
        Item.Favorites -> "我喜欢的音乐"
        Item.Sound -> "音效"
        Item.HomeQuality -> if (both) "音质 · 在家" else "音质"
        Item.AwayQuality -> "音质 · 在外"
        Item.Screen -> "屏保"
        Item.Update -> "应用更新"
        Item.About -> "关于"
    }
    val group = mapOf(Item.Server to "曲库", Item.Sound to "播放", Item.Update to "这台电视")
    Row(Modifier.fillMaxSize().padding(horizontal = gutter), horizontalArrangement = Arrangement.spacedBy(if (short) 28.dp else 48.dp)) {
        Column(Modifier.weight(.92f).fillMaxHeight().verticalScroll(rememberScrollState()).padding(top = 4.dp, bottom = 36.dp)) {
            Text("设置", color = Ink, fontFamily = FontFamily.SansSerif, fontSize = if (short) 26.sp else 34.sp, fontWeight = FontWeight.SemiBold,
                modifier = Modifier.padding(start = 14.dp, bottom = if (short) 6.dp else 12.dp))
            items.forEach { item ->
                group[item]?.let { Text(it, color = Muted.copy(alpha = .8f), fontSize = 13.sp, modifier = Modifier.padding(start = 14.dp, top = if (item == Item.Server) 0.dp else 14.dp, bottom = 4.dp)) }
                SettingRow(title(item), value(item), shown == item, if (item == Item.Server) Modifier.focusRequester(first) else Modifier,
                    onFocus = { shown = item }) {
                    when (item) {
                        Item.Server -> settings()
                        Item.Favorites -> favorites?.let(open)
                        else -> {}
                    }
                }
            }
        }
        // → from the list lands on the option in use, the way the TV's own settings do.
        val choosing = shown in listOf(Item.Sound, Item.HomeQuality, Item.AwayQuality, Item.Screen)
        Column(Modifier.weight(1.08f).fillMaxHeight().focusProperties { enter = { if (choosing) current else FocusRequester.Default } }.focusGroup()
            .verticalScroll(rememberScrollState()).padding(top = if (short) 44.dp else 62.dp, bottom = 36.dp),
            verticalArrangement = Arrangement.spacedBy(6.dp)) {
            when (shown) {
                Item.Server -> Detail(link.server.name, "${if (link.server.web) "在外" else "在家直连"} · ${link.server.address.host}") {
                    Text(if (both) "在家、在外两个地址都已保存，出门会自己换过去。" else "还只有一个地址。加上在外地址，出门也能听。", color = Ink.copy(alpha = .86f), fontSize = 17.sp)
                    Box(Modifier.height(10.dp))
                    TvButton("打开连接设置", onClick = settings)
                }
                Item.Favorites -> Detail("我喜欢的音乐", favorites?.let { "${it.count} 首" } ?: "") {
                    TvButton("打开", enabled = favorites != null) { favorites?.let(open) }
                }
                Item.Sound -> Detail("音效", "只作用于这台电视。小爱音箱自己解码，收不到这里的音效。") {
                    EQ_PRESETS.forEach { p -> OptionRow(p.label, p.name == sound, current) { SoundSettings.choose(context, p.name) } }
                }
                Item.HomeQuality, Item.AwayQuality -> {
                    val away = shown == Item.AwayQuality || !both && link.server.web
                    val chosen = if (away) link.awayKbps else link.homeKbps
                    Detail(title(shown), "曲库里的歌按这个音质送到电视，从下一首开始。") {
                        QUALITIES.forEach { (kbps, name) -> OptionRow(name, kbps == chosen, current) { chooseQuality(context, nas, away, kbps) } }
                    }
                }
                Item.Screen -> Detail("屏保", "暂停以后，照系统设置的时间进屏保。") {
                    OptionRow("播放时不进屏保", awake, current) { ScreenSettings.choose(context, true) }
                    OptionRow("按系统设置", !awake, current) { ScreenSettings.choose(context, false) }
                }
                Item.Update -> Detail("应用更新", "当前 $version，新版核对签名后才安装") { UpdateBody(nas, version) }
                Item.About -> Detail("关于", "") {
                    Text("TrackFerry TV $version · ${TvUpdate.abi}", color = Ink, fontSize = 18.sp)
                    Text("作者 madrays · MIT 许可开源", color = Muted, fontSize = 16.sp)
                    Text("github.com/madrays/trackferry", color = Teal, fontSize = 16.sp)
                }
            }
        }
    }
}

private val QUALITIES = listOf(0 to "原文件", 320 to "320k", 192 to "192k", 128 to "128k")
private fun qualityName(kbps: Int) = QUALITIES.firstOrNull { it.first == kbps }?.second ?: "${kbps}k"

private fun chooseQuality(context: android.content.Context, nas: NasConnection, away: Boolean, kbps: Int) {
    val now = NasPlayback.connection?.takeIf { it.link.token == nas.link.token } ?: return
    val next = NasConnection(if (away) now.link.copy(awayKbps = kbps) else now.link.copy(homeKbps = kbps))
    if (next.link == now.link) return
    NasPlayback.connection = next
    NasPlayback.relocated.value = next
    kotlinx.coroutines.CoroutineScope(Dispatchers.IO).launch { runCatching { TvCredentials(context).save(next.link) } }
}

/** 一个设置项：名字在左，现在的值在右。右边正显示它的选项时，左边亮一条细线。 */
@Composable
private fun SettingRow(title: String, value: String, shown: Boolean, modifier: Modifier, onFocus: () -> Unit, onClick: () -> Unit) {
    var focused by remember { mutableStateOf(false) }
    StageTile(modifier.fillMaxWidth().height(58.dp).onFocusChanged { focused = it.isFocused; if (it.isFocused) onFocus() }, quiet = true, onClick = onClick) {
        Row(Modifier.fillMaxSize(), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.width(3.dp).height(24.dp).clip(RoundedCornerShape(2.dp)).background(if (shown && !focused) Teal else Color.Transparent))
            Row(Modifier.weight(1f).padding(horizontal = 11.dp), horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
                FitText(title, Modifier.weight(1f), color = Ink, fontSize = 19.sp, fontWeight = if (focused) FontWeight.SemiBold else FontWeight.Medium)
                Text(value, color = if (focused) Ink.copy(alpha = .86f) else Muted, fontSize = 16.sp, maxLines = 1)
            }
        }
    }
}

/** 右边：这一项的名字、一句说明，下面是选项。 */
@Composable
private fun Detail(title: String, about: String, content: @Composable () -> Unit) {
    Text(title, color = Ink, fontSize = 26.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(start = 14.dp))
    if (about.isNotBlank()) Text(about, color = Muted, fontSize = 15.sp, modifier = Modifier.padding(start = 14.dp, bottom = 10.dp))
    Column(verticalArrangement = Arrangement.spacedBy(2.dp)) { content() }
}

/** 一个选项：用中的打勾。 */
@Composable
private fun OptionRow(label: String, chosen: Boolean, focus: FocusRequester, onClick: () -> Unit) {
    var focused by remember { mutableStateOf(false) }
    StageTile((if (chosen) Modifier.focusRequester(focus) else Modifier).fillMaxWidth().height(54.dp).onFocusChanged { focused = it.isFocused }, quiet = true, onClick = onClick) {
        Row(Modifier.fillMaxSize().padding(horizontal = 14.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(label, Modifier.weight(1f), color = if (chosen) Ink else Ink.copy(alpha = .78f), fontSize = 18.sp,
                fontWeight = if (chosen) FontWeight.SemiBold else FontWeight.Normal)
            if (chosen) Tick(if (focused) Ink else Teal)
        }
    }
}

/** 应用更新：现在到哪一步，下载时的进度，和该按的那个按钮。 */
@Composable
private fun UpdateBody(nas: NasConnection, version: String) {
    val context = LocalContext.current
    val step by TvUpdate.step.collectAsState()
    Column(Modifier.padding(start = 14.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        fun pct(done: Long, total: Long) = if (total > 0) " ${(done * 100 / total).coerceIn(0, 100)}%" else ""
        val (line, fraction) = when (val s = step) {
            TvUpdate.Step.Idle, TvUpdate.Step.Checking -> "正在问服务器有没有新版…" to null
            is TvUpdate.Step.Current -> (if (s.version == version) "已是最新版" else "已是最新版（服务器 ${s.version}）") to null
            is TvUpdate.Step.Available -> "服务器已经是 ${s.version}，这台电视可以跟上${if (s.size > 0) "（${s.size / 1_048_576 + 1} MB）" else ""}" to null
            is TvUpdate.Step.Preparing -> "服务器正在取 ${s.version} 并核对签名${pct(s.done, s.total)}" to s.total.takeIf { it > 0 }?.let { s.done.toFloat() / it }
            is TvUpdate.Step.Downloading -> "正在下载 ${s.version}${pct(s.done, s.total)}" to s.total.takeIf { it > 0 }?.let { s.done.toFloat() / it }
            is TvUpdate.Step.Installing -> "已交给系统安装，按屏幕上的提示确认" to 1f
            is TvUpdate.Step.Permission -> "要先允许 TrackFerry 安装应用，允许后会自己接着装" to null
            is TvUpdate.Step.Failed -> s.message to null
        }
        Text(line, color = if (step is TvUpdate.Step.Failed) Accent else Ink.copy(alpha = .9f), fontSize = 17.sp)
        if (fraction != null) {
            val shown = remember { mutableLongStateOf(0) }
            shown.longValue = (fraction.coerceIn(0f, 1f) * 1000).toLong()
            FishTrack(shown, 1000, Modifier.fillMaxWidth(), fish = 22.dp)
        }
        when (val s = step) {
            is TvUpdate.Step.Available -> TvButton("更新到 ${s.version}", primary = true) { TvUpdate.launch { TvUpdate.install(context, nas) } }
            is TvUpdate.Step.Permission -> TvButton("去允许", primary = true) {
                if (!TvUpdate.askPermission(context)) Toast.makeText(context, "请在系统设置的“安装未知应用”里允许 TrackFerry", Toast.LENGTH_LONG).show()
            }
            is TvUpdate.Step.Failed -> TvButton("重试", primary = true) {
                TvUpdate.launch { if (s.version.isNotEmpty()) TvUpdate.install(context, nas) else TvUpdate.check(context, nas) }
            }
            is TvUpdate.Step.Current -> TvButton("再检查一次") { TvUpdate.launch { TvUpdate.check(context, nas) } }
            else -> {}
        }
    }
}

@Composable
internal fun SoundPanel(short: Boolean, modifier: Modifier = Modifier) {
    val context = LocalContext.current
    val chosen by SoundSettings.preset.collectAsState()
    StagePanel(modifier.fillMaxWidth(), padding = 14.dp) {
        Column(verticalArrangement = Arrangement.spacedBy(9.dp)) {
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
                StageIcon(TvGlyph.Volume, Modifier.size(18.dp), Teal)
                Text("音效", color = Ink, fontSize = 18.sp, fontWeight = FontWeight.SemiBold)
                Text("和网页里的预设一样，只作用于这台电视", color = Muted, fontSize = 12.sp)
            }
            EQ_PRESETS.chunked(4).forEach { row ->
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    row.forEach { p -> PresetChip(p.label, p.name == chosen, Modifier.weight(1f)) { SoundSettings.choose(context, p.name) } }
                }
            }
            if (!short) Text("小爱音箱自己解码播放，收不到这里的音效。", color = Muted, fontSize = 12.sp)
        }
    }
}

/** One preset: the one in use is lit teal with a dot, plain to see from the sofa; focus is the warm fill. */
@Composable
private fun PresetChip(label: String, chosen: Boolean, modifier: Modifier, onClick: () -> Unit) {
    var focused by remember { mutableStateOf(false) }
    val shape = RoundedCornerShape(22.dp)
    androidx.tv.material3.Surface(onClick = onClick, modifier = modifier.tapToClick(onClick = onClick).height(44.dp).onFocusChanged { focused = it.isFocused }
        .then(if (chosen && !focused) Modifier.border(1.5.dp, FishLow, shape) else Modifier),
        shape = androidx.tv.material3.ClickableSurfaceDefaults.shape(shape),
        colors = androidx.tv.material3.ClickableSurfaceDefaults.colors(
            containerColor = if (chosen) FishLow.copy(alpha = .26f) else Glass, contentColor = if (chosen) Color(0xFFD9F3FA) else Ink,
            focusedContainerColor = Accent, focusedContentColor = Backdrop),
        scale = androidx.tv.material3.ClickableSurfaceDefaults.scale(focusedScale = 1.05f, pressedScale = .98f)) {
        Row(Modifier.fillMaxSize(), horizontalArrangement = Arrangement.spacedBy(7.dp, Alignment.CenterHorizontally), verticalAlignment = Alignment.CenterVertically) {
            if (chosen) Box(Modifier.size(7.dp).clip(CircleShape).background(if (focused) Backdrop else FishLow))
            Text(label, fontSize = 15.sp, fontWeight = if (chosen) FontWeight.Bold else FontWeight.Medium, maxLines = 1)
        }
    }
}
