using OverlayForTS6.Core.State;
using OverlayForTS6.Core.TeamSpeak;
using OverlayForTS6.Core.Tests.Infrastructure;

namespace OverlayForTS6.Core.Tests.State;

/// <summary>
/// Контракт alpha-API: реальные по форме кадры из Fixtures → парсер → reducer → снимок.
/// Это главный щит от изменения полей у TS6 (ARCHITECTURE §12).
/// </summary>
public sealed class GoldenFixtureTests
{
    [Fact]
    public void AuthFixture_BuildsSnapshotWithChannelsAndSelf()
    {
        var auth = Fixture.Auth();

        Assert.Equal("fixture-api-key", auth.ApiKey);
        Assert.Equal(2, auth.Connections.Count);

        var connection = auth.Connections[0];
        Assert.Equal(7, connection.Id);
        Assert.Equal(42, connection.ClientId);
        Assert.Equal(3, connection.Channels.Count);
        Assert.Equal("Lobby", connection.Channels[0].Name);
        Assert.Equal(102, connection.Channels[1].Id);
        Assert.Equal("Squad A", connection.Channels[2].Name);

        Assert.Equal([42, 7, 8, 9], connection.Clients.Select(client => client.Id));
        Assert.Equal("Ilya", connection.Clients[0].Properties.Nickname);
        Assert.True(connection.Clients[2].Properties.InputMuted);
        Assert.True(connection.Clients[2].Properties.FlagTalking);

        var snapshot = ChannelReducer.FromAuth(auth);
        Assert.Equal(7, snapshot.ConnectionId);
        Assert.Equal(42, snapshot.SelfClientId);
        Assert.True(snapshot.Connected);
        Assert.Equal(102, snapshot.CurrentChannelId);
        Assert.Equal("Gaming", snapshot.CurrentChannelName);
        Assert.Equal([42, 7], snapshot.CurrentChannelClients.Select(client => client.Id));
        Assert.Equal([42, 7, 8, 9], snapshot.Clients.Select(client => client.Id));

        // Выключенный микрофон гасит flagTalking; flagTalking у немого — страховка снимка.
        Assert.False(snapshot.Clients.Single(client => client.Id == 8).Talking);
        Assert.True(snapshot.Clients.Single(client => client.Id == 9).Talking);
        Assert.False(snapshot.Clients.Single(client => client.Id == 7).Talking);
    }

    [Fact]
    public void TalkStatusFixture_MarksClientTalking()
    {
        var evt = Assert.IsType<TalkStatusChangedEvent>(Fixture.Parse("talk-status-changed.json"));
        Assert.Equal(7, evt.ConnectionId);
        Assert.Equal(7, evt.ClientId);
        Assert.True(evt.Talking);
        Assert.False(evt.IsWhisper);

        var snapshot = ChannelReducer.Apply(ChannelReducer.FromAuth(Fixture.Auth()), evt);

        Assert.True(snapshot.Clients.Single(client => client.Id == 7).Talking);
    }

    [Fact]
    public void ClientPropertiesFixture_ReplacesWholeObject()
    {
        var talking = ChannelReducer.Apply(
            ChannelReducer.FromAuth(Fixture.Auth()),
            Fixture.Parse("talk-status-changed.json"));
        Assert.True(talking.Clients.Single(client => client.Id == 7).Talking);

        var evt = Assert.IsType<ClientPropertiesUpdatedEvent>(Fixture.Parse("client-properties-updated.json"));
        Assert.Equal("Alice (AFK)", evt.Properties.Nickname);
        Assert.True(evt.Properties.InputMuted);
        Assert.True(evt.Properties.Away);
        Assert.True(evt.Properties.OutputMuted);
        Assert.False(evt.Properties.FlagTalking);

        var snapshot = ChannelReducer.Apply(talking, evt);
        var alice = snapshot.Clients.Single(client => client.Id == 7);
        Assert.Equal("Alice (AFK)", alice.Nickname);
        Assert.True(alice.InputMuted);
        Assert.False(alice.Talking);
    }

    [Fact]
    public void ClientMovedFixture_MovesClientOutOfCurrentChannel()
    {
        var evt = Assert.IsType<ClientMovedEvent>(Fixture.Parse("client-moved.json"));
        Assert.Equal(102, evt.OldChannelId);
        Assert.Equal(103, evt.NewChannelId);

        var snapshot = ChannelReducer.Apply(ChannelReducer.FromAuth(Fixture.Auth()), evt);

        Assert.Equal(103, snapshot.Clients.Single(client => client.Id == 7).ChannelId);
        Assert.Equal([42], snapshot.CurrentChannelClients.Select(client => client.Id));
    }

    [Fact]
    public void ClientSelfPropertyFixture_UpdatesOwnMicrophone()
    {
        var evt = Assert.IsType<ClientSelfPropertyUpdatedEvent>(
            Fixture.Parse("client-self-property-updated.json"));
        Assert.Equal("inputMuted", evt.Flag);
        Assert.True(evt.NewValue);

        var snapshot = ChannelReducer.Apply(ChannelReducer.FromAuth(Fixture.Auth()), evt);

        Assert.True(snapshot.Clients.Single(client => client.Id == 42).InputMuted);
    }

    [Fact]
    public void ChannelsFixture_ReplacesChannelList()
    {
        var evt = Assert.IsType<ChannelsReceivedEvent>(Fixture.Parse("channels.json"));
        Assert.Equal(2, evt.Channels.Count);

        var snapshot = ChannelReducer.Apply(ChannelReducer.FromAuth(Fixture.Auth()), evt);

        Assert.Equal(2, snapshot.Channels.Count);
        Assert.Equal("Gaming (new)", snapshot.CurrentChannelName);
        Assert.Equal(4, snapshot.Clients.Count);
    }

