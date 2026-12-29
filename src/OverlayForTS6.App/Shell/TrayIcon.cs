using System.ComponentModel;
using System.Runtime.InteropServices;
using OverlayForTS6.Core.Logging;
using static OverlayForTS6.App.Shell.Native;

namespace OverlayForTS6.App.Shell;

internal sealed class TrayIcon : IDisposable
{
    private const int Callback = 0x8002;
    private const int Add = 0, Modify = 1, Delete = 2;
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly nint _idle, _live;
    private readonly ILog _log;
    private readonly string _version;
    private IconData _data;
    private bool _logging, _menuOpen;
    private string? _tag;
    private Action<bool>? _respond;

    public TrayIcon(nint owner, ILog log, string version)
    {
        _log = log;
        _version = version;
        _idle = Dot(0x929292);
        try { _live = Dot(0x53c16a); }
        catch { DestroyIcon(_idle); throw; }
        _data = new IconData
        {
            Size = Marshal.SizeOf<IconData>(), Owner = owner, Id = 1, Message = Callback,
            Icon = _idle, Tip = FormatTip(_version), Flags = 1 | 2 | 4
        };
        Install();
    }

    private void Install()
    {
        if (!Shell_NotifyIcon(Add, ref _data) && !Shell_NotifyIcon(Modify, ref _data))
            _log.Warn("tray icon unavailable");
    }

    public event EventHandler? CheckUpdatesClicked;
    public event EventHandler? CheckConnectionClicked;
    public event EventHandler? MoveOverlayClicked;
    public event EventHandler? ToggleVisibleClicked;
    public event EventHandler? OpenConfigClicked;
    public event EventHandler? OpenLogClicked;
    public event EventHandler? ToggleLoggingClicked;
    public event EventHandler? ExitClicked;

    public bool Process(int message, nint l)
    {
        if (message == _taskbarCreated && message != 0)
        {
            Install();
            return true;
        }
        if (message != Callback) return false;
        if (!_menuOpen && (int)l is LeftUp or 0x205) ShowMenu();
        return true;
    }

    public void SetLoggingEnabled(bool enabled) => _logging = enabled;

    public void OfferUpdate(string tag, Action<bool> respond)
    {
        _respond = respond;
        _tag = tag;
        ShowMessage("Доступно обновление", $"Версия {tag}. Выберите «Обновить» или «Позже» в меню трея.");
    }

    public void ClearUpdate()
    {
        _tag = null;
        _respond = null;
    }

    internal static string FormatTip(string version, string? status = null)
    {
        var text = $"Overlay for TS6 v{version}";
        if (!string.IsNullOrEmpty(status)) text += $" — {status}";
        return text[..Math.Min(text.Length, 120)];
    }

    public void SetStatus(string status, bool live)
    {
        _data.Icon = live ? _live : _idle;
        _data.Tip = FormatTip(_version, status);
        if (!Shell_NotifyIcon(Modify, ref _data)) Install();
    }

    public void ShowMessage(string title, string text)
    {
        var balloon = _data;
        balloon.Flags = 16; // NIF_INFO
        balloon.Title = title;
        balloon.Info = text;
        balloon.InfoFlags = 1;
        Shell_NotifyIcon(Modify, ref balloon);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        _menuOpen = true;
        int command;
        var respond = _respond;
        try
        {
            AppendMenu(menu, 1, 0, $"Установлена v{_version}"); // MF_GRAYED
            AppendMenu(menu, 0x800, 0, null);
            if (_tag != null)
            {
                AppendMenu(menu, 0, 1, $"Обновить до {_tag}");
                AppendMenu(menu, 0, 2, "Позже");
            }
            AppendMenu(menu, 0, 10, "Проверить обновления");
            AppendMenu(menu, 0, 3, "Проверить подключение");
            AppendMenu(menu, 0, 4, "Переместить оверлей");
            AppendMenu(menu, 0, 5, "Показать/скрыть оверлей");
            AppendMenu(menu, 0x800, 0, null);
            AppendMenu(menu, 0, 6, "Открыть конфиг");
            AppendMenu(menu, 0, 7, "Открыть лог");
            AppendMenu(menu, _logging ? 8 : 0, 8, _logging ? "Запись логов: включена" : "Запись логов: выключена");
            AppendMenu(menu, 0x800, 0, null);
            AppendMenu(menu, 0, 9, "Выход");
            GetCursorPos(out var pos);
            SetForegroundWindow(_data.Owner);
            command = TrackPopupMenu(menu, 0x102, pos.X, pos.Y, 0, _data.Owner, 0);
            PostMessage(_data.Owner, 0, 0, 0);
        }
        finally
        {
            DestroyMenu(menu);
            _menuOpen = false;
        }
        if (command is 1 or 2 && respond == _respond)
        {
            ClearUpdate();
            respond?.Invoke(command == 1);
            return;
        }
        EventHandler? handler = command switch
        {
            3 => CheckConnectionClicked, 4 => MoveOverlayClicked, 5 => ToggleVisibleClicked,
            6 => OpenConfigClicked, 7 => OpenLogClicked, 8 => ToggleLoggingClicked,
            9 => ExitClicked, 10 => CheckUpdatesClicked, _ => null
        };
        handler?.Invoke(this, EventArgs.Empty);
    }

    private static nint Dot(uint rgb)
    {
        var pixels = new uint[256];
        for (int i = 0; i < pixels.Length; i++)
        {
            double x = i % 16 - 7.5, y = i / 16 - 7.5;
            uint a = (uint)(255 * Math.Clamp(6.5 - Math.Sqrt(x * x + y * y), 0, 1));
            pixels[i] = a << 24 | (rgb & 255) * a / 255 |
                ((rgb >> 8 & 255) * a / 255 << 8) | ((rgb >> 16) * a / 255 << 16);
        }
        var icon = CreateIcon(GetModuleHandle(null), 16, 16, 1, 32, new byte[32], pixels);
        return icon != 0 ? icon : throw new Win32Exception();
    }

    public void Dispose()
    {
        Shell_NotifyIcon(Delete, ref _data);
        DestroyIcon(_idle);
        DestroyIcon(_live);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public int Size;
        public nint Owner;
        public int Id, Flags, Message;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public int State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public int Timeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Title;
        public int InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIcon(int action, ref IconData data);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
    [DllImport("user32", SetLastError = true)] private static extern nint CreateIcon(nint instance, int width, int height, byte planes, byte bits, byte[] mask, uint[] pixels);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32")] private static extern nint CreatePopupMenu();
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, int flags, nint id, string? text);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] private static extern int TrackPopupMenu(nint menu, int flags, int x, int y, int reserved, nint hwnd, nint rect);
    [DllImport("user32")] private static extern bool DestroyMenu(nint menu);
}
