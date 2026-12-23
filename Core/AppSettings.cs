using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VideoRenamer.Core;

/// <summary>User settings saved to %LOCALAPPDATA%\VideoRenamer\settings.json (same file as 1.x, upgraded in place).</summary>
public sealed class AppSettings
{
    /// <summary>1.0/1.1 stored the key in plain text. It is read once, encrypted, and cleared.</summary>
    public string? TmdbApiKey { get; set; }
    /// <summary>The TMDb key encrypted for this Windows user (DPAPI); unreadable on other accounts or PCs.</summary>
    public string? TmdbApiKeyProtected { get; set; }
    public string? OutputFolder { get; set; }
    public bool KeepOriginals { get; set; } = true;
    public string? LastFolder { get; set; }
    public List<string> RecentSources { get; set; } = new();
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FolderLayout Layout { get; set; } = FolderLayout.Flat;
    public string TvPattern { get; set; } = Naming.DefaultTvPattern;
    public string MoviePattern { get; set; } = Naming.DefaultMoviePattern;
    /// <summary>System, Light or Dark.</summary>
    public string Theme { get; set; } = "System";
    /// <summary>Ask GitHub for a newer version each time the app starts.</summary>
    public bool CheckForUpdates { get; set; } = true;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool WindowMaximized { get; set; }

    public static string DataFolder =>
        Environment.GetEnvironmentVariable("VR_DATA") is { Length: > 0 } d ? d :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VideoRenamer");

    static string FilePath => Path.Combine(DataFolder, "settings.json");
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("VideoRenamer.TMDb");

    [JsonIgnore]
    public string ApiKey
    {
        get
        {
            if (!string.IsNullOrEmpty(TmdbApiKeyProtected) && OperatingSystem.IsWindows())
            {
                try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(TmdbApiKeyProtected), Entropy, DataProtectionScope.CurrentUser)); }
                catch (Exception ex) { AppLog.Error("The saved TMDb key couldn't be decrypted (different Windows user?)", ex); return ""; }
            }
            return TmdbApiKey ?? "";
        }
        set
        {
            value = (value ?? "").Trim();
            if (OperatingSystem.IsWindows())
            {
                TmdbApiKeyProtected = value.Length == 0 ? null
                    : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
                TmdbApiKey = null;
            }
            else TmdbApiKey = value; // tests on other systems
        }
    }

    public static AppSettings Load()
    {
        AppSettings s = new();
        try
        {
            if (File.Exists(FilePath))
                s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception ex) { AppLog.Error("Could not read settings; using defaults", ex); }
        // Upgrade from 1.x: encrypt a plain-text key.
        if (!string.IsNullOrEmpty(s.TmdbApiKey) && OperatingSystem.IsWindows()) { s.ApiKey = s.TmdbApiKey; s.Save(); }
        if (string.IsNullOrWhiteSpace(s.TvPattern)) s.TvPattern = Naming.DefaultTvPattern;
        if (string.IsNullOrWhiteSpace(s.MoviePattern)) s.MoviePattern = Naming.DefaultMoviePattern;
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex) { AppLog.Error("Could not save settings", ex); }
    }

    public void AddRecent(string path)
    {
        RecentSources.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentSources.Insert(0, path);
        if (RecentSources.Count > 8) RecentSources.RemoveRange(8, RecentSources.Count - 8);
    }
}
