using OverlayForTS6.Core.TeamSpeak;

namespace OverlayForTS6.Core.Tests.TeamSpeak;

public sealed class TeamSpeakProcessWatcherTests
{
    [Theory]
    [InlineData("TeamSpeak", "TeamSpeak")]
    [InlineData("TeamSpeak.exe", "TeamSpeak")]
    [InlineData(@"C:\Program Files\TeamSpeak\TeamSpeak.exe", "TeamSpeak")]
    [InlineData("  teamSpeak.exe  ", "teamSpeak")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void NormalizeName_AcceptsNameOrPath(string? input, string expected)
    {
        Assert.Equal(expected, TeamSpeakProcessWatcher.NormalizeName(input));
    }

    [Fact]
    public void TryStart_UnknownProcess_ReturnsNull()
    {
        Assert.Null(TeamSpeakProcessWatcher.TryStart("overlay-for-ts6-no-such-process"));
    }
}
