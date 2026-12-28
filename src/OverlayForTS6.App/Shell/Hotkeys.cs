using System.Runtime.InteropServices;
using OverlayForTS6.Core.Logging;

namespace OverlayForTS6.App.Shell;

/// <summary>
/// Глобальные хоткеи (ARCHITECTURE §10): скрытое окно трея принимает WM_HOTKEY,
/// поэтому комбинации работают и когда окна оверлея нет. Разбор записи из overlay.json —
/// здесь, в приложении; Core только валидирует строку
/// (<see cref="OverlayForTS6.Core.Config.HotkeyFormat"/>).
/// </summary>
internal sealed class Hotkeys : IDisposable
{
    private const int ErrorHotkeyAlreadyRegistered = 1409;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private readonly nint _handle;
    private readonly ILog _log;
    private readonly Dictionary<int, Action> _actions = [];
    private readonly List<int> _registered = [];

    private int _nextId = 1;
    private bool _disposed;

    public Hotkeys(ILog log, nint handle)
    {
        _log = log;
        _handle = handle;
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
            if (!RegisterHotKey(_handle, id, modifiers | ModNoRepeat, virtualKey))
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

    public void Invoke(int id)
    {
        if (!_actions.TryGetValue(id, out var action)) return;
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _log.Error($"hotkey action failed: {ex}");
        }
    }

    private void UnregisterAll()
    {
        foreach (var id in _registered)
        {
            UnregisterHotKey(_handle, id);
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
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);
}
