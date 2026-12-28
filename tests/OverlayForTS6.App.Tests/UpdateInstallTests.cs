using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using OverlayForTS6.Core.Updates;
using OverlayForTS6.Core.Config;
using Xunit;

namespace OverlayForTS6.App.Tests;

public sealed class UpdateInstallTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private static readonly string Source = typeof(App).Assembly.Location;
    private static readonly byte[] Bytes = File.ReadAllBytes(Source);
    private static readonly string Tag = "v" + FileVersionInfo.GetVersionInfo(Source).ProductVersion;
    private static readonly string Digest = "sha256:" + Convert.ToHexString(SHA256.HashData(Bytes));
    private string Exe => Path.Combine(_dir, "OverlayForTS6.exe");
    private string Config => Path.Combine(_dir, "overlay.json");

    public UpdateInstallTests()
    {
        File.WriteAllText(Exe, "old");
        File.WriteAllText(Config, "settings");
        File.WriteAllText(Exe + ".other.previous", "neighbor");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData(null, false)]
    [InlineData("overlay.width, hotkeys.moveMode", false)]
    [InlineData("overlay.width, hotkeys.moveMode", true)]
    public async Task RestartPreservesCompatibleSettingsAndRollsBackOnFailure(string? reset, bool crash)
    {
        const string json = """
            {"overlay":{"x":40,"y":40,"width":455,"fontSize":18},"hotkeys":{"moveMode":"Ctrl+F8"},"custom":true}
            """;
        File.WriteAllText(Config, json);
        var install = new UpdateInstall(Exe, new(Tag, Digest, ResetFields: reset));
        using var http = new HttpClient(new Download());
        await install.DownloadAsync(http, "0.0.0-beta.0", TestContext.Current.CancellationToken);
        void Apply() => install.ReplaceAndStart(() =>
        {
            var loaded = ConfigLoader.Load(Config).Config;
            Assert.Equal(40, loaded.Overlay.X);
            Assert.Equal(40, loaded.Overlay.Y);
            Assert.Equal(18, loaded.Overlay.FontSize);
            Assert.Equal(reset == null ? 455 : 320, loaded.Overlay.Width);
            Assert.Equal(reset == null ? "Ctrl+F8" : "Ctrl+Alt+F10", loaded.Hotkeys.MoveMode);
            Assert.Contains("custom", File.ReadAllText(Config));
            if (crash) throw new IOException("startup failed");
            ConfigLoader.SaveApiKey(Config, loaded.TeamSpeak, "new");
            Assert.Equal(loaded.Overlay, ConfigLoader.Load(Config).Config.Overlay);
        });
        if (crash)
        {
            Assert.Throws<IOException>(Apply);
            Assert.Equal("old", File.ReadAllText(Exe));
            Assert.Equal(json, File.ReadAllText(Config));
        }
        else Apply();
        Assert.Single(Directory.GetFiles(_dir, "overlay.json*"));
    }

    [Theory]
    [InlineData("success")]
    [InlineData("crash")]
    [InlineData("locked")]
    [InlineData("tampered")]
    public async Task ReplacesOnlyVerifiedFileAndRestoresOnFailure(string scenario)
    {
        var install = new UpdateInstall(Exe, new(Tag, Digest));
        using var http = new HttpClient(new Download());
        await install.DownloadAsync(http, "0.0.0-beta.0", TestContext.Current.CancellationToken);
        if (scenario == "tampered") File.AppendAllText(install.Temporary, "changed");
        using var busy = scenario == "locked" ? File.OpenRead(Exe) : null;
        int starts = 0;
        void Apply() => install.ReplaceAndStart(() =>
        {
            starts++;
            Assert.Equal("old", File.ReadAllText(install.Backup));
            if (scenario == "crash") throw new IOException("startup failed");
        });
        if (scenario == "success")
        {
            Apply();
            Assert.Equal(Bytes, File.ReadAllBytes(Exe));
            Assert.True(File.Exists(install.Backup));
        }
        else
        {
            if (scenario == "tampered") Assert.Throws<InvalidDataException>(Apply);
            else Assert.ThrowsAny<IOException>(Apply);
            Assert.Equal("old", File.ReadAllText(Exe));
        }
        Assert.Equal(scenario is "success" or "crash" ? 1 : 0, starts);
        Assert.False(File.Exists(install.Temporary));
        Assert.Equal("settings", File.ReadAllText(Config));
        Assert.Equal("neighbor", File.ReadAllText(Exe + ".other.previous"));
    }

    [Theory]
    [InlineData("hash")]
    [InlineData("missing")]
    [InlineData("version")]
    [InlineData("redirect")]
    [InlineData("interrupted")]
    [InlineData("occupied")]
    public async Task RejectsUnsafeOrIncompleteDownloads(string scenario)
    {
        var release = new ReleaseResult(scenario == "version" ? "v99.0.0" : Tag,
            scenario switch { "hash" => "sha256:" + new string('0', 64), "missing" => null, _ => Digest });
        var install = new UpdateInstall(Exe, release);
        if (scenario == "occupied") File.WriteAllText(install.Temporary, "foreign");
        using var http = new HttpClient(new Download(scenario));
        Task Prepare() => install.DownloadAsync(http, "0.0.0-beta.0", TestContext.Current.CancellationToken);
        if (scenario == "interrupted") await Assert.ThrowsAsync<HttpRequestException>(Prepare);
        else if (scenario == "occupied") await Assert.ThrowsAsync<IOException>(Prepare);
        else await Assert.ThrowsAsync<InvalidDataException>(Prepare);
        if (scenario == "occupied") Assert.Equal("foreign", File.ReadAllText(install.Temporary));
        else Assert.False(File.Exists(install.Temporary));
        Assert.Equal("old", File.ReadAllText(Exe));
        Assert.Equal("settings", File.ReadAllText(Config));
    }

    [Fact]
    public async Task DeniedWriteKeepsTheOriginalAndItsSettings()
    {
        var install = new UpdateInstall(Exe, new(Tag, Digest));
        using var http = new HttpClient(new Download());
        await install.DownloadAsync(http, "0.0.0-beta.0", TestContext.Current.CancellationToken);
        File.SetAttributes(Exe, FileAttributes.ReadOnly);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() =>
                install.ReplaceAndStart(() => Assert.Fail("Unexpected launch")));
            Assert.Equal("old", File.ReadAllText(Exe));
            Assert.Equal("settings", File.ReadAllText(Config));
            Assert.False(File.Exists(install.Temporary));
        }
        finally
        {
            File.SetAttributes(Exe, FileAttributes.Normal);
        }
    }

    private sealed class Download(string scenario = "") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("github.com", request.RequestUri!.Host);
            if (scenario == "interrupted") throw new HttpRequestException("offline");
            if (scenario == "redirect")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
                    { Headers = { Location = new Uri("https://example.org/") } });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) });
        }
    }
}
