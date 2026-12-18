using System.Numerics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TrackFerry.CoreBridge.Models;
using TrackFerry.CoreBridge.Voice;
using TrackFerry.Desktop.Services;
using TrackFerry.Desktop.SystemIntegration;
using Windows.System;

namespace TrackFerry.Desktop.Controls;

/// <summary>
/// 传声：选音箱，按住光球说话，松手发送，上滑取消。布局、文案与网页 Announce.tsx 一致，光球在最下面；
/// 音箱再多，光球和它上面的字也看得见，只有再上面的部分会滚动。
/// </summary>
public sealed class AnnouncePanelControl : UserControl
{
    private const double PullUp = 76;
    private static readonly string KeptPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrackFerry", "announce.json");

    private readonly AppServices _services = AppServices.Instance;
    private readonly Grid _root = new();
    private readonly Border _card = new() { Width = 440, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _top = new() { Spacing = 10 };
    private readonly TextBlock _line = VoiceParts.Text("", 21, bold: true);
    private readonly TextBlock _under = VoiceParts.Text("", 14, "TfInk2Brush");
    private readonly ContentControl _act = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
    private readonly HoldArea _hold = new();
    private readonly CompositeTransform _orbMove = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private AuroraView? _orb, _rim;
    private AnnounceSession? _session;
    private object? _shown;
    private double _pressY;
    private int _opening;
    private bool _sliding;
    private bool _seen = true, _byKey;

    public AnnouncePanelControl()
    {
        Visibility = Visibility.Collapsed;
        _card.Style = VoiceParts.Named("TfSheetSurface");
        _card.Shadow = new ThemeShadow();
        _card.Translation = new Vector3(0, 0, 16);
        var scrim = new Border { Background = VoiceParts.Res("TfScrimBrush") };
        scrim.Tapped += (_, _) => Close();
        _line.HorizontalAlignment = _under.HorizontalAlignment = HorizontalAlignment.Center;
        _line.Margin = new Thickness(0, 22, 0, 0);
        _under.Margin = new Thickness(12, 3, 12, 0);
        _under.TextWrapping = TextWrapping.Wrap;
        _under.TextAlignment = TextAlignment.Center;
        _under.MinHeight = 20;
        AutomationProperties.SetLiveSetting(_line, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

        var close = new Button { Style = VoiceParts.Named("TfButtonStyle"), Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(17), Content = new MorphIcon { Kind = IconKind.Close, Size = 12 } };
        ToolTipService.SetToolTip(close, "关闭 (Esc)");
        AutomationProperties.SetName(close, "关闭");
        close.Click += (_, _) => Close();
        var head = VoiceParts.Head("传声", close);
        ((TextBlock)head.Children[0]).FontSize = 18;

        _hold.Width = _hold.Height = 120;
        _hold.HorizontalAlignment = HorizontalAlignment.Center;
        _hold.Margin = new Thickness(0, 2, 0, 0);
        _hold.RenderTransformOrigin = new(.5, .5);
        _hold.RenderTransform = _orbMove;
        AutomationProperties.SetName(_hold, "按住说话，松手发送");
        _hold.PointerPressed += OnPressed;
        _hold.PointerMoved += (_, e) => { if (_session?.Phase == AnnouncePhase.Live) _session.Move(_pressY - e.GetCurrentPoint(_root).Position.Y > PullUp); };
        _hold.PointerReleased += (_, e) => { Finish(); _hold.ReleasePointerCapture(e.Pointer); };
        _hold.PointerCanceled += (_, _) => Finish(drop: true);
        _hold.PointerCaptureLost += (_, _) => Finish(drop: true); // 正常松手时已经结束，这里不会再起作用
        _hold.LostFocus += (_, _) => { if (_byKey) Finish(drop: true); };
        _hold.KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Space or VirtualKey.Enter)) return;
            e.Handled = true;
            if (e.KeyStatus.WasKeyDown) return;
            _byKey = true;
            _session?.Begin();
        };
        _hold.KeyUp += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Space or VirtualKey.Enter)) return;
            e.Handled = true;
            _byKey = false;
            Finish();
        };

        var layout = new Grid { Padding = new Thickness(20, 16, 20, 12) };
        foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto })
            layout.RowDefinitions.Add(new RowDefinition { Height = height });
        var scroll = new ScrollViewer { Content = _top, Margin = new Thickness(0, 10, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
        layout.Children.Add(VoiceParts.At(head, 0, 0));
        layout.Children.Add(VoiceParts.At(scroll, 1, 0));
        layout.Children.Add(VoiceParts.At(_line, 2, 0));
        layout.Children.Add(VoiceParts.At(_under, 3, 0));
        layout.Children.Add(VoiceParts.At(_act, 4, 0));
        layout.Children.Add(VoiceParts.At(_hold, 5, 0));
        _card.Child = layout;
        _root.Children.Add(scrim);
        _root.Children.Add(_card);
        _root.SizeChanged += (_, e) => _card.MaxHeight = Math.Max(360, Math.Min(780, e.NewSize.Height - 40));
        Content = _root;
        _tick.Tick += (_, _) => _session?.Tick();
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open()
    {
        if (IsOpen) return;
        TrackFerry.CoreBridge.Diagnostics.DiagLog.I("传声", "打开面板");
        _session = new AnnounceSession(_services.ApiClient, LoadKept(), SaveKept, PauseOwn, () =>
        {
            if (!_services.PlaybackStore.IsPlaying) _ = _services.PlaybackStore.TogglePlayPauseAsync();
        });
        _session.Changed += Render;
        // 光每次打开都从脚下重新升起
        _orb = new AuroraView { Heard = () => _session?.Level ?? 0 };
        _rim = new AuroraView(true) { Heard = () => _session?.Level ?? 0 };
        _hold.Content = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Children = { _orb } }; // 有底色才接得住鼠标
        _root.Children.Add(_rim);
        _shown = null;
        Visibility = Visibility.Visible;
        Render();
        _ = LoadThenOpenAsync(_session);
        _hold.Focus(FocusState.Programmatic);
    }

    /// <summary>录音时先收回这段话，再按一次才关。</summary>
    public void Close()
    {
        if (!IsOpen) return;
        if (_session?.Phase == AnnouncePhase.Live) { Finish(drop: true); return; }
        TrackFerry.CoreBridge.Diagnostics.DiagLog.I("传声", "关上面板");
        _opening++;
        _tick.Stop();
        _session?.Dispose();
        _session = null;
        if (_rim is not null) _root.Children.Remove(_rim);
        _hold.Content = _orb = _rim = null;
        Visibility = Visibility.Collapsed;
    }

    /// <summary>窗口最小化时放开麦克风，回来再打开。</summary>
    public void OnWindowVisible(bool visible)
    {
        if (visible == _seen) return; // 移动窗口时也会来问
        _seen = visible;
        if (!IsOpen || _session is null) return;
        if (!visible)
        {
            _opening++;
            _session.Shut(_session.Trouble);
        }
        else if (_session.Voice is null && _session.Usable) OpenVoice();
    }

    public void RefreshTheme()
    {
        _shown = null;
        if (IsOpen) Render();
    }

    /// <summary>先知道音箱能不能传声，再打开麦克风。</summary>
    private async Task LoadThenOpenAsync(AnnounceSession session)
    {
        await session.LoadAsync();
        if (session == _session && session.Usable && _seen) OpenVoice();
    }

    private async void OpenVoice()
    {
        var mine = ++_opening;
        var session = _session;
        var (voice, trouble) = await VoiceCapture.OpenAsync(() => DispatcherQueue.TryEnqueue(() => { if (mine == _opening) session?.Shut(VoiceTrouble.Busy); }));
        if (mine != _opening || session is null || session != _session) { voice?.Dispose(); return; }
        if (voice is null) session.Shut(trouble);
        else session.Opened(voice);
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_session is null || !e.GetCurrentPoint(_hold).Properties.IsLeftButtonPressed) return;
        // 只有看得见的光球算，四周的光晕不算
        var at = e.GetCurrentPoint(_hold).Position;
        if (double.Hypot(at.X - _hold.ActualWidth / 2, at.Y - _hold.ActualHeight / 2) > _hold.ActualWidth * .35) return;
        _hold.CapturePointer(e.Pointer);
        _pressY = e.GetCurrentPoint(_root).Position.Y;
        _session.Begin();
        e.Handled = true;
    }

    private void Finish(bool drop = false)
    {
        if (_session is { Phase: AnnouncePhase.Live } s) _ = s.FinishAsync(drop);
    }

    private void Render()
    {
        if (_session is not { } s) return;
        var live = s.Phase == AnnouncePhase.Live;
        if (live != _tick.IsEnabled) { if (live) _tick.Start(); else _tick.Stop(); }
        _orbMove.ScaleX = _orbMove.ScaleY = !live ? 1 : s.Away ? .82 : 1.12;
        var unavailable = s.Targets?.Unavailable ?? "";
        if (_orb is not null) _orb.Mood = s.Mood;
        if (_rim is not null)
        {
            _rim.Mood = s.Mood;
            _rim.Visibility = unavailable.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        _hold.Visibility = _line.Visibility = unavailable.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        _line.Text = s.Line;
        _line.Foreground = VoiceParts.Res(s.Away ? "TfBadBrush" : "TfInkBrush");
        var playing = s.Playing && s.Idle;
        _under.Text = unavailable.Length > 0 ? unavailable : s.Under;
        _under.Visibility = playing ? Visibility.Collapsed : Visibility.Visible;
        _under.Foreground = VoiceParts.Res(s.Warns ? "TfBadBrush" : "TfInk2Brush");
        _top.Opacity = s.Idle ? 1 : .38;
        _top.IsHitTestVisible = s.Idle;

        // 上半部分只在选择或播放状态变了时重建；录音计时每秒都会到这里，重建会闪
        if (_sliding) _shown = Look(s);
        if (Equals(Look(s), _shown)) return;
        _shown = Look(s);
        VoiceParts.KeepFocus(_top, () => Choices(s));
    }

    /// <summary>上半部分看得见的内容；轮询到同样的状态就不重建。</summary>
    private static object Look(AnnounceSession s) => (s.Targets, s.Own, string.Join("|", s.Job?.Targets.Select(t => t.Id + t.Says) ?? []), s.Job?.Done, s.Trouble, s.Idle);

    private void Choices(AnnounceSession s)
    {
        var unavailable = s.Targets?.Unavailable ?? "";
        var playing = s.Playing && s.Idle;
        _act.Content = playing ? VoiceParts.Act("停止播放", () => _ = s.StopAsync())
            : s.Idle && s.Trouble == VoiceTrouble.Denied ? VoiceParts.Act("打开麦克风设置", () => _ = Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-microphone")))
            : s.Idle && s.Trouble != VoiceTrouble.None ? VoiceParts.Act("再试一次", OpenVoice) : null;
        _act.Visibility = _act.Content is null ? Visibility.Collapsed : Visibility.Visible;
        _top.Children.Clear();
        if (s.Speakers.Count == 0 || unavailable.Length > 0) return;
        if (s.Speakers.Count > 1)
        {
            var all = new HyperlinkButton { Content = s.On.Count == s.Speakers.Count ? "全不选" : "全选", Foreground = VoiceParts.Res("TfInkBrush"), Padding = new Thickness(6, 4, 6, 4), FontSize = 14 };
            all.Click += (_, _) => s.FlipAll();
            var headRow = VoiceParts.Head(s.On.Count == 0 ? "还没选音箱" : $"播到 {s.On.Count} 台音箱", all);
            var words = (TextBlock)headRow.Children[0];
            words.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
            words.Foreground = VoiceParts.Res("TfInk2Brush");
            _top.Children.Add(headRow);
        }
        _top.Children.Add(VoiceParts.Speakers(s.Speakers, x => !s.Own.Off.Contains(x.Id), x =>
        {
            var at = s.Job?.Targets.FirstOrDefault(t => t.Id == x.Id);
            return at is null ? (x.Playing ? "正在放歌" : "空闲", "TfInk2Brush") : (at.Says, at.State switch { "playing" => "TfOkBrush", "failed" => "TfBadBrush", _ => "TfInk2Brush" });
        }, x => s.Flip(x.Id)));
        var set = new Grid { ColumnSpacing = 10 };
        set.ColumnDefinitions.Add(new ColumnDefinition());
        set.ColumnDefinitions.Add(new ColumnDefinition());
        var own = s.Own;
        var volume = VoiceParts.Tile(VoiceParts.Loud, "音量", VolumeSays(own.Volume), VoiceParts.Res("TfInk2Brush"), own.Volume > 0, false, false, () => s.Set(s.Own with { Volume = s.Own.Volume > 0 ? 0 : 45 }));
        set.Children.Add(volume);
        set.Children.Add(VoiceParts.At(VoiceParts.Tile(VoiceParts.Bell, "提示音", own.Chime ? "开口前响两声" : "关", VoiceParts.Res("TfInk2Brush"), own.Chime, false, false, () => s.Set(s.Own with { Chime = !s.Own.Chime })), 0, 1));
        _top.Children.Add(set);
        if (own.Volume > 0)
        {
            var slider = new Slider { Style = VoiceParts.Named("TfSliderStyle"), Minimum = 5, Maximum = 100, Value = own.Volume, Margin = new Thickness(6, 0, 6, 0) };
            AutomationProperties.SetName(slider, "传声音量");
            slider.ValueChanged += (_, e) =>
            {
                // 拖动中只改文字，不重建，免得滑块从手里断开
                _sliding = true;
                s.Set(s.Own with { Volume = (int)e.NewValue });
                _sliding = false;
                if (volume.Content is Grid g && g.Children[1] is StackPanel { Children: [_, TextBlock note] }) note.Text = VolumeSays((int)e.NewValue);
            };
            _top.Children.Add(slider);
        }
    }

    private static string VolumeSays(int volume) => volume > 0 ? $"{volume}，播完还原" : "跟随音箱";

    private bool PauseOwn()
    {
        var store = _services.PlaybackStore;
        if (!store.IsPlaying || store.ActiveOutputTarget.Kind != OutputTargetKind.LocalDesktop) return false;
        _ = store.TogglePlayPauseAsync();
        return true;
    }

    private static AnnounceKept LoadKept()
    {
        try { return System.IO.File.Exists(KeptPath) && JsonSerializer.Deserialize<AnnounceKept>(System.IO.File.ReadAllText(KeptPath)) is { Off: not null } k ? k : AnnounceKept.Fresh; }
        catch (Exception) { return AnnounceKept.Fresh; }
    }

    private static void SaveKept(AnnounceKept kept)
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(KeptPath)!);
            System.IO.File.WriteAllText(KeptPath, JsonSerializer.Serialize(kept));
        }
        catch (Exception ex) { TrackFerry.CoreBridge.Diagnostics.DiagLog.W("传声", $"选择没存下来：{ex.Message}"); }
    }

    /// <summary>能拿到焦点、整块可按的区域。</summary>
    private sealed class HoldArea : ContentControl
    {
        public HoldArea()
        {
            IsTabStop = true;
            UseSystemFocusVisuals = true;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;
        }
    }
}
