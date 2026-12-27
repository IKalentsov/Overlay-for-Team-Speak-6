using OverlayForTS6.Core.Logging;

namespace OverlayForTS6.Core.Tests.Logging;

public sealed class FileLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "overlay-log-" + Guid.NewGuid().ToString("N"));

    public FileLogTests() => Directory.CreateDirectory(_dir);

    private string LogPath => Path.Combine(_dir, "overlay.log");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Write_AppendsLevelAndMessage()
    {
        using (var log = new FileLog(LogPath))
        {
            log.Write(LogLevel.Info, "connected");
        }

        var line = File.ReadAllText(LogPath);
        Assert.Contains("info", line);
        Assert.Contains("connected", line);
        Assert.EndsWith(Environment.NewLine, line);
    }

    [Fact]
    public void Write_BelowMinimumLevel_IsIgnored()
    {
        using (var log = new FileLog(LogPath, minLevel: LogLevel.Warn))
        {
            log.Write(LogLevel.Debug, "noise");
            log.Write(LogLevel.Error, "boom");
        }

        var text = File.ReadAllText(LogPath);
        Assert.DoesNotContain("noise", text);
        Assert.Contains("boom", text);
    }

    [Fact]
    public void Write_BeyondLimit_RollsToOldFile()
    {
        using (var log = new FileLog(LogPath, maxBytes: 400))
        {
            for (var i = 0; i < 20; i++)
            {
                log.Write(LogLevel.Info, $"line {i} padding padding padding");
            }
        }

        Assert.True(File.Exists(LogPath + ".old"), "old log should exist");
        Assert.True(new FileInfo(LogPath + ".old").Length > 0);
        Assert.True(new FileInfo(LogPath).Length < 400 * 2);
        Assert.Contains("line 19", File.ReadAllText(LogPath));
    }

    [Fact]
    public void Dispose_ReleasesFile()
    {
        var log = new FileLog(LogPath);
        log.Write(LogLevel.Info, "x");
        log.Dispose();

        File.Delete(LogPath);
        Assert.False(File.Exists(LogPath));
    }

    [Fact]
    public void Off_DoesNotCreateFileAndWritesNothing()
    {
        using (var log = new FileLog(LogPath, minLevel: LogLevel.Off))
        {
            log.Write(LogLevel.Error, "must not be written");
            Assert.False(log.IsEnabled);
        }

        Assert.False(File.Exists(LogPath), "выключенный лог не должен создавать файл");
    }

    [Fact]
    public void SetMinLevel_TogglesFileWriting()
    {
        using var log = new FileLog(LogPath, minLevel: LogLevel.Off);
        log.Write(LogLevel.Info, "before");

        log.SetMinLevel(LogLevel.Info);
        log.Write(LogLevel.Info, "enabled line");
        Assert.True(log.IsEnabled);
        Assert.Contains("enabled line", ReadShared(LogPath));

        log.SetMinLevel(LogLevel.Off);
        log.Write(LogLevel.Error, "after");
        Assert.False(log.IsEnabled);
        Assert.DoesNotContain("after", ReadShared(LogPath));
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Theory]
    [InlineData("off", LogLevel.Off, "off")]
    [InlineData("info", LogLevel.Info, "info")]
    [InlineData("error", LogLevel.Error, "error")]
    public void LogLevels_ParseAndFormat(string text, LogLevel expected, string formatted)
    {
        Assert.True(LogLevels.TryParse(text, out var level));
        Assert.Equal(expected, level);
        Assert.Equal(formatted, LogLevels.ToConfigValue(level));
    }

    [Fact]
    public void LogLevels_UnknownFallsBackToOff()
    {
        Assert.False(LogLevels.TryParse("verbose", out var level));
        Assert.Equal(LogLevel.Off, level);
    }
}
