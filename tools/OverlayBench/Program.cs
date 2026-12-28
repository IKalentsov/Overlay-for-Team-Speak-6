using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using OverlayForTS6.FakeServer;
using static Windows;

// From repo root: OverlayBench <exe> <new directory> <1|15> [stress|profile|quick|shell|startup]
var exe = Path.GetFullPath(args[0]);
var dir = Path.GetFullPath(args[1]);
int count = int.Parse(args[2]);
var mode = args.ElementAtOrDefault(3) ?? "normal";
if (mode is not ("normal" or "stress" or "shell" or "startup" or "quick" or "profile") || count is not (1 or 15))
    throw new ArgumentException("Expected 1 or 15 clients and a known mode");
if (Directory.Exists(dir) || Process.GetProcessesByName("OverlayForTS6").Length != 0 ||
    Mutex.TryOpenExisting(@"Local\OverlayForTS6.SingleInstance", out _))
    throw new InvalidOperationException("Use a fresh directory and exit the running overlay first.");
Directory.CreateDirectory(dir);
var copy = Path.Combine(dir, "OverlayForTS6.exe");
File.Copy(exe, copy);
var config = JsonNode.Parse(File.ReadAllText("overlay.json.example"))!;
var path = Path.Combine(dir, "overlay.json");
await using var server = FakeTeamSpeakServer.Start(clientCount: count, autoScript: false, log: _ => { });
config["teamSpeak"]!["port"] = server.Port;
void Configure(string name)
{
    config["teamSpeak"]!["processName"] = name;
    File.WriteAllText(path, config.ToJsonString());
}
if (mode == "shell") config["logLevel"] = "info";
Configure("MissingTS6ForBenchmark");
if (mode == "shell" && !RegisterHotKey(0, 1, 3, 0x78))
    throw new Exception("Test requires a free Ctrl+Alt+F9");
