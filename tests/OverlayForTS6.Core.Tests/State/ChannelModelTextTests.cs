using OverlayForTS6.Core.State;
using OverlayForTS6.Core.TeamSpeak;
using OverlayForTS6.Core.Tests.Infrastructure;

namespace OverlayForTS6.Core.Tests.State;

public sealed class ChannelModelTextTests
{
    [Fact]
    public void NoChannel_ReportsNoActiveChannel()
    {
        var lines = ChannelModelText.Describe(ChannelSnapshot.Empty, showSelf: true);

        Assert.Equal(["no active channel"], lines);
    }

    [Fact]
    public void Channel_ShowsNickSpeechAndMicrophone()
    {
        var snapshot = ChannelReducer.FromAuth(Fixture.Auth());
        snapshot = ChannelReducer.Apply(snapshot, Fixture.Parse("talk-status-changed.json"));
        snapshot = ChannelReducer.Apply(snapshot, Fixture.Parse("client-self-property-updated.json"));

        var lines = ChannelModelText.Describe(snapshot, showSelf: true);

        Assert.Equal(3, lines.Count);
        Assert.Equal("channel \"Gaming\" (id 102), self clid 42, 2 client(s)", lines[0]);
        Assert.Contains("\"Ilya\" talking=no inputMuted=yes", lines);
        Assert.Contains("\"Alice\" talking=yes inputMuted=no", lines);
    }

    [Fact]
    public void ShowSelfFalse_ExcludesOwnRow()
    {
        var lines = ChannelModelText.Describe(ChannelReducer.FromAuth(Fixture.Auth()), showSelf: false);

        Assert.Equal(2, lines.Count);
        Assert.DoesNotContain(lines, line => line.Contains("Ilya", StringComparison.Ordinal));
        Assert.Contains("\"Alice\"", lines[1]);
    }

    [Fact]
    public void MutedClient_IsMarked()
    {
        var snapshot = ChannelReducer.Apply(
            ChannelReducer.FromAuth(Fixture.Auth()),
            Fixture.Parse("client-properties-updated.json"));

        var lines = ChannelModelText.Describe(snapshot, showSelf: true);

        Assert.Contains(lines, line => line.Contains("\"Alice (AFK)\"", StringComparison.Ordinal) &&
                                       line.Contains("inputMuted=yes", StringComparison.Ordinal));
    }
}
