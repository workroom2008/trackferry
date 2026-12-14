using TrackFerry.CoreBridge.Data;
using TrackFerry.CoreBridge.Models;
using Xunit;

namespace TrackFerry.Desktop.Tests;

public sealed class NetworkRouteManagerTests
{
    [Fact]
    public async Task EvaluateRoute_PrefersLanWhenReachableAndServerIdMatches()
    {
        var manager = new NetworkRouteManager((url, _, _) =>
        {
            if (url.StartsWith("http://192.168", StringComparison.Ordinal))
            {
                return Task.FromResult(new PingProbeResult(true, "srv-home-01", "2.4.0", 6));
            }
            return Task.FromResult(new PingProbeResult(true, "srv-home-01", "2.4.0", 48));
        });

        manager.Configure(new ServerEndpointConfig(
            "srv-home-01", "Home NAS", "http://192.168.50.10:18561", "https://music.example.com", "tok"));

        var route = await manager.EvaluateRouteAsync();
        Assert.Equal(NetworkRouteKind.LanDirect, route);
        Assert.Equal(AudioQuality.Original, manager.ResolveEffectiveQuality());
    }

    [Fact]
    public async Task EvaluateRoute_RejectsMismatchedLanServerId_AndFallsBackToWanHttps()
    {
        var manager = new NetworkRouteManager((url, _, _) =>
        {
            if (url.StartsWith("http://192.168", StringComparison.Ordinal))
            {
                // 局域网同 IP 指向了另一台不同 server_id 的实例，必须拦截防串服
                return Task.FromResult(new PingProbeResult(true, "srv-wrong-99", "2.4.0", 5));
            }
            return Task.FromResult(new PingProbeResult(true, "srv-home-01", "2.4.0", 55));
        });

        manager.Configure(new ServerEndpointConfig(
            "srv-home-01", "Home NAS", "http://192.168.50.10:18561", "https://music.example.com", "tok",
            LanQuality: AudioQuality.Original,
            WanQuality: AudioQuality.Standard192));

        var route = await manager.EvaluateRouteAsync();
        Assert.Equal(NetworkRouteKind.WanHttps, route);
        Assert.Equal(AudioQuality.Standard192, manager.ResolveEffectiveQuality());
    }
}
