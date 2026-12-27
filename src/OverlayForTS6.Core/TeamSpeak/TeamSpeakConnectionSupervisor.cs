using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.Logging;
using OverlayForTS6.Core.State;

namespace OverlayForTS6.Core.TeamSpeak;

public enum ConnectionState
{
    NoProcess,
    Connecting,
    AuthPending,
    AuthRejected,
    RetryWait,
    RetriesStopped,
    Live,
    NoChannel,
    Disconnected,
}

public sealed record ConnectionStatus(ConnectionState State, string Message)
{
    public bool Live => State == ConnectionState.Live;
}

/// <summary>
/// Сценарии §3: сначала процесс TS, потом порт; повторы 1→2→5 с и стоп; ветки auth;
/// закрытие процесса TS обрывает сокет. События reducer-а превращаются в иммутабельный снимок.
/// </summary>
public sealed class TeamSpeakConnectionSupervisor : IAsyncDisposable
{
    public static readonly IReadOnlyList<TimeSpan> DefaultRetryDelays =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    private static readonly TimeSpan DefaultAuthTimeout = TimeSpan.FromSeconds(10);

    private readonly ILog _log;
    private readonly Func<TeamSpeakConfig, ILog, IRemoteAppsClient> _clientFactory;
    private readonly Func<string, ITeamSpeakProcess?> _processFactory;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly IReadOnlyList<TimeSpan> _retryDelays;
    private readonly TimeSpan _authTimeout;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ChannelStore _store = new();

    private TeamSpeakConfig _config;
    private ConnectionStatus? _status;
    private Task? _runTask;
    private bool _processExited;
    private bool _disposed;

    public TeamSpeakConnectionSupervisor(
        TeamSpeakConfig config,
        ILog log,
        Func<TeamSpeakConfig, ILog, IRemoteAppsClient>? clientFactory = null,
        Func<string, ITeamSpeakProcess?>? processFactory = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        IReadOnlyList<TimeSpan>? retryDelays = null,
        TimeSpan? authTimeout = null)
    {
        _config = config;
        _log = log;
        _clientFactory = clientFactory ?? ((cfg, logger) => new RemoteAppsClient(cfg, logger));
        _processFactory = processFactory ?? (name => TeamSpeakProcessWatcher.TryStart(name, log));
        _delay = delay ?? ((wait, ct) => Task.Delay(wait, ct));
        _retryDelays = retryDelays ?? DefaultRetryDelays;
        _authTimeout = authTimeout ?? DefaultAuthTimeout;
    }

    public event EventHandler<ConnectionStatus>? StatusChanged;

    public event EventHandler<ChannelSnapshot>? SnapshotChanged;

    /// <summary>Пустая строка — ключ стёрт (auth отклонён), непустая — новый ключ для overlay.json.</summary>
    public event EventHandler<string>? ApiKeyChanged;

    public ChannelSnapshot CurrentSnapshot => _store.Current;

    /// <summary>Остановить сценарий, не дожидаясь Dispose (например, при выходе из приложения).</summary>
    public void Cancel() => _lifetime.Cancel();

    public Task RunAsync(CancellationToken ct)
    {
        if (_runTask is not null)
        {
            throw new InvalidOperationException("supervisor is already running");
        }

        _runTask = RunCoreAsync(ct);
        return _runTask;
    }

    private async Task RunCoreAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        var token = linked.Token;

        using var process = _processFactory(_config.ProcessName);
        if (process is null || !process.IsRunning)
        {
            _log.Info("ts process not running, idle");
            SetStatus(ConnectionState.NoProcess, "ts process not running");
            ResetSnapshot();
            return;
        }

        EventHandler onProcessExited = (_, _) =>
        {
            _processExited = true;
            _log.Info("ts process exited");
            linked.Cancel();
        };
        process.Exited += onProcessExited;

