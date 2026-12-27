namespace OverlayForTS6.Core.Config;

/// <summary>
/// Содержимое overlay.json (ARCHITECTURE §9). Значения по умолчанию — инициализаторы свойств,
/// поэтому <c>new OverlayConfig()</c> и есть дефолтный конфиг.
/// </summary>
public sealed record OverlayConfig
{
    public TeamSpeakConfig TeamSpeak { get; init; } = new();

    public OverlayOptions Overlay { get; init; } = new();

    public HotkeyOptions Hotkeys { get; init; } = new();

    public string LogLevel { get; init; } = "off";
}

public sealed record TeamSpeakConfig
{
    public string ProcessName { get; init; } = "TeamSpeak";

    public string Host { get; init; } = "127.0.0.1";

    public int Port { get; init; } = 5899;

    public string ApiKey { get; init; } = "";
}

public sealed record OverlayOptions
{
    public int X { get; init; } = 40;

    public int Y { get; init; } = 40;

    public int Width { get; init; } = 320;

    public int MaxRows { get; init; } = 12;

    public double OpacityIdle { get; init; } = 0.35;

    public double OpacityTalking { get; init; } = 1.0;

    public string Background { get; init; } = "#73000000";

    public double CornerRadius { get; init; } = 6;

    public string FontFamily { get; init; } = "Segoe UI";

    public double FontSize { get; init; } = 13;

    public double RowHeight { get; init; } = 22;

    public double Padding { get; init; } = 8;

    /// <summary>Зазор между плашками пользователей (§8).</summary>
    public double RowGap { get; init; } = 3;

    public bool ShowSelf { get; init; } = true;
}

public sealed record HotkeyOptions
{
    public string MoveMode { get; init; } = "Ctrl+Alt+F10";

    public string ToggleVisible { get; init; } = "Ctrl+Alt+F9";
}
