using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace VideoRenamer.Core;

/// <summary>A file sitting in the Recycle Bin: its data file ($R…) and its record ($I…) of where it came from.</summary>
public sealed record RecycledItem(string DataFile, string? InfoFile, string OriginalPath, DateTime DeletedUtc);

/// <summary>
/// Sends files to the Windows Recycle Bin instead of deleting them, and puts them back on Undo.
/// Only drives that really have a Recycle Bin are used (fixed local drives); elsewhere Windows would
/// delete permanently, so callers keep the original instead.
/// </summary>
public static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    const uint FO_DELETE = 3;
    const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

    static string TestBin => Path.Combine(AppSettings.DataFolder, ".trash");

    /// <summary>True when files on this path's drive go to a Recycle Bin (fixed local drives). Network shares and flash drives don't have one.</summary>
    public static bool IsSupported(string path)
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            var full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\")) return false; // UNC path: network share
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return false;
            return new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch { return false; }
    }

    /// <summary>
    /// Moves a file to the Recycle Bin and returns where it went (null if that can't be determined).
    /// If Windows would have to delete it permanently instead (for example it's bigger than the bin allows),
    /// Windows asks first; saying No leaves the file where it is and this throws.
    /// </summary>
    public static RecycledItem? Send(string file)
    {
        if (!File.Exists(file)) return null;
        string full = Path.GetFullPath(file);
        if (!OperatingSystem.IsWindows())
        {
            // Test stand-in: a .trash folder in the data folder.
            Directory.CreateDirectory(TestBin);
            var dest = Path.Combine(TestBin, Guid.NewGuid().ToString("N") + "_" + Path.GetFileName(file));
            File.Move(file, dest);
            File.WriteAllText(dest + ".origin", full);
            return new RecycledItem(dest, dest + ".origin", full, DateTime.UtcNow);
        }
        if (!IsSupported(full)) throw new IOException($"\"{Path.GetFileName(file)}\" is on a drive without a Recycle Bin.");

        var started = DateTime.UtcNow.AddSeconds(-5);
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = full + "\0\0", // double-null-terminated list
            // FOF_WANTNUKEWARNING makes Windows ask before permanently deleting a file it can't recycle
            // (for example one larger than the Recycle Bin's size limit). Without it, NOCONFIRMATION would delete silently.
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_SILENT | FOF_NOERRORUI,
        };
        int rc = SHFileOperation(ref op);
        if (rc != 0 || op.fAnyOperationsAborted || File.Exists(full))
            throw new IOException($"Couldn't move \"{Path.GetFileName(file)}\" to the Recycle Bin (code {rc}).");
        return Find(full, started);
    }

    /// <summary>The most recent Recycle Bin entry for <paramref name="originalPath"/>, deleted after <paramref name="since"/>.</summary>
    public static RecycledItem? Find(string originalPath, DateTime? since = null)
    {
        string full = Path.GetFullPath(originalPath);
        IEnumerable<RecycledItem> items;
        if (!OperatingSystem.IsWindows())
        {
            items = Directory.Exists(TestBin)
                ? Directory.GetFiles(TestBin, "*.origin").Select(o => new RecycledItem(o[..^7], o, File.ReadAllText(o), File.GetLastWriteTimeUtc(o)))
                : [];
        }
        else
        {
            string? dir = BinFolder(full);
            if (dir == null) return null;
            var list = new List<RecycledItem>();
            foreach (var info in Directory.EnumerateFiles(dir, "$I*"))
            {
                try
                {
                    var parsed = ParseInfoFile(File.ReadAllBytes(info));
                    if (parsed == null) continue;
                    var data = Path.Combine(dir, "$R" + Path.GetFileName(info)[2..]);
                    list.Add(new RecycledItem(data, info, parsed.Value.Path, parsed.Value.DeletedUtc));
                }
                catch { /* unreadable entry */ }
            }
            items = list;
        }
        return items.Where(i => string.Equals(i.OriginalPath, full, StringComparison.OrdinalIgnoreCase)
                             && (since == null || i.DeletedUtc >= since.Value)
                             && File.Exists(i.DataFile))
                    .OrderByDescending(i => i.DeletedUtc).FirstOrDefault();
    }

    /// <summary>
    /// Puts a recycled file back where it came from. Returns false (and changes nothing) if it's no longer in the
    /// Recycle Bin or something else now has its name.
    /// </summary>
    public static bool Restore(RecycledItem item)
    {
        if (!File.Exists(item.DataFile) || File.Exists(item.OriginalPath)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(item.OriginalPath)!);
        File.Move(item.DataFile, item.OriginalPath, overwrite: false); // same drive: an instant rename
        if (item.InfoFile != null) { try { File.Delete(item.InfoFile); } catch { } }
        ShellNotify.Created(item.OriginalPath);
        ShellNotify.Deleted(item.DataFile); // updates an open Recycle Bin window
        return true;
    }

    /// <summary>This user's Recycle Bin folder on the path's drive: X:\$Recycle.Bin\&lt;SID&gt;.</summary>
    static string? BinFolder(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var root = Path.GetPathRoot(path);
            var sid = WindowsIdentity.GetCurrent().User?.Value;
            if (root == null || sid == null) return null;
            var dir = Path.Combine(root, "$Recycle.Bin", sid);
            return Directory.Exists(dir) ? dir : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Reads a Recycle Bin record ($I file). Version 1 (Windows Vista–8.1): 8-byte version, 8-byte size,
    /// 8-byte FILETIME, then a 260-character path. Version 2 (Windows 10/11): the same, then a 4-byte path
    /// length in characters and the path.
    /// </summary>
    public static (string Path, DateTime DeletedUtc)? ParseInfoFile(byte[] b)
    {
        if (b.Length < 24) return null;
        long version = BitConverter.ToInt64(b, 0);
        var deleted = DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 16));
        string path;
        if (version == 2)
        {
            if (b.Length < 28) return null;
            int chars = BitConverter.ToInt32(b, 24);
            if (chars <= 0 || 28 + chars * 2 > b.Length) return null;
            path = Encoding.Unicode.GetString(b, 28, chars * 2);
        }
        else if (version == 1)
        {
            if (b.Length < 24 + 520) return null;
            path = Encoding.Unicode.GetString(b, 24, 520);
        }
        else return null;
        int nul = path.IndexOf('\0');
        if (nul >= 0) path = path[..nul];
        return path.Length > 0 ? (path, deleted) : null;
    }
}
