using System.Text.RegularExpressions;

namespace VideoRenamer.Core;

public sealed class MediaInfo
{
    public bool IsTv; public string Title = ""; public int? Year;
    public int Season; public List<int> Episodes = new();
}

/// <summary>Everything a name pattern can use.</summary>
public sealed record NameParts(bool IsTv, string Name, int? Year, int Season, IReadOnlyList<int> Episodes, string? EpisodeTitle);

public enum FolderLayout { Flat, Library }

public static class Naming
{
    public const string DefaultTvPattern = "{n} {s00e00}";
    public const string DefaultMoviePattern = "{n} ({y})";

    // FileBot n.colon(' - ') + Windows-safe cleanup
    public static string Colon(string n)
    {
        n = Regex.Replace(n, @"\s*:\s*", " - ");
        n = Regex.Replace(n, "[<>\"/\\\\|?*\\x00-\\x1F]", "");
        return Regex.Replace(n, @"\s{2,}", " ").Trim(' ', '.');
    }

    public static string S00E00(int s, IEnumerable<int> eps) =>
        $"S{s:00}" + string.Concat(eps.Select(e => $"E{e:00}"));

    static readonly Regex Junk = new(@"\b(2160p|1080p|720p|480p|4k|uhd|hdr|bluray|blu-ray|brrip|web-?dl|webrip|hdtv|x264|x265|h\.?264|h\.?265|hevc|aac|ac3|dts|remux|proper|repack|extended|unrated|10bit|ddp?5\.1|atmos)\b.*", RegexOptions.IgnoreCase);

    /// <summary>File-name parsing (SxxExx / 1x02 / year), unchanged from 1.1.</summary>
    public static MediaInfo Parse(string path)
    {
        var t = Regex.Replace(Path.GetFileNameWithoutExtension(path), @"[._]+", " ");
        var m = Regex.Match(t, @"\b[Ss](\d{1,2})[ ._-]?((?:[Ee]\d{1,3}[ -]?)+)");
        if (!m.Success) m = Regex.Match(t, @"\b(\d{1,2})x(\d{2,3})\b");
        if (m.Success)
        {
            var info = new MediaInfo { IsTv = true, Season = int.Parse(m.Groups[1].Value) };
            info.Episodes = Regex.Matches(m.Groups[2].Value, @"\d+").Select(x => int.Parse(x.Value)).ToList();
            var title = t[..m.Index];
            var y = Regex.Match(title, @"\(?\b((?:19|20)\d{2})\b\)?\s*$");
            if (y.Success) { info.Year = int.Parse(y.Groups[1].Value); title = title[..y.Index]; }
            info.Title = title.Trim(' ', '-', '(', '[');
            return info;
        }
        var movie = new MediaInfo();
        var years = Regex.Matches(t, @"\(?\b((?:19|20)\d{2})\b\)?");
        var last = years.Count > 0 ? years[^1] : null;
        if (last != null && last.Index > 0) { movie.Title = t[..last.Index]; movie.Year = int.Parse(last.Groups[1].Value); }
        else movie.Title = Junk.Replace(t, "");
        movie.Title = movie.Title.Trim(' ', '-', '(', '[');
        return movie;
    }

    /// <summary>
    /// Fills a pattern. Tokens: {n} name, {y} year, {s00e00} S01E02, {s} season, {e} episode, {t} episode title.
    /// Brackets/dashes left empty by a missing value are tidied away, e.g. "{n} ({y})" with no year gives "Name".
    /// </summary>
    public static string Format(string pattern, NameParts p)
    {
        if (string.IsNullOrWhiteSpace(pattern)) pattern = p.IsTv ? DefaultTvPattern : DefaultMoviePattern;
        string s = pattern
            .Replace("{s00e00}", p.IsTv ? S00E00(p.Season, p.Episodes) : "", StringComparison.OrdinalIgnoreCase)
            .Replace("{n}", p.Name, StringComparison.OrdinalIgnoreCase)
            .Replace("{y}", p.Year?.ToString() ?? "", StringComparison.OrdinalIgnoreCase)
            .Replace("{s}", p.IsTv ? p.Season.ToString() : "", StringComparison.OrdinalIgnoreCase)
            .Replace("{e}", p.IsTv ? string.Join("-", p.Episodes) : "", StringComparison.OrdinalIgnoreCase)
            .Replace("{t}", p.EpisodeTitle ?? "", StringComparison.OrdinalIgnoreCase);
        s = Regex.Replace(s, @"\(\s*\)|\[\s*\]", "");          // empty brackets
        s = Regex.Replace(s, @"(\s*-\s*){2,}", " - ");          // doubled separators
        s = Regex.Replace(s, @"^\s*-\s*|\s*-\s*$", "");         // dangling separators
        s = Colon(s);
        return s.Length == 0 ? Colon(p.Name) : s;
    }

    public static string NewName(NameParts p, string tvPattern, string moviePattern) =>
        Format(p.IsTv ? tvPattern : moviePattern, p) + ".mp4";

    /// <summary>
    /// Sub-folder under the output root for the library layout used by Plex, Jellyfin and Emby:
    /// "Show (Year)\Season 01" for TV and "Movie (Year)" for films. Empty for the flat layout.
    /// </summary>
    public static string LibraryFolder(NameParts p, FolderLayout layout)
    {
        if (layout != FolderLayout.Library) return "";
        string show = Colon(p.Year.HasValue ? $"{p.Name} ({p.Year})" : p.Name);
        return p.IsTv ? Path.Combine(show, $"Season {p.Season:00}") : show;
    }
}
