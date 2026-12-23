using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace VideoRenamer.Core;

public enum ItemState { Analyzing, Ready, NeedsLook, Problem, Waiting, Working, Done, Failed, Skipped, Cancelled }
public enum Tone { Neutral, Info, Success, Warning, Error }

public sealed record BatchOptions(string TvPattern, string MoviePattern, FolderLayout Layout, string? OutputFolder, bool KeepOriginals);

/// <summary>One video in the list. Raises change notifications so the window can bind to it directly.</summary>
public sealed class VideoItem : INotifyPropertyChanged
{
    public VideoItem(string source, string root)
    {
        Source = source; Root = root;
        Info = Naming.Parse(source);
    }

    public string Source { get; }
    /// <summary>The folder the user picked (or the file's folder); the library layout is built under it when no output folder is set.</summary>
    public string Root { get; }
    public MediaInfo Info { get; }
    public string OriginalName => Path.GetFileName(Source);
    public string SourceFolder => Path.GetDirectoryName(Source) ?? "";

    TmdbMatch? match; public TmdbMatch? Match { get => match; set => Set(ref match, value); }
    TmdbCandidate? chosen; public TmdbCandidate? Chosen { get => chosen; set { Set(ref chosen, value); Notify(nameof(MatchText)); } }
    string? episodeTitle; public string? EpisodeTitle { get => episodeTitle; set => Set(ref episodeTitle, value); }
    string? posterFile; public string? PosterFile { get => posterFile; set => Set(ref posterFile, value); }
    ProbeResult? probe; public ProbeResult? Probe { get => probe; set => Set(ref probe, value); }
    RemuxPlan? plan; public RemuxPlan? Plan { get => plan; set => Set(ref plan, value); }
    string newName = ""; public string NewName { get => newName; set { Set(ref newName, value); Notify(nameof(DestPath)); } }
    /// <summary>The user typed a name; it is no longer regenerated from the pattern.</summary>
    public bool CustomName { get; set; }
    /// <summary>The user picked the match in "Change match".</summary>
    public bool MatchConfirmed { get; set; }
    string destFolder = ""; public string DestFolder { get => destFolder; set { Set(ref destFolder, value); Notify(nameof(DestPath)); } }
    public string DestPath => Path.Combine(DestFolder, NewName);
    bool included = true; public bool IsIncluded { get => included; set => Set(ref included, value); }
    ItemState state = ItemState.Analyzing; public ItemState State { get => state; set { Set(ref state, value); Notify(nameof(StatusTone)); Notify(nameof(IsWorking)); } }
    public bool IsWorking => State == ItemState.Working;
    string status = "Analyzing…"; public string Status { get => status; set => Set(ref status, value); }
    double progress; public double Progress { get => progress; set => Set(ref progress, value); }
    public string? LookupError { get; set; }
    string? probeError; public string? ProbeError { get => probeError; set => Set(ref probeError, value); }

    public string MatchText => Chosen == null ? "No TMDb match" : $"{Chosen.Display} · {(Chosen.IsTv ? "TV" : "Movie")}";
    public string TypeText => Info.IsTv ? "TV" : "Movie";

    public Tone StatusTone => State switch
    {
        ItemState.Ready or ItemState.Done => Tone.Success,
        ItemState.NeedsLook or ItemState.Skipped or ItemState.Cancelled => Tone.Warning,
        ItemState.Problem or ItemState.Failed => Tone.Error,
        ItemState.Working => Tone.Info,
        _ => Tone.Neutral,
    };

    public bool CanConvert => IsIncluded && Plan?.CanConvert == true && State is ItemState.Ready or ItemState.NeedsLook;

    public NameParts Parts()
    {
        var c = Chosen;
        string name = c?.Name is { Length: > 0 } n ? n : Info.Title;
        int? year = c?.Year ?? Info.Year;
        return new NameParts(Info.IsTv, name, year, Info.Season, Info.Episodes, EpisodeTitle);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    void Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value; Notify(name);
    }
}

public static class Batch
{
    public const string MissingSource = "Original not found (moved, renamed or in the Recycle Bin)";
    /// <summary>Hidden folder (next to the output) where ffmpeg writes; Explorer never shows half-written files.</summary>
    public const string WorkFolderName = ".videorenamer-work";

