package com.trackferry.nativeapp.voice

import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.log10

/** 录音的纯计算部分：与网页 `web/src/voice/pcm.ts` 同一套规则。 */
internal object VoiceWav {
    /** 单声道 16 位 PCM 加上 WAV 头。 */
    fun encode(parts: List<ShortArray>, rate: Int): ByteArray {
        val samples = parts.sumOf { it.size }
        val out = ByteBuffer.allocate(44 + samples * 2).order(ByteOrder.LITTLE_ENDIAN)
        out.put("RIFF".toByteArray()).putInt(36 + samples * 2).put("WAVEfmt ".toByteArray())
        out.putInt(16).putShort(1).putShort(1).putInt(rate).putInt(rate * 2).putShort(2).putShort(16)
        out.put("data".toByteArray()).putInt(samples * 2)
        parts.forEach { part -> part.forEach(out::putShort) }
        return out.array()
    }

    /** 这一小段听起来多响，0 到 1：轻声说话也有起伏，大喊不会顶死。 */
    fun loudness(samples: ShortArray, count: Int = samples.size): Float {
        if (count <= 0) return 0f
        var sum = 0.0
        for (i in 0 until count) {
            val v = samples[i] / 32768.0
            sum += v * v
        }
        return ((10 * log10(sum / count + 1e-10) + 52) / 38).coerceIn(0.0, 1.0).toFloat()
    }
}
