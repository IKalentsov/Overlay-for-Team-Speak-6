using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.Logging;

namespace OverlayForTS6.Core.TeamSpeak;

/// <summary>
/// Клиент Remote Apps WebSocket TS6 (ARCHITECTURE §2): один сеанс, auth-хендшейк и разбор кадров
/// в типизированные события. Повторы и ветки auth — в <see cref="TeamSpeakConnectionSupervisor"/>.
/// </summary>
public sealed class RemoteAppsClient : IRemoteAppsClient
{
    private const string Identifier = "dev.ikalentsov.overlayforts6";
    private const int MaxFrameBytes = 1_048_576;

    private readonly TeamSpeakConfig _config;
    private readonly ILog _log;
    private readonly Func<Uri, CancellationToken, Task<WebSocket>> _connect;
    private readonly byte[] _buffer = new byte[64 * 1024];
    private readonly TaskCompletionSource<AuthSnapshot> _auth = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private WebSocket? _socket;
    private CancellationTokenSource? _cts;
    private Task? _receiveLoop;

    /// <param name="connect">
    /// Как открыть сокет. По умолчанию — <see cref="ClientWebSocket"/> по ws://; подменяется в тестах,
    /// где loopback-TCP недоступен (в песочнице connect() блокируется).
    /// </param>
    public RemoteAppsClient(
        TeamSpeakConfig config,
        ILog log,
        Func<Uri, CancellationToken, Task<WebSocket>>? connect = null)
    {
        _config = config;
        _log = log;
        _connect = connect ?? ConnectWebSocketAsync;
    }

    public event EventHandler? AuthRequested;

    public event EventHandler<TeamSpeakEvent>? EventReceived;

    private static async Task<WebSocket> ConnectWebSocketAsync(Uri uri, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        try
        {
            await socket.ConnectAsync(uri, ct);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task<AuthSnapshot> ConnectAsync(CancellationToken ct)
    {
        var uri = new Uri($"ws://{_config.Host}:{_config.Port}/");
        _log.Debug($"ws connecting to {uri}");

        var socket = await _connect(uri, ct);

        _socket = socket;
        _cts = new CancellationTokenSource();
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(socket, _cts.Token), CancellationToken.None);

        await SendAuthAsync(socket, ct);
        _log.Info($"ws connected to {uri}, auth request sent");

        try
        {
            AuthRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _log.Error($"auth-requested handler failed: {ex}");
        }

        return await _auth.Task.WaitAsync(ct);
    }

    public Task WaitForDisconnectAsync(CancellationToken ct) => _disconnected.Task.WaitAsync(ct);

    private async Task SendAuthAsync(WebSocket socket, CancellationToken ct)
    {
        var version = typeof(RemoteAppsClient).Assembly.GetName().Version;
        var auth = new
        {
            type = "auth",
            payload = new
            {
                identifier = Identifier,
                version = version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}",
                name = "Overlay for TeamSpeak 6",
                description = "Read-only channel overlay",
                content = new { apiKey = _config.ApiKey },
            },
        };

        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(auth));
        await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private async Task ReceiveLoopAsync(WebSocket socket, CancellationToken ct)
    {
        var message = new StringBuilder();
        try
        {
            while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(_buffer.AsMemory(), ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    _log.Warn("ws closed by server");
                    break;
                }

                message.Append(Encoding.UTF8.GetString(_buffer, 0, result.Count));
                if (message.Length > MaxFrameBytes)
                {
                    _log.Warn($"frame too large ({message.Length} chars), dropped");
                    message.Clear();
                    continue;
                }

                if (!result.EndOfMessage)
                {
                    continue;
                }

                var frame = message.ToString();
                message.Clear();
                HandleFrame(frame);
            }
        }
        catch (OperationCanceledException)
        {
            // штатное завершение по токену
        }
        catch (WebSocketException ex)
        {
            _log.Warn($"ws receive failed: {ex.Message}");
        }
        catch (Exception ex)
        {
            _log.Error($"receive loop crashed: {ex}");
        }
        finally
        {
            if (!_auth.Task.IsCompleted)
            {
                _auth.TrySetException(ct.IsCancellationRequested
                    ? new OperationCanceledException(ct)
                    : string.IsNullOrEmpty(_config.ApiKey)
                        ? new AuthPendingCanceledException("connection closed before auth response")
                        : new AuthRejectedException("connection closed before auth response"));
            }

            _disconnected.TrySetResult();
        }
    }

    private void HandleFrame(string frame)
    {
        string type;
        string payloadJson;
        try
        {
            using var document = JsonDocument.Parse(frame);
            if (!document.RootElement.TryGetProperty("type", out var typeElement))
            {
                _log.Warn($"bad frame (no type): {Truncate(frame)}");
                return;
            }

            type = typeElement.GetString() ?? "";
            payloadJson = document.RootElement.TryGetProperty("payload", out var payload) ? payload.GetRawText() : "{}";
        }
        catch (JsonException ex)
        {
            _log.Warn($"bad frame: {ex.Message}: {Truncate(frame)}");
            return;
        }

        if (type == "auth")
        {
            OnAuth(payloadJson);
            return;
        }

        _log.Debug($"event {type}: {Truncate(payloadJson, 200)}");
        if (!TeamSpeakEventParser.TryParse(type, payloadJson, _log, out var evt) || evt is null)
        {
            return;
        }

        try
        {
            EventReceived?.Invoke(this, evt);
        }
        catch (Exception ex)
        {
            _log.Error($"event handler failed for {type}: {ex}");
        }
    }

    private void OnAuth(string payloadJson)
    {
        AuthSnapshot snapshot;
        try
        {
            snapshot = AuthSnapshot.FromJson(payloadJson);
        }
        catch (JsonException ex)
        {
            // apiKey в лог не пишем; для alpha-API важен состав connections.
            _log.Warn($"bad auth payload: {ex.Message}; connections={Truncate(ConnectionsJson(payloadJson), 4000)}");
            _auth.TrySetException(ex);
            return;
        }

        _log.Info($"auth response: apiKey={(string.IsNullOrEmpty(snapshot.ApiKey) ? "none" : "present")}, " +
                  $"connections={snapshot.Connections.Count}, clients={snapshot.Connections.Sum(c => c.Clients.Count)}");
        _auth.TrySetResult(snapshot);
    }

    private static string Truncate(string text, int max = 200) => text.Length <= max ? text : text[..max] + "…";

    private static string ConnectionsJson(string payloadJson)
    {
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            return document.RootElement.TryGetProperty("connections", out var connections)
                ? connections.GetRawText()
                : "<no connections>";
        }
        catch (JsonException)
        {
            return "<unparsable>";
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _auth.TrySetCanceled();
        _disconnected.TrySetResult();

        if (_receiveLoop is not null)
        {
            try
            {
                await _receiveLoop.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception)
            {
                // цикл не остановился за 2 с — сокет всё равно закрываем
            }
        }

        if (_socket is not null)
        {
            try
            {
                if (_socket.State == WebSocketState.Open)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", timeout.Token);
                }
            }
            catch (Exception)
            {
                // закрытие — best effort
            }

            _socket.Dispose();
            _socket = null;
        }

        _cts?.Dispose();
        _cts = null;
    }
}
