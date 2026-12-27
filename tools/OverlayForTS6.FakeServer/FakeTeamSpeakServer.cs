using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OverlayForTS6.FakeServer;

/// <summary>
/// Фейковый Remote Apps WebSocket-сервер TS6 для M0: auth-хендшейк, снимок канала и пара событий.
/// Сделан на голом <see cref="TcpListener"/> + <see cref="WebSocket.CreateFromStream"/>, чтобы не
/// зависеть от прав на регистрацию URL (HttpListener) и от TeamSpeak.
/// </summary>
public sealed class FakeTeamSpeakServer : IAsyncDisposable
{
    private const string HandshakeGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private readonly TcpListener _listener;
    private readonly ConcurrentDictionary<WebSocket, byte> _sockets = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private readonly TaskCompletionSource _authenticated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _cyclesDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly int _clientCount;
    private readonly bool _autoScript;
    private readonly int _cycles;
    private readonly int _cycleIntervalMs;
    private int _clientIndex;
    private int _cycleStarted;

    private FakeTeamSpeakServer(
        TcpListener listener,
        int port,
        int clientCount,
        bool autoScript,
        int cycles,
        int cycleIntervalMs,
        Action<string> log)
    {
        _listener = listener;
        Port = port;
        _clientCount = clientCount;
        _autoScript = autoScript;
        _cycles = cycles;
        _cycleIntervalMs = cycleIntervalMs;
        Log = log;
        _acceptLoop = AcceptLoopAsync(_cts.Token);
    }

    public int Port { get; }

    public Action<string> Log { get; }

