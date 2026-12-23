using System.Windows;
using System.Windows.Controls;

namespace VideoRenamer;

/// <summary>A message box in the app's own style (daisyUI "modal"). Same arguments and results as MessageBox.Show.</summary>
public partial class DialogWindow : Window
{
    MessageBoxResult result;

    DialogWindow(string message, string title, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult preferred)
    {
        InitializeComponent();
        DaisyTheme.ApplyTitleBar(this);
        Title = Heading.Text = title;

        var lines = message.Split('\n');
        if (lines.All(l => l.Contains('\t')))
        {
            Keys.ItemsSource = lines.Select(l => l.Split('\t')).ToList();
            Keys.Visibility = Visibility.Visible;
            Message.Visibility = Visibility.Collapsed;
        }
        else Message.Text = message;

        (string glyph, string color) = image switch
        {
            MessageBoxImage.Error => ("\uEA39", "Error"),
            MessageBoxImage.Warning => ("\uE7BA", "Warning"),
            MessageBoxImage.Question => ("\uE9CE", "Accent"),
            MessageBoxImage.Information => ("\uE946", "Info"),
            _ => ("", "Info"),
        };
        if (glyph.Length > 0)
        {
            Glyph.Text = glyph;
            Glyph.SetResourceReference(TextBlock.ForegroundProperty, color);
            Glyph.Visibility = Visibility.Visible;
        }

        MessageBoxResult[] choices = buttons switch
        {
            MessageBoxButton.YesNo => [MessageBoxResult.Yes, MessageBoxResult.No],
            MessageBoxButton.YesNoCancel => [MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel],
            MessageBoxButton.OKCancel => [MessageBoxResult.OK, MessageBoxResult.Cancel],
            _ => [MessageBoxResult.OK],
        };
        // Esc or closing the window gives the last choice, which is always the one that changes nothing.
        result = choices[^1];
        if (!choices.Contains(preferred)) preferred = choices[0];
        foreach (var choice in choices)
        {
            var b = new Button
            {
                Content = choice.ToString(),
                MinWidth = 88,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = choice == preferred,
                IsCancel = choice == choices[^1],
            };
            if (choice == choices[0]) b.Style = (Style)FindResource("BtnPrimary");
            b.Click += (_, _) => { result = choice; Close(); };
            Buttons.Children.Add(b);
            if (choice == preferred) Loaded += (_, _) => b.Focus();
        }
    }

    public static MessageBoxResult Show(Window owner, string message, string title, MessageBoxButton buttons, MessageBoxImage image,
        MessageBoxResult preferred = MessageBoxResult.None)
    {
        var d = new DialogWindow(message, title, buttons, image, preferred) { Owner = owner };
        d.ShowDialog();
        return d.result;
    }
}
