using System.Runtime.InteropServices;

namespace VideoRenamer.Core;

/// <summary>
/// Tells Windows Explorer about file changes straight away. Explorer otherwise notices files that arrive by
/// a move (as converted files do) only after a delay or a manual refresh, especially on the Desktop.
/// </summary>
public static class ShellNotify
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern void SHChangeNotify(int eventId, uint flags, string? item1, string? item2);

    const int SHCNE_CREATE = 0x2, SHCNE_DELETE = 0x4, SHCNE_MKDIR = 0x8, SHCNE_RMDIR = 0x10, SHCNE_UPDATEDIR = 0x1000;
    const uint SHCNF_PATHW = 0x5, SHCNF_FLUSHNOWAIT = 0x3000;

    static void Send(int ev, string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { SHChangeNotify(ev, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, Path.GetFullPath(path), null); } catch { }
    }

    public static void Created(string file) { Send(SHCNE_CREATE, file); FolderChanged(Path.GetDirectoryName(file)); }
    public static void Deleted(string file) { Send(SHCNE_DELETE, file); FolderChanged(Path.GetDirectoryName(file)); }
    public static void FolderCreated(string dir) => Send(SHCNE_MKDIR, dir);
    public static void FolderRemoved(string dir) => Send(SHCNE_RMDIR, dir);
    static void FolderChanged(string? dir) { if (!string.IsNullOrEmpty(dir)) Send(SHCNE_UPDATEDIR, dir); }
}
