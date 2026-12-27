using OverlayForTS6.Core.Logging;

namespace OverlayForTS6.Core.Config;

public sealed record ConfigValidation(OverlayConfig Config, IReadOnlyList<string> Issues);

/// <summary>
/// Приводит прочитанный конфиг к рабочему виду: каждое неверное значение заменяется дефолтом
/// и попадает в список замечаний (ARCHITECTURE §9: «пишем в лог, работаем на дефолтах»).
/// </summary>
public static class ConfigValidator
{
    public static ConfigValidation Validate(OverlayConfig? input)
    {
        var issues = new List<string>();
        var source = input ?? new OverlayConfig();

        var teamSpeak = source.TeamSpeak;
        if (teamSpeak is null)
        {
            issues.Add("teamSpeak: section is missing, using defaults");
            teamSpeak = new TeamSpeakConfig();
        }

        var overlay = source.Overlay;
        if (overlay is null)
        {
            issues.Add("overlay: section is missing, using defaults");
            overlay = new OverlayOptions();
        }

        var hotkeys = source.Hotkeys;
        if (hotkeys is null)
        {
            issues.Add("hotkeys: section is missing, using defaults");
            hotkeys = new HotkeyOptions();
        }

        var normalizedTeamSpeak = new TeamSpeakConfig
        {
            ProcessName = Text(issues, "teamSpeak.processName", teamSpeak.ProcessName, new TeamSpeakConfig().ProcessName),
            Host = Text(issues, "teamSpeak.host", teamSpeak.Host, new TeamSpeakConfig().Host),
            Port = Int(issues, "teamSpeak.port", teamSpeak.Port, 1, 65535, new TeamSpeakConfig().Port),
            ApiKey = teamSpeak.ApiKey ?? "",
        };

        var defaults = new OverlayOptions();
        var normalizedOverlay = new OverlayOptions
        {
            X = overlay.X,
            Y = overlay.Y,
            Width = Int(issues, "overlay.width", overlay.Width, 100, 4096, defaults.Width),
            MaxRows = Int(issues, "overlay.maxRows", overlay.MaxRows, 1, 12, defaults.MaxRows),
            OpacityIdle = Number(issues, "overlay.opacityIdle", overlay.OpacityIdle, 0, 1, defaults.OpacityIdle),
            OpacityTalking = Number(issues, "overlay.opacityTalking", overlay.OpacityTalking, 0, 1, defaults.OpacityTalking),
            Background = Color(issues, "overlay.background", overlay.Background, defaults.Background),
            CornerRadius = Number(issues, "overlay.cornerRadius", overlay.CornerRadius, 0, 64, defaults.CornerRadius),
            FontFamily = Text(issues, "overlay.fontFamily", overlay.FontFamily, defaults.FontFamily),
            FontSize = Number(issues, "overlay.fontSize", overlay.FontSize, 6, 96, defaults.FontSize),
            RowHeight = Number(issues, "overlay.rowHeight", overlay.RowHeight, 8, 200, defaults.RowHeight),
            Padding = Number(issues, "overlay.padding", overlay.Padding, 0, 64, defaults.Padding),
            RowGap = Number(issues, "overlay.rowGap", overlay.RowGap, 0, 32, defaults.RowGap),
            ShowSelf = overlay.ShowSelf,
        };

        var hotkeyDefaults = new HotkeyOptions();
        var normalizedHotkeys = new HotkeyOptions
        {
            MoveMode = Hotkey(issues, "hotkeys.moveMode", hotkeys.MoveMode, hotkeyDefaults.MoveMode),
            ToggleVisible = Hotkey(issues, "hotkeys.toggleVisible", hotkeys.ToggleVisible, hotkeyDefaults.ToggleVisible),
        };

        var level = LogLevel.Off;
        if (!LogLevels.TryParse(source.LogLevel, out level))
        {
            issues.Add($"logLevel=\"{source.LogLevel}\" is unknown, using \"off\"");
            level = LogLevel.Off;
        }

        var config = new OverlayConfig
        {
            TeamSpeak = normalizedTeamSpeak,
            Overlay = normalizedOverlay,
            Hotkeys = normalizedHotkeys,
            LogLevel = LogLevels.ToConfigValue(level),
        };

        return new ConfigValidation(config, issues);
    }

    private static int Int(List<string> issues, string name, int value, int min, int max, int fallback)
    {
        if (value >= min && value <= max)
        {
            return value;
        }

        issues.Add($"{name}={value} is out of {min}..{max}, using {fallback}");
        return fallback;
    }

    private static double Number(List<string> issues, string name, double value, double min, double max, double fallback)
    {
        if (double.IsFinite(value) && value >= min && value <= max)
        {
            return value;
        }

        issues.Add($"{name}={value} is out of {min}..{max}, using {fallback}");
        return fallback;
    }

    private static string Text(List<string> issues, string name, string? value, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        issues.Add($"{name} is empty, using \"{fallback}\"");
        return fallback;
    }

    private static string Color(List<string> issues, string name, string? value, string fallback)
    {
        if (ColorText.IsValid(value))
        {
            return value!;
        }

        issues.Add($"{name}=\"{value}\" is not #RRGGBB or #AARRGGBB, using {fallback}");
        return fallback;
    }

    private static string Hotkey(List<string> issues, string name, string? value, string fallback)
    {
        if (HotkeyFormat.IsValid(value))
        {
            return value!;
        }

        issues.Add($"{name}=\"{value}\" is not a known hotkey, using {fallback}");
        return fallback;
    }
}
