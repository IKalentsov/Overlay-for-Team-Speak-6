using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.Logging;
using OverlayForTS6.Core.TeamSpeak;
using OverlayForTS6.Core.Tests.Infrastructure;
using OverlayForTS6.FakeServer;

namespace OverlayForTS6.Core.Tests.TeamSpeak;

public sealed class RemoteAppsClientTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Транспорт-независимая проверка протокола: auth-хендшейк, снимок, битый кадр, события.
    /// Идёт поверх named pipe, поэтому работает и там, где loopback-TCP запрещён.
    /// </summary>
    [Fact]
    public async Task OverPipe_HandshakeSnapshotAndTypedEvents()
    {
        using var ct = new CancellationTokenSource(Timeout);
        using var pair = await DuplexWebSocketPair.CreateAsync(ct.Token);

        await using var client = new RemoteAppsClient(
            new TeamSpeakConfig(), NullLog.Instance, (_, _) => Task.FromResult(pair.Client));

        var authRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventTask = new TaskCompletionSource<TeamSpeakEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.AuthRequested += (_, _) => authRequested.TrySetResult();
        client.EventReceived += (_, e) =>
        {
            if (e is TalkStatusChangedEvent)
            {
                eventTask.TrySetResult(e);
            }
        };

        var serverTask = Task.Run(async () =>
        {
            var buffer = new byte[8192];
            var auth = await DuplexWebSocketPair.ReceiveTextAsync(pair.Server, buffer, ct.Token);
            Assert.Contains("\"type\":\"auth\"", auth);
            Assert.Contains("dev.ikalentsov.overlayforts6", auth);

            await DuplexWebSocketPair.SendTextAsync(pair.Server, FakeTs6Frames.AuthFrame(12), ct.Token);
            await DuplexWebSocketPair.SendTextAsync(pair.Server, " definitely not json ", ct.Token);
            await DuplexWebSocketPair.SendTextAsync(pair.Server, FakeTs6Frames.Talk(3, 1), ct.Token);
        }, ct.Token);

        var snapshot = await client.ConnectAsync(ct.Token);

        await authRequested.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(FakeTs6Frames.ApiKey, snapshot.ApiKey);
        var connection = Assert.Single(snapshot.Connections);
        Assert.Equal(12, connection.Clients.Count);
        Assert.Equal("Player 01", connection.Clients[0].Properties.Nickname);
        Assert.True(connection.Clients[1].Properties.InputMuted);
        Assert.True(connection.Clients[2].Properties.FlagTalking);
        Assert.Equal(2, connection.Channels.Count);
        Assert.Equal("General", connection.Channels[0].Name);

        var received = Assert.IsType<TalkStatusChangedEvent>(await eventTask.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken));
        Assert.Equal(3, received.ClientId);
        Assert.True(received.Talking);

        await serverTask;
    }

    [Fact]
    public async Task OverPipe_EventsAfterBadFrame_StillArriveTyped()
    {
        using var ct = new CancellationTokenSource(Timeout);
        using var pair = await DuplexWebSocketPair.CreateAsync(ct.Token);

        await using var client = new RemoteAppsClient(
            new TeamSpeakConfig(), NullLog.Instance, (_, _) => Task.FromResult(pair.Client));

        var eventTask = new TaskCompletionSource<ClientPropertiesUpdatedEvent>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        client.EventReceived += (_, e) =>
        {
            if (e is ClientPropertiesUpdatedEvent updated)
            {
                eventTask.TrySetResult(updated);
            }
        };

        _ = Task.Run(async () =>
        {
            var buffer = new byte[8192];
            await DuplexWebSocketPair.ReceiveTextAsync(pair.Server, buffer, ct.Token);
            await DuplexWebSocketPair.SendTextAsync(pair.Server, FakeTs6Frames.AuthFrame(2), ct.Token);
            await DuplexWebSocketPair.SendTextAsync(pair.Server, "{ broken", ct.Token);
            await DuplexWebSocketPair.SendTextAsync(pair.Server, FakeTs6Frames.ClientUpdated(5, "Player 05 muted", true), ct.Token);
        }, ct.Token);

        _ = await client.ConnectAsync(ct.Token);

        var received = await eventTask.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(5, received.ClientId);
        Assert.Equal("Player 05 muted", received.Properties.Nickname);
        Assert.True(received.Properties.InputMuted);
    }

    [Fact]
    public async Task OverPipe_CloseBeforeAuth_WithKey_ThrowsAuthRejected()
    {
        using var ct = new CancellationTokenSource(Timeout);
        using var pair = await DuplexWebSocketPair.CreateAsync(ct.Token);

        await using var client = new RemoteAppsClient(
            new TeamSpeakConfig { ApiKey = "stale-key" },
            NullLog.Instance,
            (_, _) => Task.FromResult(pair.Client));

        var serverTask = Task.Run(async () =>
        {
            var buffer = new byte[8192];
            await DuplexWebSocketPair.ReceiveTextAsync(pair.Server, buffer, ct.Token);
            await pair.Server.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "denied", ct.Token);
        }, ct.Token);

        await Assert.ThrowsAsync<AuthRejectedException>(() => client.ConnectAsync(ct.Token));
        await serverTask;
    }

    [Fact]
    public async Task OverPipe_CloseBeforeAuth_WithoutKey_ThrowsPendingCanceled()
    {
        using var ct = new CancellationTokenSource(Timeout);
        using var pair = await DuplexWebSocketPair.CreateAsync(ct.Token);

        await using var client = new RemoteAppsClient(
            new TeamSpeakConfig(),
            NullLog.Instance,
            (_, _) => Task.FromResult(pair.Client));

        var serverTask = Task.Run(async () =>
        {
            var buffer = new byte[8192];
            await DuplexWebSocketPair.ReceiveTextAsync(pair.Server, buffer, ct.Token);
            await pair.Server.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "denied", ct.Token);
        }, ct.Token);

        await Assert.ThrowsAsync<AuthPendingCanceledException>(() => client.ConnectAsync(ct.Token));
        await serverTask;
    }

    /// <summary>Настоящий loopback: проверяет HTTP-хендшейк и наш TcpListener-сервер.</summary>
    [Fact]
    public async Task Tcp_TalkStatusChanged_IsReportedAsTypedEvent()
    {
        Assert.SkipUnless(!Networking.LoopbackTcpIsBlocked(), "loopback TCP is blocked in this sandbox");

        await using var server = FakeTeamSpeakServer.Start(clientCount: 12, autoScript: false, log: _ => { });
        await using var client = new RemoteAppsClient(new TeamSpeakConfig { Port = server.Port }, NullLog.Instance);
        using var ct = new CancellationTokenSource(Timeout);

        var eventTask = new TaskCompletionSource<TalkStatusChangedEvent>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        client.EventReceived += (_, e) =>
        {
            if (e is TalkStatusChangedEvent talk)
            {
                eventTask.TrySetResult(talk);
            }
        };

        _ = await client.ConnectAsync(ct.Token);
        await server.SendTalkAsync(3, 1);

        var received = await eventTask.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(3, received.ClientId);
        Assert.Equal(1, received.Status);
        Assert.True(received.Talking);
    }

    [Fact]
    public async Task Tcp_Connect_WhenServerIsDown_Throws()
    {
        Assert.SkipUnless(!Networking.LoopbackTcpIsBlocked(), "loopback TCP is blocked in this sandbox");

        int freePort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            freePort = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        await using var client = new RemoteAppsClient(new TeamSpeakConfig { Port = freePort }, NullLog.Instance);
        using var ct = new CancellationTokenSource(Timeout);

        await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync(ct.Token));
    }
}
