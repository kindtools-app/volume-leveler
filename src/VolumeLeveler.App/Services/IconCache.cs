using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VolumeLeveler.Services;

/// <summary>Extracts and caches application icons as frozen WPF images. UI thread only.</summary>
public sealed class IconCache
{
    private readonly Dictionary<string, ImageSource?> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Demo mode: icons drawn for made-up apps, looked up by their made-up path.</summary>
    public Func<string, ImageSource?>? Override { get; init; }

    public ImageSource? Get(string? executablePath)
    {
        if (string.IsNullOrEmpty(executablePath)) return null;
        if (_cache.TryGetValue(executablePath, out var cached)) return cached;
        ImageSource? image = Override is not null ? Override(executablePath) : Extract(executablePath);
        _cache[executablePath] = image;
        return image;
    }

    private static BitmapSource? Extract(string executablePath)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(executablePath);
            if (icon is null) return null;
            var source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            // Packaged apps (WindowsApps) and protected processes may deny access; a glyph is shown instead.
            return null;
        }
    }
}