        try
        {
            var failures = 0;
            while (!token.IsCancellationRequested)
            {
                var attemptConfig = _config;
                var client = _clientFactory(attemptConfig, _log);
                var authHandler = new EventHandler((_, _) =>
                {
                    if (string.IsNullOrEmpty(attemptConfig.ApiKey) &&
                        Volatile.Read(ref _status)?.State is not ConnectionState.Live)
                    {
                        _log.Info("auth pending");
                        SetStatus(ConnectionState.AuthPending, "auth pending");
                    }
                });
                var eventHandler = new EventHandler<TeamSpeakEvent>((_, evt) => OnEvent(evt));

                client.AuthRequested += authHandler;
                client.EventReceived += eventHandler;

                try
                {
                    SetStatus(ConnectionState.Connecting, "connecting…");

                    AuthSnapshot snapshot;
                    using (var attempt = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        if (!string.IsNullOrEmpty(attemptConfig.ApiKey))
                        {
                            attempt.CancelAfter(_authTimeout);
                        }

                        snapshot = await client.ConnectAsync(attempt.Token).ConfigureAwait(false);
                    }

                    OnAuthenticated(snapshot);
                    await client.WaitForDisconnectAsync(token).ConfigureAwait(false);

                    _log.Info("disconnected");
                    SetStatus(ConnectionState.Disconnected, "disconnected");
                    ResetSnapshot();
                    return;
                }
                catch (AuthRejectedException)
                {
                    _log.Warn("auth rejected, retrying as new app");
                    SetStatus(ConnectionState.AuthRejected, "auth rejected, retrying as new app");
                    _config = _config with { ApiKey = "" };
                    RaiseApiKeyChanged("");
                    failures = 0;
                    continue;
                }
                catch (AuthPendingCanceledException)
                {
                    _log.Warn("auth pending canceled");
                    _log.Info("retries stopped");
                    SetStatus(ConnectionState.RetriesStopped, "auth pending canceled");
                    ResetSnapshot();
                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    if (_processExited)
                    {
                        SetStatus(ConnectionState.NoProcess, "ts process exited");
                        ResetSnapshot();
                    }

                    return;
                }
                catch (Exception ex)
                {
                    var reason = ex is OperationCanceledException
                        ? $"timeout after {_authTimeout.TotalSeconds:0}s"
                        : ex.Message;
                    _log.Warn($"connect failed: {reason}");

                    if (failures >= _retryDelays.Count)
                    {
                        _log.Info("retries stopped");
                        SetStatus(ConnectionState.RetriesStopped, "retries stopped");
                        ResetSnapshot();
                        return;
                    }

                    var wait = _retryDelays[failures];
                    failures++;
                    SetStatus(ConnectionState.RetryWait, $"retrying in {wait.TotalSeconds:0}s");

                    try
                    {
                        await _delay(wait, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        if (_processExited)
                        {
                            SetStatus(ConnectionState.NoProcess, "ts process exited");
                            ResetSnapshot();
                        }

                        return;
                    }
                }
                finally
                {
                    client.AuthRequested -= authHandler;
                    client.EventReceived -= eventHandler;
                    await client.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            process.Exited -= onProcessExited;
        }
    }

    private void OnAuthenticated(AuthSnapshot snapshot)
    {
        if (!string.IsNullOrEmpty(snapshot.ApiKey) && snapshot.ApiKey != _config.ApiKey)
        {
            _config = _config with { ApiKey = snapshot.ApiKey };
            _log.Info("apiKey received, saving to config");
            RaiseApiKeyChanged(snapshot.ApiKey);
        }

        var channel = _store.Set(ChannelReducer.FromAuth(snapshot));
        if (channel.InChannel)
        {
            _log.Info($"channel \"{channel.CurrentChannelName}\" ({channel.CurrentChannelClients.Count} client(s))");
            SetStatus(ConnectionState.Live, "live");
        }
        else
        {
            _log.Info("no active channel");
            SetStatus(ConnectionState.NoChannel, "no active channel");
        }

        RaiseSnapshotChanged(channel);
    }

    private void OnEvent(TeamSpeakEvent evt)
    {
        var before = _store.Current;
        var after = _store.Apply(evt);
        if (ReferenceEquals(before, after))
        {
            return;
        }

        if (before.InChannel && !after.InChannel)
        {
            _log.Info("no active channel");
        }
        else if (!before.InChannel && after.InChannel)
        {
            _log.Info($"channel \"{after.CurrentChannelName}\" ({after.CurrentChannelClients.Count} client(s))");
        }

        if (after.InChannel)
        {
            if (Volatile.Read(ref _status)?.State != ConnectionState.Live)
            {
                SetStatus(ConnectionState.Live, "live");
            }
        }
        else if (Volatile.Read(ref _status)?.State != ConnectionState.NoChannel)
        {
            SetStatus(ConnectionState.NoChannel, "no active channel");
        }

        RaiseSnapshotChanged(after);
    }

    private void ResetSnapshot()
    {
        var snapshot = _store.Reset();
        RaiseSnapshotChanged(snapshot);
    }

    private void SetStatus(ConnectionState state, string message)
    {
        var status = new ConnectionStatus(state, message);
        Volatile.Write(ref _status, status);

        try
        {
            StatusChanged?.Invoke(this, status);
        }
        catch (Exception ex)
        {
            _log.Error($"status handler failed: {ex}");
        }
    }

    private void RaiseSnapshotChanged(ChannelSnapshot snapshot)
    {
        try
        {
            SnapshotChanged?.Invoke(this, snapshot);
        }
        catch (Exception ex)
        {
            _log.Error($"snapshot handler failed: {ex}");
        }
    }

    private void RaiseApiKeyChanged(string apiKey)
    {
        try
        {
            ApiKeyChanged?.Invoke(this, apiKey);
        }
        catch (Exception ex)
        {
            _log.Error($"apiKey handler failed: {ex}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();

        if (_runTask is not null)
        {
            try
            {
                await _runTask.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception)
            {
                // цикл не остановился за 2 с — процесс всё равно завершается
            }
        }

        _lifetime.Dispose();
    }
}
