using System.Runtime.InteropServices;
using System.Windows.Interop;
using OverlayForTS6.Core.Logging;

namespace OverlayForTS6.App.Shell;

/// <summary>
/// Глобальные хоткеи (ARCHITECTURE §10): постоянное message-only окно принимает WM_HOTKEY,
/// поэтому комбинации работают и когда окна оверлея нет. Разбор записи из overlay.json —
/// здесь, в приложении; Core только валидирует строку
/// (<see cref="OverlayForTS6.Core.Config.HotkeyFormat"/>).
/// </summary>
internal sealed class Hotkeys : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HwndMessage = -3;
    private const int ErrorHotkeyAlreadyRegistered = 1409;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private readonly HwndSource _source;
    private readonly ILog _log;
    private readonly Dictionary<int, Action> _actions = [];
    private readonly List<int> _registered = [];

    private int _nextId = 1;
    private bool _disposed;

    public Hotkeys(ILog log)
    {
        _log = log;
        _source = new HwndSource(new HwndSourceParameters("OverlayForTS6Hotkeys")
        {
            ParentWindow = new IntPtr(HwndMessage),
            WindowStyle = 0,
            Width = 0,
            Height = 0,
        });
        _source.AddHook(WndProc);
    }

    public readonly record struct Binding(string Spec, string Name, Action Action);

    /// <summary>
    /// Перерегистрирует набор комбинаций. Возвращает ошибки по тем, которые Windows не отдала
    /// (заняты другой программой): вызывающий пишет их в лог и подсказывает в трее (§10).
    /// </summary>
    public IReadOnlyList<string> Apply(IReadOnlyList<Binding> bindings)
    {
        UnregisterAll();
        var errors = new List<string>();

        foreach (var binding in bindings)
        {
            if (!TryParse(binding.Spec, out var modifiers, out var virtualKey))
            {
                errors.Add($"{binding.Name}: \"{binding.Spec}\" не разобрана как сочетание клавиш");
                continue;
            }

            var id = _nextId++;
            if (!RegisterHotKey(_source.Handle, id, modifiers | ModNoRepeat, virtualKey))
            {
                var code = Marshal.GetLastWin32Error();
                errors.Add(code == ErrorHotkeyAlreadyRegistered
                    ? $"{binding.Name}: {binding.Spec} занята другой программой"
                    : $"{binding.Name}: Windows не дала зарегистрировать {binding.Spec} (ошибка {code})");
                continue;
            }

            _actions[id] = binding.Action;
            _registered.Add(id);
        }

        return errors;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != WmHotkey || !_actions.TryGetValue((int)wParam, out var action))
        {
            return 0;
        }

        handled = true;
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _log.Error($"hotkey action failed: {ex}");
        }

        return 0;
    }

    private void UnregisterAll()
    {
        foreach (var id in _registered)
        {
            UnregisterHotKey(_source.Handle, id);
        }

        _registered.Clear();
        _actions.Clear();
    }

    private static bool TryParse(string spec, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;

        var parts = spec.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        foreach (var part in parts[..^1])
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control":
                    modifiers |= ModControl;
                    break;
                case "alt":
                    modifiers |= ModAlt;
                    break;
                case "shift":
                    modifiers |= ModShift;
                    break;
                case "win" or "windows":
                    modifiers |= ModWin;
                    break;
                default:
                    return false;
            }
        }

        virtualKey = KeyToVirtualKey(parts[^1]);
        return virtualKey != 0;
    }

    /// <summary>Поддержано ровно то, что пропускает HotkeyFormat: A–Z, 0–9, F1–F24.</summary>
    private static uint KeyToVirtualKey(string key)
    {
        if (key.Length == 1)
        {
            var c = char.ToUpperInvariant(key[0]);
            return c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') ? c : 0u;
        }

        if (key[0] is 'F' or 'f' && int.TryParse(key.AsSpan(1), out var number) && number is >= 1 and <= 24)
        {
            return (uint)(0x70 + number - 1);
        }

        return 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnregisterAll();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);
}
