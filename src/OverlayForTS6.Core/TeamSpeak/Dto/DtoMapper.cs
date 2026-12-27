using System.Globalization;
using System.Text.Json;

namespace OverlayForTS6.Core.TeamSpeak.Dto;

/// <summary>Преобразование DTO alpha-API в доменные записи. Неизвестные поля отбрасываются.</summary>
internal static class DtoMapper
{
    public static ClientProperties ToDomain(ClientPropertiesDto? dto) => new(
        Nickname: dto?.Nickname ?? "",
        UniqueIdentifier: dto?.UniqueIdentifier ?? "",
        InputMuted: dto?.InputMuted ?? false,
        InputHardware: dto?.InputHardware ?? false,
        InputDeactivated: dto?.InputDeactivated ?? false,
        OutputMuted: dto?.OutputMuted ?? false,
        OutputOnlyMuted: dto?.OutputOnlyMuted ?? false,
        IsMuted: dto?.IsMuted ?? false,
        Away: dto?.Away ?? false,
        FlagTalking: dto?.FlagTalking);

    public static IReadOnlyList<TeamSpeakChannel> ToChannels(ChannelInfosDto? infos)
    {
        var channels = new List<TeamSpeakChannel>();
        if (infos?.RootChannels is { } roots)
        {
            channels.AddRange(roots.Select(ToChannel));
        }

        if (infos?.SubChannels is { } subs)
        {
            foreach (var group in subs.Values)
            {
                if (group is not null)
                {
                    channels.AddRange(group.Select(ToChannel));
                }
            }
        }

        return channels;
    }

    public static TeamSpeakChannel ToChannel(ChannelDto dto)
    {
        var order = JsonInt(dto.Properties?.Order);
        if (order == 0)
        {
            order = JsonInt(dto.Order);
        }

        return new TeamSpeakChannel(JsonInt(dto.Id), JsonInt(dto.ParentId), order, dto.Properties?.Name ?? "");
    }

    public static TeamSpeakChannel ToChannel(ChannelCreatedDto dto) => new(
        Id: JsonInt(dto.ChannelId),
        ParentId: JsonInt(dto.ParentId),
        Order: JsonInt(dto.Properties?.Order),
        Name: dto.Properties?.Name ?? "");

    /// <summary>TS6 присылает id каналов и порядок то числом, то строкой — принимаем оба варианта.</summary>
    public static int JsonInt(JsonElement? element)
    {
        return element?.ValueKind switch
        {
            JsonValueKind.Number when element.Value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(element.Value.GetString(), CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => 0,
        };
    }

    /// <summary>
    /// Живой TS6 присылает clientSelfPropertyUpdated.newValue то bool, то строкой/числом
    /// (проверено на live-логе M3). Принимаем все варианты, мусор считаем false.
    /// </summary>
    public static bool JsonBool(JsonElement? element)
    {
        return element?.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when element.Value.TryGetInt32(out var number) => number != 0,
            JsonValueKind.Number => element.Value.GetDouble() != 0,
            JsonValueKind.String => ParseBoolString(element.Value.GetString()),
            _ => false,
        };
    }

    private static bool ParseBoolString(string? value)
    {
        if (bool.TryParse(value, out var parsed))
        {
            return parsed;
        }

        return int.TryParse(value, CultureInfo.InvariantCulture, out var number) && number != 0;
    }
}
