using OverlayForTS6.Core.Logging;
using OverlayForTS6.Core.TeamSpeak;

namespace OverlayForTS6.Core.Tests.TeamSpeak;

/// <summary>
/// Живой TS6 6.0.0.0 присылает newValue не только JSON-bool: в логе M3 встречались
/// строка/число. Парсер не должен терять clientSelfPropertyUpdated из-за типа поля.
/// </summary>
public sealed class TeamSpeakEventParserTests
{
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("\"true\"", true)]
    [InlineData("\"false\"", false)]
    [InlineData("\"1\"", true)]
    [InlineData("\"0\"", false)]
    [InlineData("1", true)]
    [InlineData("0", false)]
    public void ClientSelfPropertyUpdated_AcceptsBoolStringAndNumber(string newValueJson, bool expected)
    {
        var payload =
            $$"""{"connectionId":7,"flag":"inputMuted","newValue":{{newValueJson}},"oldValue":false}""";

        Assert.True(
            TeamSpeakEventParser.TryParse("clientSelfPropertyUpdated", payload, NullLog.Instance, out var evt),
            $"payload did not parse: {payload}");

        var self = Assert.IsType<ClientSelfPropertyUpdatedEvent>(evt);
        Assert.Equal("inputMuted", self.Flag);
        Assert.Equal(expected, self.NewValue);
    }
}
