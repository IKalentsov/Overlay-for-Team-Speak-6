using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OverlayForTS6.Core.Config;

namespace OverlayForTS6.Core.Updates;

public sealed record ReleaseResult(string? Tag, string? Digest = null, bool Failed = false, string? ResetFields = null)
{
    public string Page => $"https://github.com/{ReleaseCheck.Repository}/releases" +
        (Tag == null ? "" : $"/tag/{Tag}");

    public void Respond(bool consent, Action<ReleaseResult> install, Func<string, bool>? confirmReset = null)
    {
        if (consent && Tag != null && (ResetFields == null || confirmReset?.Invoke(ResetFields) == true))
            install(this);
    }
}

public sealed class ReleaseCheck(string current)
{
    public const string Repository = "IKalentsov/Overlay-for-Team-Speak-6";
    private Task<ReleaseResult>? _startup, _pending;
    private readonly Lock _gate = new();

    private sealed record Asset(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("digest")] string? Digest);

    private sealed record Release(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("body")] string? Body,
        [property: JsonPropertyName("draft")] bool? Draft,
        [property: JsonPropertyName("prerelease")] bool? Prerelease,
        [property: JsonPropertyName("assets")] Asset?[]? Assets);

    public Task<ReleaseResult> StartAsync(HttpClient http, CancellationToken token)
    {
        lock (_gate) return _startup ??= ManualAsync(http, token);
    }

    public Task<ReleaseResult> ManualAsync(HttpClient http, CancellationToken token)
    {
        lock (_gate)
        {
            if (_pending is not { IsCompleted: false })
                _pending = Task.Run(() => QueryAsync(http, token), token);
            return _pending;
        }
    }

    private async Task<ReleaseResult> QueryAsync(HttpClient http, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{Repository}/releases?per_page=100");
            request.Headers.UserAgent.ParseAdd($"OverlayForTS6/{current}");
            using var response = await http.SendAsync(request, token);
            if (!response.IsSuccessStatusCode)
            {
                return new(null, Failed: true);
            }

            var releases = JsonSerializer.Deserialize<Release?[]>(await response.Content.ReadAsByteArrayAsync(token));
            if (releases == null) return new(null, Failed: true);
            ReleaseResult best = new(null);
            string? notes = null;
            foreach (var release in releases)
            {
                if (release is not { Draft: false, Tag: { } tag, Prerelease: { } preview } ||
                    preview != tag.Contains("-beta.", StringComparison.Ordinal) || !IsUpgrade(current, tag))
                {
                    continue;
                }

                if (best.Tag is null || Parse(tag[1..]) > Parse(best.Tag[1..]))
                {
                    var asset = release.Assets?.FirstOrDefault(a => a?.Name == "OverlayForTS6.exe");
                    best = new(tag, asset?.Digest);
                    notes = release.Body;
                }
            }

            return best with { ResetFields = ReadResetFields(notes, best.Tag) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException
                                   or JsonException || ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            return new(null, Failed: true);
        }
    }

    // В описании релиза перечислены и предыдущие несовместимые изменения для пропущенных версий.
    private string? ReadResetFields(string? notes, string? tag)
    {
        const string prefix = "Config-Reset:";
        var fields = new HashSet<string>();
        foreach (var line in (notes ?? "").Split('\n'))
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var parts = line[prefix.Length..].Trim().Split(' ', 2);
            if (parts.Length != 2 || !parts[0].StartsWith('v') || Parse(parts[0][1..]) is not { } since ||
                since > Parse(tag![1..]))
                throw new JsonException();
            if (since <= Parse(current)) continue;

            foreach (var field in parts[1].Split(',', StringSplitOptions.TrimEntries))
            {
                if (!ConfigLoader.IsSetting(field)) throw new JsonException();
                fields.Add(field);
            }
        }
        return fields.Count == 0 ? null : string.Join(", ", fields);
    }

    public static bool IsUpgrade(string current, string tag) =>
        tag.StartsWith('v') && Parse(current) is { } installed && Parse(tag[1..]) is { } candidate &&
        (installed.Revision != int.MaxValue || candidate.Revision == int.MaxValue) && candidate > installed;

    // Ревизия сортирует beta.2 перед beta.10, финальный релиз — после всех бет.
    private static Version? Parse(string text)
    {
        var parts = text.Split("-beta.", StringSplitOptions.None);
        if (!Version.TryParse(parts[0], out var version) || version.Build < 0 ||
            version.Revision >= 0 || version.ToString() != parts[0])
        {
            return null;
        }

        var revision = int.MaxValue;
        if (parts.Length > 1 && (parts.Length != 2 ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out revision) ||
            revision == int.MaxValue || revision.ToString(CultureInfo.InvariantCulture) != parts[1]))
        {
            return null;
        }

        return new Version(version.Major, version.Minor, version.Build, revision);
    }
}
