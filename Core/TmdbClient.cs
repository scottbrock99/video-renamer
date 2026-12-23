using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VideoRenamer.Core;

public enum MatchQuality { Matched, Ambiguous, Uncertain, NotFound }

public sealed record TmdbCandidate(int Id, bool IsTv, string Name, string OriginalName, int? Year, string? PosterPath, string Overview)
{
    public string Display => Year.HasValue ? $"{Name} ({Year})" : Name;
}

public sealed record TmdbMatch(TmdbCandidate? Best, MatchQuality Quality, IReadOnlyList<TmdbCandidate> Candidates);

public sealed record SeasonDetails(string? PosterPath, IReadOnlyDictionary<int, string> EpisodeTitles);

public enum KeyStatus { Valid, Invalid, Unreachable }

/// <summary>The key was rejected by TMDb (401). Lookups stop until it is fixed.</summary>
public sealed class TmdbKeyException(string message) : Exception(message);

/// <summary>
/// TMDb lookups with caching, so a season of episodes costs one search, one season request and one poster.
/// Accepts either a v3 API key or a v4 "API Read Access Token" (sent as a Bearer header).
/// </summary>
public sealed class TmdbClient : IDisposable
{
    public const string Attribution = "This product uses the TMDB API but is not endorsed or certified by TMDB.";
    const string Api = "https://api.themoviedb.org/3";
    const string Img = "https://image.tmdb.org/t/p/";

    readonly HttpClient http;
    readonly string key;
    readonly bool bearer;
    readonly ConcurrentDictionary<string, Lazy<Task<object?>>> cache = new();

