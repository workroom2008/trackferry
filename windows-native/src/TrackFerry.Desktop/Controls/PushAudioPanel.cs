using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TrackFerry.CoreBridge.Voice;
using TrackFerry.Desktop.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace TrackFerry.Desktop.Controls;

/// <summary>
/// 推送音频：让别的程序把一个音频网址推到音箱上播。分组、文案与网页 PushAudio.tsx 一致；改了就存，没有保存按钮。
/// </summary>
public sealed class PushAudioPanel : UserControl
{
    private readonly AppServices _services = AppServices.Instance;
    private readonly ToggleSwitch _switch = new() { OnContent = "已开启", OffContent = "已关闭", IsEnabled = false };
    private readonly TextBlock _error = VoiceParts.Text("", 13, "TfBadBrush");
    private readonly StackPanel _body = new() { Spacing = 24 };
    private readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private PushSettings? _kept, _form;
    private IReadOnlyList<AnnounceSpeaker> _speakers = [];
    private string _token = "", _host = "", _copied = "";
    private bool _asking, _play, _busy, _filling;
    private int _turn;
    private readonly SemaphoreSlim _writing = new(1, 1); // 一次只写一个，后改的一定后落库

    /// <summary>标题右侧的一句状态。</summary>
    public event Action<string>? SummaryChanged;

