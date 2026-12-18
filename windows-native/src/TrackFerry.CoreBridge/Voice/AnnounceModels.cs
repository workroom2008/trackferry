using System.Text.Json;

namespace TrackFerry.CoreBridge.Voice;

public sealed record AnnounceSpeaker(string Id, string Name, bool Playing, bool Stereo);

/// <summary>能传声的音箱。Unavailable 不为空时整个功能用不了，内容是原因。</summary>
public sealed record AnnounceTargets(IReadOnlyList<AnnounceSpeaker> Speakers, int MaxSeconds, string Unavailable)
{
    public static AnnounceTargets Parse(JsonElement root) => new(
        Json.Items(root, "speakers").Select(s => new AnnounceSpeaker(Json.Text(s, "id"), Json.Text(s, "name"), Json.Flag(s, "playing"), Json.Flag(s, "stereo"))).ToArray(),
        Json.Number(root, "max_seconds", 60), Json.Text(root, "unavailable"));
}

public sealed record AnnounceTarget(string Id, string Name, string State, string Detail, bool Resumed)
{
    public string Says => State switch
    {
        "waiting" => "等待播放",
        "playing" => "正在播",
        "done" => Resumed ? "播完，接着放歌" : "播完了",
        "cancelled" => "已停止",
        _ => "没播成",
    };
}

public sealed record AnnounceJob(string Id, bool Done, IReadOnlyList<AnnounceTarget> Targets)
{
    public static AnnounceJob Parse(JsonElement root) => new(Json.Text(root, "id"), Json.Flag(root, "done"),
        Json.Items(root, "targets").Select(t => new AnnounceTarget(Json.Text(t, "device_id"), Json.Text(t, "name"), Json.Text(t, "state"), Json.Text(t, "detail"), Json.Flag(t, "resumed"))).ToArray());
}

/// <summary>上次的选择。Off 记的是取消勾选的音箱，新添的音箱默认会播；Volume 为 0 是跟随音箱。</summary>
public sealed record AnnounceKept(IReadOnlyList<string> Off, int Volume = 0, bool Chime = true)
{
    public static readonly AnnounceKept Fresh = new([]);
}

/// <summary>推送音频的设置。Speakers 为空是全部音箱，MaxVolume 为 0 是不限，QuietFrom 为空是没有免打扰。</summary>
/// <param name="NasOffset">NAS 的时区（东偏分钟），免打扰按它执行；不知道时为 null。</param>
public sealed record PushSettings(bool Enabled, bool HasToken, IReadOnlyList<string> Speakers, int MaxVolume, string QuietFrom, string QuietTo, IReadOnlyList<string> Hosts, int? NasOffset = null)
{
    public static readonly PushSettings Off = new(false, false, [], 0, "", "", []);

    public static PushSettings Parse(JsonElement root) => new(Json.Flag(root, "enabled"), Json.Flag(root, "has_token"), Json.Words(root, "speakers"),
        Json.Number(root, "max_volume", 0), Json.Text(root, "quiet_from"), Json.Text(root, "quiet_to"), Json.Words(root, "hosts"),
        root.TryGetProperty("clock", out var clock) && clock.ValueKind == JsonValueKind.Object && clock.TryGetProperty("offset_min", out var off) && off.TryGetInt32(out var min) ? min : null);

    public object Payload() => new { enabled = Enabled, speakers = Speakers, max_volume = MaxVolume, quiet_from = QuietFrom, quiet_to = QuietTo, hosts = Hosts };
}

/// <summary>免打扰时间条的换算：条子从中午到中午，夜里那一段在上面是连着的；拖动按一刻钟取整。</summary>
public static class QuietClock
{
    public const int Day = 24 * 60;
    public const int Step = 15;

    public static int Minutes(string time)
    {
        var p = time.Split(':');
        return p.Length == 2 && int.TryParse(p[0], out var h) && int.TryParse(p[1], out var m) ? (h * 60 + m) % Day : 0;
    }

    public static string Text(int minutes) { minutes = (minutes % Day + Day) % Day; return $"{minutes / 60:00}:{minutes % 60:00}"; }

    /// <summary>这台电脑比 NAS 快多少分钟：免打扰按电脑时间填写、按 NAS 时间保存。</summary>
    public static int Shift(int? nasOffset) => nasOffset is { } nas ? (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes - nas : 0;
    public static double Place(int minutes) => (minutes + Day / 2) % Day / (double)Day;
    public static int At(double fraction) => ((int)Math.Round(Math.Clamp(fraction, 0, 1) * Day / Step) * Step + Day / 2) % Day;
}

internal static class Json
{
    public static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    public static bool Flag(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    public static int Number(JsonElement e, string name, int otherwise) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : otherwise;
    public static IEnumerable<JsonElement> Items(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
    public static string[] Words(JsonElement e, string name) => Items(e, name).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray();
}
