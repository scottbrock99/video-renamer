using System.Diagnostics;

namespace VideoRenamer.Core;

/// <summary>Simple daily log files in %LOCALAPPDATA%\VideoRenamer\logs (kept 30 days).</summary>
public static class AppLog
{
    static readonly object Gate = new();

    public static string Folder => Path.Combine(AppSettings.DataFolder, "logs");

    public static void Info(string message) => Write("INFO", message, null);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                string file = Path.Combine(Folder, $"log-{DateTime.Now:yyyy-MM-dd}.txt");
                string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
                if (ex != null) line += Environment.NewLine + ex;
                File.AppendAllText(file, line + Environment.NewLine);
            }
        }
        catch { /* logging must never crash the app */ }
    }

    public static void Cleanup(int keepDays = 30)
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var f in Directory.EnumerateFiles(Folder, "log-*.txt"))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-keepDays)) File.Delete(f);
        }
        catch { }
    }

    public static void OpenFolder()
    {
        Directory.CreateDirectory(Folder);
        Process.Start(new ProcessStartInfo { FileName = Folder, UseShellExecute = true });
    }
}
