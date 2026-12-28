using OverlayForTS6.Core.TeamSpeak;

namespace OverlayForTS6.Core.State;

public sealed record ChannelClient(int Id, int ChannelId, string Nickname, bool InputMuted, bool Talking)
{
    public bool MutedSpeech { get; init; }
}

/// <summary>
/// Иммутабельный снимок того, что показывает оверлей (ARCHITECTURE §4). Все клиенты соединения
/// хранятся в порядке клиента; текущий канал — канал своего clid.
/// </summary>
public sealed record ChannelSnapshot(
    int ConnectionId,
    bool Connected,
    int SelfClientId,
    IReadOnlyList<TeamSpeakChannel> Channels,
    IReadOnlyList<ChannelClient> Clients)
{
    public static ChannelSnapshot Empty { get; } = new(0, false, 0, [], []);

    public ChannelClient? Self => Connected ? Clients.FirstOrDefault(client => client.Id == SelfClientId) : null;

    public int CurrentChannelId => Self?.ChannelId ?? 0;

    public bool InChannel => CurrentChannelId != 0;

    public TeamSpeakChannel? CurrentChannel => InChannel
        ? Channels.FirstOrDefault(channel => channel.Id == CurrentChannelId)
        : null;

    public string CurrentChannelName => CurrentChannel?.Name ?? (InChannel ? $"channel {CurrentChannelId}" : "");

    public IReadOnlyList<ChannelClient> CurrentChannelClients
    {
        get
        {
            var channelId = CurrentChannelId;
            return channelId == 0 ? [] : Clients.Where(client => client.ChannelId == channelId).ToList();
        }
    }
}
