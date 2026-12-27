using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.Logging;
using OverlayForTS6.Core.State;
using OverlayForTS6.Core.TeamSpeak;
using OverlayForTS6.Core.Tests.Infrastructure;

namespace OverlayForTS6.Core.Tests.TeamSpeak;

public sealed class TeamSpeakConnectionSupervisorTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ProcessMissing_NoConnectionAttempts_AndIdleLog()
    {
        var log = new RecordingLog();
        var attempts = 0;
        var statuses = new List<ConnectionStatus>();
        var supervisor = new TeamSpeakConnectionSupervisor(
            new TeamSpeakConfig(),
            log,
            clientFactory: (_, _) =>
            {
                attempts++;
                return new FakeClient();
            },
            processFactory: _ => null,
            delay: (_, _) => Task.CompletedTask);
        supervisor.StatusChanged += (_, status) => statuses.Add(status);

        await supervisor.RunAsync(CancellationToken.None);

        Assert.Equal(0, attempts);
        Assert.True(log.Contains("ts process not running, idle"));
        Assert.Contains(statuses, status => status.State == ConnectionState.NoProcess);
        await supervisor.DisposeAsync();
    }

    [Fact]
    public async Task PortClosed_RetriesOneTwoFiveThenStops()
    {
        var log = new RecordingLog();
        var process = new FakeTeamSpeakProcess();
        var attempts = 0;
        var delays = new List<TimeSpan>();
        var statuses = new List<ConnectionStatus>();

        var supervisor = new TeamSpeakConnectionSupervisor(
            new TeamSpeakConfig(),
            log,
            clientFactory: (_, _) =>
            {
                attempts++;
                return new FakeClient
                {
                    Connect = _ => throw new System.Net.Sockets.SocketException(10061, "refused"),
                };
            },
            processFactory: _ => process,
            delay: (wait, _) =>
            {
                delays.Add(wait);
                return Task.CompletedTask;
            });
        supervisor.StatusChanged += (_, status) => statuses.Add(status);

        await supervisor.RunAsync(CancellationToken.None);

        Assert.Equal(4, attempts);
        Assert.Equal(
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)],
            delays);
        Assert.Equal(4, log.Entries.Count(entry => entry.Message.Contains("connect failed")));
        Assert.True(log.Contains("retries stopped"));
        Assert.Contains(statuses, status => status.State == ConnectionState.RetriesStopped);
        await supervisor.DisposeAsync();
    }

    [Fact]
    public async Task RetrySucceeds_ReachesLive()
    {
        var log = new RecordingLog();
        var process = new FakeTeamSpeakProcess();
        var attempts = 0;
        var live = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshot = new TaskCompletionSource<ChannelSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

        var supervisor = new TeamSpeakConnectionSupervisor(
            new TeamSpeakConfig { ApiKey = "valid-key" },
            log,
            clientFactory: (_, _) =>
            {
                attempts++;
                var client = new FakeClient
                {
                    Connect = _ => attempts < 3
                        ? throw new System.Net.Sockets.SocketException(10061, "refused")
                        : Task.FromResult(Auth("valid-key")),
                };
                return client;
            },
            processFactory: _ => process,
            delay: (_, _) => Task.CompletedTask);
        supervisor.StatusChanged += (_, status) =>
        {
            if (status.State == ConnectionState.Live)
            {
                live.TrySetResult();
            }
        };
        supervisor.SnapshotChanged += (_, current) =>
        {
            if (current.InChannel)
            {
                snapshot.TrySetResult(current);
            }
        };

        var run = supervisor.RunAsync(CancellationToken.None);
        await live.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(3, attempts);
        var current = await snapshot.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(2, current.CurrentChannelClients.Count);

        // дальше сеанс не нужен: закрываем сокет, супервизор должен завершиться
        supervisor.Cancel();
        await run.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        await supervisor.DisposeAsync();
    }

    [Fact]
    public async Task AuthPending_LogsAndReportsStatus()
    {
        var log = new RecordingLog();
        var process = new FakeTeamSpeakProcess();
        var pending = new TaskCompletionSource<ConnectionStatus>(TaskCreationOptions.RunContinuationsAsynchronously);

        var supervisor = new TeamSpeakConnectionSupervisor(
            new TeamSpeakConfig(),
            log,
            clientFactory: (_, _) => new FakeClient
            {
                Connect = async ct =>
                {
                    await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
                    return Auth("");
                },
            },
            processFactory: _ => process);
        supervisor.StatusChanged += (_, status) =>
        {
            if (status.State == ConnectionState.AuthPending)
            {
                pending.TrySetResult(status);
            }
        };

        var run = supervisor.RunAsync(CancellationToken.None);
        var status = await pending.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal("auth pending", status.Message);
        Assert.True(log.Contains("auth pending"));

        supervisor.Cancel();
        await run.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        await supervisor.DisposeAsync();
    }

    [Fact]
    public async Task AuthRejected_ClearsKey_AndRetriesAsNewApp()
    {
        var log = new RecordingLog();
        var process = new FakeTeamSpeakProcess();
        var keys = new List<string>();
        var apiKeys = new List<string>();
        var statuses = new List<ConnectionStatus>();
        var attempt = 0;

        var supervisor = new TeamSpeakConnectionSupervisor(
            new TeamSpeakConfig { ApiKey = "stale-key" },
            log,
            clientFactory: (config, _) =>
            {
                keys.Add(config.ApiKey);
                attempt++;
                return attempt == 1
                    ? new FakeClient { Connect = _ => throw new AuthRejectedException("denied") }
                    : new FakeClient { Connect = _ => throw new AuthPendingCanceledException("denied") };
            },
            processFactory: _ => process,
            delay: (_, _) => Task.CompletedTask);
        supervisor.ApiKeyChanged += (_, key) => apiKeys.Add(key);
        supervisor.StatusChanged += (_, status) => statuses.Add(status);

        await supervisor.RunAsync(CancellationToken.None);

        Assert.Equal(["stale-key", ""], keys);
        Assert.Equal([""], apiKeys);
        Assert.True(log.Contains("auth rejected, retrying as new app"));
        Assert.Contains(statuses, status => status.State == ConnectionState.AuthRejected);
        Assert.Contains(statuses, status => status.State == ConnectionState.RetriesStopped);
        await supervisor.DisposeAsync();
    }

    [Fact]
    public async Task ProcessExit_StopsSocketAndClearsSnapshot()
    {
        var log = new RecordingLog();
        var process = new FakeTeamSpeakProcess();
        var live = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var empty = new TaskCompletionSource<ChannelSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

        var supervisor = new TeamSpeakConnectionSupervisor(
            new TeamSpeakConfig { ApiKey = "valid-key" },
            log,
            clientFactory: (_, _) => new FakeClient { Connect = _ => Task.FromResult(Auth("valid-key")) },
            processFactory: _ => process);
        supervisor.StatusChanged += (_, status) =>
        {
            if (status.State == ConnectionState.Live)
            {
                live.TrySetResult();
            }
        };
        supervisor.SnapshotChanged += (_, snapshot) =>
        {
            if (!snapshot.InChannel)
            {
                empty.TrySetResult(snapshot);
            }
        };

        var run = supervisor.RunAsync(CancellationToken.None);
        await live.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        process.Exit();
        await run.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        var snapshot = await empty.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.False(snapshot.InChannel);
        Assert.Empty(snapshot.Clients);
        Assert.True(log.Contains("ts process exited"));
        await supervisor.DisposeAsync();
    }

    [Fact]
    public async Task LiveEvent_UpdatesSnapshot()
    {
        var log = new RecordingLog();
        var process = new FakeTeamSpeakProcess();
        var client = new FakeClient { Connect = _ => Task.FromResult(Auth("valid-key")) };
        var live = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var talking = new TaskCompletionSource<ChannelSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

        var supervisor = new TeamSpeakConnectionSupervisor(
            new TeamSpeakConfig { ApiKey = "valid-key" },
            log,
            clientFactory: (_, _) => client,
            processFactory: _ => process);
        supervisor.StatusChanged += (_, status) =>
        {
            if (status.State == ConnectionState.Live)
            {
                live.TrySetResult();
            }
        };
        supervisor.SnapshotChanged += (_, snapshot) =>
        {
            if (snapshot.Clients.Any(member => member.Id == 11 && member.Talking))
            {
                talking.TrySetResult(snapshot);
            }
        };

        var run = supervisor.RunAsync(CancellationToken.None);
        await live.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        client.Raise(new TalkStatusChangedEvent(1, 11, 1, false));
        var current = await talking.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.True(current.Clients.Single(member => member.Id == 11).Talking);

        supervisor.Cancel();
        await run.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        await supervisor.DisposeAsync();
    }

    [Fact]
    public async Task AuthResponse_SavesNewApiKey()
    {
        var log = new RecordingLog();
        var process = new FakeTeamSpeakProcess();
        var keys = new List<string>();
        var live = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var supervisor = new TeamSpeakConnectionSupervisor(
            new TeamSpeakConfig(),
            log,
            clientFactory: (_, _) => new FakeClient { Connect = _ => Task.FromResult(Auth("issued-key")) },
            processFactory: _ => process);
        supervisor.ApiKeyChanged += (_, key) => keys.Add(key);
        supervisor.StatusChanged += (_, status) =>
        {
            if (status.State == ConnectionState.Live)
            {
                live.TrySetResult();
            }
        };

        var run = supervisor.RunAsync(CancellationToken.None);
        await live.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal(["issued-key"], keys);
        Assert.True(log.Contains("apiKey received"));

        supervisor.Cancel();
        await run.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        await supervisor.DisposeAsync();
    }

    private static AuthSnapshot Auth(string apiKey)
    {
        var properties = new ClientProperties(
            "Nick", "", InputMuted: false, InputHardware: true, InputDeactivated: false,
            OutputMuted: false, OutputOnlyMuted: false, IsMuted: false, Away: false, FlagTalking: false);
        var other = new AuthClient(11, 1, properties with { Nickname = "Other" });

        return new AuthSnapshot(apiKey,
        [
            new ConnectionSnapshot(
                1,
                10,
                [new TeamSpeakChannel(1, 0, 0, "General")],
                [new AuthClient(10, 1, properties), other]),
        ]);
    }

    private sealed class FakeClient : IRemoteAppsClient
    {
        private readonly TaskCompletionSource _disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<CancellationToken, Task<AuthSnapshot>> Connect { get; init; } =
            _ => Task.FromResult(Auth(""));

        public event EventHandler? AuthRequested;

        public event EventHandler<TeamSpeakEvent>? EventReceived;

        public async Task<AuthSnapshot> ConnectAsync(CancellationToken ct)
        {
            AuthRequested?.Invoke(this, EventArgs.Empty);
            return await Connect(ct);
        }

        public Task WaitForDisconnectAsync(CancellationToken ct) => _disconnected.Task.WaitAsync(ct);

        public void Raise(TeamSpeakEvent evt) => EventReceived?.Invoke(this, evt);

        public ValueTask DisposeAsync()
        {
            _disconnected.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }
}
