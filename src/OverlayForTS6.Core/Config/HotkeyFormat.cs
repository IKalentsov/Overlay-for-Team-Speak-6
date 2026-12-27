namespace OverlayForTS6.Core.Config;

/// <summary>
/// Проверка записи хоткея вида <c>Ctrl+Alt+F10</c>. Разбор в виртуальный ключ живёт в приложении
/// (RegisterHotKey); здесь — только то, что нужно валидации конфига.
/// </summary>
public static class HotkeyFormat
{
    private static readonly HashSet<string> Modifiers =
        new(StringComparer.OrdinalIgnoreCase) { "ctrl", "control", "alt", "shift", "win", "windows" };

    public static bool IsValid(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 1 || parts.Any(string.IsNullOrEmpty))
        {
            return false;
        }

        if (!IsKeyName(parts[^1]))
        {
            return false;
        }

        return parts[..^1].All(part => Modifiers.Contains(part));
    }

    private static bool IsKeyName(string part)
    {
        if (part.Length == 1)
        {
            return char.IsAsciiLetterOrDigit(part[0]);
        }

        if (part[0] is 'F' or 'f' && int.TryParse(part.AsSpan(1), out var number))
        {
            return number is >= 1 and <= 24;
        }

        return false;
    }
}
