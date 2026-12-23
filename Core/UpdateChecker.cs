using System.Net.Http.Headers;
using System.Text.Json;

namespace VideoRenamer.Core;

/// <summary>The newest published release, and whether it's newer than this copy.</summary>
public sealed record UpdateResult(bool IsNewer, Version Latest, string PageUrl);

/// <summary>
/// Asks GitHub for the newest published release (drafts and pre-releases are never returned by this address).
/// Only reads the version: nothing is downloaded or installed, and nothing about the user or their files is sent.
/// </summary>
public static class UpdateChecker
{
    public const string ProjectUrl = "https://github.com/scottbrock99/video-renamer";
    const string LatestApi = "https://api.github.com/repos/scottbrock99/video-renamer/releases/latest";

    /// <summary>This copy's version, from the .csproj.</summary>
    public static Version Current { get; } = Normalize(typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0, 0));

    static readonly HttpClient http = CreateClient();

    static HttpClient CreateClient()
    {
        // Generous: a freshly installed copy's first connection was seen to take over 10 seconds.
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("VideoRenamer", Current.ToString())); // GitHub requires one
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    /// <summary>Throws when GitHub can't be reached or its answer makes no sense; the caller decides whether to mention it.</summary>
    public static async Task<UpdateResult> CheckAsync() => Read(await http.GetStringAsync(LatestApi), Current);

    /// <summary>Turns GitHub's answer into a result. Separate from the download so it can be tested offline.</summary>
    public static UpdateResult Read(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var parsed)) throw new FormatException($"Unexpected release name \"{tag}\".");
        var latest = Normalize(parsed);

        // The page is opened in the browser, so only ever accept one that belongs to this project.
        string? page = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() : null;
        if (page == null || !page.StartsWith(ProjectUrl + "/", StringComparison.OrdinalIgnoreCase)) page = ProjectUrl + "/releases/latest";
        return new UpdateResult(latest > Normalize(current), latest, page);
    }

    /// <summary>Three parts, so 1.1, 1.1.0 and 1.1.0.0 all count as the same version.</summary>
    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));
}
