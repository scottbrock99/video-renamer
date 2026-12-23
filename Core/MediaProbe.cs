using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace VideoRenamer.Core;

public enum StreamKind { Video, Audio, Subtitle, Attachment, Data, Cover }

public sealed record StreamInfo(int Index, StreamKind Kind, string Codec, string? Language, string? Title, int Channels, bool IsDefault, bool IsForced);

public sealed record ProbeResult(double DurationSeconds, IReadOnlyList<StreamInfo> Streams, int Chapters);

public enum TrackAction { Copy, ConvertToAac, ConvertToText, Drop }

/// <summary>What will happen to one track, in plain words for the detail pane.</summary>
public sealed record TrackPlan(StreamInfo Stream, TrackAction Action, string Description, string Outcome, bool IsWarning);

/// <summary>How a file will be processed. <see cref="RenameOnly"/>: an MP4 that is only renamed and tagged, never run through ffmpeg.</summary>
public sealed record RemuxPlan(IReadOnlyList<TrackPlan> Tracks, string? Problem, bool RenameOnly = false)
{
    public bool CanConvert => Problem == null;
    public TrackPlan? Video => Tracks.FirstOrDefault(t => t.Stream.Kind == StreamKind.Video && t.Action == TrackAction.Copy);
}

/// <summary>Reads a video's tracks with the bundled ffprobe and decides what MP4 can hold.</summary>
public static class MediaProbe
{
    public static string? ExePath => Tools.Find("ffprobe");

    public static async Task<ProbeResult> ProbeAsync(string file, CancellationToken ct = default)
    {
        var exe = ExePath ?? throw new InvalidOperationException("ffprobe was not found. Please reinstall Video Renamer.");
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        foreach (var a in new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", file })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        string json = await outTask, err = await errTask;
        if (p.ExitCode != 0) throw new InvalidOperationException(FirstLine(err) ?? "ffprobe couldn't read this file.");
        return Parse(json);
    }

    static string? FirstLine(string s) => s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);

