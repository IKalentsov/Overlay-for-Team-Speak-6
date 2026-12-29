using OverlayForTS6.App.Shell;
using Xunit;

namespace OverlayForTS6.App.Tests;

public class TrayIconTests
{
    [Fact]
    public void TipKeepsInstalledVersionBeforeAndAfterConnection()
    {
        const string version = "0.1.1-beta.7";
        const string title = "Overlay for TS6 v0.1.1-beta.7";
        Assert.Equal(title, TrayIcon.FormatTip(version));
        Assert.Equal($"{title} — Нет связи", TrayIcon.FormatTip(version, "Нет связи"));
        Assert.Equal($"{title} — Подключено", TrayIcon.FormatTip(version, "Подключено"));
    }

    [Fact]
    public void LongStatusIsTruncatedAfterVersion()
    {
        var tip = TrayIcon.FormatTip("1.2.3", new string('я', 150));
        Assert.Equal(120, tip.Length);
        Assert.StartsWith("Overlay for TS6 v1.2.3 — я", tip);
    }
}
