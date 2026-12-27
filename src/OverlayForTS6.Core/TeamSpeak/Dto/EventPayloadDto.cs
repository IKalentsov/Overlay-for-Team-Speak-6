using System.Text.Json;
using System.Text.Json.Serialization;

namespace OverlayForTS6.Core.TeamSpeak.Dto;

internal sealed class TalkStatusChangedDto
{
    [JsonPropertyName("connectionId")]
    public JsonElement ConnectionId { get; set; }

    [JsonPropertyName("clientId")]
    public JsonElement ClientId { get; set; }

    [JsonPropertyName("status")]
    public JsonElement Status { get; set; }

    [JsonPropertyName("isWhisper")]
    public bool IsWhisper { get; set; }
}

internal sealed class ClientPropertiesUpdatedDto
{
    [JsonPropertyName("connectionId")]
    public JsonElement ConnectionId { get; set; }

    [JsonPropertyName("clientId")]
    public JsonElement ClientId { get; set; }

    [JsonPropertyName("properties")]
    public ClientPropertiesDto? Properties { get; set; }
}

internal sealed class ClientMovedDto
{
    [JsonPropertyName("connectionId")]
    public JsonElement ConnectionId { get; set; }

    [JsonPropertyName("clientId")]
    public JsonElement ClientId { get; set; }

    [JsonPropertyName("oldChannelId")]
    public JsonElement OldChannelId { get; set; }

    [JsonPropertyName("newChannelId")]
    public JsonElement NewChannelId { get; set; }

    [JsonPropertyName("properties")]
    public ClientPropertiesDto? Properties { get; set; }
}

internal sealed class ClientSelfPropertyUpdatedDto
{
    [JsonPropertyName("connectionId")]
    public JsonElement ConnectionId { get; set; }

    [JsonPropertyName("flag")]
    public string? Flag { get; set; }

    [JsonPropertyName("newValue")]
    public JsonElement NewValue { get; set; }

    [JsonPropertyName("oldValue")]
    public JsonElement OldValue { get; set; }
}

internal sealed class ConnectStatusChangedDto
{
    [JsonPropertyName("connectionId")]
    public JsonElement ConnectionId { get; set; }

    [JsonPropertyName("status")]
    public JsonElement Status { get; set; }

    [JsonPropertyName("error")]
    public JsonElement Error { get; set; }

    [JsonPropertyName("info")]
    public ConnectInfoDto? Info { get; set; }
}

internal sealed class ConnectInfoDto
{
    [JsonPropertyName("clientId")]
    public JsonElement ClientId { get; set; }
}

internal sealed class ChannelsDto
{
    [JsonPropertyName("connectionId")]
    public JsonElement ConnectionId { get; set; }

    [JsonPropertyName("info")]
    public ChannelInfosDto? Info { get; set; }
}

internal sealed class ChannelCreatedDto
{
    [JsonPropertyName("connectionId")]
    public JsonElement ConnectionId { get; set; }

    [JsonPropertyName("channelId")]
    public JsonElement ChannelId { get; set; }

    [JsonPropertyName("parentId")]
    public JsonElement ParentId { get; set; }

    [JsonPropertyName("properties")]
    public ChannelPropertiesDto? Properties { get; set; }
}

internal sealed class ChannelInfosDto
{
    [JsonPropertyName("rootChannels")]
    public List<ChannelDto>? RootChannels { get; set; }

    [JsonPropertyName("subChannels")]
    public Dictionary<string, List<ChannelDto>>? SubChannels { get; set; }
}

internal sealed class ChannelDto
{
    [JsonPropertyName("id")]
    public JsonElement Id { get; set; }

    [JsonPropertyName("parentId")]
    public JsonElement ParentId { get; set; }

    [JsonPropertyName("order")]
    public JsonElement Order { get; set; }

    [JsonPropertyName("properties")]
    public ChannelPropertiesDto? Properties { get; set; }
}

internal sealed class ChannelPropertiesDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("order")]
    public JsonElement Order { get; set; }
}
