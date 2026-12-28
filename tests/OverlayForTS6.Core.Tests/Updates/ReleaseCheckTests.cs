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
        var token = TestContext.Current.CancellationToken;
        var check = new ReleaseCheck("0.1.1-beta.1");
        Assert.True((await check.StartAsync(http, token)).Failed);
        Assert.True((await check.StartAsync(http, token)).Failed);
        Assert.Equal(1, handler.Count);
        Assert.True((await check.ManualAsync(http, token)).Failed);
        Assert.Equal(2, handler.Count);
        await new ReleaseCheck("0.1.1-beta.1").StartAsync(http, token);
        Assert.Equal(3, handler.Count);
    }

    [Fact]
    public async Task LaterAllowsManualCheckAndRestart()
    {
        var handler = new Handler(200, """
            [{"tag_name":"v3.0.0","draft":true,"prerelease":false},
             {"tag_name":"v2.0.0-beta.2","draft":false,"prerelease":true,"html_url":"https://example.org"},
             {"tag_name":"v1.0.0","draft":false,"prerelease":false}]
            """);
        using var http = new HttpClient(handler);
        var token = TestContext.Current.CancellationToken;
        var check = new ReleaseCheck("0.1.1-beta.1");
        var first = await check.StartAsync(http, token);
        Assert.Equal("v2.0.0-beta.2", first.Tag);
        Assert.Equal("https://github.com/IKalentsov/Overlay-for-Team-Speak-6/releases/tag/v2.0.0-beta.2", first.Page);
        first.Respond(false, _ => Assert.Fail("Unexpected installation"));
        ReleaseResult? chosen = null;
        (await check.ManualAsync(http, token)).Respond(true, result => chosen = result);
        Assert.Equal(first, chosen);
        Assert.Equal(first, await new ReleaseCheck("0.1.1-beta.1").StartAsync(http, token));
        Assert.Equal(3, handler.Count);
    }

    [Fact]
    public async Task ManualRequestsJoinStartup()
    {
        var handler = new Handler(200, "[]") { Gate = new() };
        using var http = new HttpClient(handler);
        var token = TestContext.Current.CancellationToken;
        var check = new ReleaseCheck("1.0.0");
        var first = check.StartAsync(http, token);
        Assert.Same(first, check.ManualAsync(http, token));
        Assert.Same(first, check.ManualAsync(http, token));
        handler.Gate.SetResult();
        Assert.False((await first).Failed);
        Assert.Null((await first).Tag);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task ExitCancelsRequest()
    {
        var handler = new Handler(200, "[]") { Gate = new() };
        using var http = new HttpClient(handler);
        using var stop = new CancellationTokenSource();
        var pending = new ReleaseCheck("1.0.0").StartAsync(http, stop.Token);
        await handler.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    private sealed class Handler(int status, string body) : HttpMessageHandler
    {
        public int Count { get; private set; }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Gate { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++;
            Entered.TrySetResult();
            if (Gate != null) await Gate.Task.WaitAsync(token);
            if (status == 0) throw new HttpRequestException("offline");
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
        }
    }
}
