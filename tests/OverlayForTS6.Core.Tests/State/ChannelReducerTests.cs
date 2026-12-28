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

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void TalkStatus_WhenSelfMuted_ChangesOnlyMicrophoneUntilSilence(int status)
    {
        var snapshot = ChannelReducer.Apply(
            Snapshot(),
            new ClientSelfPropertyUpdatedEvent(7, "inputMuted", NewValue: true, OldValue: false));

        var next = ChannelReducer.Apply(snapshot, new TalkStatusChangedEvent(7, 42, status, false));

        Assert.False(snapshot.Self!.MutedSpeech);
        Assert.True(next.Self!.MutedSpeech);
        Assert.True(next.Self.InputMuted);
        Assert.False(next.Self.Talking);
        Assert.Same(next, ChannelReducer.Apply(next, new TalkStatusChangedEvent(7, 42, status, false)));
        var stopped = ChannelReducer.Apply(next, new TalkStatusChangedEvent(7, 42, 0, false));
        Assert.False(stopped.Self!.MutedSpeech);
        Assert.True(stopped.Self.InputMuted);
    }

    [Fact]
    public void SameMutedSpeaker_WarnsOnlyOnOwnClientAndNeverDisplacesAnotherRow()
    {
        var properties = new ClientProperties("Me", "", true, true, false, false, false, false, false, null);
        var muted = ChannelReducer.Apply(Snapshot(), new ClientPropertiesUpdatedEvent(7, 42, properties));
        var talk = new TalkStatusChangedEvent(7, 42, 1, false);
        var local = ChannelReducer.Apply(muted, talk);
        var remote = ChannelReducer.Apply(muted with { SelfClientId = 7 }, talk);
        Assert.True(local.Self!.MutedSpeech);
        Assert.False(remote.Clients.Single(c => c.Id == 42).MutedSpeech);
        var other = local.Clients.Single(c => c.Id == 7);
        Assert.Equal(other, Assert.Single(RowSelector.Select([other, local.Self], 1)));
        var stopped = ChannelReducer.Apply(local, new ClientPropertiesUpdatedEvent(7, 42, properties with { FlagTalking = false }));
        Assert.False(stopped.Self!.MutedSpeech);
    }

    [Fact]
    public void ToggleMuteDuringSpeech_SwitchesBetweenAudibleAndMutedSpeech()
    {
        var talking = ChannelReducer.Apply(Snapshot(), new TalkStatusChangedEvent(7, 42, 1, false));
        var muted = ChannelReducer.Apply(talking, new ClientSelfPropertyUpdatedEvent(7, "inputMuted", true, false));
        Assert.True(muted.Self!.MutedSpeech);
        Assert.False(muted.Self.Talking);
        var audible = ChannelReducer.Apply(muted, new ClientSelfPropertyUpdatedEvent(7, "inputMuted", false, true));
        Assert.False(audible.Self!.MutedSpeech);
        Assert.True(audible.Self.Talking);
    }

    [Fact]
    public void MutedSpeech_DoesNotSurviveMoveReentryOrReconnect()
    {
        var muted = ChannelReducer.Apply(Snapshot(), new ClientSelfPropertyUpdatedEvent(7, "inputMuted", true, false));
        var active = ChannelReducer.Apply(muted, new TalkStatusChangedEvent(7, 42, 1, false));
        Assert.True(active.Self!.MutedSpeech);
        var channel = active.CurrentChannelId;
        var moved = ChannelReducer.Apply(active, new ClientMovedEvent(7, 42, channel, channel + 1, null));
        Assert.False(moved.Self!.MutedSpeech);
        var left = ChannelReducer.Apply(active, new ClientMovedEvent(7, 42, channel, 0, null));
        var back = ChannelReducer.Apply(left, new ClientMovedEvent(7, 42, 0, channel, null));
        Assert.False(back.Self!.MutedSpeech);
        var connecting = ChannelReducer.Apply(active, new ConnectStatusChangedEvent(7, 2, 0, 42));
        var connected = ChannelReducer.Apply(connecting, new ConnectStatusChangedEvent(7, 4, 0, 42));
        Assert.False(connected.Self!.MutedSpeech);
        Assert.Same(ChannelSnapshot.Empty, ChannelReducer.Apply(active, new ConnectStatusChangedEvent(7, 0, 0, 42)));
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
        Assert.False(next.Clients.Single(client => client.Id == 7).MutedSpeech);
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
