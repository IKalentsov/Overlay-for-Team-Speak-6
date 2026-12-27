namespace OverlayForTS6.Core.TeamSpeak;

/// <summary>
/// Типизированное событие Remote Apps (ARCHITECTURE §2.1). Сырой payload сюда не попадает:
/// разбор и игнор неизвестных типов/полей — в <see cref="TeamSpeakEventParser"/>.
/// </summary>
public abstract record TeamSpeakEvent(int ConnectionId);

public sealed record TalkStatusChangedEvent(int ConnectionId, int ClientId, int Status, bool IsWhisper)
    : TeamSpeakEvent(ConnectionId)
{
    public bool Talking => Status != 0;
}

public sealed record ClientPropertiesUpdatedEvent(int ConnectionId, int ClientId, ClientProperties Properties)
    : TeamSpeakEvent(ConnectionId);

public sealed record ClientMovedEvent(
    int ConnectionId,
    int ClientId,
    int OldChannelId,
    int NewChannelId,
    ClientProperties? Properties)
    : TeamSpeakEvent(ConnectionId);

public sealed record ClientSelfPropertyUpdatedEvent(int ConnectionId, string Flag, bool NewValue, bool OldValue)
    : TeamSpeakEvent(ConnectionId);

public sealed record ConnectStatusChangedEvent(int ConnectionId, int Status, int Error, int? ClientId)
    : TeamSpeakEvent(ConnectionId)
{
    public bool Disconnected => Status == 0;

    public bool Connected => Status == 4;
}

public sealed record ChannelsReceivedEvent(int ConnectionId, IReadOnlyList<TeamSpeakChannel> Channels)
    : TeamSpeakEvent(ConnectionId);

public sealed record ChannelCreatedEvent(int ConnectionId, TeamSpeakChannel Channel)
    : TeamSpeakEvent(ConnectionId);
