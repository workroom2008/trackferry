using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using TrackFerry.CoreBridge.Data;
using TrackFerry.CoreBridge.Voice;
using TrackFerry.Desktop.Controls;
using Xunit;

namespace TrackFerry.Desktop.Tests;

/// <summary>传声与推送音频。只连本机假服务，音箱都是虚构的。</summary>
public sealed class AnnounceTests
{
    private sealed class FakeVoice : IVoiceInput
    {
        public string Log = "";
        public float Level => .5f;
        public void Begin(bool fresh = false) => Log += "录";
        public byte[] End() { Log += "完"; return [1]; }
        public void Drop() => Log += "弃";
        public void Dispose() => Log += "关";
    }

    private sealed class Stage : IDisposable
    {
        public DateTime Now = DateTime.UnixEpoch;
        public AnnounceKept Kept = AnnounceKept.Fresh;
        public string Music = "";
        public readonly FakeVoice Voice = new();
        public readonly AnnounceSession Session;
        private readonly SandboxTrackFerryApiClient _api = new();

        public Stage()
        {
            Session = new AnnounceSession(_api, Kept, k => Kept = k, () => { Music += "停"; return true; }, () => Music += "放", () => Now);
        }

        public static async Task<Stage> OpenAsync()
        {
            var s = new Stage();
            await s.Session.LoadAsync();
            s.Session.Opened(s.Voice);
            return s;
        }

        public void Dispose() { Session.Dispose(); _api.Dispose(); }
    }

    [Fact]
    public async Task HoldAndLetGo_SendsToChosenSpeakers()
    {
        using var s = await Stage.OpenAsync();
        Assert.Equal("按住说话", s.Session.Line);
        Assert.Equal("会在全部 3 台音箱上播", s.Session.Under);
        s.Session.Flip("demo-2");
        Assert.Equal("会在 2 台音箱上播", s.Session.Under);
        Assert.Equal(["demo-2"], s.Kept.Off);

        s.Session.Begin();
        Assert.Equal("正在听 0:00", s.Session.Line);
        s.Now = s.Now.AddSeconds(3);
        s.Session.Tick();
        Assert.Equal("正在听 0:03", s.Session.Line);
        await s.Session.FinishAsync();
        Assert.Equal("录完", s.Voice.Log);
        Assert.Equal("停放", s.Music);
        Assert.Equal(["demo-1", "demo-3"], s.Session.Job!.Targets.Select(t => t.Id));
        Assert.Equal("音箱正在准备", s.Session.Line);
        await s.Session.StopAsync();
        Assert.Equal("已停止", s.Session.Line);
        Assert.Equal("按住可以再说一段", s.Session.Under);
    }

    [Fact]
    public async Task SlideUpOrShortPress_SendsNothing()
    {
        using var s = await Stage.OpenAsync();
        s.Session.Begin();
        s.Now = s.Now.AddSeconds(2);
        s.Session.Move(true);
        Assert.Equal(("松手取消", AnnounceMood.Cancel), (s.Session.Line, s.Session.Mood));
        await s.Session.FinishAsync();
        Assert.Equal("已取消，按住可以重录", s.Session.Under);

        s.Session.Begin();
        s.Now = s.Now.AddMilliseconds(200);
        await s.Session.FinishAsync();
        Assert.Equal("按住不放，说完再松手", s.Session.Under);
        Assert.Null(s.Session.Job);
        Assert.Equal("录弃录弃", s.Voice.Log);
        Assert.Equal("停放停放", s.Music);
    }

    [Fact]
    public async Task NoSpeaker_AsksForOne_AndTimeUpSends()
    {
        using var s = await Stage.OpenAsync();
        s.Session.FlipAll();
        s.Session.Begin();
        Assert.True(s.Session.Idle && s.Session.Warns);
        Assert.Equal("先选至少一台音箱", s.Session.Under);
        s.Session.FlipAll();
        s.Session.Begin();
        s.Now = s.Now.AddSeconds(52);
        s.Session.Tick();
        Assert.Equal("还能说 8 秒", s.Session.Line);
        s.Now = s.Now.AddSeconds(9);
        s.Session.Tick();
        Assert.Equal(AnnouncePhase.Sending, s.Session.Phase);
        for (var i = 0; i < 100 && s.Session.Job is null; i++) await Task.Delay(20);
        Assert.NotNull(s.Session.Job);
    }

    [Fact]
    public async Task ClosingWhileRecording_DropsItAndLetsTheMicrophoneGo()
    {
        var s = await Stage.OpenAsync();
        s.Session.Begin();
        s.Dispose();
        Assert.Equal("录弃关", s.Voice.Log);
        Assert.Equal("停放", s.Music);
        var late = new FakeVoice();
        s.Session.Opened(late);
        Assert.Equal("关", late.Log);
    }

