using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TrackFerry.CoreBridge.Voice;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace TrackFerry.Desktop.Controls;

/// <summary>
/// 传声的光。<paramref name="rim"/> 为 false 是光球，为 true 是沿窗口四周流动的光。
/// 只在看得见时画，约每秒 30 帧；系统关掉动画时光不再流动，只跟着声音明暗。
/// </summary>
public sealed class AuroraView : UserControl
{
    private const int OrbSide = 112;
    private const int RimLongest = 200;

    private readonly bool _rim;
    private readonly CanvasControl _canvas = new() { IsHitTestVisible = false, ClearColor = Color.FromArgb(0, 0, 0, 0) };
    private readonly AuroraLight _light;
    private readonly bool _still = !new UISettings().AnimationsEnabled;
    private CanvasBitmap? _bitmap;
    private byte[] _pixels = [];
    private FramePacer _pacer;
    private long _last;
    private bool _running;
    private bool _active = true;

    public AuroraView() : this(false) { }

    public AuroraView(bool rim)
    {
        _rim = rim;
        _light = rim ? new AuroraLight(2, 0, true) : new AuroraLight(8, .1f, false);
        IsHitTestVisible = false;
        IsTabStop = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        _canvas.Draw += OnDraw;
        _canvas.CreateResources += (_, _) => _bitmap = null;
        Content = _canvas;
        Loaded += (_, _) => Run();
        Unloaded += (_, _) => Halt();
    }

    /// <summary>边光关掉、淡没以后停帧；换了状态再接着走。</summary>
    internal AnnounceMood Mood
    {
        get => _mood;
        set
        {
            if (_mood == value) return;
            _mood = value;
            if (IsLoaded) Run();
        }
    }
    private AnnounceMood _mood;
    internal Func<float>? Heard { get; set; }

    /// <summary>被别的内容盖住时停下来，省电。</summary>
    public bool Active
    {
        get => _active;
        set
        {
            _active = value;
            if (value && IsLoaded) Run();
            else Halt();
        }
    }

    private (float T, float Level, float Heat, float Dim, float Show, float Glow, float Day, double W, double H) _drawn = (-1, 0, 0, 0, 0, 0, 0, 0, 0);

    private void Run()
    {
        if (_running || !_active) return;
        _running = true;
        _pacer.Reset();
        _last = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnFrame;
    }

    private void Halt()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, object args)
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_last, now).TotalSeconds;
        _last = now;
        if (!_pacer.Step(elapsed, out var step, FramePacer.CalmStep)) return;
        _light.Day = ActualTheme == ElementTheme.Light ? 1 : 0;
        _light.Step((float)step, Mood, Heard?.Invoke() ?? 0, _still);
        // 画面和上一帧一样（减少动态效果，或已经停稳）、边光已经淡没了：不重画，省下逐像素计算
        var look = (_light.T, _light.Level, _light.Heat, _light.Dim, _light.Show, _light.Glow, _light.Day, ActualWidth, ActualHeight);
        if (_rim && _mood == AnnounceMood.Off && _light.Glow < .004f && _drawn.Glow < .004f) { Halt(); return; }
        if (look == _drawn || (_rim && _light.Glow < .004f && _drawn.Glow < .004f)) return;
        _drawn = look;
        _canvas.Invalidate();
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var (w, h) = (sender.Size.Width, sender.Size.Height);
        if (w < 2 || h < 2) return;
        int cols = OrbSide, rows = OrbSide;
        if (_rim)
        {
            var cell = Math.Max(w, h) / RimLongest;
            (cols, rows) = (Math.Max(2, (int)(w / cell)), Math.Max(2, (int)(h / cell)));
        }
        if (_pixels.Length != cols * rows * 4) _pixels = new byte[cols * rows * 4];
        if (_rim) AuroraPixels.Rim(_pixels, cols, rows, (float)w, (float)h, _light);
        else AuroraPixels.Orb(_pixels, cols, _light);
        if (_bitmap is null || _bitmap.SizeInPixels.Width != cols || _bitmap.SizeInPixels.Height != rows)
        {
            _bitmap?.Dispose();
            _bitmap = CanvasBitmap.CreateFromBytes(sender, _pixels, cols, rows, DirectXPixelFormat.B8G8R8A8UIntNormalized);
        }
        else _bitmap.SetPixelBytes(_pixels);
        args.DrawingSession.DrawImage(_bitmap, new Rect(0, 0, w, h), _bitmap.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
        if (_rim) args.DrawingSession.DrawRoundedRectangle(new Rect(0, 0, w, h), 8, 8, Color.FromArgb((byte)(70 * _light.Glow * _light.Show), 255, 255, 255), 2.5f);
    }
}
