using System.Diagnostics;
using System.Text;

namespace VideoRenamer.Core;

/// <summary>Runs the bundled ffmpeg (installed to {app}\ffmpeg\ffmpeg.exe).</summary>
public static class Ffmpeg
{
    public static string? ExePath => Tools.Find("ffmpeg");

    /// <summary>
    /// Runs ffmpeg, reporting 0-100 % from "-progress pipe:1" against <paramref name="durationSec"/>.
    /// stdin is closed and both pipes are drained so ffmpeg can never hang; cancelling kills it.
    /// </summary>
    static async Task<(bool ok, string err)> Run(IReadOnlyList<string> args, double durationSec, IProgress<double>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ExePath ?? throw new InvalidOperationException("ffmpeg was not found. Please reinstall Video Renamer."))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        var errText = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (errText) errText.AppendLine(e.Data); };
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null || progress == null) return;
            // out_time_us / out_time_ms are both microseconds in ffmpeg's progress output.
            if (durationSec > 0 && (e.Data.StartsWith("out_time_us=") || e.Data.StartsWith("out_time_ms=")) &&
                long.TryParse(e.Data[(e.Data.IndexOf('=') + 1)..], out long us) && us >= 0)
                progress.Report(Math.Clamp(us / 1_000_000.0 / durationSec * 100, 0, 100));
            else if (e.Data == "progress=end") progress.Report(100);
        };
        p.Start();
        p.StandardInput.Close();
        p.BeginErrorReadLine(); p.BeginOutputReadLine();
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            try { p.WaitForExit(5000); } catch { }
            throw;
        }
        p.WaitForExit(); // flushes the async readers
        string err;
        lock (errText) err = errText.ToString().Trim();
        var lines = err.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("Input #") &&
            !l.StartsWith("Duration:") && !l.StartsWith("Stream #") && !l.StartsWith("Metadata:")).ToList();
        return (p.ExitCode == 0, lines.Count > 0 ? lines[^1] : err);
    }

    sealed record Attempt(bool AllAudioToAac, bool KeepSubs, bool Poster, string Label);

    /// <summary>
    /// Lossless remux to MP4 following <paramref name="plan"/>: video copied (never re-encoded), audio copied or
    /// converted to AAC per track, text subtitles kept, image subtitles dropped, TMDb poster embedded.
    /// If the planned run fails it retries with all audio as AAC, then without subtitles, then without the poster.
    /// </summary>
    public static async Task<(bool ok, string err, string notes)> Remux(string src, string dst, string? poster, RemuxPlan plan,
        double durationSec, string? title, IProgress<double>? progress, CancellationToken ct)
    {
        if (!plan.CanConvert) return (false, plan.Problem!, "");
        var attempts = new List<Attempt> { new(false, true, poster != null, "as planned") };
        if (plan.Tracks.Any(t => t.Stream.Kind == StreamKind.Audio && t.Action == TrackAction.Copy))
            attempts.Add(new(true, true, poster != null, "all audio converted to AAC"));
        if (plan.Tracks.Any(t => t.Action == TrackAction.ConvertToText))
            attempts.Add(new(true, false, poster != null, "subtitles left out"));
        if (poster != null) attempts.Add(new(true, false, false, "without the poster"));

        (bool ok, string err) last = (false, "");
        foreach (var at in attempts)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(0);
            var args = BuildArgs(src, dst, at.Poster ? poster : null, plan, at.AllAudioToAac, at.KeepSubs, title);
            last = await Run(args, durationSec, progress, ct);
            if (last.ok)
            {
                AppLog.Info($"Remux ok ({at.Label}): {Path.GetFileName(src)}");
                return (true, "", at == attempts[0] ? "" : $"Converted with {at.Label}");
            }
            AppLog.Info($"Remux attempt failed ({at.Label}) for {Path.GetFileName(src)}: {last.err}");
            try { if (File.Exists(dst)) File.Delete(dst); } catch { }
        }
        return (false, last.err, "");
    }

    public static List<string> BuildArgs(string src, string dst, string? poster, RemuxPlan plan, bool allAudioToAac, bool keepSubs, string? title)
    {
        var a = new List<string> { "-nostdin", "-y", "-hide_banner", "-loglevel", "error", "-nostats", "-progress", "pipe:1", "-i", src };
        if (poster != null) a.AddRange(["-i", poster]);

        var video = plan.Video!;
        a.AddRange(["-map", $"0:{video.Stream.Index}"]);
        var audio = plan.Tracks.Where(t => t.Stream.Kind == StreamKind.Audio && t.Action != TrackAction.Drop).ToList();
        foreach (var t in audio) a.AddRange(["-map", $"0:{t.Stream.Index}"]);
        var subs = keepSubs ? plan.Tracks.Where(t => t.Action == TrackAction.ConvertToText).ToList() : [];
        foreach (var t in subs) a.AddRange(["-map", $"0:{t.Stream.Index}"]);
        if (poster != null) a.AddRange(["-map", "1:0"]);

        a.AddRange(["-c:v:0", "copy"]);
        // Apple players (and some TVs) only play HEVC in MP4 when it is tagged hvc1.
        if (video.Stream.Codec.Equals("hevc", StringComparison.OrdinalIgnoreCase)) a.AddRange(["-tag:v:0", "hvc1"]);
        for (int i = 0; i < audio.Count; i++)
        {
            var t = audio[i];
            if (allAudioToAac || t.Action == TrackAction.ConvertToAac)
            {
                int ch = t.Stream.Channels;
                string rate = ch <= 2 ? "192k" : ch <= 6 ? "384k" : "512k";
                a.AddRange([$"-c:a:{i}", "aac", $"-b:a:{i}", rate]);
            }
            else a.AddRange([$"-c:a:{i}", "copy"]);
        }
        for (int i = 0; i < subs.Count; i++) a.AddRange([$"-c:s:{i}", "mov_text"]);
        if (poster != null) a.AddRange(["-c:v:1", "mjpeg", "-disposition:v:1", "attached_pic"]);

        a.AddRange(["-map_metadata", "0", "-map_chapters", "0"]);
        if (!string.IsNullOrWhiteSpace(title)) a.AddRange(["-metadata", $"title={title}"]);
        a.AddRange(["-movflags", "+faststart", "-f", "mp4", dst]);
        return a;
    }
}
