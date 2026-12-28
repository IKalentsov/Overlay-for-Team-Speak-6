using System.Runtime.InteropServices;
using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.State;
using static OverlayForTS6.App.Shell.Native;

namespace OverlayForTS6.App.Overlay;

internal sealed class OverlayWindow(OverlayOptions initial, Action<Pair> moved) : IDisposable
{
    private const int Styles = Layered | ToolWindow | Topmost | NoActivate;
    private const int Frame = 1, MoveTimeout = 2;
    private readonly nint _handle = Create("TS6.Overlay", Styles | Transparent, initial.X ?? 0, initial.Y ?? 0);
    private readonly Renderer _renderer = new();
    private RowVisual[] _rows = [];
    private OverlayOptions _theme = initial;
    private Pair _position;
    private Pair _offset;
    private bool _moving, _dragging, _timer;
    public bool IsVisible { get; private set; }

    public void Show(IReadOnlyList<ChannelClient> clients, OverlayOptions options, int selfClientId)
    {
        bool layout = _theme != options;
        _theme = options;
        var now = Environment.TickCount64;
        if (!SameOrder(clients))
        {
            layout = true;
            var ordered = new RowVisual[clients.Count];
            for (int i = 0; i < clients.Count; i++)
            {
                var client = clients[i];
                ordered[i] = Array.Find(_rows, r => r.Client.Id == client.Id)
                    ?? new RowVisual(client, Opacity(client));
            }
            _rows = ordered;
        }
        for (int i = 0; i < clients.Count; i++)
            layout |= _rows[i].Update(clients[i], Opacity(clients[i]), now, clients[i].Id == selfClientId);

        if (layout || !IsVisible) Layout();
        else if (!_timer && Animating(now)) StartTimer();
        if (!IsVisible)
        {
            IsVisible = true;
            ShowWindow(_handle, 4); // SW_SHOWNOACTIVATE
        }
    }

    private double Opacity(ChannelClient client) => client.Talking ? _theme.OpacityTalking : _theme.OpacityIdle;

    private bool SameOrder(IReadOnlyList<ChannelClient> clients)
    {
        if (_rows.Length != clients.Count) return false;
        for (int i = 0; i < clients.Count; i++)
            if (_rows[i].Client.Id != clients[i].Id) return false;
        return true;
    }

    private bool Animating(long now)
    {
        foreach (var row in _rows)
            if (row.Animating(now)) return true;
        return false;
    }

    private void Layout()
    {
        _renderer.Layout(_rows, _theme, GetDpiForWindow(_handle));
        if (!_moving) _position = ConfiguredPosition();
        Draw();
    }

    private Pair ConfiguredPosition() =>
        Position(_theme, _renderer.ContentSize, new(GetSystemMetrics(0), GetSystemMetrics(1)));

    internal static Pair Position(OverlayOptions options, Pair content, Pair screen) =>
        new(options.X ?? 50,
            options.Y ?? Math.Max(0, (screen.Y - content.Y) / 2));

    private void Draw()
    {
        long now = Environment.TickCount64;
        foreach (var row in _rows)
            if (row.ExpireWarning(now))
                _renderer.Layout(_rows, _theme, GetDpiForWindow(_handle));
        _renderer.Draw(_handle, _position, _rows, now);
        if (!Animating(now)) StopTimer();
        else if (!_timer) StartTimer();
    }

    private void StartTimer() => _timer = SetTimer(_handle, Frame, 15, 0) != 0;

    private void StopTimer()
    {
        if (_timer) KillTimer(_handle, Frame);
        _timer = false;
    }

    public void HideOverlay()
    {
        if (!IsVisible) return;
        IsVisible = false;
        EndMove(false);
        StopTimer();
        _rows = [];
        ShowWindow(_handle, 0);
    }

    public bool BeginMoveMode()
    {
        if (!IsVisible || _moving || SetTimer(_handle, MoveTimeout, 10000, 0) == 0) return false;
        _moving = true;
        SetWindowLong(_handle, -20, Styles);
        return true;
    }

    private void EndMove(bool save)
    {
        if (!_moving) return;
        _moving = _dragging = false;
        KillTimer(_handle, MoveTimeout);
        if (GetCapture() == _handle) ReleaseCapture();
        SetWindowLong(_handle, -20, Styles | Transparent);
        if (save)
        {
            _theme = _theme with { X = _position.X, Y = _position.Y };
            moved(_position);
        }
        else Move(ConfiguredPosition());
    }

    private void Move(Pair point)
    {
        _position = point;
        SetWindowPos(_handle, 0, point.X, point.Y, 0, 0, 0x15); // NOSIZE | NOZORDER | NOACTIVATE
    }

    // Координаты мыши относительно окна могут быть отрицательными при захвате.
    internal static Pair MousePoint(nint value) => new((short)value, (short)(value >> 16));

    public bool Process(nint hwnd, int msg, nint w, nint l)
    {
        if (hwnd != _handle) return false;
        switch (msg)
        {
            case WmTimer when w == Frame && _timer:
                Draw();
                return true;
            case WmTimer when w == MoveTimeout && !_dragging:
                EndMove(false);
                return true;
            case 0x2e0 when IsVisible: // WM_DPICHANGED
                Layout();
                return true;
            case 0x20 when _moving:
                SetCursor(LoadCursor(0, 32646)); // IDC_SIZEALL
                return true;
            case 0x201 when _moving:
                _offset = MousePoint(l);
                SetCapture(hwnd);
                _dragging = GetCapture() == hwnd;
                return true;
            case 0x200 when _dragging:
                var cursor = MousePoint(l);
                Move(new(_position.X + cursor.X - _offset.X, _position.Y + cursor.Y - _offset.Y));
                return true;
            case LeftUp when _dragging:
                EndMove(true);
                return true;
            case 0x215 when _dragging: // WM_CAPTURECHANGED
            case 0x1f when _moving: // WM_CANCELMODE
                EndMove(false);
                return true;
            case Close:
                return true;
            default:
                return false;
        }
    }

    public void Dispose()
    {
        HideOverlay();
        DestroyWindow(_handle);
        _renderer.Dispose();
    }

    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32")] private static extern int GetDpiForWindow(nint hwnd);
    [DllImport("user32")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32")] private static extern int SetWindowLong(nint hwnd, int index, int value);
    [DllImport("user32")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, int flags);
    [DllImport("user32")] private static extern nint SetCapture(nint hwnd);
    [DllImport("user32")] private static extern nint GetCapture();
    [DllImport("user32")] private static extern bool ReleaseCapture();
}
