using System.Text.Json;
using System.Text.Json.Serialization;

namespace VideoRenamer.Core;

/// <summary>Renamed: an MP4 that was moved to its new name (no copy was made); undo moves it back.</summary>
public enum OriginalHandling { Kept, Recycled, ReplacedInPlace, Renamed }

public sealed record JournalEntry(string Source, string Dest, [property: JsonConverter(typeof(JsonStringEnumConverter))] OriginalHandling Original);

/// <summary>
/// Records the last batch so it can be undone: converted files go to the Recycle Bin, folders the batch
/// created are removed if empty, and originals that were recycled can be restored from the Recycle Bin.
/// Saved after every file, so a crash mid-batch can still be undone.
/// </summary>
public sealed class UndoJournal
{
    public DateTime Started { get; set; } = DateTime.Now;
    public List<JournalEntry> Entries { get; set; } = new();
    public List<string> CreatedFolders { get; set; } = new();

    static string FilePath => Path.Combine(AppSettings.DataFolder, "last-batch.json");
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static UndoJournal? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var j = JsonSerializer.Deserialize<UndoJournal>(File.ReadAllText(FilePath));
            return j is { Entries.Count: > 0 } ? j : null;
        }
        catch (Exception ex) { AppLog.Error("Could not read the undo journal", ex); return null; }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataFolder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex) { AppLog.Error("Could not save the undo journal", ex); }
    }

    public static void Clear() { try { File.Delete(FilePath); } catch { } }

    /// <summary>Creates a folder (and parents), remembering the ones that didn't exist yet.</summary>
    public void EnsureFolder(string dir)
    {
        var missing = new List<string>();
        for (var d = Path.GetFullPath(dir); !string.IsNullOrEmpty(d) && !Directory.Exists(d); d = Path.GetDirectoryName(d)!)
            missing.Add(d);
        Directory.CreateDirectory(dir);
        foreach (var m in missing.AsEnumerable().Reverse()) ShellNotify.FolderCreated(m);
        foreach (var m in missing) if (!CreatedFolders.Contains(m, StringComparer.OrdinalIgnoreCase)) CreatedFolders.Add(m);
    }

    public sealed record UndoResult(int Removed, int Restored, int LeftInPlace, int Missing, int Failed, int Renamed = 0);

    /// <summary>
    /// Undoes the batch, newest first. For each file:
    /// - original kept: the converted file goes to the Recycle Bin;
    /// - MP4 renamed (no copy made): it is renamed back (the poster and title stay in its metadata);
    /// - original recycled: the original is restored from the Recycle Bin first, and only then is the converted
    ///   file removed. If the original can't be restored (Recycle Bin emptied, or its name is taken), the converted
    ///   file is left where it is, because it's now the only copy.
    /// Folders the batch created are removed if they end up empty.
    /// </summary>
    public UndoResult Undo()
    {
        int removed = 0, restored = 0, left = 0, missing = 0, failed = 0, renamed = 0;
        var since = Started.ToUniversalTime().AddMinutes(-2);
        var remaining = new List<JournalEntry>();
        foreach (var e in Entries.AsEnumerable().Reverse())
        {
            try
            {
                switch (e.Original)
                {
                    case OriginalHandling.Kept:
                        if (!File.Exists(e.Dest)) { missing++; break; }
                        RemoveConverted(e.Dest); removed++;
                        break;

                    case OriginalHandling.Recycled:
                    {
                        var item = File.Exists(e.Source) ? null : RecycleBin.Find(e.Source, since);
                        if (item == null || !RecycleBin.Restore(item))
                        {
                            left++; remaining.Add(e);
                            AppLog.Info($"Undo: original not restorable, kept {e.Dest}");
                            break;
                        }
                        restored++; AppLog.Info($"Undo: restored {e.Source}");
                        if (File.Exists(e.Dest)) { RemoveConverted(e.Dest); removed++; } else missing++;
                        break;
                    }

                    case OriginalHandling.Renamed:
                        // Only the name (and the poster/title tags) changed: give the file its old name back.
                        if (!File.Exists(e.Dest)) { missing++; break; }
                        if (File.Exists(e.Source)) { left++; remaining.Add(e); AppLog.Info($"Undo: {e.Source} exists again, kept {e.Dest}"); break; }
                        Directory.CreateDirectory(Path.GetDirectoryName(e.Source)!);
                        File.Move(e.Dest, e.Source, overwrite: false);
                        ShellNotify.Deleted(e.Dest); ShellNotify.Created(e.Source);
                        renamed++; AppLog.Info($"Undo: renamed {e.Dest} back to {e.Source}");
                        break;

                    case OriginalHandling.ReplacedInPlace:
                    {
                        // The converted file has the original's name: find the original first, then swap them.
                        var item = RecycleBin.Find(e.Source, since);
                        if (item == null) { left++; remaining.Add(e); AppLog.Info($"Undo: original not in the Recycle Bin, kept {e.Dest}"); break; }
                        if (File.Exists(e.Dest)) { RemoveConverted(e.Dest); removed++; }
                        if (RecycleBin.Restore(item)) { restored++; AppLog.Info($"Undo: restored {e.Source}"); }
                        else { failed++; remaining.Add(e); }
                        break;
                    }
                }
            }
            catch (Exception ex) { failed++; remaining.Add(e); AppLog.Error($"Undo failed for {e.Dest}", ex); }
        }
        // Remove folders this batch created, deepest first, only if they are now empty.
        foreach (var d in CreatedFolders.OrderByDescending(x => x.Length))
            try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) { Directory.Delete(d); ShellNotify.FolderRemoved(d); } } catch { }
        if (failed == 0) Clear();
        else { Entries = remaining.AsEnumerable().Reverse().ToList(); Save(); }
        return new UndoResult(removed, restored, left, missing, failed, renamed);
    }

    /// <summary>Recycle Bin when the drive has one; otherwise deleted (its original still exists).</summary>
    static void RemoveConverted(string file)
    {
        if (RecycleBin.IsSupported(file)) RecycleBin.Send(file);
        else File.Delete(file);
        ShellNotify.Deleted(file);
    }
}
