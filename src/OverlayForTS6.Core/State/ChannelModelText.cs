namespace OverlayForTS6.Core.State;

/// <summary>
/// Текст лога модели (DoD M1): канал, ник, речь и выключенный микрофон. Отдельно от WPF,
/// чтобы формат проверялся тестом, а не глазами в окне.
/// </summary>
public static class ChannelModelText
{
    public static IReadOnlyList<string> Describe(ChannelSnapshot snapshot, bool showSelf)
    {
        if (!snapshot.InChannel)
        {
            return ["no active channel"];
        }

        var members = snapshot.CurrentChannelClients
            .Where(client => showSelf || client.Id != snapshot.SelfClientId)
            .ToList();

        var lines = new List<string>(members.Count + 1)
        {
            $"channel \"{snapshot.CurrentChannelName}\" (id {snapshot.CurrentChannelId}), " +
            $"self clid {snapshot.SelfClientId}, {members.Count} client(s)",
        };

        foreach (var member in members)
        {
            lines.Add($"\"{member.Nickname}\" talking={(member.Talking ? "yes" : "no")} " +
                      $"inputMuted={(member.InputMuted ? "yes" : "no")}");
        }

        return lines;
    }
}
