using OverlayForTS6.Core.TeamSpeak;

namespace OverlayForTS6.Core.State;

/// <summary>
/// Чистое правило «событие + снимок → новый снимок» (ARCHITECTURE §4, §5). Неизвестные клиенты
/// и события чужого соединения игнорируются; неизвестные события не роняют цикл.
/// </summary>
public static class ChannelReducer
{
    public static ChannelSnapshot FromAuth(AuthSnapshot auth)
    {
        // v1 показывает одно соединение; при нескольких вкладках берём первое живое.
        var connection = auth.Connections.FirstOrDefault(candidate => candidate.Clients.Count > 0)
                         ?? auth.Connections.FirstOrDefault();
        if (connection is null)
        {
            return ChannelSnapshot.Empty;
        }

        var clients = connection.Clients
            .Select(client => new ChannelClient(
                client.Id,
                client.ChannelId,
                client.Properties.Nickname,
                client.Properties.InputMuted,
                Talking(client.Properties.FlagTalking ?? false, client.Properties.InputMuted)))
            .ToList();

        var self = clients.FirstOrDefault(client => client.Id == connection.ClientId);
        return new ChannelSnapshot(
            connection.Id,
            self is not null,
            connection.ClientId,
            connection.Channels,
            clients);
    }

    public static ChannelSnapshot Apply(ChannelSnapshot snapshot, TeamSpeakEvent evt)
    {
        if (snapshot.ConnectionId != 0 && evt.ConnectionId != snapshot.ConnectionId)
        {
            return snapshot;
        }

        // auth мог прийти без соединений (клиент не на сервере); первое событие задаёт соединение.
        if (snapshot.ConnectionId == 0)
        {
            if (evt is ConnectStatusChangedEvent { Disconnected: true })
            {
                return snapshot;
            }

            snapshot = snapshot with { ConnectionId = evt.ConnectionId };
        }

        return evt switch
        {
            TalkStatusChangedEvent talk => OnTalk(snapshot, talk),
            ClientPropertiesUpdatedEvent updated => OnPropertiesUpdated(snapshot, updated),
            ClientMovedEvent moved => OnMoved(snapshot, moved),
            ClientSelfPropertyUpdatedEvent self => OnSelfPropertyUpdated(snapshot, self),
            ConnectStatusChangedEvent status => OnConnectStatus(snapshot, status),
            ChannelsReceivedEvent channels => snapshot with { Channels = channels.Channels },
            ChannelCreatedEvent created => OnChannelCreated(snapshot, created),
            _ => snapshot,
        };
    }

    private static ChannelSnapshot OnTalk(ChannelSnapshot snapshot, TalkStatusChangedEvent evt)
    {
        var index = IndexOf(snapshot.Clients, evt.ClientId);
        if (index < 0)
        {
            return snapshot;
        }

        var client = snapshot.Clients[index];
        var talking = Talking(evt.Talking, client.InputMuted);
        if (client.Talking == talking)
        {
            return snapshot;
        }

        var clients = snapshot.Clients.ToList();
        clients[index] = client with { Talking = talking };
        return snapshot with { Clients = clients };
    }

    private static ChannelSnapshot OnPropertiesUpdated(ChannelSnapshot snapshot, ClientPropertiesUpdatedEvent evt)
    {
        var index = IndexOf(snapshot.Clients, evt.ClientId);
        if (index < 0)
        {
            return snapshot;
        }

        var clients = snapshot.Clients.ToList();
        var previous = clients[index];
        var properties = evt.Properties;

        // clientPropertiesUpdated присылает объект целиком — заменяем, не мержим по полям.
        clients[index] = previous with
        {
            Nickname = properties.Nickname,
            InputMuted = properties.InputMuted,
            Talking = Talking(properties.FlagTalking ?? previous.Talking, properties.InputMuted),
        };

        return snapshot with { Clients = clients };
    }

    private static ChannelSnapshot OnMoved(ChannelSnapshot snapshot, ClientMovedEvent evt)
    {
        var clients = snapshot.Clients.ToList();
        var index = IndexOf(clients, evt.ClientId);

        if (evt.NewChannelId == 0)
        {
            if (index >= 0)
            {
                clients.RemoveAt(index);
            }

            return index >= 0 ? snapshot with { Clients = clients } : snapshot;
        }

        if (index >= 0)
        {
            var previous = clients[index];
            var inputMuted = evt.Properties?.InputMuted ?? previous.InputMuted;
            clients[index] = previous with
            {
                ChannelId = evt.NewChannelId,
                Nickname = evt.Properties?.Nickname ?? previous.Nickname,
                InputMuted = inputMuted,
                Talking = Talking(evt.Properties?.FlagTalking ?? previous.Talking, inputMuted),
            };
        }
        else
        {
            var inputMuted = evt.Properties?.InputMuted ?? false;
            clients.Add(new ChannelClient(
                evt.ClientId,
                evt.NewChannelId,
                evt.Properties?.Nickname ?? "",
                inputMuted,
                Talking(evt.Properties?.FlagTalking ?? false, inputMuted)));
        }

        return snapshot with { Clients = clients };
    }

    private static ChannelSnapshot OnSelfPropertyUpdated(
        ChannelSnapshot snapshot,
        ClientSelfPropertyUpdatedEvent evt)
    {
        if (!string.Equals(evt.Flag, "inputMuted", StringComparison.OrdinalIgnoreCase))
        {
            return snapshot;
        }

        var index = IndexOf(snapshot.Clients, snapshot.SelfClientId);
        if (index < 0)
        {
            return snapshot;
        }

        var clients = snapshot.Clients.ToList();
        clients[index] = clients[index] with
        {
            InputMuted = evt.NewValue,
            Talking = evt.NewValue ? false : clients[index].Talking,
        };
        return snapshot with { Clients = clients };
    }

    private static ChannelSnapshot OnConnectStatus(ChannelSnapshot snapshot, ConnectStatusChangedEvent evt)
    {
        if (evt.Disconnected)
        {
            return ChannelSnapshot.Empty;
        }

        if (evt.Connected)
        {
            return snapshot with
            {
                Connected = true,
                SelfClientId = evt.ClientId ?? snapshot.SelfClientId,
            };
        }

        // 1..3 — шаги подключения: старые данные показывать нельзя.
        return snapshot with { Connected = false };
    }

    private static ChannelSnapshot OnChannelCreated(ChannelSnapshot snapshot, ChannelCreatedEvent evt)
    {
        var channels = snapshot.Channels.Where(channel => channel.Id != evt.Channel.Id).ToList();
        channels.Add(evt.Channel);
        return snapshot with { Channels = channels };
    }

    private static int IndexOf(IReadOnlyList<ChannelClient> clients, int id)
    {
        for (var i = 0; i < clients.Count; i++)
        {
            if (clients[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Выключенный микрофон важнее talkStatus: TS6 продолжает слать status=1, пока клиент
    /// нажимает кнопку передачи, даже если вход замьючен. Подсвечивать такого человека нельзя.
    /// </summary>
    private static bool Talking(bool talking, bool inputMuted) => talking && !inputMuted;
}
