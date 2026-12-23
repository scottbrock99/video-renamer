using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using VideoRenamer.Core;

namespace VideoRenamer;

public partial class MainWindow : Window
{
    readonly AppSettings settings;
    readonly ObservableCollection<VideoItem> items = new();
    readonly string posterFolder = Path.Combine(Path.GetTempPath(), "VideoRenamer", "posters");
    TmdbClient? tmdb;
    CancellationTokenSource? cts;
    bool busy, converting, keyRejected, closingAfterCancel;
    int analyzing;
    Action? bannerAction;
    UpdateResult? update; // last answer from the update check, if any

    public MainWindow(AppSettings settings)
    {
        this.settings = settings;
        InitializeComponent();
        DaisyTheme.ApplyTitleBar(this);
        RestorePlacement();
        FileList.ItemsSource = items;
        RebuildTmdb();
        UpdateThemeChecks();
        Wire();
        RefreshRecent();
        UpdateUndoButton();
        UpdateUi();
        Loaded += async (_, _) => await StartupChecksAsync();
        Loaded += async (_, _) => await CheckForUpdatesQuietlyAsync();
        _ = Task.Run(() =>
        {
            // Posters are cached between runs; drop ones not used for 30 days.
            try { foreach (var f in Directory.EnumerateFiles(posterFolder)) if (File.GetLastAccessTime(f) < DateTime.Now.AddDays(-30)) File.Delete(f); } catch { }
        });
    }

    BatchOptions Options => new(settings.TvPattern, settings.MoviePattern, settings.Layout,
        string.IsNullOrWhiteSpace(settings.OutputFolder) ? null : settings.OutputFolder, settings.KeepOriginals);

    void RebuildTmdb()
    {
        tmdb?.Dispose();
        string key = settings.ApiKey;
        tmdb = key.Length > 0 ? new TmdbClient(key) : null;
        keyRejected = false;
    }

    // =================================================================== wiring

    void Wire()
    {
        AddFolderButton.Click += (_, _) => AddFolderDialog();
        EmptyAddFolder.Click += (_, _) => AddFolderDialog();
        AddFilesButton.Click += (_, _) => AddFilesDialog();
        EmptyAddFiles.Click += (_, _) => AddFilesDialog();
        SettingsButton.Click += (_, _) => OpenSettings();
        UndoButton.Click += async (_, _) => await UndoAsync();
        MoreButton.Click += (_, _) => { MoreMenu.PlacementTarget = MoreButton; MoreMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; MoreMenu.IsOpen = true; };
        MenuLogs.Click += (_, _) => { try { Directory.CreateDirectory(AppLog.Folder); Process.Start(new ProcessStartInfo(AppLog.Folder) { UseShellExecute = true }); } catch (Exception ex) { ShowBanner(Tone.Error, "The log folder couldn't be opened. " + ex.Message); } };
        foreach (var m in new[] { MenuThemeSystem, MenuThemeLight, MenuThemeDark })
            m.Click += (s, _) => { settings.Theme = (string)((MenuItem)s).Tag; settings.Save(); App.ApplyTheme(settings.Theme); UpdateThemeChecks(); };
        MenuShortcuts.Click += (_, _) => ShowShortcuts();
        MenuAbout.Click += (_, _) => ShowAbout();
        MenuUpdates.Click += (_, _) => ShowAbout(checkNow: true);
        UpdateButton.Click += (_, _) => ShowAbout();

        RefreshButton.Click += async (_, _) => await RelookupAsync(items.Where(i => i.State != ItemState.Done).ToList());
        ClearButton.Click += (_, _) => ClearList();
        SelectAll.Click += (_, _) =>
        {
            bool on = SelectAll.IsChecked == true;
            foreach (var it in items.Where(i => i.State != ItemState.Done)) it.IsIncluded = on;
            Batch.RefreshAll(items, Options); UpdateUi();
        };
        FileList.SelectionChanged += (_, _) => ShowDetails();
        FileList.KeyDown += (_, e) => { if (e.Key == Key.Delete) { RemoveSelected(); e.Handled = true; } };
        CtxRemove.Click += (_, _) => RemoveSelected();
        CtxChangeMatch.Click += async (_, _) => await ChangeMatchAsync();
        CtxOpenFolder.Click += (_, _) =>
        {
            if (FileList.SelectedItem is VideoItem it)
            {
                string target = File.Exists(it.DestPath) ? it.DestPath : it.Source;
                if (File.Exists(target)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
            }
        };
        ChangeMatchButton.Click += async (_, _) => await ChangeMatchAsync();
        NameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyName(); e.Handled = true; } };
        NameBox.LostKeyboardFocus += (_, _) => ApplyName();
        ResetNameButton.Click += (_, _) =>
        {
            if (FileList.SelectedItem is not VideoItem it) return;
            it.CustomName = false;
            Batch.RefreshAll(items, Options); ShowDetails(); UpdateUi();
        };

