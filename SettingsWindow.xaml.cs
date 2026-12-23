using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using VideoRenamer.Core;

namespace VideoRenamer;

public partial class SettingsWindow : Window
{
    readonly AppSettings settings;
    static readonly NameParts SampleTv = new(true, "Star Wars: Andor", 2022, 1, [3], "Reckoning");
    static readonly NameParts SampleMovie = new(false, "Mission: Impossible", 1996, 0, [], null);

    public SettingsWindow(AppSettings settings)
    {
        this.settings = settings;
        InitializeComponent();
        DaisyTheme.ApplyTitleBar(this);
        KeyBox.Password = settings.ApiKey;
        OutputBox.Text = settings.OutputFolder ?? "";
        LayoutFlat.IsChecked = settings.Layout == FolderLayout.Flat;
        LayoutLibrary.IsChecked = settings.Layout == FolderLayout.Library;
        KeepOriginals.IsChecked = settings.KeepOriginals;
        TvPattern.Text = settings.TvPattern;
        MoviePattern.Text = settings.MoviePattern;
        ThemeBox.SelectedItem = ThemeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == settings.Theme) ?? ThemeBox.Items[0];
        Attribution.Text = TmdbClient.Attribution;

        ShowKey.Click += (_, _) =>
        {
            bool show = ShowKey.IsChecked == true;
            if (show) KeyText.Text = KeyBox.Password; else KeyBox.Password = KeyText.Text;
            KeyText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            KeyBox.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        };
        CheckKey.Click += async (_, _) => await CheckKeyAsync();
        GetKeyLink.RequestNavigate += (_, e) => { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); e.Handled = true; };
        BrowseOutput.Click += (_, _) =>
        {
            var d = new OpenFolderDialog { Title = "Choose where converted files are saved" };
            if (Directory.Exists(OutputBox.Text)) d.InitialDirectory = OutputBox.Text;
            if (d.ShowDialog(this) == true) OutputBox.Text = d.FolderName;
        };
        ClearOutput.Click += (_, _) => OutputBox.Text = "";
        OutputBox.TextChanged += (_, _) => { OutputPlaceholder.Visibility = OutputBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; UpdateExamples(); };
        LayoutFlat.Checked += (_, _) => UpdateExamples();
        LayoutLibrary.Checked += (_, _) => UpdateExamples();
        TvPattern.TextChanged += (_, _) => UpdateExamples();
        MoviePattern.TextChanged += (_, _) => UpdateExamples();
        ResetPatterns.Click += (_, _) => { TvPattern.Text = Naming.DefaultTvPattern; MoviePattern.Text = Naming.DefaultMoviePattern; };
        SaveButton.Click += (_, _) => Save();
        OutputPlaceholder.Visibility = OutputBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateExamples();
    }

    string Key => (ShowKey.IsChecked == true ? KeyText.Text : KeyBox.Password).Trim();

    async Task CheckKeyAsync()
    {
        if (Key.Length == 0) { KeyStatus.Text = "Enter a key first."; return; }
        CheckKey.IsEnabled = false;
        KeyStatus.Text = "Checking…";
        using var c = new TmdbClient(Key);
        var r = await c.CheckKeyAsync();
        KeyStatus.Text = r switch
        {
            Core.KeyStatus.Valid => "✓ TMDb accepted this key.",
            Core.KeyStatus.Invalid => "TMDb didn't accept this key. Copy it again from themoviedb.org.",
            _ => "TMDb couldn't be reached. Check your internet connection.",
        };
        KeyStatus.SetResourceReference(TextBlock.ForegroundProperty, r == Core.KeyStatus.Valid ? "Success" : "Warning");
        CheckKey.IsEnabled = true;
    }

    void UpdateExamples()
    {
        if (TvExample == null || MovieExample == null || LayoutExample == null) return;
        TvExample.Text = "Example: " + Naming.NewName(SampleTv, TvPattern.Text, MoviePattern.Text);
        MovieExample.Text = "Example: " + Naming.NewName(SampleMovie, TvPattern.Text, MoviePattern.Text);
        var layout = LayoutLibrary.IsChecked == true ? FolderLayout.Library : FolderLayout.Flat;
        string root = OutputBox.Text.Trim().Length > 0 ? OutputBox.Text.Trim() : (layout == FolderLayout.Library ? "<the folder you added>" : "<next to each video>");
        LayoutExample.Text = layout == FolderLayout.Library
            ? $"{Path.Combine(root, Naming.LibraryFolder(SampleTv, layout), Naming.NewName(SampleTv, TvPattern.Text, MoviePattern.Text))}\n{Path.Combine(root, Naming.LibraryFolder(SampleMovie, layout), Naming.NewName(SampleMovie, TvPattern.Text, MoviePattern.Text))}"
            : $"{Path.Combine(root, Naming.NewName(SampleTv, TvPattern.Text, MoviePattern.Text))}\n{Path.Combine(root, Naming.NewName(SampleMovie, TvPattern.Text, MoviePattern.Text))}";
    }

    void Save()
    {
        string output = OutputBox.Text.Trim();
        if (output.Length > 0)
        {
            try { output = Path.GetFullPath(output); }
            catch { DialogWindow.Show(this, "That output folder isn't a valid path.", "Settings", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        }
        try { settings.ApiKey = Key; }
        catch (Exception ex) { DialogWindow.Show(this, "The key couldn't be saved securely: " + ex.Message, "Settings", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        settings.OutputFolder = output.Length > 0 ? output : null;
        settings.Layout = LayoutLibrary.IsChecked == true ? FolderLayout.Library : FolderLayout.Flat;
        settings.KeepOriginals = KeepOriginals.IsChecked == true;
        settings.TvPattern = string.IsNullOrWhiteSpace(TvPattern.Text) ? Naming.DefaultTvPattern : TvPattern.Text.Trim();
        settings.MoviePattern = string.IsNullOrWhiteSpace(MoviePattern.Text) ? Naming.DefaultMoviePattern : MoviePattern.Text.Trim();
        string theme = (string)((ComboBoxItem)ThemeBox.SelectedItem).Tag;
        if (theme != settings.Theme) { settings.Theme = theme; App.ApplyTheme(theme); }
        settings.Save();
        DialogResult = true;
    }
}
