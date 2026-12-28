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
    public void Save_RoundTripsConfig()
    {
        var config = new OverlayConfig
        {
            TeamSpeak = new TeamSpeakConfig { Port = 6010, ApiKey = "abc" },
            Overlay = new OverlayOptions { X = 7, Y = 9, Width = 500 },
        };

        ConfigLoader.Save(ConfigPath, config);
        var result = ConfigLoader.Load(ConfigPath);

        Assert.Equal(6010, result.Config.TeamSpeak.Port);
        Assert.Equal("abc", result.Config.TeamSpeak.ApiKey);
        Assert.Equal(7, result.Config.Overlay.X);
        Assert.Equal(500, result.Config.Overlay.Width);
        Assert.Empty(result.Issues);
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
