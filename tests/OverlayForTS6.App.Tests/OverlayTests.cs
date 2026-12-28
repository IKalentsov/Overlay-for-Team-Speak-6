using OverlayForTS6.App.Overlay;
using OverlayForTS6.Core.Config;
using OverlayForTS6.Core.State;
using OverlayForTS6.Core.TeamSpeak;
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

    [Theory]
    [InlineData(null, null, 50, 515)]
    [InlineData(null, -20, 50, -20)]
    [InlineData(40, 40, 40, 40)]
    [InlineData(-300, 0, -300, 0)]
    [InlineData(10, null, 10, 515)]
    public void ApplyDefaultsOnlyToUnsetCoordinates(int? x, int? y, int left, int top)
    {
        var point = OverlayWindow.Position(new() { X = x, Y = y }, new(200, 50), new(1920, 1080));
        Assert.Equal(left, point.X);
        Assert.Equal(top, point.Y);
    }

    [Theory]
    [InlineData(120, 50, 515)]
    [InlineData(400, 50, 515)]
    [InlineData(400, 150, 465)]
    public void KeepLeftMarginAndCenterVerticallyAsContentChanges(int width, int height, int top)
    {
        var point = OverlayWindow.Position(new(), new(width, height), new(1920, 1080));
        Assert.Equal(50, point.X);
        Assert.Equal(top, point.Y);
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
    public void MuteDuringActivity_ShowsRedEvenWhenPropertiesReportSilence()
    {
        var snapshot = new ChannelSnapshot(1, true, Idle.Id, [], [Idle]);
        var active = ChannelReducer.Apply(snapshot, new TalkStatusChangedEvent(1, Idle.Id, 1, false));
        var properties = new ClientProperties(Idle.Nickname, "", true, true, false, false, false, false, false, false);
        var muted = ChannelReducer.Apply(active, new ClientPropertiesUpdatedEvent(1, Idle.Id, properties));
        RowVisual[] rows = [new(active.Self!, 1)];
        Assert.True(rows[0].Update(muted.Self!, .35, 1000, isSelf: true));

        using var renderer = new Renderer();
        renderer.Layout(rows, new OverlayOptions(), 144);
        Assert.Contains(renderer.Compose(rows, 1000).ToArray(),
            pixel => (pixel & 0xff0000) != 0 && (pixel & 0xffff) == 0);
        Assert.False(rows[0].Client.Talking);
        Assert.False(rows[0].Client.MutedSpeech);
        Assert.True(rows[0].Animating(1599));
        Assert.True(rows[0].ExpireWarning(1600));
        Assert.False(rows[0].Animating(1600));
        renderer.Layout(rows, new OverlayOptions(), 144);
        Assert.DoesNotContain(renderer.Compose(rows, 1600).ToArray(),
            pixel => (pixel & 0xff0000) != 0 && (pixel & 0xffff) == 0);
    }

    [Fact]
    public void MuteThenImmediateStop_KeepsWarningWithoutExtendingItOnDuplicates()
    {
        var row = new RowVisual(Idle with { Talking = true }, 1);
        var muted = Idle with { InputMuted = true };
        row.Update(muted with { MutedSpeech = true }, .35, 1000, isSelf: true);
        row.Update(muted, .35, 1000, isSelf: true);
        row.Update(muted, .35, 1500, isSelf: true);
        Assert.False(row.ExpireWarning(1599));
        Assert.True(row.ShowWarning);
        Assert.True(row.ExpireWarning(1600));
        Assert.False(row.ShowWarning);
    }

    [Fact]
    public void OngoingMutedSpeech_OutlastsMinimumWarningAndStopsOnSilence()
    {
        var row = new RowVisual(Idle with { Talking = true }, 1);
        var muted = Idle with { InputMuted = true };
        row.Update(muted with { MutedSpeech = true }, .35, 1000, isSelf: true);
        Assert.False(row.Animating(1200));
        Assert.True(row.ShowWarning);
        Assert.True(row.Update(muted, .35, 2000, isSelf: true));
        Assert.False(row.ShowWarning);
    }

    [Fact]
    public void MuteWarning_OnlyForActiveSelfAndClearedOnUnmuteOrMove()
    {
        var active = Idle with { Talking = true };
        var muted = Idle with { InputMuted = true };
        var other = new RowVisual(active, 1);
        other.Update(muted, .35, 1000, isSelf: false);
        Assert.False(other.ShowWarning);
        var self = new RowVisual(Idle, .35);
        self.Update(muted, .35, 1000, isSelf: true);
        Assert.False(self.ShowWarning);
        foreach (var next in new[] { Idle, muted with { ChannelId = 2 } })
        {
            var row = new RowVisual(active, 1);
            row.Update(muted, .35, 1000, isSelf: true);
            Assert.True(row.ShowWarning);
            row.Update(next, .35, 1010, isSelf: true);
            Assert.False(row.ShowWarning);
        }
    }

    [Fact]
    public void MutedSpeech_OnlyRecolorsOwnIconAndRestoresItAfterSilence()
    {
        using var renderer = new Renderer();
        var options = new OverlayOptions { Background = "#80000000" };
        var metrics = Metrics.Scale(options, 96);
        var muted = Idle with { InputMuted = true };
        RowVisual[] rows = [new(muted, .35), new(muted with { Id = 8 }, .35)];
        renderer.Layout(rows, options, 96);
        var normal = renderer.Compose(rows, 0).ToArray();
        Assert.True(rows[0].Update(muted with { MutedSpeech = true }, .35, 1));
        renderer.Layout(rows, options, 96);
        var warning = renderer.Compose(rows, 1);
        int width = normal.Length / (2 * (metrics.Height + metrics.Gap));
        int changed = 0;
        for (int i = 0; i < normal.Length; i++)
        {
            if (normal[i] == warning[i]) continue;
            Assert.True(i / width < metrics.Height);
            Assert.InRange(i % width, width - metrics.Padding - metrics.Font, width - metrics.Padding - 1);
            Assert.Equal(0u, warning[i] & 0xffff);
            Assert.True((warning[i] & 0xff0000) > 0);
            changed++;
        }
        Assert.True(changed > 0);
        Assert.True(rows[0].Update(muted, .35, 2));
        renderer.Layout(rows, options, 96);
        Assert.Equal(normal, renderer.Compose(rows, 2).ToArray());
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