    public static bool IsMp4(string p) => p.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);

    public static bool IsVideo(string p) => File.Exists(p) &&
        (p.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase));

    /// <summary>Video files under the given paths (folders are searched recursively), with the root each came from.</summary>
    public static List<(string file, string root)> Collect(IEnumerable<string> paths)
    {
        var list = new List<(string, string)>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
                list.AddRange(Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories)
                    .Where(f => IsVideo(f) && !Path.GetFileName(f).StartsWith(".~vr-") &&
                                !f.Contains(Path.DirectorySeparatorChar + WorkFolderName + Path.DirectorySeparatorChar))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Select(f => (f, p)));
            else if (IsVideo(p)) list.Add((p, Path.GetDirectoryName(p)!));
        }
        return list.DistinctBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Looks up each file on TMDb (cached per show/season), downloads posters once, and reads its tracks.
    /// Runs four files at a time. A rejected TMDb key stops further lookups and is reported via <paramref name="keyRejected"/>.
    /// </summary>
    public static async Task AnalyzeAsync(IReadOnlyList<VideoItem> items, TmdbClient? tmdb, BatchOptions opts, string posterFolder,
        Action<VideoItem> onUpdated, Action keyRejected, CancellationToken ct)
    {
        bool tmdbOff = tmdb == null || !tmdb.HasKey;
        using var gate = new SemaphoreSlim(4);
        var tasks = items.Select(async it =>
        {
            await gate.WaitAsync(ct);
            try
            {
                if (!tmdbOff) await LookupAsync(it, tmdb!, posterFolder, ct, () => { tmdbOff = true; keyRejected(); });
                try
                {
                    it.Probe = await MediaProbe.ProbeAsync(it.Source, ct);
                    // MP4s are only renamed and tagged; ffmpeg is used for MKV files only.
                    it.Plan = IsMp4(it.Source) ? MediaProbe.PlanRenameOnly(it.Probe) : MediaProbe.Plan(it.Probe);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { it.ProbeError = ex.Message; AppLog.Error($"Probe failed: {it.Source}", ex); }
                Refresh(it, opts);
                onUpdated(it);
            }
            finally { gate.Release(); }
        });
        await Task.WhenAll(tasks);
        RefreshAll(items, opts);
    }

    public static async Task LookupAsync(VideoItem it, TmdbClient tmdb, string posterFolder, CancellationToken ct, Action? onKeyRejected = null)
    {
        try
        {
            it.LookupError = null;
            var m = await tmdb.FindAsync(it.Info, ct);
            it.Match = m;
            await ApplyChoiceAsync(it, m.Best, tmdb, posterFolder, ct);
        }
        catch (TmdbKeyException) { onKeyRejected?.Invoke(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { it.LookupError = "TMDb lookup failed: " + ex.Message; AppLog.Error($"TMDb lookup failed for '{it.Info.Title}'", ex); }
    }

    /// <summary>Uses <paramref name="c"/> as the match: fetches the season (poster, episode titles) and the poster file.</summary>
    public static async Task ApplyChoiceAsync(VideoItem it, TmdbCandidate? c, TmdbClient tmdb, string posterFolder, CancellationToken ct)
    {
        it.Chosen = c;
        it.EpisodeTitle = null;
        it.PosterFile = null;
        if (c == null) return;
        string? poster = c.PosterPath;
        if (c.IsTv && it.Info.IsTv)
        {
            try
            {
                var season = await tmdb.SeasonAsync(c.Id, it.Info.Season, ct);
                if (season != null)
                {
                    poster = season.PosterPath ?? poster;
                    var titles = it.Info.Episodes.Select(e => season.EpisodeTitles.GetValueOrDefault(e)).Where(t => t != null).ToList();
                    if (titles.Count > 0) it.EpisodeTitle = string.Join(" & ", titles.Distinct());
                }
            }
            catch (TmdbKeyException) { throw; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { AppLog.Error($"Season lookup failed for {c.Name} S{it.Info.Season}", ex); }
        }
        if (poster != null)
        {
            try { it.PosterFile = await tmdb.PosterFileAsync(poster, posterFolder, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { AppLog.Error($"Poster download failed: {poster}", ex); }
        }
    }

    /// <summary>Recomputes the name, destination and state of one item from its match and the options.</summary>
    public static void Refresh(VideoItem it, BatchOptions o)
    {
        var parts = it.Parts();
        if (!it.CustomName) it.NewName = Naming.NewName(parts, o.TvPattern, o.MoviePattern);
        string root = !string.IsNullOrWhiteSpace(o.OutputFolder) ? o.OutputFolder!
                    : o.Layout == FolderLayout.Library ? it.Root : it.SourceFolder;
        it.DestFolder = Path.Combine(root, Naming.LibraryFolder(parts, o.Layout));

        if (!File.Exists(it.Source)) { it.State = ItemState.Problem; it.Status = MissingSource; return; }
        if (it.ProbeError != null) { it.State = ItemState.Problem; it.Status = "Can't read this file"; return; }
        if (it.Plan is { CanConvert: false }) { it.State = ItemState.Problem; it.Status = it.Plan.Problem!; return; }
        if (it.Plan == null) { it.State = ItemState.Analyzing; it.Status = "Analyzing…"; return; }
        (it.State, it.Status) = it.Match?.Quality switch
        {
            _ when it.LookupError != null => (ItemState.NeedsLook, "TMDb lookup failed, using the file name"),
            null => (ItemState.Ready, "Ready (no TMDb lookup)"),
            MatchQuality.Matched => (ItemState.Ready, "Matched"),
            MatchQuality.Ambiguous => (ItemState.NeedsLook, $"Several {(it.Info.IsTv ? "shows" : "movies")} have this name, check the match"),
            MatchQuality.Uncertain => (ItemState.NeedsLook, "Check the match"),
            _ => (ItemState.NeedsLook, "Not found on TMDb, using the file name"),
        };
        if (it.MatchConfirmed && it.State == ItemState.NeedsLook) (it.State, it.Status) = (ItemState.Ready, "Match chosen by you");
        if (it.CustomName && it.State == ItemState.NeedsLook) (it.State, it.Status) = (ItemState.Ready, "Name set by you");
    }

    /// <summary>Re-evaluates every item that hasn't been converted yet (after an edit, a new match or a settings change).</summary>
    public static void RefreshAll(IEnumerable<VideoItem> items, BatchOptions o)
    {
        var list = items.ToList();
        foreach (var it in list)
            if (it.State is not (ItemState.Done or ItemState.Working or ItemState.Waiting or ItemState.Analyzing)) Refresh(it, o);
        Validate(list);
    }

    /// <summary>Flags files that would end up with the same name, or whose name is already taken on disk. Call after Refresh.</summary>
    public static void Validate(IEnumerable<VideoItem> items)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in items)
        {
            if (!it.IsIncluded || it.State is not (ItemState.Ready or ItemState.NeedsLook)) continue;
            string dest = Path.GetFullPath(it.DestPath);
            bool inPlace = string.Equals(dest, Path.GetFullPath(it.Source), StringComparison.OrdinalIgnoreCase);
            if (!seen.Add(dest)) { it.State = ItemState.Problem; it.Status = "Same name as another file in the list"; }
            else if (!inPlace && File.Exists(dest)) { it.State = ItemState.Problem; it.Status = "A file with this name already exists"; }
        }
    }

    // ---------------------------------------------------------------- convert

    public sealed record ConvertSummary(int Done, int Failed, int Skipped, bool Cancelled);

    /// <summary>
    /// Converts the included items one at a time. Order of operations protects the originals:
    /// convert to a temporary file → move it into place (never overwriting) → only then send the original
    /// to the Recycle Bin (if "Keep originals" is off). Cancelling stops ffmpeg and deletes the temporary file.
    /// </summary>
    public static async Task<ConvertSummary> ConvertAsync(IReadOnlyList<VideoItem> items, BatchOptions o, UndoJournal journal,
        Action<VideoItem, int, int> onStart, CancellationToken ct)
    {
        var queue = items.Where(i => i.CanConvert).ToList();
        foreach (var it in queue) { it.State = ItemState.Waiting; it.Status = "Waiting"; it.Progress = 0; }
        int done = 0, failed = 0, skipped = 0;
        for (int n = 0; n < queue.Count; n++)
        {
            var it = queue[n];
            if (ct.IsCancellationRequested)
            {
                foreach (var rest in queue.Skip(n)) { rest.State = ItemState.Cancelled; rest.Status = "Cancelled"; }
                return new ConvertSummary(done, failed, skipped, true);
            }
            onStart(it, n, queue.Count);
            it.State = ItemState.Working; it.Status = it.Plan?.RenameOnly == true ? "Renaming…" : "Converting…"; it.Progress = 0;
            string? tmp = null;
            try
            {
                string dst = it.DestPath;
                string outDir = Path.GetDirectoryName(dst)!;
                bool inPlace = string.Equals(Path.GetFullPath(dst), Path.GetFullPath(it.Source), StringComparison.OrdinalIgnoreCase);
                if (!File.Exists(it.Source)) { it.State = ItemState.Failed; it.Status = MissingSource; failed++; AppLog.Info($"Skipped, original missing: {it.Source}"); continue; }
                if (!inPlace && File.Exists(dst)) { it.State = ItemState.Skipped; it.Status = "Skipped: a file with this name already exists"; skipped++; continue; }

                var prog = new Progress<double>(p => it.Progress = p);
                if (it.Plan!.RenameOnly)
                {
                    it.Status = await RenameMp4Async(it, o, journal, dst, inPlace, prog, ct);
                    it.Progress = 100;
                    it.State = ItemState.Done;
                    done++;
                    continue;
                }

                journal.EnsureFolder(outDir);
                tmp = Path.Combine(WorkFolder(outDir), $".~vr-{Guid.NewGuid():N}.mp4");
                string title = Path.GetFileNameWithoutExtension(it.NewName);
                var (ok, err, notes) = await Ffmpeg.Remux(it.Source, tmp, it.PosterFile, it.Plan!, it.Probe?.DurationSeconds ?? 0, title, prog, ct);
                if (!ok)
                {
                    TryDelete(tmp);
                    it.State = ItemState.Failed; it.Status = "Failed: " + err; failed++;
                    AppLog.Error($"Convert failed: {it.Source}\n{err}");
                    continue;
                }

                OriginalHandling handling;
                string extra = "";
                if (inPlace)
                {
                    // Same name as the original MP4: the original goes to the Recycle Bin first, then the new file takes its place.
                    if (!RecycleBin.IsSupported(it.Source))
                    {
                        TryDelete(tmp); tmp = null;
                        it.State = ItemState.Skipped; it.Status = "Skipped: already named correctly, and its drive has no Recycle Bin to hold the original";
                        skipped++; continue;
                    }
                    var rec = RecycleBin.Send(it.Source);
                    try { File.Move(tmp, dst, overwrite: false); ShellNotify.Created(dst); }
                    catch
                    {
                        if (rec != null) RecycleBin.Restore(rec); // put the original back
                        throw;
                    }
                    handling = OriginalHandling.ReplacedInPlace;
                }
                else
                {
                    File.Move(tmp, dst, overwrite: false);
                    ShellNotify.Created(dst);
                    handling = OriginalHandling.Kept;
                }
                tmp = null;
                if (!o.KeepOriginals && !inPlace) (handling, extra) = RecycleOriginal(it.Source);
                journal.Entries.Add(new JournalEntry(it.Source, dst, handling));
                journal.Save();

                it.Progress = 100;
                it.State = ItemState.Done;
                it.Status = (it.PosterFile != null ? "Done" : "Done, no poster") + (notes.Length > 0 ? $" ({notes})" : "") + extra;
                done++;
                AppLog.Info($"Converted: {it.Source} -> {dst} ({handling})");
            }
            catch (OperationCanceledException)
            {
                if (tmp != null) TryDelete(tmp);
                it.State = ItemState.Cancelled; it.Status = "Cancelled"; it.Progress = 0;
                foreach (var rest in queue.Skip(n + 1)) { rest.State = ItemState.Cancelled; rest.Status = "Cancelled"; }
                return new ConvertSummary(done, failed, skipped, true);
            }
            catch (Exception ex)
            {
                if (tmp != null) TryDelete(tmp);
                it.State = ItemState.Failed; it.Status = "Failed: " + ex.Message; failed++;
                AppLog.Error($"Convert failed: {it.Source}", ex);
            }
            finally { RemoveWorkFolder(Path.GetDirectoryName(it.DestPath)!); }
        }
        return new ConvertSummary(done, failed, skipped, false);
    }

    /// <summary>Sends an original to the Recycle Bin after its new file is in place; keeps it if that isn't possible.</summary>
    static (OriginalHandling handling, string note) RecycleOriginal(string source)
    {
        if (!RecycleBin.IsSupported(source)) return (OriginalHandling.Kept, " (original kept: its drive has no Recycle Bin)");
        try { RecycleBin.Send(source); ShellNotify.Deleted(source); return (OriginalHandling.Recycled, ""); }
        catch (Exception ex) { AppLog.Error("Recycle failed", ex); return (OriginalHandling.Kept, " (original kept: it couldn't go to the Recycle Bin)"); }
    }

    // ---------------------------------------------------------------- MP4: rename and tag, no ffmpeg

    /// <summary>
    /// An MP4 is never run through ffmpeg. It is renamed (moved, instantly, when it stays on the same drive and the
    /// original isn't kept) or copied when the original is kept or the destination is on another drive. Then the
    /// TMDb poster and the title are written into its metadata; the audio and video are not touched.
    /// Returns the status text.
    /// </summary>
    static async Task<string> RenameMp4Async(VideoItem it, BatchOptions o, UndoJournal journal, string dst, bool inPlace,
        IProgress<double> progress, CancellationToken ct)
    {
        string title = Path.GetFileNameWithoutExtension(it.NewName);
        if (inPlace)
        {
            string? n0 = await TagAsync(dst, it.PosterFile, title);
            AppLog.Info($"Tagged in place (name already correct): {dst}");
            return "Done, name was already correct" + TagNote(it, n0);
        }

        string outDir = Path.GetDirectoryName(dst)!;
        journal.EnsureFolder(outDir);

        if (!o.KeepOriginals && SameDrive(it.Source, outDir))
        {
            File.Move(it.Source, dst, overwrite: false);
            ShellNotify.Deleted(it.Source); ShellNotify.Created(dst);
            journal.Entries.Add(new JournalEntry(it.Source, dst, OriginalHandling.Renamed));
            journal.Save();
            string? n1 = await TagAsync(dst, it.PosterFile, title);
            AppLog.Info($"Renamed: {it.Source} -> {dst}");
            return "Done, renamed" + TagNote(it, n1);
        }

        // Keep the original, or another drive: copy into the hidden work folder, tag the copy, then move it into place.
        string? tmp = Path.Combine(WorkFolder(outDir), $".~vr-{Guid.NewGuid():N}.mp4");
        try
        {
            await CopyAsync(it.Source, tmp, progress, ct);
            string? n2 = await TagAsync(tmp, it.PosterFile, title);
            File.Move(tmp, dst, overwrite: false);
            tmp = null;
            ShellNotify.Created(dst);
            var (handling, extra) = o.KeepOriginals ? (OriginalHandling.Kept, "") : RecycleOriginal(it.Source);
            journal.Entries.Add(new JournalEntry(it.Source, dst, handling));
            journal.Save();
            AppLog.Info($"Copied and renamed: {it.Source} -> {dst} ({handling})");
            return "Done, renamed" + TagNote(it, n2) + extra;
        }
        finally { if (tmp != null) TryDelete(tmp); }
    }

    /// <summary>Writes the poster and title. A file that can't be tagged keeps its new name; the reason is returned.</summary>
    static async Task<string?> TagAsync(string file, string? poster, string title)
    {
        try
        {
            await Task.Run(() => Mp4Tagger.Write(file, poster, title));
            return null;
        }
        catch (Exception ex) when (ex is Mp4TagException or IOException or UnauthorizedAccessException)
        {
            AppLog.Error($"Couldn't add the poster/title to {file}", ex);
            return ex.Message;
        }
    }

    static string TagNote(VideoItem it, string? tagError) =>
        tagError != null ? $" (poster not added: {tagError})" : it.PosterFile == null ? ", no poster" : ", poster added";

    static bool SameDrive(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    static async Task CopyAsync(string src, string dst, IProgress<double> progress, CancellationToken ct)
    {
        const int Buf = 4 << 20;
        await using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, Buf, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None, Buf, FileOptions.Asynchronous);
        long total = input.Length, copied = 0;
        output.SetLength(total);
        var buffer = new byte[Buf];
        int read, lastPct = -1;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            copied += read;
            int pct = total > 0 ? (int)(copied * 100 / total) : 100;
            if (pct != lastPct) { progress.Report(pct); lastPct = pct; }
        }
        output.SetLength(copied);
    }

    static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

    /// <summary>Hidden work folder on the same drive as the output, so the finished file is moved into place instantly.</summary>
    static string WorkFolder(string outDir)
    {
        var dir = new DirectoryInfo(Path.Combine(outDir, WorkFolderName));
        if (!dir.Exists) dir.Create();
        try { dir.Attributes |= FileAttributes.Hidden; } catch { }
        return dir.FullName;
    }

    static void RemoveWorkFolder(string outDir)
    {
        try
        {
            var d = Path.Combine(outDir, WorkFolderName);
            if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
        }
        catch { }
    }
}
