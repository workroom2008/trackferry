using System.Text.Json;
using TrackFerry.CoreBridge.Voice;

namespace TrackFerry.CoreBridge.Data;

// 传声与推送音频
public sealed partial class HttpTrackFerryApiClient
{
    private const string NoSuchApi = "没有这个接口"; // 老版本服务器的回答

    private async Task<(T? Value, string Error)> AskAsync<T>(HttpMethod method, string path, object? payload, Func<JsonElement, T> parse, CancellationToken ct, TimeSpan? timeout = null) where T : class
    {
        var (ok, doc, error) = await SendJsonWithBodyAsync(method, path, payload, ct, timeout);
        if (!ok) return (null, error);
        if (doc is null) return (null, "服务器没有返回内容");
        using (doc) return (parse(doc.RootElement), "");
    }

    public async Task<(AnnounceTargets? Targets, string Error)> GetAnnounceTargetsAsync(CancellationToken ct = default)
    {
        var (targets, error) = await AskAsync(HttpMethod.Get, "/api/announce", null, AnnounceTargets.Parse, ct);
        return error == NoSuchApi ? (new AnnounceTargets([], 0, "服务器还没有传声功能，更新服务器后再用"), "") : (targets, error);
    }

    public Task<(AnnounceJob? Job, string Error)> SendAnnounceAsync(byte[] wav, IReadOnlyList<string> speakers, int volume, bool chime, CancellationToken ct = default)
        => AskAsync(HttpMethod.Post, $"/api/announce?{string.Join("&", speakers.Select(s => "device=" + Uri.EscapeDataString(s)))}&volume={volume}&chime={(chime ? 1 : 0)}", wav, AnnounceJob.Parse, ct, TimeSpan.FromSeconds(60));

    public Task<(AnnounceJob? Job, string Error)> GetAnnounceAsync(string id, CancellationToken ct = default)
        => AskAsync(HttpMethod.Get, $"/api/announce/{Uri.EscapeDataString(id)}", null, AnnounceJob.Parse, ct);

    public Task<(AnnounceJob? Job, string Error)> StopAnnounceAsync(string id, CancellationToken ct = default)
        => AskAsync(HttpMethod.Delete, $"/api/announce/{Uri.EscapeDataString(id)}", null, AnnounceJob.Parse, ct);

    public async Task<(PushSettings? Settings, string Error)> GetPushSettingsAsync(CancellationToken ct = default)
    {
        var (settings, error) = await AskAsync(HttpMethod.Get, "/api/push/settings", null, PushSettings.Parse, ct);
        return (settings, error == NoSuchApi ? "服务器需要更新" : error);
    }

    public Task<(PushSettings? Settings, string Error)> SavePushSettingsAsync(PushSettings settings, CancellationToken ct = default)
        => AskAsync(HttpMethod.Put, "/api/push/settings", settings.Payload(), PushSettings.Parse, ct);

    public Task<(string? Token, string Error)> GeneratePushTokenAsync(CancellationToken ct = default)
        => AskAsync(HttpMethod.Post, "/api/push/settings/token", new { }, root => GetString(root, "token") ?? "", ct);
}
