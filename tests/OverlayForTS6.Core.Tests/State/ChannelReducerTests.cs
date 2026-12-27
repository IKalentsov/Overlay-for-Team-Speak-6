using OverlayForTS6.Core.State;
using OverlayForTS6.Core.TeamSpeak;
using OverlayForTS6.Core.Tests.Infrastructure;

namespace OverlayForTS6.Core.Tests.State;

public sealed class ChannelReducerTests
{
    private static ChannelSnapshot Snapshot() => ChannelReducer.FromAuth(Fixture.Auth());

    [Fact]
    public void RepeatedTalkStatus_DoesNotPublishAnotherSnapshot()
    {
        var talk = new TalkStatusChangedEvent(7, 42, 1, false);
        var snapshot = ChannelReducer.Apply(Snapshot(), talk);

        Assert.Same(snapshot, ChannelReducer.Apply(snapshot, talk));
    }

    [Fact]
    public void Moved_NewClient_IsAppendedToTheEnd()
    {
        var properties = new ClientProperties(
            "Dave", "uid-dave-50", InputMuted: true, InputHardware: true, InputDeactivated: false,
            OutputMuted: false, OutputOnlyMuted: false, IsMuted: false, Away: false, FlagTalking: false);

        var snapshot = ChannelReducer.Apply(
            Snapshot(),
            new ClientMovedEvent(7, 50, 0, 102, properties));

        Assert.Equal([42, 7, 8, 9, 50], snapshot.Clients.Select(client => client.Id));
        var dave = snapshot.Clients[^1];
        Assert.Equal("Dave", dave.Nickname);
        Assert.True(dave.InputMuted);
        Assert.Equal([42, 7, 50], snapshot.CurrentChannelClients.Select(client => client.Id));
    }

    [Fact]
    public void Moved_SelfLeavesChannel_HidesOverlay()
    {
        var snapshot = ChannelReducer.Apply(Snapshot(), new ClientMovedEvent(7, 42, 102, 0, null));

        Assert.False(snapshot.InChannel);
        Assert.Null(snapshot.Self);
    }

    [Fact]
    public void SelfProperty_UnknownFlag_DoesNotChangeSnapshot()
    {
        var snapshot = Snapshot();

        var next = ChannelReducer.Apply(snapshot, new ClientSelfPropertyUpdatedEvent(7, "outputMuted", true, false));

        Assert.Same(snapshot, next);
    }

    [Fact]
    public void TalkStatus_UnknownClient_DoesNotChangeSnapshot()
    {
        var snapshot = Snapshot();

        var next = ChannelReducer.Apply(snapshot, new TalkStatusChangedEvent(7, 12345, 1, false));

        Assert.Same(snapshot, next);
    }

    [Fact]
    public void ConnectStatus_ConnectingHidesStaleChannel()
    {
        var snapshot = ChannelReducer.Apply(Snapshot(), new ConnectStatusChangedEvent(7, 2, 0, 42));

        Assert.False(snapshot.Connected);
        Assert.False(snapshot.InChannel);
    }

    [Fact]
    public void TalkStatus_BeforeKnownClient_IsIgnored()
    {
        var empty = ChannelReducer.Apply(ChannelSnapshot.Empty, new ConnectStatusChangedEvent(7, 4, 0, 42));

        var next = ChannelReducer.Apply(empty, new TalkStatusChangedEvent(7, 42, 1, false));

        Assert.Same(empty, next);
    }

    [Fact]
    public void ChannelStore_SerialisesConcurrentUpdates()
    {
        var store = new ChannelStore();
        store.Set(Snapshot());
        var properties = new ClientProperties(
            "New", "", false, false, false, false, false, false, false, false);

        Parallel.For(0, 50, index =>
            store.Apply(new ClientMovedEvent(7, 100 + index, 0, 102, properties)));

        Assert.Equal(54, store.Current.Clients.Count);
        Assert.Equal(54, store.Current.Clients.Select(client => client.Id).Distinct().Count());
    }

    [Fact]
    public void TalkStatus_WhenSelfMuted_DoesNotHighlight()
    {
        var snapshot = ChannelReducer.Apply(
            Snapshot(),
            new ClientSelfPropertyUpdatedEvent(7, "inputMuted", NewValue: true, OldValue: false));

        var next = ChannelReducer.Apply(snapshot, new TalkStatusChangedEvent(7, 42, 1, false));

        Assert.True(next.Self!.InputMuted);
        Assert.False(next.Self.Talking);
    }

    [Fact]
    public void TalkStatus_WhenClientMuted_DoesNotHighlight()
    {
        var muted = ChannelReducer.Apply(
            Snapshot(),
            new ClientPropertiesUpdatedEvent(
                7,
                7,
                new ClientProperties(
                    "Alice", "uid-alice-7", InputMuted: true, InputHardware: true, InputDeactivated: false,
                    OutputMuted: false, OutputOnlyMuted: false, IsMuted: false, Away: false, FlagTalking: true)));

        var next = ChannelReducer.Apply(muted, new TalkStatusChangedEvent(7, 7, 1, false));

        Assert.False(next.Clients.Single(client => client.Id == 7).Talking);
    }

    [Fact]
    public void ChannelStore_UnchangedEvent_ReturnsSameSnapshot()
    {
        var store = new ChannelStore();
        var snapshot = store.Set(Snapshot());

        var next = store.Apply(new ClientSelfPropertyUpdatedEvent(7, "inputHardware", true, false));

        Assert.Same(snapshot, next);
    }
}