    public PushAudioPanel()
    {
        _error.TextWrapping = TextWrapping.Wrap;
        _error.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(_error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        AutomationProperties.SetName(_switch, "启用推送音频");
        _switch.Toggled += async (_, _) =>
        {
            if (_filling || _kept is null) return;
            if (!_switch.IsOn) _token = "";
            await SaveAsync((_form ?? _kept) with { Enabled = _switch.IsOn });
        };
        _later.Tick += (_, _) => { _later.Stop(); if (_form is { } f) _ = SaveAsync(f); };
        Unloaded += (_, _) => { if (_later.IsEnabled) { _later.Stop(); if (_form is { } f) _ = SaveAsync(f); } };
        Content = new StackPanel { Spacing = 14, Padding = new Thickness(4), Children = { _switch, _error, _body } };
    }

    public async Task LoadAsync()
    {
        if (_later.IsEnabled || _busy) return; // 正在改，别把手里的值冲掉
        var mine = ++_turn;
        var (settings, error) = await _services.ApiClient.GetPushSettingsAsync();
        var (targets, _) = await _services.ApiClient.GetAnnounceTargetsAsync();
        if (mine != _turn) return;
        if (targets is not null) _speakers = targets.Speakers;
        if (settings is null) { SummaryChanged?.Invoke(error == "服务器需要更新" ? error : "没读到"); Fail(error); return; }
        Fail("");
        Take(settings);
    }

    public void RefreshTheme() => Render();

    private void Take(PushSettings settings)
    {
        _kept = _form = settings;
        _filling = true;
        _switch.IsEnabled = true;
        _switch.IsOn = settings.Enabled;
        _filling = false;
        SummaryChanged?.Invoke(!settings.Enabled ? "已关闭" : settings.HasToken ? "已启用" : "还没有令牌");
        Render();
    }

    private void Fail(string error)
    {
        _error.Text = error;
        _error.Visibility = error.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>马上存，并按新值重画。</summary>
    private void Change(PushSettings next)
    {
        _form = next;
        Render();
        _ = SaveAsync(next);
    }

    /// <summary>滑块和时间条：手停下来再存，也不重画，免得从手里断开。</summary>
    private void ChangeLater(PushSettings next)
    {
        _form = next;
        _later.Stop();
        _later.Start();
    }

    private async Task SaveAsync(PushSettings next)
    {
        _later.Stop();
        Fail("");
        var mine = ++_turn;
        await _writing.WaitAsync();
        (PushSettings? saved, string error) result;
        try
        {
            if (mine != _turn) return; // 排队时又改了：只写最新的那份
            result = await _services.ApiClient.SavePushSettingsAsync(next);
        }
        finally { _writing.Release(); }
        var (saved, error) = result;
        // 存成功的都是服务端现在的样子：后面那次失败要退回这里，而不是更早的值
        if (saved is not null) _kept = saved;
        if (mine != _turn || _later.IsEnabled) return; // 界面只认最后一次
        if (saved is not null) { Take(saved); return; }
        Fail(error);
        if (_kept is not null) Take(_kept);
    }

    private async void MakeToken()
    {
        if (_busy) return;
        _busy = true;
        var (token, error) = await _services.ApiClient.GeneratePushTokenAsync();
        _busy = false;
        if (string.IsNullOrEmpty(token)) { Fail(error); return; }
        (_token, _asking) = (token, false);
        Fail("");
        if (_kept is not null) _kept = _kept with { HasToken = true };
        if (_form is not null) _form = _form with { HasToken = true };
        SummaryChanged?.Invoke("已启用");
        Render();
    }

    private Button Copier(string what, string text, bool main = false) => VoiceParts.Act(_copied == what ? "已复制" : "复制", async () =>
    {
        var data = new DataPackage();
        data.SetText(text);
        try { Clipboard.SetContent(data); }
        catch (Exception) { Fail("剪贴板被别的程序占着，再试一次"); return; }
        _copied = what;
        Render();
        await Task.Delay(1600);
        if (_copied != what) return;
        _copied = "";
        Render();
    }, main);

    private static TextBlock Code(string text, double size = 13)
    {
        var t = VoiceParts.Text(text, size);
        t.FontFamily = (FontFamily)Application.Current.Resources["TfMonoFont"];
        t.IsTextSelectionEnabled = true;
        return t;
    }

    private static StackPanel Pair(string small, string code)
    {
        var box = new StackPanel { Spacing = 1, Children = { VoiceParts.Text(small, 12, "TfInk2Brush") } };
        if (code.Length > 0) box.Children.Add(Code(code));
        else ((TextBlock)box.Children[0]).TextWrapping = TextWrapping.Wrap;
        return box;
    }

    private static StackPanel Section(params UIElement[] parts)
    {
        var s = new StackPanel { Spacing = 10 };
        foreach (var p in parts) s.Children.Add(p);
        return s;
    }

    private static FrameworkElement List(IEnumerable<UIElement> rows)
    {
        var box = new StackPanel();
        foreach (var r in rows)
        {
            if (box.Children.Count > 0) box.Children.Add(VoiceParts.Hair());
            box.Children.Add(r);
        }
        return VoiceParts.Group(box);
    }

    private void Render() => VoiceParts.KeepFocus(_body, Build);

    private void Build()
    {
        _body.Children.Clear();
        if (_form is not { Enabled: true } form) return;
        var address = (_services.ApiClient.IsSandbox ? "http://服务器地址:18561" : _services.ApiClient.BaseUrl.TrimEnd('/')) + "/api/push";
        bool Has(AnnounceSpeaker s) => form.Speakers.Count == 0 || form.Speakers.Contains(s.Id);

        // 地址与令牌
        var token = _token.Length > 0 ? VoiceParts.Row(Pair("新令牌，只显示这一次", _token), Copier("token", _token, true))
            : _asking ? VoiceParts.Row(Pair("换新后旧令牌立即失效，用它的程序都要重新填", ""), VoiceParts.Act("取消", () => { _asking = false; Render(); }), VoiceParts.Act("换新", MakeToken, bad: true))
            : form.HasToken ? VoiceParts.Row(Pair("令牌", "tfpush_••••••••"), VoiceParts.Act("换新", () => { _asking = true; Render(); }))
            : VoiceParts.Row(Pair("令牌", "还没有生成"), VoiceParts.Act("生成", MakeToken, main: true));
        _body.Children.Add(Section(List([VoiceParts.Row(Pair("推送地址", address), Copier("address", address)), token]), VoiceParts.Says("令牌只能推音频，看不到也改不了别的东西。")));

        // 音箱
        if (_speakers.Count > 0)
        {
            FrameworkElement? right = null;
            if (_speakers.Count > 1)
            {
                if (form.Speakers.Count == 0) right = VoiceParts.Text("全部，以后新添的也算", 13, "TfInk2Brush");
                else
                {
                    var all = new HyperlinkButton { Content = "全选", Foreground = VoiceParts.Res("TfInkBrush"), Padding = new Thickness(6, 4, 6, 4) };
                    all.Click += (_, _) => Change(form with { Speakers = [] });
                    right = all;
                }
            }
            _body.Children.Add(Section(VoiceParts.Head("能推到的音箱", right), VoiceParts.Speakers(_speakers, Has, s => (Has(s) ? "可以推" : "不接收", "TfInk2Brush"), s =>
            {
                var now = _speakers.Where(x => x.Id == s.Id ? !Has(x) : Has(x)).Select(x => x.Id).ToArray();
                if (now.Length == 0) Fail("至少留一台音箱；不想再收推送就关掉上面的开关");
                else Change(_form! with { Speakers = now.Length == _speakers.Count ? [] : now });
            })));
        }

        // 音量上限
        static string Most(int v) => v == 0 ? "不限" : v.ToString();
        var most = VoiceParts.Text(Most(form.MaxVolume), 14, "TfInk2Brush");
        var level = new Slider { Style = VoiceParts.Named("TfSliderStyle"), Minimum = 5, Maximum = 100, StepFrequency = 5, Value = form.MaxVolume == 0 ? 100 : form.MaxVolume, Margin = new Thickness(4, 0, 4, 0) };
        AutomationProperties.SetName(level, "插播音量上限");
        level.ValueChanged += (_, e) =>
        {
            var v = (int)e.NewValue % 100;
            most.Text = Most(v);
            ChangeLater(_form! with { MaxVolume = v });
        };
        _body.Children.Add(Section(VoiceParts.Head("插播音量上限", most), level, VoiceParts.Says("推送的一方要求再响，也不会超过这里。拉到最右是不限。")));

        // 免打扰
        var quiet = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, IsOn = form.QuietFrom.Length > 0 };
        AutomationProperties.SetName(quiet, "免打扰");
        // 按这台电脑的时间填和看，按 NAS 的时间存
        var shift = QuietClock.Shift(form.NasOffset);
        string Local(string nas) => QuietClock.Text(QuietClock.Minutes(nas) + shift);
        string NasTime(string here) => QuietClock.Text(QuietClock.Minutes(here) - shift);
        quiet.Toggled += (_, _) => Change(quiet.IsOn ? _form! with { QuietFrom = NasTime("23:00"), QuietTo = NasTime("07:00") } : _form! with { QuietFrom = "", QuietTo = "" });
        _body.Children.Add(Section(VoiceParts.Head("免打扰", quiet), form.QuietFrom.Length > 0
            ? new QuietHours(Local(form.QuietFrom), Local(form.QuietTo), (from, to) => ChangeLater(_form! with { QuietFrom = NasTime(from), QuietTo = NasTime(to) }))
            : VoiceParts.Says("打开后可以选一段时间，这段时间里的推送一律不播。")));

        // 内网地址
        var rows = new List<UIElement>();
        foreach (var h in form.Hosts)
        {
            var remove = new Button { Style = VoiceParts.Named("TfIconButtonStyle"), Width = 36, Height = 36, Padding = new Thickness(0), Content = new MorphIcon { Kind = IconKind.Close, Size = 11 } };
            AutomationProperties.SetName(remove, $"移除 {h}");
            remove.Click += (_, _) => Change(_form! with { Hosts = _form.Hosts.Where(x => x != h).ToArray() });
            rows.Add(VoiceParts.Row(Code(h), remove));
        }
        var box = new TextBox { Text = _host, PlaceholderText = "地址和端口，如 192.168.1.10:8123", IsSpellCheckEnabled = false, BorderThickness = new Thickness(0), Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)), Padding = new Thickness(0, 8, 0, 8) };
        AutomationProperties.SetName(box, "内网地址和端口");
        void Add()
        {
            var more = _host.Split([' ', ',', '，', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (more.Length == 0) return;
            _host = "";
            Change(_form! with { Hosts = _form.Hosts.Concat(more).Distinct().ToArray() });
        }
        var add = VoiceParts.Act("添加", Add);
        add.IsEnabled = _host.Trim().Length > 0;
        box.TextChanged += (_, _) => { _host = box.Text; add.IsEnabled = _host.Trim().Length > 0; };
        box.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; Add(); } };
        rows.Add(VoiceParts.Row(box, add));
        _body.Children.Add(Section(VoiceParts.Head("允许的内网地址"), List(rows), VoiceParts.Says("公网上的音频可以直接推。音频放在家里的设备上，要先把它的地址和端口加进来，免得有人借推送打探家里的网络。Home Assistant 放音频也按这份名单。")));

