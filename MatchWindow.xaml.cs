using System.Windows;
using VideoRenamer.Core;

namespace VideoRenamer;

public partial class MatchWindow : Window
{
    readonly TmdbClient tmdb;
    public TmdbCandidate? Selected { get; private set; }
    public bool ApplyToSiblings => ApplyAll.Visibility == Visibility.Visible && ApplyAll.IsChecked == true;

    public MatchWindow(TmdbClient tmdb, VideoItem item, int siblings)
    {
        this.tmdb = tmdb;
        InitializeComponent();
        DaisyTheme.ApplyTitleBar(this);
        FileText.Text = item.OriginalName;
        QueryBox.Text = item.Info.Title;
        YearBox.Text = item.Info.Year?.ToString() ?? "";
        KindBox.SelectedIndex = item.Info.IsTv ? 0 : 1;
        if (siblings > 0)
        {
            ApplyAll.Content = $"Also use for the other {siblings} episode{(siblings == 1 ? "" : "s")} of this show";
            ApplyAll.Visibility = Visibility.Visible;
        }
        var initial = item.Match?.Candidates ?? [];
        SearchButton.Click += async (_, _) => await SearchAsync();
        Results.SelectionChanged += (_, _) => UseButton.IsEnabled = Results.SelectedItem != null;
        Results.MouseDoubleClick += (_, _) => Use();
        UseButton.Click += (_, _) => Use();
        // After the handlers above, so the match highlighted at the start enables "Use this match".
        ShowResults(initial, item.Chosen);
        Loaded += async (_, _) => { if (initial.Count == 0) await SearchAsync(); QueryBox.Focus(); QueryBox.SelectAll(); };
    }

    void ShowResults(IReadOnlyList<TmdbCandidate> list, TmdbCandidate? select = null)
    {
        Results.ItemsSource = list;
        Results.SelectedItem = select != null ? list.FirstOrDefault(c => c.Id == select.Id && c.IsTv == select.IsTv) : null;
        if (Results.SelectedItem != null) Results.ScrollIntoView(Results.SelectedItem);
        EmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = "Nothing found. Try a shorter title, or remove the year.";
    }

    async Task SearchAsync()
    {
        string q = QueryBox.Text.Trim();
        if (q.Length == 0) return;
        int? year = int.TryParse(YearBox.Text.Trim(), out var y) && y is > 1870 and < 2100 ? y : null;
        SearchButton.IsEnabled = false;
        EmptyText.Text = "Searching…"; EmptyText.Visibility = Visibility.Visible; Results.ItemsSource = null;
        try
        {
            var r = await tmdb.SearchAsync(KindBox.SelectedIndex == 0, q, year) ?? [];
            ShowResults(r);
        }
        catch (TmdbKeyException ex) { EmptyText.Text = ex.Message; }
        catch (Exception ex) { EmptyText.Text = "TMDb couldn't be reached: " + ex.Message; }
        finally { SearchButton.IsEnabled = true; }
    }

    void Use()
    {
        if (Results.SelectedItem is not TmdbCandidate c) return;
        Selected = c;
        DialogResult = true;
    }
}