    [Fact]
    public void ChannelCreatedFixture_AddsNumberAndStringIds()
    {
        var evt = Assert.IsType<ChannelCreatedEvent>(Fixture.Parse("channel-created.json"));
        Assert.Equal(104, evt.Channel.Id);
        Assert.Equal(102, evt.Channel.ParentId);
        Assert.Equal(2, evt.Channel.Order);
        Assert.Equal("Squad B", evt.Channel.Name);

        var snapshot = ChannelReducer.Apply(ChannelReducer.FromAuth(Fixture.Auth()), evt);

        Assert.Equal(4, snapshot.Channels.Count);
        Assert.Contains(snapshot.Channels, channel => channel.Id == 104 && channel.Name == "Squad B");
    }

    [Fact]
    public void ConnectStatusFixture_ConnectsKnownConnection()
    {
        var evt = Assert.IsType<ConnectStatusChangedEvent>(Fixture.Parse("connect-status-changed.json"));
        Assert.True(evt.Connected);
        Assert.Equal(42, evt.ClientId);

        var snapshot = ChannelReducer.Apply(ChannelSnapshot.Empty, evt);

        Assert.Equal(7, snapshot.ConnectionId);
        Assert.True(snapshot.Connected);
        Assert.Equal(42, snapshot.SelfClientId);
    }

    [Fact]
    public void ConnectStatusFixture_DisconnectClearsSnapshot()
    {
        var evt = Assert.IsType<ConnectStatusChangedEvent>(Fixture.Parse("connect-status-disconnected.json"));
        Assert.True(evt.Disconnected);

        var snapshot = ChannelReducer.Apply(ChannelReducer.FromAuth(Fixture.Auth()), evt);

        Assert.False(snapshot.InChannel);
        Assert.Empty(snapshot.Clients);
    }

    [Fact]
    public void UnknownEvent_IsIgnoredWithDebugLog()
    {
        var log = new RecordingLog();
        var (type, payload) = Fixture.Load("unknown-event.json");

        var parsed = TeamSpeakEventParser.TryParse(type, payload, log, out var evt);

        Assert.False(parsed);
        Assert.Null(evt);
        Assert.Contains("unknown type", log.Text);
        Assert.Contains(log.Entries, entry => entry.Level == OverlayForTS6.Core.Logging.LogLevel.Debug);
    }

    [Fact]
    public void BrokenPayload_IsLoggedAndIgnored()
    {
        var log = new RecordingLog();

        var parsed = TeamSpeakEventParser.TryParse("talkStatusChanged", "{ \"connectionId\":", log, out var evt);

        Assert.False(parsed);
        Assert.Null(evt);
        Assert.Contains("bad event talkStatusChanged", log.Text);
    }

    [Fact]
    public void ClientPropertiesUpdated_WithoutProperties_IsIgnored()
    {
        var log = new RecordingLog();

        var parsed = TeamSpeakEventParser.TryParse(
            "clientPropertiesUpdated", """{ "connectionId": 7, "clientId": 7 }""", log, out var evt);

        Assert.False(parsed);
        Assert.Null(evt);
        Assert.Contains("properties missing", log.Text);
    }

    [Fact]
    public void EventFromAnotherConnection_IsIgnored()
    {
        var snapshot = ChannelReducer.FromAuth(Fixture.Auth());

        var next = ChannelReducer.Apply(snapshot, new TalkStatusChangedEvent(999, 7, 1, false));

        Assert.Same(snapshot, next);
    }

    /// <summary>Реальный TS6 присылает id каналов/клиентов строками — проверяем оба варианта.</summary>
    [Fact]
    public void AuthPayloadWithStringIds_IsAccepted()
    {
        const string payload = """
            {
              "apiKey": "string-ids-key",
              "connections": [
                {
                  "id": "7",
                  "clientId": "42",
                  "channelInfos": {
                    "rootChannels": [
                      { "id": "101", "parentId": "0", "order": "0", "properties": { "name": "Lobby" } }
                    ],
                    "subChannels": {}
                  },
                  "clientInfos": [
                    {
                      "id": "42",
                      "channelId": "101",
                      "properties": { "nickname": "Me", "inputMuted": false, "flagTalking": false }
                    }
                  ]
                }
              ]
            }
            """;

        var auth = AuthSnapshot.FromJson(payload);
        var connection = Assert.Single(auth.Connections);
        Assert.Equal(7, connection.Id);
        Assert.Equal(42, connection.ClientId);
        Assert.Equal(101, connection.Channels[0].Id);
        Assert.Equal(42, connection.Clients[0].Id);
        Assert.Equal(101, connection.Clients[0].ChannelId);

        var snapshot = ChannelReducer.FromAuth(auth);
        Assert.True(snapshot.InChannel);
        Assert.Equal("Lobby", snapshot.CurrentChannelName);
    }

    [Fact]
    public void EventWithStringIdsAndStatus_IsParsed()
    {
        const string payload = """
            { "connectionId": "7", "clientId": "42", "status": "1", "isWhisper": false }
            """;

        var parsed = TeamSpeakEventParser.TryParse("talkStatusChanged", payload, new RecordingLog(), out var evt);

        Assert.True(parsed);
        var talk = Assert.IsType<TalkStatusChangedEvent>(evt);
        Assert.Equal(7, talk.ConnectionId);
        Assert.Equal(42, talk.ClientId);
        Assert.True(talk.Talking);
    }
}
