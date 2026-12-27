using OverlayForTS6.Core.State;

namespace OverlayForTS6.Core.Tests.State;

/// <summary>
/// Правило выбора строк (ARCHITECTURE §6): базовый список фиксирован, говорящие из-за предела
/// видимости занимают строки с конца. Ожидания — из текста §6, не из реализации.
/// </summary>
public sealed class RowSelectorTests
{
    [Fact]
    public void Select_WhenChannelFitsMaxRows_KeepsClientOrder()
    {
        var clients = Clients(1, 2, 3, 4);

        var rows = RowSelector.Select(clients, maxRows: 4);

        Assert.Equal([1, 2, 3, 4], Ids(rows));
    }

    [Fact]
    public void Select_WhenTalkerOutsideBase_ReplacesLastRow()
    {
        // 15 человек A…O, базовый список A…L (maxRows = 12)
        var clients = Clients(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);

        var rows = RowSelector.Select(Talk(clients, 15), maxRows: 12);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 15], Ids(rows));
        Assert.Equal(15, rows[^1].Id);
    }

    [Fact]
    public void Select_WhenTwoTalkersOutsideBase_FillTwoRowsFromTheEnd()
    {
        var clients = Clients(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);

        var rows = RowSelector.Select(Talk(clients, 14, 15), maxRows: 12);

        // 14 и 15 говорящие вне базы: хвост A…J заменяется на N, O в порядке клиента
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 14, 15], Ids(rows));
    }

    [Fact]
    public void Select_WhenTalkersSilent_ReturnsBaseList()
    {
        var clients = Clients(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);

        var rows = RowSelector.Select(clients, maxRows: 12);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12], Ids(rows));
    }

    [Fact]
    public void Select_WhenTalkerInsideBase_DoesNotMove()
    {
        var clients = Clients(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);

        var rows = RowSelector.Select(Talk(clients, 5), maxRows: 12);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12], Ids(rows));
    }

    [Fact]
    public void Select_WhenSeveralTalkersOutsideBase_FillFromTheEndInClientOrder()
    {
        var clients = Clients(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);

        var rows = RowSelector.Select(Talk(clients, 13, 14, 15), maxRows: 12);

        // три говорящих вне базы занимают последние три строки в порядке клиента
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 13, 14, 15], Ids(rows));
    }

    [Fact]
    public void Select_WhenMutedTalkerOutsideBase_IsNotTalking()
    {
        var clients = Clients(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);
        clients[14] = clients[14] with { Talking = true, InputMuted = true };

        var rows = RowSelector.Select(clients, maxRows: 12);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12], Ids(rows));
    }

    [Fact]
    public void Select_WhenNewClientAppended_GoesToTheEnd()
    {
        var clients = Clients(1, 2, 3, 4);
        clients.Add(Client(5));

        var rows = RowSelector.Select(clients, maxRows: 12);

        Assert.Equal([1, 2, 3, 4, 5], Ids(rows));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(12)]
    public void Select_WhenMaxRowsFromConfig_ReturnsAtMostMaxRows(int maxRows)
    {
        var clients = Clients(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);

        var rows = RowSelector.Select(Talk(clients, 15), maxRows);

        Assert.Equal(maxRows, rows.Count);
        Assert.Equal(15, rows[^1].Id);
    }

    [Fact]
    public void Select_WhenOutsideTalkerDisplacesTalkingBaseMember_EvictsLastRow()
    {
        var clients = Clients(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);

        // K (11) и L (12) говорят из базы, O (15) — вне базы; O занимает последнюю строку,
        // и L с неё вытесняется, хотя тоже говорит
        var rows = RowSelector.Select(Talk(clients, 11, 12, 15), maxRows: 12);

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 15], Ids(rows));
    }

    [Fact]
    public void Select_WhenSingleRowAndOutsideTalker_ShowsTalker()
    {
        var clients = Clients(1, 2, 3);

        var rows = RowSelector.Select(Talk(clients, 3), maxRows: 1);

        Assert.Equal([3], Ids(rows));
    }

    private static List<ChannelClient> Clients(params int[] ids) =>
        ids.Select(Client).ToList();

    private static ChannelClient Client(int id) =>
        new(id, ChannelId: 100, Nickname: ((char)('A' + ((id - 1) % 26))).ToString(), InputMuted: false, Talking: false);

    private static List<ChannelClient> Talk(List<ChannelClient> clients, params int[] ids)
    {
        var talking = clients.ToList();
        for (var i = 0; i < talking.Count; i++)
        {
            if (ids.Contains(talking[i].Id))
            {
                talking[i] = talking[i] with { Talking = true };
            }
        }

        return talking;
    }

    private static int[] Ids(IEnumerable<ChannelClient> rows) =>
        rows.Select(row => row.Id).ToArray();
}
