using System.Net;
using System.Net.Sockets;

namespace OverlayForTS6.Core.Tests.Infrastructure;

public static class Networking
{
    /// <summary>
    /// В песочнице DSH исходящие TCP-соединения запрещены (WSAEADDRNOTAVAIL даже на loopback),
    /// поэтому тесты, которым нужен реальный сокет, помечаются skipped, а не падают.
    /// </summary>
    public static bool LoopbackTcpIsBlocked()
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;

            using var client = new TcpClient();
            return !client.ConnectAsync(IPAddress.Loopback, port).Wait(TimeSpan.FromSeconds(2)) || !client.Connected;
        }
        catch (Exception)
        {
            return true;
        }
    }
}
