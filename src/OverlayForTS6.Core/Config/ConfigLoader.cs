using System.Text.Json;
using System.Text.Json.Nodes;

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
        string json;
        try
        {
            if (!File.Exists(path))
            {
                var defaults = new OverlayConfig();
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                WriteAtomic(path, JsonSerializer.Serialize(defaults, JsonOptions), original: null);
                return new ConfigLoadResult(defaults, ConfigLoadStatus.Created, Array.Empty<string>());
            }

            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ConfigLoadResult(new OverlayConfig(), ConfigLoadStatus.InvalidJson, [$"config unreadable: {ex.Message}"]);
        }

        OverlayConfig? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<OverlayConfig>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return new ConfigLoadResult(new OverlayConfig(), ConfigLoadStatus.InvalidJson, ["config is not valid JSON"]);
        }

        if (parsed is null)
        {
            return new ConfigLoadResult(new OverlayConfig(), ConfigLoadStatus.InvalidJson, ["config is empty"]);
        }

        var validation = ConfigValidator.Validate(parsed);
        return new ConfigLoadResult(validation.Config, ConfigLoadStatus.Loaded, validation.Issues);
    }

    public static void SaveApiKey(string path, TeamSpeakConfig expected, string apiKey) =>
        Update(path, (root, current) =>
        {
            // Ключ относится к конкретному подключению.
            if (current.TeamSpeak != expected)
                throw new IOException("teamSpeak settings changed");

            Section(root, "teamSpeak")["apiKey"] = apiKey;
        });

    public static void SavePosition(string path, OverlayOptions expected, int x, int y) =>
        Update(path, (root, current) =>
        {
            if (current.Overlay.X != expected.X || current.Overlay.Y != expected.Y)
                throw new IOException("overlay position changed");

            var overlay = Section(root, "overlay");
            overlay["x"] = x;
            overlay["y"] = y;
        });

    public static void SaveLogLevel(string path, string expected, string level) =>
        Update(path, (root, current) =>
        {
            if (current.LogLevel != expected)
                throw new IOException("log level changed");

            root["logLevel"] = level;
        });

    private static JsonObject Section(JsonObject root, string name)
    {
        root[name] ??= new JsonObject();
        return root[name]!.AsObject();
    }

    internal static bool IsSetting(string field)
    {
        var defaults = JsonSerializer.SerializeToNode(new OverlayConfig(), JsonOptions)!;
        return field.Split('.') switch
        {
            ["logLevel"] => true,
            [var section, var key] => defaults[section] is JsonObject obj && obj.ContainsKey(key),
            _ => false,
        };
    }

    // Удалённые поля получат дефолты новой версии. Для отката держим оригинал только в памяти.
    public static Action ResetForUpdate(string path, string fields)
    {
        try
        {
            return Update(path, (root, _) =>
            {
                foreach (var field in fields.Split(',', StringSplitOptions.TrimEntries))
                {
                    if (!IsSetting(field)) throw new JsonException();
                    var parts = field.Split('.');
                    if (parts.Length == 1) root.Remove(field);
                    else root[parts[0]]?.AsObject().Remove(parts[1]);
                }
            });
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException("Проверьте содержимое overlay.json перед обновлением.");
        }
    }

    private static Action Update(string path, Action<JsonObject, OverlayConfig> edit)
    {
        var original = File.ReadAllText(path, new System.Text.UTF8Encoding(false, true));
        var parsed = JsonSerializer.Deserialize<OverlayConfig>(original, JsonOptions)
            ?? throw new JsonException();
        var root = JsonNode.Parse(original,
            new JsonNodeOptions { PropertyNameCaseInsensitive = true },
            new JsonDocumentOptions
            {
                CommentHandling = JsonOptions.ReadCommentHandling,
                AllowTrailingCommas = JsonOptions.AllowTrailingCommas,
                AllowDuplicateProperties = false,
            })!.AsObject();

        edit(root, ConfigValidator.Validate(parsed).Config);
        var updated = root.ToJsonString(JsonOptions);
        WriteAtomic(path, updated, original);
        return () => WriteAtomic(path, original, updated);
    }

    private static void WriteAtomic(string path, string json, string? original)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var writer = new StreamWriter(stream);
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (original is null)
            {
                File.Move(temp, path);
                return;
            }

            // Не даём открыть файл на запись между повторным чтением и заменой.
            using var current = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(current);
            if (reader.ReadToEnd() != original)
            {
                throw new IOException("config changed during save");
            }

            File.Replace(temp, path, null);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
