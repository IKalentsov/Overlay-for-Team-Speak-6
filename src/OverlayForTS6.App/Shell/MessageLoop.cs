using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using static OverlayForTS6.App.Shell.Native;

namespace OverlayForTS6.App.Shell;

// Скрытое верхнеуровневое окно получает и широковещательный TaskbarCreated.
// Один и тот же WndProc остаётся жив до уничтожения обоих окон.
internal sealed class MessageLoop : SynchronizationContext, IDisposable
{
    private const int Dispatch = 0x8001;
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly WindowProc _proc;
    public nint Handle { get; }
    public event Func<nint, int, nint, nint, bool>? Message;
    public event Action<Exception>? Failed;

    public MessageLoop()
    {
        _proc = Process;
        foreach (var name in new[] { "TS6.Shell", "TS6.Overlay" })
        {
            var wc = new WindowClass
            {
                Instance = GetModuleHandle(null), Name = name,
                Proc = Marshal.GetFunctionPointerForDelegate(_proc),
                Cursor = LoadCursor(0, 32512)
            };
            if (RegisterClass(ref wc) == 0) throw new Win32Exception();
        }
        Handle = Create("TS6.Shell", ToolWindow, 0, 0);
        SetSynchronizationContext(this);
    }

    public override void Post(SendOrPostCallback callback, object? state)
    {
        _queue.Enqueue((callback, state));
        PostMessage(Handle, Dispatch, 0, 0);
    }

    public void BeginInvoke(Action action) => Post(static a => ((Action)a!)(), action);

    private nint Process(nint hwnd, int msg, nint w, nint l)
    {
        try
        {
            if (hwnd == Handle && msg == Dispatch)
            {
                if (_queue.TryDequeue(out var item)) item.Callback(item.State);
                return 0;
            }
            if (Message?.Invoke(hwnd, msg, w, l) == true) return 0;
        }
        catch (Exception ex)
        {
            Failed?.Invoke(ex);
            return 0;
        }
        return DefWindowProc(hwnd, msg, w, l);
    }

    public void Run()
    {
        while (true)
        {
            int result = GetMessage(out var message, 0, 0, 0);
            if (result < 0) throw new Win32Exception();
            if (result == 0) return;
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
    }

    public void Dispose()
    {
        SetSynchronizationContext(null);
        DestroyWindow(Handle);
        UnregisterClass("TS6.Overlay", GetModuleHandle(null));
        UnregisterClass("TS6.Shell", GetModuleHandle(null));
        GC.KeepAlive(_proc);
    }
}

internal static class Native
{
    public const int ToolWindow = 0x80, Transparent = 0x20, Layered = 0x80000,
        NoActivate = 0x08000000, Topmost = 8;
    public const int WmTimer = 0x113, Close = 0x10, LeftUp = 0x202;
    public delegate nint WindowProc(nint hwnd, int msg, nint w, nint l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WindowClass
    {
        public uint Style;
        public nint Proc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, Menu;
        public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    public record struct Pair(int X, int Y);
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct Msg
    {
        public nint Window;
        public uint Message;
        public nint W, L;
        public uint Time;
        public Pair Point;
        public uint Private;
    }

    public static nint Create(string name, int styles, int x, int y)
    {
        var hwnd = CreateWindowEx(styles, name, "Overlay for TeamSpeak 6", 0x80000000,
            x, y, 1, 1, 0, 0, GetModuleHandle(null), 0);
        return hwnd != 0 ? hwnd : throw new Win32Exception();
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)] internal static extern nint GetModuleHandle(string? name);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern ushort RegisterClass(ref WindowClass wc);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern bool UnregisterClass(string name, nint instance);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(int ex, string cls, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern nint DefWindowProc(nint hwnd, int msg, nint w, nint l);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern int GetMessage(out Msg data, nint hwnd, int min, int max);
    [DllImport("user32")] internal static extern bool TranslateMessage(ref Msg data);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern nint DispatchMessage(ref Msg data);
    [DllImport("user32")] internal static extern bool PostMessage(nint hwnd, int msg, nint w, nint l);
    [DllImport("user32")] internal static extern void PostQuitMessage(int code);
    [DllImport("user32")] internal static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] internal static extern nint LoadCursor(nint instance, nint id);
    [DllImport("user32")] internal static extern nint SetCursor(nint cursor);
    [DllImport("user32")] internal static extern bool GetCursorPos(out Pair point);
    [DllImport("user32")] internal static extern nint SetTimer(nint hwnd, nint id, uint ms, nint callback);
    [DllImport("user32")] internal static extern bool KillTimer(nint hwnd, nint id);
}
