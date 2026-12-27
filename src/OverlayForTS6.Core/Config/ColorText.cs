namespace OverlayForTS6.Core.Config;

/// <summary>Проверка значения цвета вида <c>#RRGGBB</c> или <c>#AARRGGBB</c> без зависимости от WPF.</summary>
public static class ColorText
{
    public static bool IsValid(string? text)
    {
        if (string.IsNullOrEmpty(text) || text[0] != '#')
        {
            return false;
        }

        var digits = text.AsSpan(1);
        if (digits.Length is not (6 or 8))
        {
            return false;
        }

        foreach (var c in digits)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
