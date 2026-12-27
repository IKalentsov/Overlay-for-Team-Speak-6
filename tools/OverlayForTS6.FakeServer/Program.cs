using OverlayForTS6.FakeServer;

var port = 5899;
var clients = 12;
var cycles = 0;
var cycleMs = 1500;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--port" when i + 1 < args.Length:
            port = int.Parse(args[++i]);
            break;
        case "--clients" when i + 1 < args.Length:
            clients = int.Parse(args[++i]);
            break;
        case "--cycles" when i + 1 < args.Length:
            cycles = int.Parse(args[++i]);
            break;
        case "--cycle-ms" when i + 1 < args.Length:
            cycleMs = int.Parse(args[++i]);
            break;
        default:
            Console.WriteLine("usage: OverlayForTS6.FakeServer [--port 5899] [--clients 12] [--cycles 0] [--cycle-ms 1500]");
            return 1;
    }
}

await using var server = FakeTeamSpeakServer.Start(
    port,
    clients,
    autoScript: cycles == 0,
    cycles: cycles,
    cycleIntervalMs: cycleMs,
    log: text => Console.WriteLine($"[fake-ts] {text}"));

Console.WriteLine($"[fake-ts] listening on ws://127.0.0.1:{server.Port}, {clients} clients in channel");

if (cycles > 0)
{
    Console.WriteLine($"[fake-ts] {cycles} channel cycles, {cycleMs} ms between leave and join");
    await server.WaitForCyclesAsync();
    Console.WriteLine("[fake-ts] cycles done");
    return 0;
}

Console.WriteLine("[fake-ts] Ctrl+C to stop");

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

try
{
    await Task.Delay(Timeout.Infinite, stop.Token);
}
catch (OperationCanceledException)
{
    // штатная остановка
}

return 0;
