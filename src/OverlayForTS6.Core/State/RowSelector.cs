namespace OverlayForTS6.Core.State;

/// <summary>
/// Правило выбора строк оверлея (ARCHITECTURE §6). Чистая функция: клиенты текущего канала
/// в порядке клиента + maxRows → строки. ShowSelf фильтруется до вызова.
/// </summary>
public static class RowSelector
{
    public static IReadOnlyList<ChannelClient> Select(IReadOnlyList<ChannelClient> clients, int maxRows)
    {
        if (maxRows <= 0)
        {
            return [];
        }

        if (clients.Count <= maxRows)
        {
            return clients;
        }

        var rows = new ChannelClient[maxRows];
        for (var i = 0; i < maxRows; i++)
        {
            rows[i] = clients[i];
        }

        // Говорящие вне базового списка занимают хвост в порядке клиента: A…K, O; затем
        // A…J, N, O. Если говорящих больше, чем строк, видны последние в списке клиента.
        var talkers = new List<ChannelClient>();
        for (var i = maxRows; i < clients.Count; i++)
        {
            if (IsTalking(clients[i]))
            {
                talkers.Add(clients[i]);
            }
        }

        var shown = Math.Min(talkers.Count, maxRows);
        var start = maxRows - shown;
        var offset = talkers.Count - shown;
        for (var i = 0; i < shown; i++)
        {
            rows[start + i] = talkers[offset + i];
        }

        return rows;
    }

    // Reducer уже гасит речь при inputMuted; правило строк проверяет это само, потому что
    // «микрофон выключен» не должно никогда выталкивать человека из базового списка.
    private static bool IsTalking(ChannelClient client) => client.Talking && !client.InputMuted;
}
