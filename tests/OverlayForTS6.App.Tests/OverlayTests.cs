using OverlayForTS6.App.Overlay;
using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.State;
using Xunit;

namespace OverlayForTS6.App.Tests;

public class OverlayTests
{
    private static readonly ChannelClient Idle = new(7, 1, "Ник", false, false);

    [Fact]
    public void AppDoesNotReferenceDesktopFrameworks()
    {
        Assert.DoesNotContain(typeof(OverlayWindow).Assembly.GetReferencedAssemblies(),
            r => r.Name is "PresentationFramework" or "PresentationCore" or "System.Windows.Forms" or "WindowsBase");
    }

    [Fact]
    public void TalkChangesOpacityWithoutLayoutAndDuplicatesDoNotRestartFade()
    {
        var row = new RowVisual(Idle, .35);
        var talk = Idle with { Talking = true };
        Assert.False(row.Update(talk, 1, 1000));
        Assert.False(row.Update(talk, 1, 1060));
        Assert.Equal(.675, row.Opacity(1060), 5);
        Assert.True(row.Animating(1119));
        Assert.False(row.Animating(1120));
        Assert.Equal(1, row.Opacity(1120));
    }

    [Fact]
    public void MuteReversesFadeAtCurrentLevelAndChangesLayout()
    {
        var row = new RowVisual(Idle, .35);
        row.Update(Idle with { Talking = true }, 1, 1000);
        Assert.True(row.Update(Idle with { InputMuted = true }, .35, 1060));
        Assert.Equal(.675, row.Opacity(1060), 5);
        Assert.Equal(.35, row.Opacity(1180), 5);
        Assert.True(row.Update(row.Client with { Nickname = "Новый" }, .35, 1200));
        Assert.False(row.Animating(1200));
    }

    [Theory]
    [InlineData(96, 22, 3, 66, 85)]
    [InlineData(144, 33, 4, 74, 103)]
    [InlineData(192, 44, 6, 82, 120)]
    public void LayoutScalesAndReservesSpaceForMute(int dpi, int height, int gap, int plain, int muted)
    {
        var m = Metrics.Scale(new(), dpi);
        Assert.Equal(height, m.Height);
        Assert.Equal(gap, m.Gap);
        Assert.Equal(plain, m.RowWidth(50, false));
        Assert.Equal(muted, m.RowWidth(50, true));
        Assert.Equal(m.Width, m.RowWidth(10000, true));
    }

    [Fact]
    public void MouseCoordinatesRemainSignedOutsideWindow()
    {
        var point = OverlayWindow.MousePoint(unchecked((int)0xfff6ff38));
        Assert.Equal(-200, point.X);
        Assert.Equal(-10, point.Y);
    }

    [Fact]
    public void ExtremePaddingDoesNotMakeTextLimitNegative()
    {
        var m = Metrics.Scale(new OverlayOptions { Width = 100, Padding = 64, FontSize = 96 }, 96);
        Assert.Equal(0, m.TextLimit);
        Assert.Equal(100, m.RowWidth(500, true));
    }

    [Fact]
    public void TranslucentPlateIsPremultipliedAndIndependentOfText()
    {
        var plate = Renderer.Premultiply(0x80ff8000, 1);
        Assert.Equal(0x80804000u, plate);
        Assert.Equal(plate, Renderer.WhiteOver(plate, 0));
        Assert.Equal(0xffffffffu, Renderer.WhiteOver(plate, 255));
        Assert.Equal(0xbfbf9f80u, Renderer.WhiteOver(plate, 128));
        Assert.Equal(0x40402000u, Renderer.Premultiply(0x80ff8000, .5));
        Assert.Equal(0u, Renderer.Premultiply(0xffffffff, 0));
    }
}
