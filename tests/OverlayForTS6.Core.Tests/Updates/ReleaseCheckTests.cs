using System.Net;
using OverlayForTS6.Core.Updates;

namespace OverlayForTS6.Core.Tests.Updates;

public sealed class ReleaseCheckTests
{
    [Theory]
    [InlineData("0.1.0", "v0.1.1-beta.1", false)]
    [InlineData("0.1.1-beta.2", "v0.1.1-beta.10", true)]
    [InlineData("0.1.1-beta.10", "v0.1.1-beta.2", false)]
    [InlineData("0.1.1-beta.1", "v0.1.1", true)]
    [InlineData("0.1.1-beta.1", "v0.1.1-beta.1", false)]
    [InlineData("0.1.1", "v0.1.1-beta.2", false)]
    [InlineData("0.1.1", "v0.2.0", true)]
    [InlineData("0.1.1-beta.1", "v0.2.0-beta.01", false)]
    [InlineData("0.1.1-beta.1", "v0.2.0/../../", false)]
    public void ChecksChannelAndVersion(string current, string tag, bool expected)
    {
        Assert.Equal(expected, ReleaseCheck.IsUpgrade(current, tag));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(200)]
    public async Task FailureDoesNotTriggerNotificationOrImmediateRetry(int status)
    {
        var handler = new Handler(status, "broken");
        using var http = new HttpClient(handler);
        var now = DateTimeOffset.UtcNow;
        var path = Path.GetTempFileName();
        try
        {
            for (var i = 0; i <= 24; i++)
            {
                var check = new ReleaseCheck(path, "0.1.1-beta.1");
                var result = await check.RunAsync(http, now.AddHours(i), TestContext.Current.CancellationToken);
                Assert.Null(result.Tag);
                Assert.Equal(i == 24 ? 2 : 1, handler.Count);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyConsentOpensHighestPublishedRelease(bool consent)
    {
        using var http = new HttpClient(new Handler(200, """
            [{"tag_name":"v3.0.0","draft":true,"prerelease":false},
             {"tag_name":"v2.0.0-beta.2","draft":false,"prerelease":true,"html_url":"https://example.org"},
             {"tag_name":"v1.0.0","draft":false,"prerelease":false}]
            """));
        var path = Path.GetTempFileName();
        try
        {
            var check = new ReleaseCheck(path, "0.1.1-beta.1");
            var result = await check.RunAsync(http, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
            Assert.Equal("v2.0.0-beta.2", result.Tag);
            string? opened = null;
            result.Respond(consent, url => opened = url);
            Assert.Equal(consent ? "https://github.com/IKalentsov/Overlay-for-Team-Speak-6/releases/tag/v2.0.0-beta.2" : null, opened);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LaterSurvivesRestartAndRepeatsOnlyAfterOneDay()
    {
        var handler = new Handler(200, """
            [{"tag_name":"v0.1.1-beta.2","draft":false,"prerelease":true}]
            """);
        using var http = new HttpClient(handler);
        var now = DateTimeOffset.UtcNow;
        var path = Path.GetTempFileName();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var first = await new ReleaseCheck(path, "0.1.1-beta.1").RunAsync(http, now, token);
            Assert.Equal("v0.1.1-beta.2", first.Tag);
            first.Respond(false, _ => Assert.Fail("Browser opened without consent"));

            var restarted = new ReleaseCheck(path, "0.1.1-beta.1");
            var early = await restarted.RunAsync(http, now.AddHours(23), token);
            Assert.Null(early.Tag);
            Assert.Equal(now.AddDays(1), early.NextCheck);
            Assert.Equal(1, handler.Count);
            var repeat = await restarted.RunAsync(http, early.NextCheck, token);
            Assert.Equal(first.Tag, repeat.Tag);
            Assert.Equal(2, handler.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class Handler(int status, string body) : HttpMessageHandler
    {
        public int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++;
            if (status == 0) throw new HttpRequestException("offline");
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) });
        }
    }
}
