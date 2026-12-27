using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OverlayForTS6.Core.Updates;

public sealed record ReleaseResult(string? Tag, DateTimeOffset NextCheck)
{
    public void Respond(bool consent, Action<string> open)
    {
        if (consent && Tag is not null)
        {
            open($"https://github.com/{ReleaseCheck.Repository}/releases/tag/{Tag}");
        }
    }
}

/// <summary>Каналы проекта — X.Y.Z и X.Y.Z-beta.N. Стабильная версия видит только стабильные релизы.</summary>
public sealed class ReleaseCheck(string statePath, string current)
{
    internal const string Repository = "IKalentsov/Overlay-for-Team-Speak-6";

    private sealed record Release(
        [property: JsonPropertyName("tag_name")] string? Tag,
        [property: JsonPropertyName("draft")] bool? Draft,
        [property: JsonPropertyName("prerelease")] bool? Prerelease);

    public async Task<ReleaseResult> RunAsync(HttpClient http, DateTimeOffset now, CancellationToken token)
    {
        var next = now.AddDays(1);
        try
        {
            if (File.Exists(statePath) &&
                long.TryParse(await File.ReadAllTextAsync(statePath, token), out var ticks) &&
                ticks > now.UtcTicks && ticks <= DateTimeOffset.MaxValue.Ticks)
            {
                return new(null, new DateTimeOffset(ticks, TimeSpan.Zero));
            }

            // Фиксируем попытку до запроса, включая офлайн, лимит API и выход во время проверки.
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(statePath))!);
            await File.WriteAllTextAsync(statePath, next.UtcTicks.ToString(CultureInfo.InvariantCulture), token);
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{Repository}/releases?per_page=100");
            request.Headers.UserAgent.ParseAdd($"OverlayForTS6/{current}");
            using var response = await http.SendAsync(request, token);
            if (!response.IsSuccessStatusCode)
            {
                return new(null, next);
            }

            var releases = JsonSerializer.Deserialize<Release?[]>(await response.Content.ReadAsByteArrayAsync(token));
            string? best = null;
            foreach (var release in releases ?? [])
            {
                if (release is not { Draft: false, Tag: { } tag, Prerelease: { } preview } ||
                    preview != tag.Contains("-beta.", StringComparison.Ordinal) || !IsUpgrade(current, tag))
                {
                    continue;
                }

                if (best is null || Parse(tag[1..]) > Parse(best[1..]))
                {
                    best = tag;
                }
            }

            return new(best, next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException
                                   or JsonException || ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            return new(null, next);
        }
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
