using System.Text.Json;

namespace OverlayForTS6.FakeServer;

/// <summary>Кадры фейкового сервера: та же форма JSON, что ждём от TS6 (ARCHITECTURE §2.1).</summary>
public static class FakeTs6Frames
{
    public const string ApiKey = "fake-api-key";

    public static string AuthFrame(int clientCount) => JsonSerializer.Serialize(new
    {
        type = "auth",
        payload = new
        {
            apiKey = ApiKey,
            connections = new[]
            {
                new
                {
                    id = 1,
                    clientId = 1,
                    channelInfos = new
                    {
                        rootChannels = new[]
                        {
                            new { id = 1, parentId = 0, order = 0, properties = new { name = "General" } },
                        },
                        subChannels = new Dictionary<string, object[]>
                        {
                            ["1"] = [new { id = 2, parentId = "1", order = "0", properties = new { name = "Gaming" } }],
                        },
                    },
                    clientInfos = Clients(clientCount),
                    properties = new { },
                },
            },
        },
    });

    public static string Talk(int clientId, int status) => JsonSerializer.Serialize(new
    {
        type = "talkStatusChanged",
        payload = new { connectionId = 1, clientId, status, isWhisper = false },
    });

    public static string ClientUpdated(int clientId, string nickname, bool inputMuted) => JsonSerializer.Serialize(new
    {
        type = "clientPropertiesUpdated",
        payload = new
        {
            connectionId = 1,
            clientId,
            properties = new
            {
                nickname,
                uniqueIdentifier = $"uid-{clientId}",
                inputMuted,
                inputHardware = true,
                inputDeactivated = false,
                outputMuted = false,
                outputOnlyMuted = false,
                isMuted = false,
                away = false,
                flagTalking = false,
            },
        },
    });

    public static string ClientMoved(int clientId, int oldChannelId, int newChannelId) => JsonSerializer.Serialize(new
    {
        type = "clientMoved",
        payload = new
        {
            connectionId = 1,
            clientId,
            oldChannelId,
            newChannelId,
            properties = newChannelId == 0
                ? null
                : (object)new
                {
                    nickname = $"Player {clientId:00}",
                    uniqueIdentifier = $"uid-{clientId}",
                    inputMuted = false,
                    inputHardware = true,
                    inputDeactivated = false,
                    outputMuted = false,
                    outputOnlyMuted = false,
                    isMuted = false,
                    away = false,
                    flagTalking = false,
                },
        },
    });

    private static List<object> Clients(int clientCount)
    {
        var clients = new List<object>(clientCount);
        for (var i = 1; i <= clientCount; i++)
        {
            clients.Add(new
            {
                id = i,
                channelId = 1,
                properties = new
                {
                    nickname = $"Player {i:00}",
                    uniqueIdentifier = $"uid-{i}",
                    inputMuted = i == 2,
                    inputHardware = true,
                    inputDeactivated = false,
                    outputMuted = false,
                    outputOnlyMuted = false,
                    isMuted = false,
                    away = false,
                    flagTalking = i == 3,
                },
            });
        }

        return clients;
    }
}
