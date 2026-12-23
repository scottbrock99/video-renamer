using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace VideoRenamer;

/// <summary>
/// Poster file path → image, decoded at the requested width (ConverterParameter) and cached.
/// Loaded fully into memory so the file is never locked while ffmpeg reads it.
/// </summary>
public sealed class PosterConverter : IValueConverter
{
    static readonly ConcurrentDictionary<string, BitmapImage> cache = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || path.Length == 0) return null;
        int width = int.TryParse(parameter as string, out var w) ? w : 96;
        bool remote = path.StartsWith("http", StringComparison.OrdinalIgnoreCase);
        if (!remote && !File.Exists(path)) return null;
        return cache.GetOrAdd($"{width}|{path}", _ =>
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.UriSource = new Uri(path, UriKind.Absolute);
                bi.DecodePixelWidth = width;
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.EndInit();
                if (!remote) bi.Freeze();
                return bi;
            }
            catch { return new BitmapImage(); }
        });
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class NullToCollapsed : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value == null || value is string { Length: 0 } ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>TMDb poster path → small thumbnail URL (loaded by WPF in the background).</summary>
public sealed class ThumbUrlConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string p || p.Length == 0) return null;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.UriSource = new Uri(Core.TmdbClient.ThumbUrl(p));
            bi.DecodePixelWidth = 92;
            bi.EndInit();
            return bi;
        }
        catch { return null; }
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
