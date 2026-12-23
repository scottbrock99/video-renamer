using System.Diagnostics;
using System.Windows;
using VideoRenamer.Core;

namespace VideoRenamer;

public partial class AboutWindow : Window
{
    /// <summary>The latest answer from GitHub, so the main window can keep its own notice in step.</summary>
    public UpdateResult? Result { get; private set; }

    public AboutWindow(AppSettings settings, UpdateResult? known, bool checkNow)
    {
        InitializeComponent();
        DaisyTheme.ApplyTitleBar(this);
        Attribution.Text = TmdbClient.Attribution;
        VersionText.Text = $"Version {UpdateChecker.Current}";
        AutoCheck.IsChecked = settings.CheckForUpdates;
        // Checked/Unchecked rather than Click, so screen readers and voice control work too.
        AutoCheck.Checked += (_, _) => { settings.CheckForUpdates = true; settings.Save(); };
        AutoCheck.Unchecked += (_, _) => { settings.CheckForUpdates = false; settings.Save(); };
        CheckButton.Click += async (_, _) => await CheckAsync();
        GetButton.Click += (_, _) => OpenInBrowser(Result?.PageUrl ?? UpdateChecker.ProjectUrl);
        ProjectButton.Click += (_, _) => OpenInBrowser(UpdateChecker.ProjectUrl);
        if (known != null) Show(known);
        else StatusText.Text = "See if there's a newer version.";
        if (checkNow) Loaded += async (_, _) => await CheckAsync();
    }

    async Task CheckAsync()
    {
        CheckButton.IsEnabled = false;
        StatusText.Text = "Checking…";
        try { Show(await UpdateChecker.CheckAsync()); }
        catch (Exception ex) { AppLog.Error("Update check failed", ex); StatusText.Text = "Couldn't check for updates. Check your internet connection and try again."; }
        finally { CheckButton.IsEnabled = true; }
    }

    void Show(UpdateResult r)
    {
        Result = r;
        StatusText.Text = r.IsNewer ? $"Version {r.Latest} is available." : "You have the latest version.";
        GetButton.Visibility = r.IsNewer ? Visibility.Visible : Visibility.Collapsed;
        CheckButton.Visibility = r.IsNewer ? Visibility.Collapsed : Visibility.Visible;
    }

    void OpenInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { StatusText.Text = $"Couldn't open your browser. The address is {url}"; }
    }
}
