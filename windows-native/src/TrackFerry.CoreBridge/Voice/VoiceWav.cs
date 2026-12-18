using System.Buffers.Binary;
using System.Text;

namespace TrackFerry.CoreBridge.Voice;

/// <summary>录音的纯计算部分：与网页 <c>web/src/voice/pcm.ts</c> 同一套规则。</summary>
public static class VoiceWav
{
    /// <summary>单声道 16 位 PCM 加上 WAV 头。</summary>
    public static byte[] Encode(IReadOnlyList<short[]> parts, int rate)
    {
        var samples = parts.Sum(p => p.Length);
        var wav = new byte[44 + samples * 2];
        var head = wav.AsSpan();
        Encoding.ASCII.GetBytes("RIFF").CopyTo(head);
        BinaryPrimitives.WriteInt32LittleEndian(head[4..], 36 + samples * 2);
        Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(head[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(head[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(head[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(head[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(head[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(head[28..], rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(head[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(head[34..], 16);
        Encoding.ASCII.GetBytes("data").CopyTo(head[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(head[40..], samples * 2);
        var at = 44;
        foreach (var part in parts)
            foreach (var s in part)
            {
                BinaryPrimitives.WriteInt16LittleEndian(head[at..], s);
                at += 2;
            }
        return wav;
    }

    /// <summary>这一小段听起来多响，0 到 1：轻声说话也有起伏，大喊不会顶死。</summary>
    public static float Loudness(ReadOnlySpan<short> samples)
    {
        if (samples.Length == 0) return 0;
        var sum = 0.0;
        foreach (var s in samples)
        {
            var v = s / 32768.0;
            sum += v * v;
        }
        return (float)Math.Clamp((10 * Math.Log10(sum / samples.Length + 1e-10) + 52) / 38, 0, 1);
    }

    /// <summary>多声道浮点样本混成单声道 16 位。</summary>
    public static short[] Mono(ReadOnlySpan<float> samples, int channels)
    {
        channels = Math.Max(1, channels);
        var mono = new short[samples.Length / channels];
        for (var i = 0; i < mono.Length; i++)
        {
            var sum = 0f;
            for (var c = 0; c < channels; c++) sum += samples[i * channels + c];
            mono[i] = (short)Math.Clamp(sum / channels * 32767f, -32768f, 32767f);
        }
        return mono;
    }
}
