using System.Runtime.InteropServices;
using TrackFerry.CoreBridge.Diagnostics;
using TrackFerry.CoreBridge.Voice;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Capture;
using Windows.Media.Render;
using WinRT;

namespace TrackFerry.Desktop.SystemIntegration;

/// <summary>
/// 传声面板开着时一直开着的麦克风：按下时连同前面一小段一起录，第一个字不会丢。关掉面板或最小化就释放。
/// </summary>
internal sealed class VoiceCapture : IVoiceInput
{
    private const double LeadSeconds = .18;

    [ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private unsafe interface IMemoryBufferByteAccess
    {
        void GetBuffer(out byte* buffer, out uint capacity);
    }

    private readonly AudioGraph _graph;
    private readonly AudioFrameOutputNode _frames;
    private readonly int _rate, _channels;
    private readonly object _gate = new();
    private readonly Queue<short[]> _lead = new();
    private List<short[]> _parts = [];
    private int _leadSamples;
    private bool _recording, _closed;
    private volatile float _level;

    public float Level => _level;

    private VoiceCapture(AudioGraph graph, AudioFrameOutputNode frames, Action lost)
    {
        (_graph, _frames) = (graph, frames);
        _rate = (int)frames.EncodingProperties.SampleRate;
        _channels = (int)frames.EncodingProperties.ChannelCount;
        graph.QuantumStarted += OnQuantum;
        graph.UnrecoverableErrorOccurred += (_, _) => { if (!_closed) lost(); };
    }

    public static async Task<(VoiceCapture? Voice, VoiceTrouble Trouble)> OpenAsync(Action lost)
    {
        AudioGraph? graph = null;
        try
        {
            var made = await AudioGraph.CreateAsync(new AudioGraphSettings(AudioRenderCategory.Other));
            if (made.Status != AudioGraphCreationStatus.Success) return (null, made.Status == AudioGraphCreationStatus.DeviceNotAvailable ? VoiceTrouble.Missing : VoiceTrouble.Busy);
            graph = made.Graph;
            var input = await graph.CreateDeviceInputNodeAsync(MediaCategory.Other);
            if (input.Status != AudioDeviceNodeCreationStatus.Success)
            {
                graph.Dispose();
                return (null, input.Status switch
                {
                    AudioDeviceNodeCreationStatus.AccessDenied => VoiceTrouble.Denied,
                    AudioDeviceNodeCreationStatus.DeviceNotAvailable => VoiceTrouble.Missing,
                    _ => VoiceTrouble.Busy,
                });
            }
            var frames = graph.CreateFrameOutputNode();
            input.DeviceInputNode.AddOutgoingConnection(frames);
            var voice = new VoiceCapture(graph, frames, lost);
            graph.Start();
            return (voice, VoiceTrouble.None);
        }
        catch (Exception ex)
        {
            graph?.Dispose();
            DiagLog.W("传声", $"打开麦克风失败：{ex.Message}");
            return (null, ex is UnauthorizedAccessException ? VoiceTrouble.Denied : VoiceTrouble.Busy);
        }
    }

    private unsafe void OnQuantum(AudioGraph sender, object args)
    {
        if (_closed) return;
        short[] part;
        using (var frame = _frames.GetFrame())
        using (var buffer = frame.LockBuffer(AudioBufferAccessMode.Read))
        using (var reference = buffer.CreateReference())
        {
            if (buffer.Length == 0) return;
            reference.As<IMemoryBufferByteAccess>().GetBuffer(out var data, out _);
            part = VoiceWav.Mono(new ReadOnlySpan<float>(data, (int)(buffer.Length / sizeof(float))), _channels);
        }
        if (part.Length == 0) return;
        _level = VoiceWav.Loudness(part);
        lock (_gate)
        {
            if (_recording) { _parts.Add(part); return; }
            _lead.Enqueue(part);
            _leadSamples += part.Length;
            while (_leadSamples > _rate * LeadSeconds && _lead.Count > 1) _leadSamples -= _lead.Dequeue().Length;
        }
    }

    /// <param name="fresh">不要按下前缓着的那一小段：本机刚在外放音乐，里面录进了歌。</param>
    public void Begin(bool fresh = false)
    {
        lock (_gate)
        {
            _parts = fresh ? [] : [.. _lead];
            _lead.Clear();
            _leadSamples = 0;
            _recording = true;
        }
    }

    public byte[] End()
    {
        List<short[]> got;
        lock (_gate)
        {
            _recording = false;
            got = _parts;
            _parts = [];
        }
        return VoiceWav.Encode(got, _rate); // 锁外编码，不卡采集回调
    }

    public void Drop()
    {
        lock (_gate)
        {
            _recording = false;
            _parts = [];
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _graph.QuantumStarted -= OnQuantum;
        try { _graph.Stop(); } catch (Exception ex) { DiagLog.W("传声", $"停止麦克风失败：{ex.Message}"); }
        _graph.Dispose();
    }
}