using var csv = new StreamWriter(Path.Combine(dir, "samples.csv")) { AutoFlush = true };
csv.WriteLine("phase,ms,cpuMs,privateWS,privateBytes,ws,handles,user,gdi,threads,modules,visible");
var clock = Stopwatch.StartNew();
using var p = Process.Start(new ProcessStartInfo(copy) { WorkingDirectory = dir })!;
Console.WriteLine($"{dir} pid={p.Id} {GetSystemMetrics(0)}x{GetSystemMetrics(1)} monitors={GetSystemMetrics(80)}");
List<(nint h, string name)> WindowsOfProcess()
{
    var list = new List<(nint, string)>();
    EnumWindows((h, _) =>
    {
        GetWindowThreadProcessId(h, out int pid);
        if (pid == p.Id)
        {
            var b = new StringBuilder(256);
            GetClassName(h, b, 256);
            list.Add((h, b.ToString()));
        }
        return true;
    }, 0);
    return list;
}
void Sample(string phase)
{
    p.Refresh();
    // PROCESS_MEMORY_COUNTERS_EX2 on x64. PrivateWorkingSetSize is at offset 80.
    var mem = new ulong[12];
    if (!GetProcessMemoryInfo(p.Handle, mem, 96)) throw new Exception("memory counters");
    var visible = WindowsOfProcess().Count(w => IsWindowVisible(w.h));
    if (phase is "entry" or "recreate" && visible == 0) throw new Exception("Missing overlay");
    csv.WriteLine(FormattableString.Invariant($"{phase},{clock.ElapsedMilliseconds},{p.TotalProcessorTime.TotalMilliseconds},{mem[10]},{p.PrivateMemorySize64},{p.WorkingSet64},{p.HandleCount},{GetGuiResources(p.Handle, 1)},{GetGuiResources(p.Handle, 0)},{p.Threads.Count},{p.Modules.Count},{visible}"));
}
try
{
    if (!p.WaitForInputIdle(15000)) throw new TimeoutException();
    while (!WindowsOfProcess().Any(w => HasIcon(w.h)))
    {
        if (clock.ElapsedMilliseconds > 15000) throw new TimeoutException("Tray missing");
        Thread.Sleep(5);
    }
    Sample("ready");
    if (mode == "shell") UnregisterHotKey(0, 1);
    if (mode != "normal") Thread.Sleep(mode == "startup" ? 11000 : 2000);
    if (mode == "normal")
    {
        Thread.Sleep(10000); Sample("warm");
        Thread.Sleep(30000);
    }
    Sample("before");
    if (mode != "startup")
    {
        Configure("OverlayForTS6");
        await server.WaitForAuthenticationAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (count >= 3) await server.SendTalkAsync(3, 0);
        Thread.Sleep(1000); Sample("entry");
        var overlay = WindowsOfProcess().First(w => IsWindowVisible(w.h)).h;
        Console.WriteLine($"dpi={GetDpiForWindow(overlay)}");
        if (mode == "shell")
        {
            var shell = WindowsOfProcess().Single(w => w.name == "TS6.Shell").h;
            void Require(bool ok, string step)
            {
                if (!ok) throw new Exception(step);
                Console.WriteLine("OK " + step);
            }
            void Send(nint hwnd, int msg, int w = 0, int l = 0) => SendMessage(hwnd, msg, w, l);
            void RectAt(int x, int y)
            {
                GetWindowRect(overlay, out var r);
                Require(r.X == x && r.Y == y, $"position {x},{y} actual {r.X},{r.Y}");
            }
            bool Transparent() => (GetWindowLong(overlay, -20) & 0x20) != 0;
            string ReadLog()
            {
                using var reader = new StreamReader(File.Open(Path.Combine(dir, "overlay.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                return reader.ReadToEnd();
            }
            Require(ReadLog().Contains("1 of 2 registered"), "busy hotkey");
            Require((GetWindowLong(overlay, -20) & 0x80800a8) == 0x80800a8, "styles");
            Require(GetForegroundWindow() != overlay, "nonactivating");
            Require(WindowFromPoint(new(55, 51)) != overlay, "click-through");
            Send(shell, RegisterWindowMessage("TaskbarCreated"));
            Require(HasIcon(shell), "taskbar notification");
            Send(shell, 0x312, 1);
            Require(!Transparent(), "move enabled");
            Send(overlay, 0x201, 1, 0x000a000a);
            Send(overlay, 0x200, 1, 0x0014001e);
            RectAt(60, 50);
            Send(overlay, 0x215);
            RectAt(40, 40);
            Require(Transparent(), "capture cancelled");
            Send(shell, 0x312, 1);
            Send(overlay, 0x201, 1, 0x000a000a);
            Send(overlay, 0x200, 1, 0x0014001e);
            Send(overlay, 0x202);
            Thread.Sleep(600);
            RectAt(60, 50);
            var saved = JsonNode.Parse(File.ReadAllText(path))!;
            Require(saved["overlay"]!["x"]!.GetValue<int>() == 60 && saved["overlay"]!["y"]!.GetValue<int>() == 50, "saved");
            saved["hotkeys"]!["toggleVisible"] = "Ctrl+Alt+F8";
            foreach (int x in new[] { -10, 2610, 40 })
            {
                saved["overlay"]!["x"] = x;
                File.WriteAllText(path, saved.ToJsonString());
                Thread.Sleep(750);
                RectAt(x, 50);
                Console.WriteLine("dpi " + GetDpiForWindow(overlay));
            }
            Require(ReadLog().Contains("2 of 2 registered"), "hotkey reload");
            Send(shell, 0x312, 4);
            Require(!IsWindowVisible(overlay), "hidden");
            await server.SendRawAsync(FakeTs6Frames.ClientMoved(1, 1, 0));
            Thread.Sleep(400);
            Send(shell, 0x113, 1);
            await server.SendRawAsync(FakeTs6Frames.ClientMoved(1, 0, 1));
            Thread.Sleep(500);
            var replacement = WindowsOfProcess().Single(w => w.name == "TS6.Overlay").h;
            Require(replacement != overlay && !IsWindowVisible(replacement), "hidden after recreation");
            using var duplicate = Process.Start(copy)!;
            Require(duplicate.WaitForExit(5000) && duplicate.ExitCode == 0, "duplicate exits");
            Thread.Sleep(500);
            Require(IsWindowVisible(replacement), "activation");
            Send(shell, 0x312, 3);
            Thread.Sleep(10500);
            Require((GetWindowLong(replacement, -20) & 0x20) != 0, "move timeout");
        }
        if (mode == "normal") Thread.Sleep(30000);
        if (mode == "profile") Thread.Sleep(12000);
        Sample("silent");
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 40; i++)
        {
            for (int j = 1; j <= count; j++) await server.SendTalkAsync(j, 1 - i % 2);
            Thread.Sleep(Math.Max(0, (int)((i + 1) * 200 - sw.ElapsedMilliseconds)));
            Sample("speech");
        }
        Thread.Sleep(1000); Sample("after");
        await server.SendTalkAsync(count, 1);
        await server.SendTalkAsync(1, 1);
        Thread.Sleep(250);
        await server.SendClientUpdatedAsync(1, "Длинное имя участника канала 0123456789 ABCDEFGHIJKLMNOP", true);
        Thread.Sleep(600); Sample("rename");
        if (mode == "profile") Thread.Sleep(10000);
        if (mode == "stress")
        {
            for (int i = 1; i <= 200; i++)
            {
                await server.SendRawAsync(FakeTs6Frames.ClientMoved(1, 1, 0));
                Thread.Sleep(50); Sample("leave");
                await server.SendRawAsync(FakeTs6Frames.ClientMoved(1, 0, 1));
                Thread.Sleep(50); Sample("return");
            }
            await server.SendRawAsync(FakeTs6Frames.ClientMoved(1, 1, 0));
            for (int i = 0; i < 61; i++) { Thread.Sleep(10000); Sample("idle"); }
            await server.SendRawAsync(FakeTs6Frames.ClientMoved(1, 0, 1));
            Thread.Sleep(1000); Sample("recreate");
        }
        server.DisconnectClients();
        Thread.Sleep(250); Sample("disconnect");
    }
    void Menu(bool exit)
    {
        var windows = WindowsOfProcess();
        var tray = windows.First(w => HasIcon(w.h));
        bool native = tray.name == "TS6.Shell";
        PostMessage(tray.h, native ? 0x8002 : 0x800, 1, exit && mode != "startup" ? 0x205 : 0x202);
        Thread.Sleep(350);
        if (exit)
        {
            Sample("menu");
            File.WriteAllLines(Path.Combine(dir, "modules.txt"), p.Modules.Cast<ProcessModule>().Select(m => m.ModuleName));
            if (mode == "profile") Thread.Sleep(12000);
        }
        var menu = WindowsOfProcess().FirstOrDefault(w => IsWindowVisible(w.h) &&
            (w.name.StartsWith("WindowsForms10.Window.20808.") || w.name == "#32768")).h;
        if (menu == 0) throw new Exception("Menu missing");
        if (native)
        {
            var iid = new Guid("618736e0-3c3d-11cf-810c-00aa00389b71");
            Marshal.ThrowExceptionForHR(AccessibleObjectFromWindow(menu, 0xfffffffc, ref iid, out var accessible));
            var popup = (IMenuAccessible)accessible;
            int item = exit ? popup.accChildCount : 1;
            popup.accDoDefaultAction(item);
            return;
        }
        PostMessage(menu, 0x100, exit ? 0x23 : 0x24, 1);
        Thread.Sleep(100);
        PostMessage(menu, 0x100, 13, 1);
    }
    if (mode != "startup")
    {
        Menu(false);
        Thread.Sleep(2000); Sample("reconnect");
        if (!WindowsOfProcess().Any(w => IsWindowVisible(w.h) && (w.name.StartsWith("HwndWrapper") || w.name == "TS6.Overlay")))
            throw new Exception("Reconnect failed");
    }
    var owner = WindowsOfProcess().First(w => HasIcon(w.h)).h;
    Menu(true);
    if (!p.WaitForExit(5000) || p.ExitCode != 0) throw new Exception("Tray exit failed");
    if (HasIcon(owner)) throw new Exception("Tray icon survived exit");
    Console.WriteLine("Tray exit OK");
}
finally
{
    if (!p.HasExited) { Console.WriteLine("Forced cleanup of test process"); p.Kill(); p.WaitForExit(); }
}
static class Windows
{
    [StructLayout(LayoutKind.Sequential)] struct IconId { public int size; public nint hwnd; public int id; public Guid guid; }
    [DllImport("shell32")] static extern int Shell_NotifyIconGetRect(ref IconId id, out System.Drawing.Rectangle rect);
    public static bool HasIcon(nint hwnd)
    {
        var id = new IconId { size = Marshal.SizeOf<IconId>(), hwnd = hwnd, id = 1 };
        return Shell_NotifyIconGetRect(ref id, out _) >= 0;
    }
    [DllImport("user32")] public static extern bool RegisterHotKey(nint h, int id, int mods, int key);
    [DllImport("user32")] public static extern bool UnregisterHotKey(nint h, int id);
    [DllImport("user32")] public static extern int GetDpiForWindow(nint hwnd);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] public static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32")] public static extern int GetWindowLong(nint h, int index);
    [DllImport("user32")] public static extern int RegisterWindowMessage(string name);
    [DllImport("user32")] public static extern bool GetWindowRect(nint h, out System.Drawing.Rectangle rect);
    [DllImport("user32")] public static extern nint SendMessage(nint h, int msg, int w, int l);
    [DllImport("oleacc")] public static extern int AccessibleObjectFromWindow(nint hwnd, uint id, ref Guid iid, [MarshalAs(UnmanagedType.IDispatch)] out object value);
    public delegate bool Callback(nint h, nint data);
    [DllImport("user32")] public static extern int GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32")] public static extern int GetClassName(nint h, StringBuilder name, int len);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] public static extern bool EnumWindows(Callback fn, nint data);
    [DllImport("user32")] public static extern bool PostMessage(nint h, int msg, int w, int l);
    [DllImport("user32")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32")] public static extern int GetGuiResources(nint process, int flag);
    [DllImport("psapi")] public static extern bool GetProcessMemoryInfo(nint process, [Out] ulong[] buffer, int size);
}

[ComImport, Guid("618736e0-3c3d-11cf-810c-00aa00389b71"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
interface IMenuAccessible
{
    [DispId(-5001)] int accChildCount { get; }
    [DispId(-5018)] void accDoDefaultAction([MarshalAs(UnmanagedType.Struct)] object child);
}
