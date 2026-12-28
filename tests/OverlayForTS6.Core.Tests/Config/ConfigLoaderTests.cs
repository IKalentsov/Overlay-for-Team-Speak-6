using System.Text.Json.Nodes;
using OverlayForTS6.Core.Config;

namespace OverlayForTS6.Core.Tests.Config;

public sealed class ConfigLoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "overlay-cfg-" + Guid.NewGuid().ToString("N"));

    public ConfigLoaderTests() => Directory.CreateDirectory(_dir);

    private string ConfigPath => Path.Combine(_dir, "overlay.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Load_MissingFile_CreatesFileWithDefaults()
    {
        var result = ConfigLoader.Load(ConfigPath);

        Assert.Equal(ConfigLoadStatus.Created, result.Status);
        Assert.Null(result.Config.Overlay.X);
        Assert.Null(result.Config.Overlay.Y);
        Assert.True(File.Exists(ConfigPath));
        Assert.Equal(5899, result.Config.TeamSpeak.Port);
        Assert.Equal(320, result.Config.Overlay.Width);
        Assert.Equal("off", result.Config.LogLevel);
        Assert.Contains("\"maxRows\": 12", File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void Load_BrokenJson_ReturnsDefaultsAndKeepsFileUntouched()
    {
        const string broken = "{ \"teamSpeak\": { \"port\": ";
        File.WriteAllText(ConfigPath, broken);

        var result = ConfigLoader.Load(ConfigPath);

        Assert.Equal(ConfigLoadStatus.InvalidJson, result.Status);
        Assert.False(result.IsUsable);
        Assert.Equal(5899, result.Config.TeamSpeak.Port);
        Assert.Equal(broken, File.ReadAllText(ConfigPath));
        Assert.NotEmpty(result.Issues);
    }

    [Fact]
    public void Load_ValidFile_ReadsValues()
    {
        File.WriteAllText(ConfigPath, """
            {
              "teamSpeak": { "host": "localhost", "port": 6000, "apiKey": "key-1" },
              "overlay": { "x": -40, "width": 400, "opacityIdle": 0.5, "background": "#80112233" },
              "hotkeys": { "moveMode": "Ctrl+Alt+F8" },
              "logLevel": "debug"
            }
            """);

        var result = ConfigLoader.Load(ConfigPath);

        Assert.Equal(ConfigLoadStatus.Loaded, result.Status);
        Assert.Equal(6000, result.Config.TeamSpeak.Port);
        Assert.Equal("localhost", result.Config.TeamSpeak.Host);
        Assert.Equal("key-1", result.Config.TeamSpeak.ApiKey);
        Assert.Equal(-40, result.Config.Overlay.X);
        Assert.Equal(400, result.Config.Overlay.Width);
        Assert.Equal(0.5, result.Config.Overlay.OpacityIdle);
        Assert.Equal("Ctrl+Alt+F8", result.Config.Hotkeys.MoveMode);
        Assert.Equal("Ctrl+Alt+F9", result.Config.Hotkeys.ToggleVisible);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Load_UnknownFields_AreIgnored()
    {
        File.WriteAllText(ConfigPath, """
            { "teamSpeak": { "port": 6001, "newAlphaField": true }, "future": { "x": 1 } }
            """);

        var result = ConfigLoader.Load(ConfigPath);

        Assert.Equal(ConfigLoadStatus.Loaded, result.Status);
        Assert.Equal(6001, result.Config.TeamSpeak.Port);
    }

    [Fact]
    public void KeyUpdate_PreservesPendingEditsAndUnknownFieldsAfterRestart()
    {
        const string json = """
            {"overlay":{"x":-420,"y":177,"width":455,"fontSize":18},
             "hotkeys":{"moveMode":"Ctrl+F8"},"custom":[42]}
            """;
        File.WriteAllText(ConfigPath, json);
        var loaded = ConfigLoader.Load(ConfigPath).Config;
        File.WriteAllText(ConfigPath, json.Replace("-420", "-650"));

        ConfigLoader.SaveApiKey(ConfigPath, loaded.TeamSpeak, "new");

        var restarted = ConfigLoader.Load(ConfigPath).Config;
        Assert.Equal(-650, restarted.Overlay.X);
        Assert.Equal(177, restarted.Overlay.Y);
        Assert.Equal(455, restarted.Overlay.Width);
        Assert.Equal(18, restarted.Overlay.FontSize);
        Assert.Equal("Ctrl+F8", restarted.Hotkeys.MoveMode);
        Assert.Equal("new", restarted.TeamSpeak.ApiKey);
        Assert.Equal(42, JsonNode.Parse(File.ReadAllText(ConfigPath))!["custom"]![0]!.GetValue<int>());
    }

    [Fact]
    public void ChangesOnlyRequestedFields()
    {
        File.WriteAllText(ConfigPath, """
            {"TeamSpeak":{"apiKey":"old","extra":1},"overlay":{"custom":true},"other":42}
            """);
        var loaded = ConfigLoader.Load(ConfigPath).Config;
        ConfigLoader.SaveApiKey(ConfigPath, loaded.TeamSpeak, "");
        ConfigLoader.SavePosition(ConfigPath, loaded.Overlay, 40, 40);
        ConfigLoader.SaveLogLevel(ConfigPath, loaded.LogLevel, "info");
        var expected = JsonNode.Parse("""
            {"TeamSpeak":{"apiKey":"","extra":1},"overlay":{"custom":true,"x":40,"y":40},"other":42,"logLevel":"info"}
            """);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(File.ReadAllText(ConfigPath))));
    }

    [Theory]
    [InlineData("{\"teamSpeak\":{\"apiKey\":\"secret\"}")]
    [InlineData("{\"overlay\":{\"width\":\"bad\"}}")]
    [InlineData("null")]
    public void InvalidConfigCannotBeOverwritten(string json)
    {
        File.WriteAllText(ConfigPath, json);
        var loaded = ConfigLoader.Load(ConfigPath);
        Assert.False(loaded.IsUsable);
        Assert.DoesNotContain("secret", string.Join(" ", loaded.Issues));
        Assert.Throws<System.Text.Json.JsonException>(() => ConfigLoader.SaveApiKey(ConfigPath, loaded.Config.TeamSpeak, "new"));
        Assert.Throws<System.Text.Json.JsonException>(() => ConfigLoader.SavePosition(ConfigPath, loaded.Config.Overlay, 1, 2));
        Assert.Throws<System.Text.Json.JsonException>(() => ConfigLoader.SaveLogLevel(ConfigPath, "off", "info"));
        Assert.Equal(json, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void ExternalChangesWinForSameSettingOrDifferentConnection()
    {
        const string json = """{"teamSpeak":{"port":6000},"logLevel":"debug"}""";
        File.WriteAllText(ConfigPath, json);
        Assert.Throws<IOException>(() => ConfigLoader.SaveApiKey(ConfigPath, new(), "new"));
        Assert.Throws<IOException>(() => ConfigLoader.SaveLogLevel(ConfigPath, "off", "info"));
        Assert.Equal(json, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void ConflictOrBlockedReplacementLeavesOriginalIntact()
    {
        const string json = """{"overlay":{"x":-650}}""";
        File.WriteAllText(ConfigPath, json);
        Assert.Throws<IOException>(() => ConfigLoader.SavePosition(ConfigPath, new(), 1, 2));
        if (OperatingSystem.IsWindows())
        {
            using var busy = File.OpenRead(ConfigPath);
            Assert.ThrowsAny<IOException>(() => ConfigLoader.SaveLogLevel(ConfigPath, "off", "info"));
        }
        Assert.Equal(json, File.ReadAllText(ConfigPath));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Validate_OutOfRangeValues_ClampedWithIssues()
    {
        var config = new OverlayConfig
        {
            TeamSpeak = new TeamSpeakConfig { Port = 0, Host = "  " },
            Overlay = new OverlayOptions { MaxRows = 40, OpacityTalking = 2.5, Background = "not-a-color" },
            LogLevel = "verbose",
        };

        var result = ConfigValidator.Validate(config);

        Assert.Equal(5899, result.Config.TeamSpeak.Port);
        Assert.Equal("127.0.0.1", result.Config.TeamSpeak.Host);
        Assert.Equal(12, result.Config.Overlay.MaxRows);
        Assert.Equal(1.0, result.Config.Overlay.OpacityTalking);
        Assert.Equal("#73000000", result.Config.Overlay.Background);
        Assert.Equal("off", result.Config.LogLevel);
        Assert.Equal(6, result.Issues.Count);
    }

    [Fact]
    public void Validate_RowGapOutOfRange_FallsBackToDefault()
    {
        var config = new OverlayConfig { Overlay = new OverlayOptions { RowGap = 999 } };

        var result = ConfigValidator.Validate(config);

        Assert.Equal(3, result.Config.Overlay.RowGap);
        Assert.Single(result.Issues);
    }

    [Fact]
    public void Validate_NullSections_AreRestored()
    {
        var config = new OverlayConfig { TeamSpeak = null!, Overlay = null!, Hotkeys = null! };

        var result = ConfigValidator.Validate(config);

        Assert.NotNull(result.Config.TeamSpeak);
        Assert.NotNull(result.Config.Overlay);
        Assert.NotNull(result.Config.Hotkeys);
        Assert.Equal(12, result.Config.Overlay.MaxRows);
        Assert.NotEmpty(result.Issues);
    }

    [Fact]
    public void Validate_BadHotkey_FallsBackToDefault()
    {
        var config = new OverlayConfig
        {
            Hotkeys = new HotkeyOptions { MoveMode = "Ctrl+", ToggleVisible = "Ctrl+Alt+F9" },
        };

        var result = ConfigValidator.Validate(config);

        Assert.Equal("Ctrl+Alt+F10", result.Config.Hotkeys.MoveMode);
        Assert.Equal("Ctrl+Alt+F9", result.Config.Hotkeys.ToggleVisible);
        Assert.Single(result.Issues);
    }

    [Theory]
    [InlineData("Ctrl+Alt+F10", true)]
    [InlineData("F10", true)]
    [InlineData("ctrl+shift+a", true)]
    [InlineData("Ctrl+Alt", false)]
    [InlineData("Ctrl+", false)]
    [InlineData("", false)]
    [InlineData("Ctrl+Alt+Fancy", false)]
    public void HotkeyFormat_RecognisesValidGestures(string text, bool expected)
    {
        Assert.Equal(expected, HotkeyFormat.IsValid(text));
    }
}

public sealed class ConfigWatcherTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "overlay-watch-" + Guid.NewGuid().ToString("N"));

    public ConfigWatcherTests() => Directory.CreateDirectory(_dir);

    private string ConfigPath => Path.Combine(_dir, "overlay.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Reloaded_AfterEdit_CarriesNewConfig()
    {
        File.WriteAllText(ConfigPath, "{}");
        using var watcher = new ConfigWatcher(ConfigPath, TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(30));
        var first = WaitFor(watcher);

        File.WriteAllText(ConfigPath, """{ "overlay": { "width": 401 } }""");

        var result = first.Result;
        Assert.True(result is not null, "watcher did not report the edit");
        Assert.NotNull(result!.Config);
        Assert.Equal(401, result.Config!.Overlay.Width);
    }

    [Fact]
    public void Reloaded_WithBrokenJson_ReportsFailureAndNoConfig()
    {
        File.WriteAllText(ConfigPath, "{}");
        using var watcher = new ConfigWatcher(ConfigPath, TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(30));
        var first = WaitFor(watcher);

        File.WriteAllText(ConfigPath, "{ broken");

        var result = first.Result;
        Assert.True(result is not null, "watcher did not report the broken edit");
        Assert.Null(result!.Config);
        Assert.NotEmpty(result.Issues);
    }

    private static Waiter<ConfigReloadResult> WaitFor(ConfigWatcher watcher)
    {
        var waiter = new Waiter<ConfigReloadResult>();
        watcher.Reloaded += (_, e) => waiter.Offer(e);
        watcher.Start();
        return waiter;
    }

    private sealed class Waiter<T>
    {
        private readonly TaskCompletionSource<T> _source = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public T? Result => _source.Task.Wait(TimeSpan.FromSeconds(5)) ? _source.Task.Result : default;

        public void Offer(T value) => _source.TrySetResult(value);
    }
}
