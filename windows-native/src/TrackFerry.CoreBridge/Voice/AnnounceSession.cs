using TrackFerry.CoreBridge.Data;

namespace TrackFerry.CoreBridge.Voice;

/// <summary>打开着的麦克风。</summary>
public interface IVoiceInput : IDisposable
{
    float Level { get; }
    /// <param name="fresh">不要按下前缓着的那一小段：本机刚在外放音乐，里面录进了歌。</param>
    void Begin(bool fresh = false);
    byte[] End();
    void Drop();
}

public enum AnnouncePhase { Idle, Live, Sending }
public enum AnnounceMood { Idle, Live, Cancel, Off }
public enum VoiceTrouble { None, Denied, Missing, Busy }

/// <summary>
/// 传声面板的全部状态，规则与网页 Announce.tsx 和安卓 AnnounceModel 一致：按住录，松手发，上滑取消。
/// 只在创建它的线程上用；状态变了触发 <see cref="Changed"/>。
/// </summary>
public sealed class AnnounceSession(ITrackFerryApiClient api, AnnounceKept kept, Action<AnnounceKept> keep, Func<bool>? pauseOwn = null, Action? resumeOwn = null, Func<DateTime>? clock = null) : IDisposable
{
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private DateTime? _pressed;
    private bool _paused, _closed;
    private string? _said;
    private int _left, _watch;

    public event Action? Changed;

    public AnnounceTargets? Targets { get; private set; }
    public AnnounceKept Own { get; private set; } = kept;
    public AnnouncePhase Phase { get; private set; }
    public bool Away { get; private set; }
    public AnnounceJob? Job { get; private set; }
    public VoiceTrouble Trouble { get; private set; }
    public IVoiceInput? Voice { get; private set; }
    public bool Bad { get; private set; }

    public IReadOnlyList<AnnounceSpeaker> Speakers => Targets?.Speakers ?? [];
    public IReadOnlyList<AnnounceSpeaker> On => Speakers.Where(s => !Own.Off.Contains(s.Id)).ToArray();
    public bool Playing => Job is { Done: false };
    public bool Idle => Phase == AnnouncePhase.Idle;
    private int Most => Targets is { MaxSeconds: > 0 } t ? t.MaxSeconds : 60;
    private AnnounceTarget? Broken => Job is { Done: true } j ? j.Targets.FirstOrDefault(t => t.State == "failed" && t.Detail.Length > 0) : null;
    public bool Warns => Idle && (Bad || Broken is not null);

    public AnnounceMood Mood => Phase == AnnouncePhase.Live ? (Away ? AnnounceMood.Cancel : AnnounceMood.Live)
        : Trouble != VoiceTrouble.None && !Playing ? AnnounceMood.Off
        : Phase == AnnouncePhase.Sending || Playing ? AnnounceMood.Live : AnnounceMood.Idle;

    public float Level => Phase == AnnouncePhase.Live ? Voice?.Level ?? 0 : .28f + .16f * MathF.Sin((float)(_now().TimeOfDay.TotalMilliseconds % 1_000_000 / 260));

    public string Line
    {
        get
        {
            if (Phase == AnnouncePhase.Live)
            {
                var s = Math.Max(0, Most - _left);
                return Away ? "松手取消" : _left <= 10 ? $"还能说 {Math.Max(0, _left)} 秒" : $"正在听 {s / 60}:{s % 60:00}";
            }
            if (Phase == AnnouncePhase.Sending) return "正在发到音箱…";
            if (Job is { } j)
            {
                if (!j.Done) return j.Targets.Any(t => t.State == "playing") ? "正在音箱上播" : "音箱正在准备";
                return j.Targets.All(t => t.State == "failed") ? "没播成" : j.Targets.Any(t => t.State == "failed") ? "有音箱没播成" : j.Targets.All(t => t.State == "cancelled") ? "已停止" : "播完了";
            }
            return Trouble switch
            {
                VoiceTrouble.Denied => "没有麦克风权限",
                VoiceTrouble.Missing => "没找到麦克风",
                VoiceTrouble.Busy => "麦克风被占用了",
                _ => Voice is null ? "正在打开麦克风" : "按住说话",
            };
        }
    }

    public string Under
    {
        get
        {
            if (Phase == AnnouncePhase.Live) return Away ? "移回来继续录" : "松手发送，上滑取消";
            if (Phase == AnnouncePhase.Sending || Playing) return "";
            if (_said is null && Broken is { } b) return $"{b.Name}：{b.Detail}";
            if (Trouble == VoiceTrouble.Denied) return "在 Windows 的「隐私和安全性 → 麦克风」里允许桌面应用使用麦克风。";
            if (Trouble == VoiceTrouble.Missing) return "接上麦克风再试一次。";
            if (Trouble == VoiceTrouble.Busy) return "关掉正在通话或录音的应用，再试一次。";
            if (_said is { } said) return said;
            if (Job is not null) return "按住可以再说一段";
            var on = On;
            return on.Count == 0 ? "" : on.Count == 1 ? $"会在「{on[0].Name}」上播" : on.Count == Speakers.Count ? $"会在全部 {on.Count} 台音箱上播" : $"会在 {on.Count} 台音箱上播";
        }
    }