        ConvertButton.Click += async (_, _) => await ConvertAsync();
        CancelButton.Click += (_, _) => CancelWork();
        BannerClose.Click += (_, _) => Banner.Visibility = Visibility.Collapsed;
        BannerAction.Click += (_, _) => bannerAction?.Invoke();

        DragEnter += OnDragOver; DragOver += OnDragOver;
        DragLeave += (_, _) => DropOverlay.Visibility = Visibility.Collapsed;
        Drop += (_, e) =>
        {
            DropOverlay.Visibility = Visibility.Collapsed;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddSources(paths);
        };
        PreviewKeyDown += OnKeyDown;
        Closing += OnClosing;
    }

    // =================================================================== start-up

    async Task StartupChecksAsync()
    {
        if (Ffmpeg.ExePath == null || MediaProbe.ExePath == null)
        {
            ShowBanner(Tone.Error, "ffmpeg wasn't found next to Video Renamer. Please reinstall it.");
            return;
        }
        if (tmdb == null) { ShowKeyBanner(); return; }
        var status = await tmdb.CheckKeyAsync();
        if (status == KeyStatus.Invalid) { keyRejected = true; ShowBanner(Tone.Error, "TMDb didn't accept your API key, so titles and posters can't be looked up.", "Open settings", OpenSettings); }
        else if (status == KeyStatus.Unreachable) ShowBanner(Tone.Warning, "TMDb can't be reached right now. Files will use names from the file name until you refresh matches.");
    }

    void ShowKeyBanner() => ShowBanner(Tone.Info,
        "Add your free TMDb API key to get official titles, episode names and posters.", "Add key", OpenSettings);

    // =================================================================== adding files

    void AddFolderDialog()
    {
        var d = new OpenFolderDialog { Title = "Add a folder of videos (subfolders are included)", Multiselect = true };
        if (settings.LastFolder is { } lf && Directory.Exists(lf)) d.InitialDirectory = lf;
        if (d.ShowDialog(this) == true) AddSources(d.FolderNames);
    }

    void AddFilesDialog()
    {
        var d = new OpenFileDialog { Title = "Add videos", Filter = "Videos (*.mp4;*.mkv)|*.mp4;*.mkv", Multiselect = true };
        if (settings.LastFolder is { } lf && Directory.Exists(lf)) d.InitialDirectory = lf;
        if (d.ShowDialog(this) == true) AddSources(d.FileNames);
    }

    async void Recent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path })
        {
            if (Directory.Exists(path) || File.Exists(path)) AddSources([path]);
            else { settings.RecentSources.Remove(path); settings.Save(); RefreshRecent(); ShowBanner(Tone.Warning, $"{path} no longer exists."); }
        }
        await Task.CompletedTask;
    }

    public void BringToFrontAndAdd(string[] paths)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate(); Topmost = true; Topmost = false; Focus();
        if (paths.Length > 0) AddSources(paths);
    }

    public async void AddSources(IEnumerable<string> paths)
    {
        if (converting) { ShowBanner(Tone.Warning, "Wait for the conversion to finish before adding more files."); return; }
        var list = paths.Where(p => Directory.Exists(p) || Batch.IsVideo(p)).ToList();
        if (list.Count == 0) { ShowBanner(Tone.Warning, "Only folders and MP4/MKV files can be added."); return; }

        // A finished batch makes way for the next one.
        if (items.Count > 0 && items.All(i => i.State is ItemState.Done or ItemState.Failed or ItemState.Skipped or ItemState.Cancelled)) items.Clear();

        foreach (var p in list) settings.AddRecent(p);
        settings.LastFolder = Directory.Exists(list[0]) ? list[0] : Path.GetDirectoryName(list[0]);
        settings.Save(); RefreshRecent();

        List<(string file, string root)> found;
        try { found = await Task.Run(() => Batch.Collect(list)); }
        catch (Exception ex) { ShowBanner(Tone.Error, "The folder couldn't be read. " + ex.Message); AppLog.Error("Collect failed", ex); return; }
        var known = new HashSet<string>(items.Select(i => i.Source), StringComparer.OrdinalIgnoreCase);
        var added = found.Where(f => !known.Contains(f.file)).Select(f => new VideoItem(f.file, f.root)).ToList();
        if (added.Count == 0)
        {
            ShowBanner(Tone.Info, found.Count == 0 ? "No MP4 or MKV files were found there." : "Those files are already in the list.");
            return;
        }
        foreach (var it in added) items.Add(it);
        if (FileList.SelectedItem == null) FileList.SelectedIndex = items.IndexOf(added[0]);
        AppLog.Info($"Added {added.Count} file(s) from {string.Join(", ", list)}");
        await AnalyzeAsync(added);
    }

    async Task AnalyzeAsync(IReadOnlyList<VideoItem> list)
    {
        cts ??= new CancellationTokenSource();
        var token = cts.Token;
        analyzing++;
        busy = true; UpdateUi();
        int done = 0;
        try
        {
            ProgressText.Text = $"Analyzing {list.Count} file(s)…";
            await Batch.AnalyzeAsync(list, keyRejected ? null : tmdb, Options, posterFolder,
                it => { done++; ProgressText.Text = $"Analyzing… {done} of {list.Count}"; OverallProgress.Value = done * 100.0 / list.Count; Batch.Validate(items); UpdateSummary(); },
                () => Dispatcher.Invoke(() =>
                {
                    keyRejected = true;
                    ShowBanner(Tone.Error, "TMDb rejected your API key, so the remaining files use names from the file name.", "Open settings", OpenSettings);
                }),
                token);
        }
        catch (OperationCanceledException) { foreach (var it in list.Where(i => i.State == ItemState.Analyzing)) { it.State = ItemState.Problem; it.Status = "Analysis cancelled"; } }
        catch (Exception ex) { ShowBanner(Tone.Error, "Analysis stopped: " + ex.Message); AppLog.Error("Analyze failed", ex); }
        finally
        {
            analyzing--;
            if (analyzing == 0) { busy = false; cts?.Dispose(); cts = null; }
            Batch.RefreshAll(items, Options);
            ProgressText.Text = "";
            UpdateUi(); ShowDetails();
            if (closingAfterCancel && !busy) Close();
        }
    }

    async Task RelookupAsync(IReadOnlyList<VideoItem> list)
    {
        if (busy || list.Count == 0) return;
        if (tmdb == null) { ShowKeyBanner(); return; }
        keyRejected = false;
        foreach (var it in list) { it.MatchConfirmed = false; it.Match = null; it.State = ItemState.Analyzing; it.Status = "Looking up…"; }
        await AnalyzeAsync(list);
    }

    void ClearList()
    {
        if (busy) return;
        items.Clear();
        UpdateUi(); ShowDetails();
    }

    void RemoveSelected()
    {
        if (busy) return;
        foreach (var it in FileList.SelectedItems.Cast<VideoItem>().ToList()) items.Remove(it);
        Batch.RefreshAll(items, Options);
        UpdateUi(); ShowDetails();
    }

    void Include_Click(object sender, RoutedEventArgs e)
    {
        Batch.RefreshAll(items, Options);
        UpdateUi();
    }

    // =================================================================== details pane

    VideoItem? shown;

    void ShowDetails()
    {
        var it = FileList.SelectedItem as VideoItem;
        if (shown != null) shown.PropertyChanged -= Shown_PropertyChanged;
        shown = it;
        if (shown != null) shown.PropertyChanged += Shown_PropertyChanged;
        Details.DataContext = it;
        Details.Visibility = it == null ? Visibility.Collapsed : Visibility.Visible;
        NoSelection.Visibility = it == null ? Visibility.Visible : Visibility.Collapsed;
        if (it == null) return;
        NameBox.Text = Path.GetFileNameWithoutExtension(it.NewName);
        bool editable = !busy && it.State is not (ItemState.Done or ItemState.Working or ItemState.Waiting);
        NameBox.IsEnabled = editable;
        ChangeMatchButton.IsEnabled = editable && tmdb != null && !keyRejected;
        ResetNameButton.Visibility = it.CustomName ? Visibility.Visible : Visibility.Collapsed;
        NameHint.Text = it.CustomName ? "Your own name" : "From your naming pattern · Enter to apply";
    }

    void Shown_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VideoItem.NewName) && !NameBox.IsKeyboardFocusWithin && shown != null)
            NameBox.Text = Path.GetFileNameWithoutExtension(shown.NewName);
    }

    void ApplyName()
    {
        if (FileList.SelectedItem is not VideoItem it || !NameBox.IsEnabled) return;
        string v = NameBox.Text.Trim();
        if (v.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) v = v[..^4];
        v = Naming.Colon(v);
        if (v.Length == 0) { NameBox.Text = Path.GetFileNameWithoutExtension(it.NewName); return; }
        if (v + ".mp4" == it.NewName) return;
        it.CustomName = true;
        it.NewName = v + ".mp4";
        Batch.RefreshAll(items, Options);
        NameBox.Text = v;
        ShowDetails(); UpdateUi();
    }

    async Task ChangeMatchAsync()
    {
        if (busy || tmdb == null || FileList.SelectedItem is not VideoItem it) return;
        var siblings = items.Where(o => o != it && o.Info.IsTv && it.Info.IsTv && o.State != ItemState.Done &&
                                        TmdbClient.Norm(o.Info.Title) == TmdbClient.Norm(it.Info.Title)).ToList();
        var w = new MatchWindow(tmdb, it, siblings.Count) { Owner = this };
        if (w.ShowDialog() != true || w.Selected == null) return;
        var targets = new List<VideoItem> { it };
        if (w.ApplyToSiblings) targets.AddRange(siblings);
        busy = true; UpdateUi();
        try
        {
            foreach (var t in targets)
            {
                t.MatchConfirmed = true;
                t.LookupError = null;
                await Batch.ApplyChoiceAsync(t, w.Selected, tmdb, posterFolder, default);
            }
        }
        catch (TmdbKeyException) { keyRejected = true; ShowBanner(Tone.Error, "TMDb rejected your API key.", "Open settings", OpenSettings); }
        catch (Exception ex) { ShowBanner(Tone.Error, "The match couldn't be applied. " + ex.Message); AppLog.Error("Change match failed", ex); }
        finally
        {
            busy = false;
            Batch.RefreshAll(items, Options);
            UpdateUi(); ShowDetails();
        }
    }

    // =================================================================== convert

    async Task ConvertAsync()
    {
        if (busy) return;
        if (Ffmpeg.ExePath == null && items.Any(i => i.CanConvert && i.Plan?.RenameOnly != true)) { ShowBanner(Tone.Error, "ffmpeg wasn't found. Please reinstall Video Renamer."); return; }
        Batch.RefreshAll(items, Options);
        var unsure = items.Where(i => i.CanConvert && i.State == ItemState.NeedsLook).ToList();
        if (unsure.Count > 0)
        {
            var r = DialogWindow.Show(this,
                $"{unsure.Count} file(s) have a TMDb match you haven't checked (marked in amber).\n\n" +
                "Yes: convert them anyway, with the names shown.\nNo: leave them out this time.\nCancel: go back and check them.",
                "Convert files with unchecked matches?", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (r == MessageBoxResult.Cancel) { FileList.SelectedItem = unsure[0]; FileList.ScrollIntoView(unsure[0]); return; }
            if (r == MessageBoxResult.No) foreach (var u in unsure) u.IsIncluded = false;
        }
        var queue = items.Where(i => i.CanConvert).ToList();
        if (queue.Count == 0) return;

        cts = new CancellationTokenSource();
        busy = converting = true;
        UpdateUi(); ShowDetails();
        var journal = new UndoJournal();
        VideoItem? current = null; int index = 0, total = queue.Count;
        void OnItemProgress(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(VideoItem.Progress) || current == null) return;
            double overall = (index + current.Progress / 100) * 100 / total;
            OverallProgress.Value = overall;
            ProgressText.Text = $"File {index + 1} of {total}: {current.Progress:0}%   ·   Overall {overall:0}%   ·   {current.NewName}";
        }
        Batch.ConvertSummary? summary = null;
        try
        {
            AppLog.Info($"Batch started: {total} file(s), keep originals={settings.KeepOriginals}, layout={settings.Layout}, output='{settings.OutputFolder}'");
            summary = await Batch.ConvertAsync(items.ToList(), Options, journal, (it, n, t) =>
            {
                if (current != null) current.PropertyChanged -= OnItemProgress;
                current = it; index = n;
                it.PropertyChanged += OnItemProgress;
                FileList.ScrollIntoView(it);
                ProgressText.Text = $"File {n + 1} of {t}: starting   ·   {it.NewName}";
            }, cts.Token);
        }
        catch (Exception ex) { ShowBanner(Tone.Error, "The conversion stopped unexpectedly: " + ex.Message); AppLog.Error("Batch failed", ex); }
        finally
        {
            if (current != null) current.PropertyChanged -= OnItemProgress;
            busy = converting = false;
            cts.Dispose(); cts = null;
            UpdateUndoButton();
            UpdateUi(); ShowDetails();
        }
        if (summary != null)
        {
            AppLog.Info($"Batch finished: {summary}");
            OverallProgress.Value = summary.Cancelled ? OverallProgress.Value : 100;
            string text = summary.Cancelled ? $"Cancelled. {summary.Done} of {total} done before stopping."
                : $"Finished: {summary.Done} of {total} done." +
                  (summary.Failed > 0 ? $" {summary.Failed} failed (see the list)." : "") +
                  (summary.Skipped > 0 ? $" {summary.Skipped} skipped." : "");
            ProgressText.Text = text;
            ShowBanner(summary.Failed > 0 || summary.Cancelled ? Tone.Warning : Tone.Success,
                text + (journal.Entries.Count > 0 ? " Changed your mind? Use Undo last batch." : ""));
        }
        if (closingAfterCancel) Close();
    }

    void CancelWork()
    {
        if (cts == null) return;
        CancelButton.IsEnabled = false;
        ProgressText.Text = "Cancelling…";
        cts.Cancel();
    }

    async Task UndoAsync()
    {
        if (busy) return;
        var j = UndoJournal.Load();
        if (j == null) { UpdateUndoButton(); return; }
        int recycled = j.Entries.Count(e => e.Original is OriginalHandling.Recycled or OriginalHandling.ReplacedInPlace);
        int renamedMp4 = j.Entries.Count(e => e.Original == OriginalHandling.Renamed);
        int created = j.Entries.Count - renamedMp4;
        string msg = $"Undo the batch from {j.Started:g}?\n\n" +
                     (created > 0 ? $"{created} new file(s) will be moved to the Recycle Bin. " : "") +
                     (renamedMp4 > 0 ? $"{renamedMp4} renamed MP4(s) will get their old names and folders back (the poster stays in them). " : "") +
                     "Any folders the batch created will be removed if empty." +
                     (recycled > 0 ? $"\n\n{recycled} original(s) will be restored from the Recycle Bin to where they were. If an original is no longer there, its converted file is left in place so nothing is lost."
                      : created > 0 ? "\n\nYour original files were kept and aren't touched." : "");
        if (DialogWindow.Show(this, msg, "Undo last batch", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        busy = true; UpdateUi();
        try
        {
            var r = await Task.Run(j.Undo);
            string text = $"Undone: {r.Removed} new file(s) moved to the Recycle Bin" +
                          (r.Renamed > 0 ? $", {r.Renamed} MP4(s) renamed back" : "") +
                          (r.Restored > 0 ? $", {r.Restored} original(s) restored." : ".") +
                          (r.LeftInPlace > 0 ? $" {r.LeftInPlace} original(s) were no longer in the Recycle Bin, so their converted files were kept." : "") +
                          (r.Missing > 0 ? $" {r.Missing} were already gone." : "") +
                          (r.Failed > 0 ? $" {r.Failed} couldn't be undone (see the log); Undo can be tried again." : "");
            ShowBanner(r.Failed > 0 || r.LeftInPlace > 0 ? Tone.Warning : Tone.Success, text);
            foreach (var it in items.Where(i => i.State == ItemState.Done)) { it.State = ItemState.Skipped; it.Status = "Undone"; it.IsIncluded = false; }
        }
        catch (Exception ex) { ShowBanner(Tone.Error, "Undo failed: " + ex.Message); AppLog.Error("Undo failed", ex); }
        finally { busy = false; UpdateUndoButton(); UpdateUi(); }
    }

    void UpdateUndoButton() => UndoButton.Visibility = UndoJournal.Load() != null ? Visibility.Visible : Visibility.Collapsed;

    // =================================================================== settings & dialogs

    void OpenSettings()
    {
        if (converting) { ShowBanner(Tone.Warning, "Settings can be changed after the conversion finishes."); return; }
        string oldKey = settings.ApiKey;
        var w = new SettingsWindow(settings) { Owner = this };
        if (w.ShowDialog() != true) return;
        settings.Save();
        UpdateThemeChecks();
        if (settings.ApiKey != oldKey)
        {
            RebuildTmdb();
            Banner.Visibility = Visibility.Collapsed;
            if (tmdb == null) ShowKeyBanner();
            else if (items.Count > 0) _ = RelookupAsync(items.Where(i => i.State != ItemState.Done).ToList());
        }
        Batch.RefreshAll(items, Options);
        UpdateUi(); ShowDetails();
    }

    void ShowShortcuts() => DialogWindow.Show(this,
        "Ctrl+O\tAdd a folder\nCtrl+Shift+O\tAdd files\nCtrl+Enter\tConvert\nEsc\tCancel the conversion\n" +
        "Delete\tRemove the selected files from the list\nF2\tEdit the selected file's name\nCtrl+M\tChange match\nCtrl+,\tSettings",
        "Keyboard shortcuts", MessageBoxButton.OK, MessageBoxImage.None);

    void ShowAbout(bool checkNow = false)
    {
        var w = new AboutWindow(settings, update, checkNow) { Owner = this };
        w.ShowDialog();
        if (w.Result != null) SetUpdate(w.Result);
    }

    /// <summary>Start-up check. Being offline is normal, so this is only logged, never shown.</summary>
    async Task CheckForUpdatesQuietlyAsync()
    {
        if (!settings.CheckForUpdates) return;
        try { SetUpdate(await UpdateChecker.CheckAsync()); }
        catch (Exception ex) { AppLog.Info("Update check skipped: " + ex.Message); }
    }

    void SetUpdate(UpdateResult r)
    {
        update = r;
        UpdateButton.Visibility = r.IsNewer ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.ToolTip = $"Version {r.Latest} is available";
    }

    void UpdateThemeChecks()
    {
        MenuThemeSystem.IsChecked = settings.Theme is not ("Light" or "Dark");
        MenuThemeLight.IsChecked = settings.Theme == "Light";
        MenuThemeDark.IsChecked = settings.Theme == "Dark";
    }

    // =================================================================== keyboard, drag-drop, closing

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (ctrl && e.Key == Key.O) { if (shift) AddFilesDialog(); else AddFolderDialog(); e.Handled = true; }
        else if (ctrl && e.Key == Key.Enter && ConvertButton.IsEnabled) { _ = ConvertAsync(); e.Handled = true; }
        else if (ctrl && e.Key == Key.M) { _ = ChangeMatchAsync(); e.Handled = true; }
        else if (ctrl && e.Key == Key.OemComma) { OpenSettings(); e.Handled = true; }
        else if (e.Key == Key.Escape && converting) { CancelWork(); e.Handled = true; }
        else if (e.Key == Key.F2 && NameBox.IsEnabled && Details.Visibility == Visibility.Visible) { NameBox.Focus(); NameBox.SelectAll(); e.Handled = true; }
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        bool ok = !converting && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (busy && cts != null)
        {
            if (!closingAfterCancel)
            {
                if (converting && DialogWindow.Show(this, "A conversion is running. Stop it and close? The file in progress is cleaned up; finished files are kept.",
                        "Video Renamer", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) { e.Cancel = true; return; }
                closingAfterCancel = true;
                CancelWork();
            }
            e.Cancel = true; // closes itself once ffmpeg has stopped and the temp file is gone
            return;
        }
        SavePlacement();
        tmdb?.Dispose();
    }

    // =================================================================== UI state

    void UpdateUi()
    {
        bool any = items.Count > 0;
        EmptyState.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        ListPanel.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        AddFolderButton.IsEnabled = AddFilesButton.IsEnabled = !converting;
        RefreshButton.IsEnabled = ClearButton.IsEnabled = SelectAll.IsEnabled = !busy && any;
        SettingsButton.IsEnabled = !converting;
        UndoButton.IsEnabled = !busy;
        CancelButton.Visibility = converting ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = converting;
        OverallProgress.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        FileList.IsEnabled = true;

        int ready = items.Count(i => i.CanConvert);
        ConvertButton.IsEnabled = !busy && ready > 0;
        // MP4s are only renamed and tagged, so a batch of only MP4s says "Rename".
        string verb = items.Where(i => i.CanConvert).All(i => i.Plan?.RenameOnly == true) && ready > 0 ? "Rename" : "Convert";
        ConvertText.Text = converting ? "Working…" : ready == 0 ? "Convert" : ready == 1 ? $"{verb} 1 file" : $"{verb} {ready} files";
        var incl = items.Where(i => i.State != ItemState.Done).ToList();
        SelectAll.IsChecked = incl.Count > 0 && incl.All(i => i.IsIncluded);
        UpdateSummary();
        SubtitleText.Text = !any ? "Renames MP4 and MKV files with official TMDb titles and adds poster art. MKV is converted to MP4 without re-encoding; MP4 is only renamed"
            : settings.Layout == FolderLayout.Library
                ? $"Library folders · {(string.IsNullOrWhiteSpace(settings.OutputFolder) ? "inside the folder you added" : settings.OutputFolder)} · originals {(settings.KeepOriginals ? "kept" : "to Recycle Bin")}"
                : $"{(string.IsNullOrWhiteSpace(settings.OutputFolder) ? "Saved next to each video" : "Saved to " + settings.OutputFolder)} · originals {(settings.KeepOriginals ? "kept" : "to Recycle Bin")}";
    }

    void UpdateSummary()
    {
        int n = items.Count;
        int matched = items.Count(i => i.State is ItemState.Ready or ItemState.Done);
        int look = items.Count(i => i.State == ItemState.NeedsLook);
        int problems = items.Count(i => i.State is ItemState.Problem or ItemState.Failed);
        int skipped = items.Count(i => !i.IsIncluded && i.State != ItemState.Done);
        var parts = new List<string> { n == 1 ? "1 file" : $"{n} files" };
        if (matched > 0) parts.Add($"{matched} ready");
        if (look > 0) parts.Add($"{look} to check");
        if (problems > 0) parts.Add($"{problems} with problems");
        if (skipped > 0) parts.Add($"{skipped} left out");
        SummaryText.Text = string.Join("  ·  ", parts);
    }

    void ShowBanner(Tone tone, string text, string? actionText = null, Action? action = null)
    {
        (string res, string fgRes, string glyph) = tone switch
        {
            Tone.Success => ("SuccessSoft", "Success", ""),
            Tone.Warning => ("WarningSoft", "Warning", ""),
            Tone.Error => ("ErrorSoft", "Error", ""),
            _ => ("InfoSoft", "Info", ""),
        };
        BannerTint.SetResourceReference(Border.BackgroundProperty, res);
        Banner.SetResourceReference(Border.BorderBrushProperty, res + "Border");
        BannerIcon.SetResourceReference(TextBlock.ForegroundProperty, fgRes);
        BannerIcon.Text = glyph;
        BannerText.Text = text;
        bannerAction = action;
        BannerAction.Content = actionText;
        BannerAction.Visibility = actionText != null ? Visibility.Visible : Visibility.Collapsed;
        Banner.Visibility = Visibility.Visible;
    }

    void RefreshRecent()
    {
        RecentList.ItemsSource = settings.RecentSources.Take(5).ToList();
        RecentPanel.Visibility = settings.RecentSources.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void RestorePlacement()
    {
        if (settings.Width is double w && settings.Height is double h && settings.Left is double l && settings.Top is double t)
        {
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (screen.IntersectsWith(new Rect(l + 40, t + 10, Math.Max(1, w - 80), 40)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = l; Top = t; Width = Math.Max(MinWidth, w); Height = Math.Max(MinHeight, h);
            }
        }
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;
    }

    void SavePlacement()
    {
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!b.IsEmpty) { settings.Left = b.Left; settings.Top = b.Top; settings.Width = b.Width; settings.Height = b.Height; }
        settings.WindowMaximized = WindowState == WindowState.Maximized;
        settings.Save();
    }
}
