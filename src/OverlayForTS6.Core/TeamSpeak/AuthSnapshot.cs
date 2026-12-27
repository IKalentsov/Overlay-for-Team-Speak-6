using System.Text.Json;
using OverlayForTS6.Core.TeamSpeak.Dto;

namespace OverlayForTS6.Core.TeamSpeak;

public sealed record AuthClient(int Id, int ChannelId, ClientProperties Properties);

public sealed record ConnectionSnapshot(
    int Id,
    int ClientId,
    IReadOnlyList<TeamSpeakChannel> Channels,
    IReadOnlyList<AuthClient> Clients);

/// <summary>Снимок, который TS6 присылает в ответ на auth (ARCHITECTURE §2.1).</summary>
public sealed record AuthSnapshot(string ApiKey, IReadOnlyList<ConnectionSnapshot> Connections)
{
    public static AuthSnapshot FromJson(string payloadJson)
    {
        var dto = JsonSerializer.Deserialize<AuthPayloadDto>(payloadJson) ?? new AuthPayloadDto();
        var connections = dto.Connections?.Select(connection => new ConnectionSnapshot(
            DtoMapper.JsonInt(connection.Id),
            DtoMapper.JsonInt(connection.ClientId),
            DtoMapper.ToChannels(connection.ChannelInfos),
            connection.ClientInfos?.Select(client => new AuthClient(
                DtoMapper.JsonInt(client.Id),
                DtoMapper.JsonInt(client.ChannelId),
                DtoMapper.ToDomain(client.Properties))).ToList() ?? []))
            .ToList() ?? [];

        return new AuthSnapshot(dto.ApiKey ?? "", connections);
    }
}