    [Fact]
    public void Wav_HasAPlainHeader_AndMixesChannels()
    {
        var mono = VoiceWav.Mono([1f, 0f, -1f, -1f], 2);
        Assert.Equal([16383, -32767], mono.Select(x => (int)x));
        var wav = VoiceWav.Encode([mono, [7]], 48000);
        Assert.Equal(44 + 6, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(48000, BitConverter.ToInt32(wav, 24));
        Assert.Equal(6, BitConverter.ToInt32(wav, 40));
        Assert.Equal(7, BitConverter.ToInt16(wav, 48));
        Assert.Equal(0, VoiceWav.Loudness(new short[100]));
        Assert.Equal(1, VoiceWav.Loudness(Enumerable.Repeat((short)30000, 100).ToArray()));
    }

    [Fact]
    public void QuietBar_RunsFromNoonToNoon()
    {
        Assert.Equal(23 * 60, QuietClock.Minutes("23:00"));
        Assert.True(QuietClock.Place(23 * 60) < QuietClock.Place(7 * 60));
        Assert.Equal(0, QuietClock.At(.5));
        Assert.Equal(12 * 60, QuietClock.At(0));
        foreach (var m in new[] { 0, 345, 720, 1425 }) Assert.Equal(m, QuietClock.At(QuietClock.Place(m)));
        Assert.Equal("03:45", QuietClock.Text(225));
    }

    [Fact]
    public void Light_IsABallInTheMiddle_AndARingAtTheEdge()
    {
        var orb = new byte[64 * 64 * 4];
        AuroraPixels.Orb(orb, 64, new AuroraLight(8, .3f, false));
        Assert.Equal(0, orb[3]);
        Assert.Equal(255, orb[(32 * 64 + 32) * 4 + 3]);
        var light = new AuroraLight(2, .4f, true);
        for (var i = 0; i < 40; i++) light.Step(.03f, AnnounceMood.Live, .5f, false);
        var rim = new byte[200 * 120 * 4];
        AuroraPixels.Rim(rim, 200, 120, 1200, 720, light);
        Assert.Equal(0, rim[(60 * 200 + 100) * 4 + 3]);
        Assert.True(rim[(60 * 200) * 4 + 3] > 100 && rim[(119 * 200 + 100) * 4 + 3] > 100);
        for (var i = 0; i < rim.Length; i += 4) Assert.True(rim[i] <= rim[i + 3] && rim[i + 1] <= rim[i + 3] && rim[i + 2] <= rim[i + 3]);
    }

    [Fact]
    public async Task Client_SendsTheRecording_AndUnderstandsOldServers()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        string? query = null, type = null, saved = null;
        var sent = 0L;
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await listener.GetContextAsync(); } catch { return; }
                using var body = new MemoryStream();
                await c.Request.InputStream.CopyToAsync(body);
                var (code, text) = (c.Request.HttpMethod, c.Request.Url!.AbsolutePath) switch
                {
                    ("POST", "/api/announce") => (202, """{"id":"a1","done":false,"targets":[{"device_id":"x 1","name":"客厅","state":"playing","detail":"","resumed":false}]}"""),
                    ("PUT", "/api/push/settings") => (200, """{"enabled":true,"has_token":true,"speakers":[],"max_volume":40,"quiet_from":"23:00","quiet_to":"07:00","hosts":["192.168.1.10:8123"]}"""),
                    _ => (404, """{"message":"没有这个接口"}"""),
                };
                if (code == 202) (query, type, sent) = (c.Request.Url.Query, c.Request.ContentType, body.Length);
                if (code == 200) saved = Encoding.UTF8.GetString(body.ToArray());
                c.Response.StatusCode = code;
                c.Response.ContentType = "application/json";
                await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(text));
                c.Response.Close();
            }
        });
        using var api = new HttpTrackFerryApiClient($"http://127.0.0.1:{port}", "demo");
        var (old, none) = await api.GetAnnounceTargetsAsync();
        Assert.Equal(("服务器还没有传声功能，更新服务器后再用", ""), (old!.Unavailable, none));
        Assert.Equal("服务器需要更新", (await api.GetPushSettingsAsync()).Error);
        var (job, _) = await api.SendAnnounceAsync(new byte[50], ["x 1", "y"], 45, true);
        Assert.Equal("正在播", job!.Targets[0].Says);
        Assert.Equal(("?device=x%201&device=y&volume=45&chime=1", "audio/wav", 50L), (query, type, sent));
        var (settings, _) = await api.SavePushSettingsAsync(PushSettings.Off with { Enabled = true, MaxVolume = 40 });
        Assert.Equal(["192.168.1.10:8123"], settings!.Hosts);
        using var doc = JsonDocument.Parse(saved!);
        Assert.Equal(["enabled", "speakers", "max_volume", "quiet_from", "quiet_to", "hosts"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        listener.Stop();
    }
}