    public static FakeTeamSpeakServer Start(
        int port = 0,
        int clientCount = 12,
        bool autoScript = true,
        int cycles = 0,
        int cycleIntervalMs = 1500,
        Action<string>? log = null)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        var bound = ((IPEndPoint)listener.LocalEndpoint).Port;
        return new FakeTeamSpeakServer(
            listener, bound, clientCount, autoScript, cycles, cycleIntervalMs,
            log ?? (text => Console.WriteLine(text)));
    }

    /// <summary>Ждёт, пока приложение пришлёт auth и получит снимок.</summary>
    public Task WaitForAuthenticationAsync(CancellationToken ct = default) => _authenticated.Task.WaitAsync(ct);

    /// <summary>Ждёт завершения заданного числа циклов входа/выхода (для стресс-прогона).</summary>
    public Task WaitForCyclesAsync(CancellationToken ct = default) => _cyclesDone.Task.WaitAsync(ct);

    public void DisconnectClients()
    {
        foreach (var socket in _sockets.Keys)
        {
            socket.Abort();
        }
    }

    public Task SendRawAsync(string json) => BroadcastAsync(json);

    public Task SendTalkAsync(int clientId, int status) => BroadcastAsync(FakeTs6Frames.Talk(clientId, status));

    public Task SendClientUpdatedAsync(int clientId, string nickname, bool inputMuted) =>
        BroadcastAsync(FakeTs6Frames.ClientUpdated(clientId, nickname, inputMuted));

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try
            {
                tcp = await _listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                return;
            }

            _ = Task.Run(() => HandleClientAsync(tcp, ct), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken ct)
    {
        WebSocket? socket = null;
        try
        {
            socket = await AcceptHandshakeAsync(tcp, ct);
            _sockets.TryAdd(socket, 0);
            Log($"client connected, {_sockets.Count} socket(s)");

            var buffer = new byte[64 * 1024];
            var message = new StringBuilder();
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                message.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                if (!result.EndOfMessage)
                {
                    continue;
                }

                var frame = message.ToString();
                message.Clear();
                await OnFrameAsync(socket, frame, ct);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
        {
            Log($"client dropped: {ex.GetType().Name}");
        }
        finally
        {
            if (socket is not null)
            {
                _sockets.TryRemove(socket, out _);
            }

            tcp.Dispose();
        }
    }

    private async Task OnFrameAsync(WebSocket socket, string frame, CancellationToken ct)
    {
        string type;
        try
        {
            using var doc = JsonDocument.Parse(frame);
            type = doc.RootElement.GetProperty("type").GetString() ?? "";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log($"bad frame from app: {frame[..Math.Min(120, frame.Length)]}");
            return;
        }

        if (type != "auth")
        {
            Log($"ignored frame: {type}");
            return;
        }

        Log($"auth request: {frame[..Math.Min(200, frame.Length)]}");
        await socket.SendAsync(Encoding.UTF8.GetBytes(FakeTs6Frames.AuthFrame(_clientCount)), WebSocketMessageType.Text, true, ct);
        Log("auth response with snapshot sent");
        _authenticated.TrySetResult();

        if (_cycles > 0)
        {
            // Сам себя двигаем из канала в «нет канала» и обратно: окно оверлея скрывается,
            // idle-таймер (в тестовом режиме короткий) закрывает его, на возврате создаётся заново.
            if (Interlocked.Exchange(ref _cycleStarted, 1) == 0)
            {
                _ = Task.Run(() => CycleAsync(socket, ct), CancellationToken.None);
            }
        }
        else if (_autoScript)
        {
            var index = Interlocked.Increment(ref _clientIndex);
            _ = Task.Run(() => ScriptAsync(socket, index, ct), CancellationToken.None);
        }
    }

    private async Task CycleAsync(WebSocket socket, CancellationToken ct)
    {
        const int selfClientId = 1;
        try
        {
            for (var i = 1; i <= _cycles; i++)
            {
                await SendToAsync(socket, FakeTs6Frames.ClientMoved(selfClientId, 1, 0), ct);
                await Task.Delay(_cycleIntervalMs, ct);
                await SendToAsync(socket, FakeTs6Frames.ClientMoved(selfClientId, 0, 1), ct);
                await Task.Delay(_cycleIntervalMs, ct);

                if (i % 10 == 0)
                {
                    Log($"cycle {i}/{_cycles}");
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
            Log($"cycles stopped: {ex.GetType().Name}");
        }
        finally
        {
            _cyclesDone.TrySetResult();
        }
    }

    private async Task ScriptAsync(WebSocket socket, int index, CancellationToken ct)
    {
        try
        {
            var talking = 3;
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
            for (var step = 0; step < 3; step++)
            {
                var next = 3 + (step % 4);
                await SendToAsync(socket, FakeTs6Frames.Talk(talking, 0), ct);
                await Task.Delay(TimeSpan.FromMilliseconds(300), ct);
                await SendToAsync(socket, FakeTs6Frames.Talk(next, 1), ct);
                Log($"script[{index}]: client {next} talking");
                talking = next;
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }

            for (var step = 0; step < 2; step++)
            {
                await SendToAsync(socket, FakeTs6Frames.ClientUpdated(5, $"Player 05 muted={step % 2 == 0}", step % 2 == 0), ct);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
            // приложение закрылось — сценарий больше не нужен
        }
    }

    private static async Task SendToAsync(WebSocket socket, string json, CancellationToken ct)
    {
        if (socket.State == WebSocketState.Open)
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);
        }
    }

    private async Task BroadcastAsync(string json)
    {
        foreach (var socket in _sockets.Keys)
        {
            await SendToAsync(socket, json, _cts.Token);
        }
    }

    private static async Task<WebSocket> AcceptHandshakeAsync(TcpClient tcp, CancellationToken ct)
    {
        var stream = tcp.GetStream();
        var request = new StringBuilder();
        var one = new byte[1];
        while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(one.AsMemory(), ct);
            if (read == 0)
            {
                throw new IOException("client closed during handshake");
            }

            request.Append((char)one[0]);
        }

        var key = request.ToString()
            .Split("\r\n")
            .FirstOrDefault(line => line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
            ?.Split(':', 2)[1]
            .Trim();

        if (string.IsNullOrEmpty(key))
        {
            throw new IOException("missing Sec-WebSocket-Key");
        }

        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + HandshakeGuid)));
        var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                       $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), ct);
        return WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();

        foreach (var socket in _sockets.Keys)
        {
            try
            {
                socket.Abort();
                socket.Dispose();
            }
            catch (Exception)
            {
                // сокет уже мёртв
            }
        }

        _sockets.Clear();
        try
        {
            await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            // не дождались — процесс всё равно завершается
        }

        _cts.Dispose();
    }
}