    private void Say(string? text, bool bad = false)
    {
        _said = text;
        Bad = bad;
    }

    private void Tell()
    {
        if (!_closed) Changed?.Invoke();
    }

    public void Set(AnnounceKept next)
    {
        if (!Idle) return;
        Own = next;
        keep(next);
        Tell();
    }

    public void Flip(string id) => Set(Own with { Off = Own.Off.Contains(id) ? Own.Off.Where(x => x != id).ToArray() : [.. Own.Off, id] });
    public void FlipAll() => Set(Own with { Off = On.Count == Speakers.Count ? Speakers.Select(s => s.Id).ToArray() : [] });

    /// <summary>音箱能收传声：这时才去开麦克风，不能传声时麦克风的灯不亮。</summary>
    public bool Usable => Targets is { Unavailable.Length: 0 };

    public async Task LoadAsync()
    {
        var (targets, error) = await api.GetAnnounceTargetsAsync();
        if (targets is not null) Targets = targets;
        else Say(error, true);
        if (!Usable) Shut(Trouble);
        Tell();
    }

    public void Opened(IVoiceInput voice)
    {
        if (_closed) { voice.Dispose(); return; }
        Voice?.Dispose();
        Voice = voice;
        Trouble = VoiceTrouble.None;
        if (!Bad) Say(null);
        Tell();
    }

    /// <summary>关掉麦克风：面板关了、窗口最小化，或麦克风被收走。</summary>
    public void Shut(VoiceTrouble why = VoiceTrouble.None)
    {
        GiveUp();
        Voice?.Dispose();
        Voice = null;
        Trouble = why;
        Tell();
    }

    public void Begin()
    {
        if (_pressed is not null || !Idle) return;
        if (Voice is null)
        {
            if (Trouble == VoiceTrouble.None) Say("正在打开麦克风，稍等");
            Tell();
            return;
        }
        if (On.Count == 0)
        {
            Say("先选至少一台音箱", true);
            Tell();
            return;
        }
        _pressed = _now();
        _paused = pauseOwn?.Invoke() ?? false;
        Voice.Begin(_paused);
        Say(null); // 上一段的停止按钮留着，等新的一段真发出去才换
        Away = false;
        _left = Most;
        Phase = AnnouncePhase.Live;
        Tell();
    }

    /// <summary>录音时由界面定时调用：更新剩余时间，到头自动发送。</summary>
    public void Tick()
    {
        if (_pressed is not { } at) return;
        var rest = Most - (_now() - at).TotalSeconds;
        var left = (int)Math.Ceiling(rest);
        if (rest <= 0) { _ = FinishAsync(); return; }
        if (left == _left) return;
        _left = left;
        Tell();
    }

    public void Move(bool away)
    {
        if (_pressed is null || away == Away) return;
        Away = away;
        Tell();
    }

    public async Task FinishAsync(bool drop = false)
    {
        if (_pressed is not { } at || Voice is not { } voice) return;
        if (drop || Away || (_now() - at).TotalMilliseconds < 350)
        {
            Say(drop || Away ? "已取消，按住可以重录" : "按住不放，说完再松手");
            GiveUp();
            Tell();
            return;
        }
        _pressed = null;
        Phase = AnnouncePhase.Sending;
        Tell();
        var to = On.Select(s => s.Id).ToArray();
        await Task.Delay(140); // 最后一个字的尾音
        var wav = voice.End();
        GoOn();
        var (job, error) = await api.SendAnnounceAsync(wav, to, Own.Volume, Own.Chime);
        Phase = AnnouncePhase.Idle;
        if (job is null) Say(error, true);
        else
        {
            Job = job;
            _ = WatchAsync(job.Id, ++_watch);
        }
        Tell();
    }

    public async Task StopAsync()
    {
        if (Job is not { Done: false } job) return;
        var (next, _) = await api.StopAnnounceAsync(job.Id);
        if (next is null || Job?.Id != job.Id) return;
        Job = next;
        Tell();
    }

    private async Task WatchAsync(string id, int turn)
    {
        var missed = 0;
        while (!_closed && turn == _watch && Playing)
        {
            await Task.Delay(missed == 0 ? 450 : 900);
            var (job, _) = await api.GetAnnounceAsync(id);
            if (_closed || turn != _watch || !Playing) return;
            if (job is not null)
            {
                missed = 0;
                Job = job;
            }
            else if (++missed > 8)
            {
                Job = null;
                Say("不知道后来播得怎么样了", true);
            }
            Tell();
        }
    }

    private void GiveUp()
    {
        if (_pressed is null) return;
        _pressed = null;
        Voice?.Drop();
        Phase = AnnouncePhase.Idle;
        Away = false;
        GoOn();
    }

    private void GoOn()
    {
        if (_paused) resumeOwn?.Invoke();
        _paused = false;
    }

    public void Dispose()
    {
        if (_closed) return;
        GiveUp();
        Voice?.Dispose();
        Voice = null;
        _closed = true;
    }
}
