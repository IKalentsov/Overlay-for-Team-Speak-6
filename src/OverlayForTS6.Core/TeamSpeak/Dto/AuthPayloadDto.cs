using System.Text.Json;
using System.Text.Json.Serialization;

namespace OverlayForTS6.Core.TeamSpeak.Dto;

internal sealed class AuthPayloadDto
{
    [JsonPropertyName("apiKey")]
    public string? ApiKey { get; set; }

    [JsonPropertyName("connections")]
    public List<ConnectionDto>? Connections { get; set; }
}

internal sealed class ConnectionDto
{
    // TS6 отдаёт id строкой; принимаем и число, и строку через DtoMapper.JsonInt.
    [JsonPropertyName("id")]
    public JsonElement Id { get; set; }

    [JsonPropertyName("clientId")]
    public JsonElement ClientId { get; set; }

    [JsonPropertyName("channelInfos")]
    public ChannelInfosDto? ChannelInfos { get; set; }

    [JsonPropertyName("clientInfos")]
    public List<ClientInfoDto>? ClientInfos { get; set; }
}

internal sealed class ClientInfoDto
{
    [JsonPropertyName("id")]
    public JsonElement Id { get; set; }

    [JsonPropertyName("channelId")]
    public JsonElement ChannelId { get; set; }

    [JsonPropertyName("properties")]
    public ClientPropertiesDto? Properties { get; set; }
}

internal sealed class ClientPropertiesDto
{
    [JsonPropertyName("nickname")]
    public string? Nickname { get; set; }

    [JsonPropertyName("uniqueIdentifier")]
    public string? UniqueIdentifier { get; set; }

    [JsonPropertyName("inputMuted")]
    public bool InputMuted { get; set; }

    [JsonPropertyName("inputHardware")]
    public bool InputHardware { get; set; }

    [JsonPropertyName("inputDeactivated")]
    public bool InputDeactivated { get; set; }

    [JsonPropertyName("outputMuted")]
    public bool OutputMuted { get; set; }

    [JsonPropertyName("outputOnlyMuted")]
    public bool OutputOnlyMuted { get; set; }

    [JsonPropertyName("isMuted")]
    public bool IsMuted { get; set; }

    [JsonPropertyName("away")]
    public bool Away { get; set; }

    [JsonPropertyName("flagTalking")]
    public bool? FlagTalking { get; set; }
}