    public static ProbeResult Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        double dur = 0;
        if (root.TryGetProperty("format", out var fmt) && fmt.TryGetProperty("duration", out var d) &&
            double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var dd)) dur = dd;
        var list = new List<StreamInfo>();
        if (root.TryGetProperty("streams", out var streams))
            foreach (var s in streams.EnumerateArray())
            {
                string type = Str(s, "codec_type") ?? "";
                string codec = Str(s, "codec_name") ?? "unknown";
                bool attachedPic = s.TryGetProperty("disposition", out var disp) && Int(disp, "attached_pic") == 1;
                var kind = type switch
                {
                    "video" when attachedPic => StreamKind.Cover,
                    "video" => StreamKind.Video,
                    "audio" => StreamKind.Audio,
                    "subtitle" => StreamKind.Subtitle,
                    "attachment" => StreamKind.Attachment,
                    _ => StreamKind.Data,
                };
                string? lang = null, title = null;
                if (s.TryGetProperty("tags", out var tags))
                {
                    foreach (var t in tags.EnumerateObject())
                    {
                        if (t.Name.Equals("language", StringComparison.OrdinalIgnoreCase)) lang = t.Value.GetString();
                        else if (t.Name.Equals("title", StringComparison.OrdinalIgnoreCase)) title = t.Value.GetString();
                    }
                }
                list.Add(new StreamInfo(Int(s, "index"), kind, codec, lang, title, Int(s, "channels"),
                    disp.ValueKind == JsonValueKind.Object && Int(disp, "default") == 1,
                    disp.ValueKind == JsonValueKind.Object && Int(disp, "forced") == 1));
            }
        int chapters = root.TryGetProperty("chapters", out var ch) ? ch.GetArrayLength() : 0;
        return new ProbeResult(dur, list, chapters);
    }

    static string? Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static int Int(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    // ---------------------------------------------------------------- planning

    static readonly HashSet<string> Mp4Video = new(StringComparer.OrdinalIgnoreCase)
        { "h264", "hevc", "av1", "vp9", "mpeg4", "mpeg2video", "mpeg1video" };
    static readonly HashSet<string> Mp4Audio = new(StringComparer.OrdinalIgnoreCase)
        { "aac", "mp3", "ac3", "eac3", "alac", "flac", "opus" };
    static readonly HashSet<string> TextSubs = new(StringComparer.OrdinalIgnoreCase)
        { "subrip", "srt", "ass", "ssa", "mov_text", "webvtt", "text" };

    /// <summary>
    /// An MP4 is already in the right format: it is renamed and gets the poster and title written into its
    /// metadata, but its tracks are left exactly as they are (ffmpeg never touches it).
    /// </summary>
    public static RemuxPlan PlanRenameOnly(ProbeResult probe)
    {
        var tracks = probe.Streams.Select(s => s.Kind == StreamKind.Cover
            ? new TrackPlan(s, TrackAction.Copy, Describe(s), "replaced by the TMDb poster", false)
            : new TrackPlan(s, TrackAction.Copy, Describe(s), "kept as is", false)).ToList();
        return new RemuxPlan(tracks, null, RenameOnly: true);
    }

    public static RemuxPlan Plan(ProbeResult probe)
    {
        var tracks = new List<TrackPlan>();
        string? problem = null;
        bool videoChosen = false;
        foreach (var s in probe.Streams)
        {
            string desc = Describe(s);
            switch (s.Kind)
            {
                case StreamKind.Video when !videoChosen:
                    videoChosen = true;
                    if (Mp4Video.Contains(s.Codec)) tracks.Add(new(s, TrackAction.Copy, desc, "copied", false));
                    else
                    {
                        tracks.Add(new(s, TrackAction.Drop, desc, "can't go in MP4", true));
                        problem = $"The video is {CodecName(s.Codec)}, which MP4 can't hold without re-encoding.";
                    }
                    break;
                case StreamKind.Video:
                    tracks.Add(new(s, TrackAction.Drop, desc, "extra video track, dropped", true));
                    break;
                case StreamKind.Audio when Mp4Audio.Contains(s.Codec):
                    tracks.Add(new(s, TrackAction.Copy, desc, "copied", false));
                    break;
                case StreamKind.Audio:
                    tracks.Add(new(s, TrackAction.ConvertToAac, desc, "converted to AAC", false));
                    break;
                case StreamKind.Subtitle when TextSubs.Contains(s.Codec):
                    tracks.Add(new(s, TrackAction.ConvertToText, desc, "kept", false));
                    break;
                case StreamKind.Subtitle:
                    tracks.Add(new(s, TrackAction.Drop, desc, "image subtitles can't go in MP4, dropped", true));
                    break;
                case StreamKind.Cover:
                    tracks.Add(new(s, TrackAction.Drop, desc, "replaced by the TMDb poster", false));
                    break;
                case StreamKind.Attachment:
                    tracks.Add(new(s, TrackAction.Drop, desc, "dropped (MP4 has no attachments)", false));
                    break;
                default:
                    tracks.Add(new(s, TrackAction.Drop, desc, "dropped", false));
                    break;
            }
        }
        if (!videoChosen) problem = "This file has no video track.";
        return new RemuxPlan(tracks, problem);
    }

    static string Describe(StreamInfo s)
    {
        string lang = s.Language is { Length: > 0 } l && l != "und" ? Language(l) + " " : "";
        string extra = s.Title is { Length: > 0 } t ? $" \"{t}\"" : "";
        string flags = (s.IsForced ? " forced" : "");
        return s.Kind switch
        {
            StreamKind.Video => $"Video: {CodecName(s.Codec)}",
            StreamKind.Audio => $"Audio: {lang}{CodecName(s.Codec)} {ChannelText(s.Channels)}{extra}".TrimEnd(),
            StreamKind.Subtitle => $"Subtitles: {lang}{CodecName(s.Codec)}{flags}{extra}",
            StreamKind.Cover => "Cover image",
            StreamKind.Attachment => $"Attachment ({s.Codec})",
            _ => $"Data ({s.Codec})",
        };
    }

    static string ChannelText(int ch) => ch switch { 0 => "", 1 => "mono", 2 => "stereo", 6 => "5.1", 8 => "7.1", _ => $"{ch} ch" };

    public static string CodecName(string c) => c.ToLowerInvariant() switch
    {
        "h264" => "H.264", "hevc" => "HEVC (H.265)", "av1" => "AV1", "vp9" => "VP9", "vp8" => "VP8", "mpeg4" => "MPEG-4",
        "mpeg2video" => "MPEG-2", "vc1" => "VC-1", "aac" => "AAC", "ac3" => "Dolby Digital", "eac3" => "Dolby Digital Plus",
        "truehd" => "Dolby TrueHD", "dts" => "DTS", "flac" => "FLAC", "opus" => "Opus", "vorbis" => "Vorbis", "mp3" => "MP3",
        "alac" => "ALAC", "subrip" => "SRT (text)", "ass" => "ASS (text)", "ssa" => "SSA (text)", "mov_text" => "text",
        "webvtt" => "WebVTT (text)", "hdmv_pgs_subtitle" => "PGS (image)", "dvd_subtitle" => "VobSub (image)",
        "dvb_subtitle" => "DVB (image)",
        _ when c.StartsWith("pcm_") => "PCM",
        _ => c,
    };

    static string Language(string code)
    {
        try
        {
            var ci = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
                .FirstOrDefault(c => c.ThreeLetterISOLanguageName.Equals(code, StringComparison.OrdinalIgnoreCase)
                                  || c.TwoLetterISOLanguageName.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (ci != null && ci.Name.Length > 0) return ci.EnglishName;
        }
        catch { }
        return code.ToUpperInvariant() switch { "GER" => "German", "FRE" => "French", "DUT" => "Dutch", "CHI" => "Chinese", "GRE" => "Greek", _ => code };
    }
}

/// <summary>Finds the bundled tools ({app}\ffmpeg\*.exe). VR_TOOLS overrides the folder (tests).</summary>
public static class Tools
{
    public static string? Find(string name)
    {
        string exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var dirs = new List<string>();
        if (Environment.GetEnvironmentVariable("VR_TOOLS") is { Length: > 0 } t) dirs.Add(t);
        dirs.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg"));
        dirs.Add(AppContext.BaseDirectory);
        return dirs.Select(d => Path.Combine(d, exe)).FirstOrDefault(File.Exists);
    }
}