    public TmdbClient(string key, HttpMessageHandler? handler = null)
    {
        this.key = key.Trim();
        bearer = this.key.StartsWith("eyJ", StringComparison.Ordinal) && this.key.Length > 60;
        http = handler != null ? new HttpClient(handler) : new HttpClient();
        http.Timeout = TimeSpan.FromSeconds(20);
        if (bearer) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", this.key);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VideoRenamer/" + UpdateChecker.Current);
    }

    public bool HasKey => key.Length > 0;

    string Url(string path, string query)
    {
        var q = bearer ? query : $"api_key={Uri.EscapeDataString(key)}" + (query.Length > 0 ? "&" + query : "");
        return $"{Api}{path}{(q.Length > 0 ? "?" + q : "")}";
    }

    async Task<JsonElement> GetJson(string path, string query, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var resp = await http.GetAsync(Url(path, query), ct);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                throw new TmdbKeyException("TMDb rejected the API key. Check it in Settings.");
            if (resp.StatusCode == (HttpStatusCode)429 && attempt < 4)
            {
                var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1 + attempt);
                await Task.Delay(wait, ct);
                continue;
            }
            if (resp.StatusCode == HttpStatusCode.NotFound) return default;
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            return doc.RootElement.Clone();
        }
    }

    Task<T?> Cached<T>(string cacheKey, Func<Task<T?>> make) where T : class
    {
        var lazy = cache.GetOrAdd(cacheKey, _ => new Lazy<Task<object?>>(async () => await make()));
        return Unwrap();
        async Task<T?> Unwrap()
        {
            try { return (T?)await lazy.Value; }
            catch { cache.TryRemove(cacheKey, out _); throw; } // don't cache failures
        }
    }

    public async Task<KeyStatus> CheckKeyAsync(CancellationToken ct = default)
    {
        if (!HasKey) return KeyStatus.Invalid;
        try { await GetJson("/configuration", "", ct); return KeyStatus.Valid; }
        catch (TmdbKeyException) { return KeyStatus.Invalid; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return KeyStatus.Unreachable; }
    }

    // ---------------------------------------------------------------- search

    public Task<IReadOnlyList<TmdbCandidate>?> SearchAsync(bool tv, string query, int? year, CancellationToken ct = default) =>
        Cached<IReadOnlyList<TmdbCandidate>>($"search|{tv}|{Norm(query)}|{year}", async () =>
        {
            string q = "query=" + Uri.EscapeDataString(query) + "&include_adult=false";
            if (year.HasValue) q += tv ? $"&first_air_date_year={year}" : $"&year={year}";
            var root = await GetJson(tv ? "/search/tv" : "/search/movie", q, ct);
            var list = new List<TmdbCandidate>();
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out var results))
                foreach (var r in results.EnumerateArray().Take(12))
                    list.Add(Candidate(r, tv));
            return list;
        });

    static TmdbCandidate Candidate(JsonElement r, bool tv)
    {
        string name = Str(r, tv ? "name" : "title") ?? "";
        string orig = Str(r, tv ? "original_name" : "original_title") ?? name;
        string? date = Str(r, tv ? "first_air_date" : "release_date");
        int? year = date is { Length: >= 4 } && int.TryParse(date[..4], out var y) ? y : null;
        return new TmdbCandidate(r.GetProperty("id").GetInt32(), tv, name, orig, year, Str(r, "poster_path"), Str(r, "overview") ?? "");
    }

    /// <summary>Finds the best match for a parsed file name and says how sure it is.</summary>
    public async Task<TmdbMatch> FindAsync(MediaInfo info, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.Title)) return new TmdbMatch(null, MatchQuality.NotFound, []);
        var results = await SearchAsync(info.IsTv, info.Title, info.Year, ct) ?? [];
        if (results.Count == 0 && info.Year.HasValue) results = await SearchAsync(info.IsTv, info.Title, null, ct) ?? [];
        return Choose(info.Title, info.Year, results);
    }

    /// <summary>
    /// Matched: the title is an exact match and the year agrees (±1) or there is only one exact title.
    /// Ambiguous: several titles match exactly and there's no year to tell them apart (e.g. The Office US/UK).
    /// Uncertain: the best result isn't an exact title match, or its year disagrees.
    /// </summary>
    public static TmdbMatch Choose(string query, int? year, IReadOnlyList<TmdbCandidate> results)
    {
        if (results.Count == 0) return new TmdbMatch(null, MatchQuality.NotFound, results);
        string q = Norm(query);
        var exact = results.Where(c => TitleMatches(c, q)).ToList();
        bool YearOk(TmdbCandidate c) => year.HasValue && c.Year.HasValue && Math.Abs(c.Year.Value - year.Value) <= 1;

        if (year.HasValue)
        {
            var best = exact.FirstOrDefault(c => c.Year == year) ?? exact.FirstOrDefault(YearOk);
            if (best != null) return new TmdbMatch(best, MatchQuality.Matched, results);
            best = results.FirstOrDefault(c => c.Year == year) ?? exact.FirstOrDefault() ?? results[0];
            return new TmdbMatch(best, MatchQuality.Uncertain, results);
        }
        if (exact.Count == 1) return new TmdbMatch(exact[0], MatchQuality.Matched, results);
        if (exact.Count > 1)
        {
            // Several exact titles: TMDb lists the most relevant first; let the user confirm.
            var ordered = exact.Concat(results.Except(exact)).ToList();
            return new TmdbMatch(exact[0], MatchQuality.Ambiguous, ordered);
        }
        return new TmdbMatch(results[0], MatchQuality.Uncertain, results);
    }

    static bool TitleMatches(TmdbCandidate c, string q)
    {
        if (Norm(c.Name) == q || Norm(c.OriginalName) == q) return true;
        // "Star Wars: Andor" for a file called "Andor"
        int colon = c.Name.LastIndexOf(':');
        return colon > 0 && Norm(c.Name[(colon + 1)..]) == q;
    }

    public static string Norm(string s)
    {
        s = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var ch in s)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        s = sb.ToString().ToLowerInvariant().Replace("&", " and ");
        s = Regex.Replace(s, @"[^a-z0-9]+", " ").Trim();
        s = Regex.Replace(s, @"^(the|a|an) ", "");
        return s;
    }

    // ---------------------------------------------------------------- season, poster

    public Task<SeasonDetails?> SeasonAsync(int tvId, int season, CancellationToken ct = default) =>
        Cached<SeasonDetails>($"season|{tvId}|{season}", async () =>
        {
            var root = await GetJson($"/tv/{tvId}/season/{season}", "", ct);
            if (root.ValueKind != JsonValueKind.Object) return null;
            var titles = new Dictionary<int, string>();
            if (root.TryGetProperty("episodes", out var eps))
                foreach (var e in eps.EnumerateArray())
                    if (e.TryGetProperty("episode_number", out var n) && n.ValueKind == JsonValueKind.Number && Str(e, "name") is { Length: > 0 } name)
                        titles[n.GetInt32()] = name;
            return new SeasonDetails(Str(root, "poster_path"), titles);
        });

    /// <summary>Downloads a poster once (by TMDb path) into <paramref name="folder"/>; returns the local file.</summary>
    public Task<string?> PosterFileAsync(string posterPath, string folder, CancellationToken ct = default) =>
        Cached<string>($"poster|{posterPath}", async () =>
        {
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(posterPath)))[..16] + ".jpg");
            if (!File.Exists(file))
            {
                var bytes = await http.GetByteArrayAsync(Img + "w780" + posterPath, ct);
                var tmp = file + ".part";
                await File.WriteAllBytesAsync(tmp, bytes, ct);
                File.Move(tmp, file, true);
            }
            return file;
        });

    public static string ThumbUrl(string posterPath) => Img + "w154" + posterPath;

    static string? Str(JsonElement e, string p) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public void Dispose() => http.Dispose();
}
