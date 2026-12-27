using System.IO.Pipes;
using System.Net.WebSockets;
using System.Text;

namespace OverlayForTS6.Core.Tests.Infrastructure;

/// <summary>
/// Пара WebSocket-сокетов поверх named pipe. Нужна потому, что в песочнице агента исходящий
/// TCP (даже loopback) запрещён — а протокол клиента проверить надо.
/// </summary>
public sealed class DuplexWebSocketPair : IDisposable
{
    private readonly NamedPipeServerStream _serverPipe;
    private readonly NamedPipeClientStream _clientPipe;

    private DuplexWebSocketPair(NamedPipeServerStream serverPipe, NamedPipeClientStream clientPipe)
    {
        _serverPipe = serverPipe;
        _clientPipe = clientPipe;
        Server = WebSocket.CreateFromStream(serverPipe, new WebSocketCreationOptions { IsServer = true });
        Client = WebSocket.CreateFromStream(clientPipe, new WebSocketCreationOptions { IsServer = false });
    }

    public WebSocket Server { get; }

    public WebSocket Client { get; }

    public static async Task<DuplexWebSocketPair> CreateAsync(CancellationToken ct)
    {
        var name = "overlay-ws-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);

        var waiting = server.WaitForConnectionAsync(ct);
        await client.ConnectAsync(ct);
        await waiting;

        return new DuplexWebSocketPair(server, client);
    }

    public static async Task<string> ReceiveTextAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        var text = new StringBuilder();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (result.EndOfMessage)
            {
                return text.ToString();
            }
        }
    }

    public static Task SendTextAsync(WebSocket socket, string json, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);

    public void Dispose()
    {
        Server.Dispose();
        Client.Dispose();
        _serverPipe.Dispose();
        _clientPipe.Dispose();
    }
}
