using System.Text.Json;

namespace OverlayForTS6.Core.Config;

public enum ConfigLoadStatus
{
    /// <summary>Файла не было — создан с дефолтами.</summary>
    Created,

    /// <summary>Файл прочитан и провалидирован.</summary>
    Loaded,

    /// <summary>JSON не разобрался: конфиг — дефолты, файл не перезаписываем.</summary>
    InvalidJson,
}

public sealed record ConfigLoadResult(OverlayConfig Config, ConfigLoadStatus Status, IReadOnlyList<string> Issues)
{
    public bool IsUsable => Status is not ConfigLoadStatus.InvalidJson;
}

public static class ConfigLoader
{
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Читает и валидирует конфиг; отсутствующий файл создаёт с дефолтами.</summary>
    public static ConfigLoadResult Load(string path)
    {
        if (!File.Exists(path))
        {
            var defaults = new OverlayConfig();
            Save(path, defaults);
            return new ConfigLoadResult(defaults, ConfigLoadStatus.Created, Array.Empty<string>());
        }

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (IOException ex)
        {
            return new ConfigLoadResult(new OverlayConfig(), ConfigLoadStatus.InvalidJson, [$"config unreadable: {ex.Message}"]);
        }

        OverlayConfig? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<OverlayConfig>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new ConfigLoadResult(new OverlayConfig(), ConfigLoadStatus.InvalidJson, [$"config is not valid JSON: {ex.Message}"]);
        }

        if (parsed is null)
        {
            return new ConfigLoadResult(new OverlayConfig(), ConfigLoadStatus.InvalidJson, ["config is empty"]);
        }

        var validation = ConfigValidator.Validate(parsed);
        return new ConfigLoadResult(validation.Config, ConfigLoadStatus.Loaded, validation.Issues);
    }

    public static void Save(string path, OverlayConfig config)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(config, JsonOptions));
    }
}
