package com.trackferry.nativeapp.voice

import android.annotation.SuppressLint
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import kotlin.concurrent.thread

/**
 * 传声面板开着时一直开着的麦克风：按下时连同前面一小段一起录，第一个字不会丢。
 * 关掉面板或退到后台就释放。
 */
internal class VoiceRecorder private constructor(
    private val record: AudioRecord,
    private val rate: Int,
    private val onLost: () -> Unit,
) : Voice {
    @Volatile
    override var level = 0f
        private set

    @Volatile
    private var open = true
    private val lock = Any()
    private var recording = false
    private val lead = ArrayDeque<ShortArray>()
    private var parts = mutableListOf<ShortArray>()

    private val worker = thread(name = "tf-voice", isDaemon = true) {
        val buffer = ShortArray(rate / 50)
        val keep = LEAD_MS / 20
        while (open) {
            val n = record.read(buffer, 0, buffer.size)
            if (n <= 0) {
                if (n < 0 && open) onLost() // close() 先把 open 置否，关掉后的读错不算失麦
                if (n < 0) break
                continue
            }
            level = VoiceWav.loudness(buffer, n)
            val part = buffer.copyOf(n)
            synchronized(lock) {
                if (recording) parts.add(part) else {
                    lead.addLast(part)
                    if (lead.size > keep) lead.removeFirst()
                }
            }
        }
        runCatching { record.stop() }
        record.release()
    }

    override fun begin(fresh: Boolean) = synchronized(lock) {
        parts = if (fresh) mutableListOf() else lead.toMutableList()
        lead.clear()
        recording = true
    }

    /** 结束录音，交出 WAV。编码在锁外做，不卡采集线程。 */
    override fun end(): ByteArray {
        val got = synchronized(lock) {
            recording = false
            parts.also { parts = mutableListOf() }
        }
        return VoiceWav.encode(got, rate)
    }

    override fun drop() = synchronized(lock) {
        recording = false
        parts = mutableListOf()
    }

    /** 立刻停掉底层录音：阻塞着的 read 随之返回，麦克风马上让出来；之后不再回报失麦。 */
    override fun close() {
        open = false
        runCatching { record.stop() }
        worker.interrupt()
    }

    companion object {
        private const val LEAD_MS = 180

        /** 打开麦克风；占用或硬件不支持时返回 null。调用前要已拿到录音权限。 */
        @SuppressLint("MissingPermission")
        fun open(onLost: () -> Unit): VoiceRecorder? {
            for (rate in intArrayOf(24_000, 48_000, 44_100, 16_000)) {
                val min = AudioRecord.getMinBufferSize(rate, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
                if (min <= 0) continue
                val record = runCatching {
                    AudioRecord(MediaRecorder.AudioSource.MIC, rate, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, maxOf(min, rate / 5) * 2)
                }.getOrNull() ?: continue
                if (record.state == AudioRecord.STATE_INITIALIZED) {
                    runCatching { record.startRecording() }
                    if (record.recordingState == AudioRecord.RECORDSTATE_RECORDING) return VoiceRecorder(record, rate, onLost)
                }
                record.release()
            }
            return null
        }
    }
}
