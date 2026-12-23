using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace VideoRenamer;

/// <summary>
/// The app's colors, named after daisyUI's theme variables (base-100, primary, base-content…).
/// daisyUI itself is a web (Tailwind CSS) library, so its look is recreated here for WPF: this class supplies the
/// colors and Theme/Daisy.xaml supplies the components. The palette is taken from the app icon.
/// </summary>
public static class DaisyTheme
{
    sealed record Palette(
        string Base100, string Base200, string Base300, string BaseContent, string Muted,
        string Primary, string PrimaryContent, string Accent, string AccentBar,
        string Neutral, string NeutralContent, string Info, string Success, string Warning, string Error);

    // Icon colors: deep purple #321852, purple #3D1551, magenta #C91D58, amber #A85A24 and its brighter highlights.
    static readonly Palette Dark = new(
        "#2A1640", "#1F0F31", "#160A24", "#F4ECF7", "#BBA8C6",
        "#C91D58", "#FFFFFF", "#F0A23C", "#F0A23C",
        "#432559", "#F4ECF7", "#86C9F7", "#67D7A0", "#F5B544", "#FF8B93");

    static readonly Palette Light = new(
        "#FFFFFF", "#F7F2F9", "#E8DDEC", "#321852", "#6B5679",
        "#C91D58", "#FFFFFF", "#A85A24", "#C97820",
        "#3D1551", "#FFFFFF", "#1D68A7", "#17703F", "#8A5000", "#B92B1C");

    static string mode = "System";
    static bool watching;

    public static bool IsDark { get; private set; }

    /// <summary>Applies "Light", "Dark" or "System", and keeps following Windows while "System" is chosen.</summary>
    public static void Apply(string theme)
    {
        mode = theme;
        if (!watching)
        {
            watching = true;
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        }
        Refresh();
    }

    /// <summary>SystemEvents holds a static reference, so this is called when the app exits.</summary>
    public static void Stop() => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;

    static void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility or UserPreferenceCategory.VisualStyle)
            Application.Current?.Dispatcher.BeginInvoke(Refresh);
    }

    static void Refresh()
    {
        IsDark = mode switch { "Dark" => true, "Light" => false, _ => WindowsUsesDark() };
        Palette p = SystemParameters.HighContrast ? HighContrast() : IsDark ? Dark : Light;
        if (SystemParameters.HighContrast) IsDark = Luma(C(p.Base100)) < 0.5;

        Color b100 = C(p.Base100), content = C(p.BaseContent), primary = C(p.Primary);
        Set("Base100", b100);
        Set("Base200", C(p.Base200));
        Set("Base300", C(p.Base300));
        Set("BaseContent", content);
        Set("BaseContentMuted", C(p.Muted));
        Set("Primary", primary);
        Set("PrimaryContent", C(p.PrimaryContent));
        Set("PrimaryHover", Mix(Colors.Black, primary, 0.12));
        Set("PrimaryActive", Mix(Colors.Black, primary, 0.20));
        Set("Accent", C(p.Accent));
        Set("AccentBar", C(p.AccentBar)); // progress bars and the selected row; too light for text in the light theme
        Set("AccentTrack", Mix(C(p.AccentBar), b100, 0.20));
        Set("Neutral", C(p.Neutral));
        Set("NeutralContent", C(p.NeutralContent));

        // daisyUI derives these from base-content: borders of inputs 20%, hover 10%, disabled 10%.
        Set("InputBorder", Mix(content, b100, 0.28));
        Set("CardBorder", Mix(content, b100, 0.12));
        Set("Hover", Fade(content, 0.10));
        Set("Pressed", Fade(content, 0.16));
        Set("Button", Mix(content, b100, 0.08));
        Set("ButtonHover", Mix(content, b100, 0.15));
        Set("ButtonActive", Mix(content, b100, 0.20));
        Set("Selected", Mix(primary, b100, IsDark ? 0.18 : 0.09));
        Set("Drop", Fade(b100, 0.92));
        Set("Scroll", Fade(content, 0.28));
        Set("ScrollHover", Fade(content, 0.50));

        // "Soft" badges and alerts: 8% of the color on base-100, with a slightly stronger border.
        foreach (var (name, hex) in new[] { ("Neutral", p.Muted), ("Info", p.Info), ("Success", p.Success), ("Warning", p.Warning), ("Error", p.Error) })
        {
            if (name != "Neutral") Set(name, C(hex));
            Set(name + "Soft", Mix(C(hex), b100, 0.10));
            Set(name + "SoftBorder", Mix(C(hex), b100, 0.26));
        }

        if (Application.Current is { } app)
            foreach (Window w in app.Windows) ApplyTitleBar(w);
    }

    static bool WindowsUsesDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; }
        catch { return false; }
    }

    static Palette HighContrast()
    {
        string back = SystemColors.WindowColor.ToString(), text = SystemColors.WindowTextColor.ToString();
        string hi = SystemColors.HighlightColor.ToString(), hiText = SystemColors.HighlightTextColor.ToString();
        return new(back, back, text, text, text, hi, hiText, text, hi, hi, hiText, text, text, text, text);
    }

    // ------------------------------------------------------------------- title bar

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Colors the Windows title bar to match (Windows 11; Windows 10 only gets light or dark).</summary>
    public static void ApplyTitleBar(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) { w.SourceInitialized -= OnSourceInitialized; w.SourceInitialized += OnSourceInitialized; return; }
        int dark = IsDark ? 1 : 0;
        bool hc = SystemParameters.HighContrast;
        int caption = hc ? -1 : ColorRef("Base200"), text = hc ? -1 : ColorRef("BaseContent"); // -1: Windows' own color
        _ = DwmSetWindowAttribute(hwnd, 20, ref dark, 4);    // DWMWA_USE_IMMERSIVE_DARK_MODE
        _ = DwmSetWindowAttribute(hwnd, 35, ref caption, 4); // DWMWA_CAPTION_COLOR
        _ = DwmSetWindowAttribute(hwnd, 36, ref text, 4);    // DWMWA_TEXT_COLOR
    }

    static void OnSourceInitialized(object? sender, EventArgs e) => ApplyTitleBar((Window)sender!);

    static int ColorRef(string key)
    {
        var c = ((SolidColorBrush)Application.Current.Resources[key]).Color;
        return c.R | c.G << 8 | c.B << 16;
    }

    // ------------------------------------------------------------------- helpers

    static void Set(string key, Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    static double Luma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
    static Color Fade(Color c, double alpha) => Color.FromArgb((byte)Math.Round(alpha * 255), c.R, c.G, c.B);
    static Color Mix(Color c, Color into, double amount)
    {
        byte M(byte a, byte b) => (byte)Math.Round(a * amount + b * (1 - amount));
        return Color.FromRgb(M(c.R, into.R), M(c.G, into.G), M(c.B, into.B));
    }
}
