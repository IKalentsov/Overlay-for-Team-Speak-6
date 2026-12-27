using System.Text.Json;
using OverlayForTS6.Core.Logging;
using OverlayForTS6.Core.TeamSpeak;

namespace OverlayForTS6.Core.Tests.Infrastructure;

public static class Fixture
{
    public static (string Type, string Payload) Load(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        return (root.GetProperty("type").GetString() ?? "", root.GetProperty("payload").GetRawText());
    }

    public static AuthSnapshot Auth()
    {
        var (type, payload) = Load("auth.json");
        Assert.Equal("auth", type);
        return AuthSnapshot.FromJson(payload);
    }

    public static TeamSpeakEvent Parse(string name, ILog? log = null)
    {
        var (type, payload) = Load(name);
        Assert.True(
            TeamSpeakEventParser.TryParse(type, payload, log ?? NullLog.Instance, out var evt),
            $"fixture {name} did not parse");
        return evt!;
    }
}
