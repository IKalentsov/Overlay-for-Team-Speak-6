using System.Text.Json;
using OverlayForTS6.Core.Logging;
using OverlayForTS6.Core.TeamSpeak.Dto;

namespace OverlayForTS6.Core.TeamSpeak;

/// <summary>
/// Разбор кадров Remote Apps в типизированные события (ARCHITECTURE §2.1). Контракт alpha-API:
/// неизвестный type — debug-лог и игнор; неизвестные поля System.Text.Json игнорирует сам;
/// битый JSON не роняет цикл.
/// </summary>
public static class TeamSpeakEventParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static bool TryParse(string type, string payloadJson, ILog log, out TeamSpeakEvent? evt)
    {
        evt = null;
        try
        {
            switch (type)
            {
                case "talkStatusChanged":
                {
                    var dto = Deserialize<TalkStatusChangedDto>(payloadJson);
                    evt = new TalkStatusChangedEvent(
                        DtoMapper.JsonInt(dto.ConnectionId),
                        DtoMapper.JsonInt(dto.ClientId),
                        DtoMapper.JsonInt(dto.Status),
                        dto.IsWhisper);
                    return true;
                }

                case "clientPropertiesUpdated":
                {
                    var dto = Deserialize<ClientPropertiesUpdatedDto>(payloadJson);
                    if (dto.Properties is null)
                    {
                        log.Warn("bad event clientPropertiesUpdated: properties missing");
                        return false;
                    }

                    evt = new ClientPropertiesUpdatedEvent(
                        DtoMapper.JsonInt(dto.ConnectionId),
                        DtoMapper.JsonInt(dto.ClientId),
                        DtoMapper.ToDomain(dto.Properties));
                    return true;
                }

                case "clientMoved":
                {
                    var dto = Deserialize<ClientMovedDto>(payloadJson);
                    evt = new ClientMovedEvent(
                        DtoMapper.JsonInt(dto.ConnectionId),
                        DtoMapper.JsonInt(dto.ClientId),
                        DtoMapper.JsonInt(dto.OldChannelId),
                        DtoMapper.JsonInt(dto.NewChannelId),
                        dto.Properties is null ? null : DtoMapper.ToDomain(dto.Properties));
                    return true;
                }

                case "clientSelfPropertyUpdated":
                {
                    var dto = Deserialize<ClientSelfPropertyUpdatedDto>(payloadJson);
                    evt = new ClientSelfPropertyUpdatedEvent(
                        DtoMapper.JsonInt(dto.ConnectionId),
                        dto.Flag ?? "",
                        DtoMapper.JsonBool(dto.NewValue),
                        DtoMapper.JsonBool(dto.OldValue));
                    return true;
                }

                case "connectStatusChanged":
                {
                    var dto = Deserialize<ConnectStatusChangedDto>(payloadJson);
                    evt = new ConnectStatusChangedEvent(
                        DtoMapper.JsonInt(dto.ConnectionId),
                        DtoMapper.JsonInt(dto.Status),
                        DtoMapper.JsonInt(dto.Error),
                        dto.Info is null ? null : DtoMapper.JsonInt(dto.Info.ClientId));
                    return true;
                }

                case "channels":
                {
                    var dto = Deserialize<ChannelsDto>(payloadJson);
                    evt = new ChannelsReceivedEvent(
                        DtoMapper.JsonInt(dto.ConnectionId), DtoMapper.ToChannels(dto.Info));
                    return true;
                }

                case "channelCreated":
                {
                    var dto = Deserialize<ChannelCreatedDto>(payloadJson);
                    evt = new ChannelCreatedEvent(DtoMapper.JsonInt(dto.ConnectionId), DtoMapper.ToChannel(dto));
                    return true;
                }

                default:
                    log.Debug($"event {type}: unknown type, ignored");
                    return false;
            }
        }
        catch (JsonException ex)
        {
            log.Warn($"bad event {type}: {ex.Message}");
            return false;
        }
    }

    private static T Deserialize<T>(string payloadJson) =>
        JsonSerializer.Deserialize<T>(payloadJson, JsonOptions)
        ?? throw new JsonException($"empty {typeof(T).Name} payload");
}