        // 怎么推
        var example = Example(address, _speakers.FirstOrDefault(Has)?.Name ?? "音箱名字");
        var ways = new Grid { ColumnSpacing = 4, Padding = new Thickness(4) };
        foreach (var (at, name, play) in new[] { (0, "插播", false), (1, "像放歌一样", true) })
        {
            ways.ColumnDefinitions.Add(new ColumnDefinition());
            var b = VoiceParts.Act(name, () => { _play = play; Render(); });
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.CornerRadius = new CornerRadius(14);
            b.BorderThickness = new Thickness(0);
            if (_play != play) b.Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
            AutomationProperties.SetItemStatus(b, _play == play ? "已选" : "未选");
            ways.Children.Add(VoiceParts.At(b, 0, at));
        }
        var code = Code(example, 12.5);
        code.LineHeight = 20;
        code.TextTrimming = TextTrimming.None;
        var foot = VoiceParts.Row(VoiceParts.Text(_play ? "从头播到尾，会换掉正在放的歌" : "先停下正在放的歌，播完接着放", 12.5, "TfInk2Brush"), Copier("example", example));
        _body.Children.Add(Section(VoiceParts.Head("怎么推"), VoiceParts.Group(ways), VoiceParts.Group(new StackPanel
        {
            Children =
            {
                new ScrollViewer { Content = code, Padding = new Thickness(16, 14, 16, 14), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled },
                VoiceParts.Hair(),
                foot,
            }
        })));
    }

    // 先按 JSON 规矩拼好（名字里有引号、反斜杠也不坏），再按 shell 单引号转义
    private string Example(string address, string speaker)
    {
        var body = System.Text.Json.JsonSerializer.Serialize(new
        {
            speakers = new[] { speaker },
            url = $"https://example.com/{(_play ? "news" : "ding")}.mp3",
            title = _play ? "早间播客" : "门铃",
            mode = _play ? "play" : "interrupt",
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return $"curl {address} \\\n  -H \"Authorization: Bearer {(_token.Length > 0 ? _token : "你的令牌")}\" \\\n  -H \"Content-Type: application/json\" \\\n  -d '{body.Replace("'", "'\\''")}'";
    }

    /// <summary>一天的长条，免打扰的一段亮着；两头都能拖，也能用方向键或直接改时间。</summary>
    private sealed class QuietHours : UserControl
    {
        private readonly Canvas _bar = new() { Height = 40, Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)) };
        private readonly Border _track = new() { Height = 28, CornerRadius = new CornerRadius(14), Background = VoiceParts.Ink(.08) };
        private readonly Border[] _parts = [Part(), Part()];
        private readonly ContentControl[] _knobs = new ContentControl[2];
        private readonly TimePicker[] _times = new TimePicker[2];
        private readonly TextBlock _until = VoiceParts.Text("", 14, "TfInk2Brush");
        private readonly int[] _ends;
        private readonly Action<string, string> _changed;
        private int _held = -1;
        private bool _filling;

        private static Border Part() => new()
        {
            Height = 28,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, .5), EndPoint = new Point(1, .5),
                GradientStops = { new GradientStop { Color = Color.FromArgb(255, 0x5b, 0x54, 0xd6) }, new GradientStop { Color = Color.FromArgb(255, 0x3a, 0x7b, 0xd5), Offset = 1 } },
            },
        };

        public QuietHours(string from, string to, Action<string, string> changed)
        {
            _ends = [QuietClock.Minutes(from), QuietClock.Minutes(to)];
            _changed = changed;
            var hours = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
            _bar.Children.Add(_track);
            foreach (var p in _parts) _bar.Children.Add(p);
            for (var i = 0; i < 2; i++)
            {
                var which = i;
                var picker = _times[i] = new TimePicker { ClockIdentifier = "24HourClock", MinuteIncrement = 1 };
                AutomationProperties.SetName(picker, i == 0 ? "免打扰开始" : "免打扰结束");
                picker.TimeChanged += (_, e) => { if (!_filling) Put(which, (int)e.NewTime.TotalMinutes); };
                var knob = _knobs[i] = new ContentControl
                {
                    IsTabStop = true, UseSystemFocusVisuals = true, Width = 24, Height = 24,
                    Content = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)), BorderBrush = VoiceParts.Ink(.16), BorderThickness = new Thickness(1) },
                };
                AutomationProperties.SetName(knob, i == 0 ? "开始时间" : "结束时间");
                knob.KeyDown += (_, e) =>
                {
                    var d = e.Key is VirtualKey.Right or VirtualKey.Up ? QuietClock.Step : e.Key is VirtualKey.Left or VirtualKey.Down ? -QuietClock.Step : 0;
                    if (d == 0) return;
                    e.Handled = true;
                    Put(which, (_ends[which] + d + QuietClock.Day) % QuietClock.Day);
                };
                _bar.Children.Add(knob);
            }
            hours.Children.Add(_times[0]);
            hours.Children.Add(_until);
            hours.Children.Add(_times[1]);

            _bar.PointerPressed += (_, e) =>
            {
                var x = At(e);
                _held = Math.Abs(x - QuietClock.Place(_ends[0])) <= Math.Abs(x - QuietClock.Place(_ends[1])) ? 0 : 1;
                _bar.CapturePointer(e.Pointer);
                Put(_held, QuietClock.At(x));
                e.Handled = true;
            };
            _bar.PointerMoved += (_, e) => { if (_held >= 0) Put(_held, QuietClock.At(At(e))); };
            _bar.PointerReleased += (_, e) => { _held = -1; _bar.ReleasePointerCapture(e.Pointer); };
            _bar.PointerCaptureLost += (_, _) => _held = -1;
            _bar.SizeChanged += (_, _) => Lay();

            var marks = new Grid();
            string[] names = ["12", "18", "0", "6", "12"];
            for (var i = 0; i < names.Length; i++)
            {
                // 五个刻度正好落在 0、1/4、1/2、3/4、1
                marks.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(i is 0 or 4 ? 1 : 2, GridUnitType.Star) });
                var t = VoiceParts.Text(names[i], 11.5, "TfInk3Brush");
                t.HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : i == 4 ? HorizontalAlignment.Right : HorizontalAlignment.Center;
                marks.Children.Add(VoiceParts.At(t, 0, i));
            }
            AutomationProperties.SetAccessibilityView(marks, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            Content = VoiceParts.Group(new StackPanel { Spacing = 6, Children = { hours, _bar, marks } }, new Thickness(16, 14, 16, 12));
            Lay();
        }

        private double At(PointerRoutedEventArgs e) => Math.Clamp(e.GetCurrentPoint(_bar).Position.X / Math.Max(1, _bar.ActualWidth), 0, 1 - QuietClock.Step / (double)QuietClock.Day);

        private void Put(int which, int minutes)
        {
            if (minutes == _ends[which]) return;
            if (minutes == _ends[1 - which]) { Lay(); return; } // 开始和结束不能是同一刻
            _ends[which] = minutes;
            Lay();
            _changed(QuietClock.Text(_ends[0]), QuietClock.Text(_ends[1]));
        }

        private void Lay()
        {
            _filling = true;
            for (var i = 0; i < 2; i++) _times[i].Time = TimeSpan.FromMinutes(_ends[i]);
            _filling = false;
            _until.Text = _ends[0] > _ends[1] ? "到次日" : "到";
            var width = _bar.ActualWidth;
            if (width <= 0) return;
            _track.Width = width;
            Canvas.SetTop(_track, 6);
            double a = QuietClock.Place(_ends[0]) * width, b = QuietClock.Place(_ends[1]) * width;
            if (a < b) { Span(_parts[0], a, b, new CornerRadius(14)); Span(_parts[1], 0, 0, default); }
            else { Span(_parts[0], 0, b, new CornerRadius(14, 0, 0, 14)); Span(_parts[1], a, width, new CornerRadius(0, 14, 14, 0)); }
            for (var i = 0; i < 2; i++)
            {
                Canvas.SetLeft(_knobs[i], Math.Clamp((i == 0 ? a : b) - 12, 0, Math.Max(0, width - 24)));
                Canvas.SetTop(_knobs[i], 8);
            }
        }

        private static void Span(Border part, double from, double to, CornerRadius radius)
        {
            part.Visibility = to > from ? Visibility.Visible : Visibility.Collapsed;
            part.Width = Math.Max(0, to - from);
            part.CornerRadius = radius;
            Canvas.SetLeft(part, from);
            Canvas.SetTop(part, 6);
        }
    }
}
