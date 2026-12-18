using TrackFerry.CoreBridge.Voice;

namespace TrackFerry.CoreBridge.Data;

// 演示模式的传声与推送：虚构的音箱，按次数演一遍，不出声
public sealed partial class SandboxTrackFerryApiClient
{
    private static readonly AnnounceSpeaker[] VoiceSpeakers = [new("demo-1", "客厅小爱", true, false), new("demo-2", "卧室小爱", false, false), new("demo-3", "书房音箱", false, true)];
    private string[] _voiceTo = [];
    private int _voiceSteps;
    private bool _voiceStopped;
    private PushSettings _push = PushSettings.Off;

    private AnnounceJob VoiceJob()
    {
        var state = _voiceStopped ? "cancelled" : _voiceSteps > 8 ? "done" : _voiceSteps > 1 ? "playing" : "waiting";
        return new AnnounceJob("demo", _voiceStopped || _voiceSteps > 8, VoiceSpeakers.Where(s => _voiceTo.Contains(s.Id)).Select(s => new AnnounceTarget(s.Id, s.Name, state, "", s.Playing)).ToArray());
    }

    public Task<(AnnounceTargets? Targets, string Error)> GetAnnounceTargetsAsync(CancellationToken ct = default)
        => Task.FromResult<(AnnounceTargets?, string)>((new AnnounceTargets(VoiceSpeakers, 60, ""), ""));

    public Task<(AnnounceJob? Job, string Error)> SendAnnounceAsync(byte[] wav, IReadOnlyList<string> speakers, int volume, bool chime, CancellationToken ct = default)
    {
        (_voiceTo, _voiceSteps, _voiceStopped) = (speakers.ToArray(), 0, false);
        return Task.FromResult<(AnnounceJob?, string)>((VoiceJob(), ""));
    }

    public Task<(AnnounceJob? Job, string Error)> GetAnnounceAsync(string id, CancellationToken ct = default)
    {
        _voiceSteps++;
        return Task.FromResult<(AnnounceJob?, string)>((VoiceJob(), ""));
    }

    public Task<(AnnounceJob? Job, string Error)> StopAnnounceAsync(string id, CancellationToken ct = default)
    {
        _voiceStopped = true;
        return Task.FromResult<(AnnounceJob?, string)>((VoiceJob(), ""));
    }

    public Task<(PushSettings? Settings, string Error)> GetPushSettingsAsync(CancellationToken ct = default) => Task.FromResult<(PushSettings?, string)>((_push, ""));

    public Task<(PushSettings? Settings, string Error)> SavePushSettingsAsync(PushSettings settings, CancellationToken ct = default)
    {
        _push = settings;
        return Task.FromResult<(PushSettings?, string)>((_push, ""));
    }

    public Task<(string? Token, string Error)> GeneratePushTokenAsync(CancellationToken ct = default)
        => Task.FromResult<(string?, string)>((null, "演示模式不签发令牌，连接服务器后再生成。"));
}
