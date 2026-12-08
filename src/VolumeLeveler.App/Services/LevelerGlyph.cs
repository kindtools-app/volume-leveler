using System.Drawing;
using System.Drawing.Drawing2D;

namespace VolumeLeveler.Services;

/// <summary>
/// The Volume Leveler mark: a "V" whose right arm ends in a dot. Drawn in a 0..1 box.
/// The same shape is drawn by tools\make-icon.ps1 (app icon) and packaging\build-msix.ps1 (Store logos).
/// </summary>
internal static class LevelerGlyph
{
    private const float Stroke = 0.115f;
    private const float DotX = 0.751f, DotY = 0.247f, DotRadius = 0.11f;

    /// <summary>
    /// Draws the mark at <paramref name="size"/> pixels. Small sizes are drawn large and scaled down, which keeps
    /// the stroke even at 16 px. <paramref name="dot"/> recolors (and slightly enlarges) the dot.
    /// </summary>
    public static Bitmap Render(int size, Color color, Color? dot = null)
    {
        const int Large = 256;
        using var large = new Bitmap(Large, Large);
        using (var g = Graphics.FromImage(large))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Draw(g, Large, color, dot);
        }

        var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(large, 0, 0, size, size);
        }

        return bitmap;
    }

    private static void Draw(Graphics g, float u, Color color, Color? dot)
    {
        using var pen = new Pen(color, Stroke * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, [new PointF(0.19f * u, 0.25f * u), new PointF(0.47f * u, 0.81f * u), new PointF(0.68f * u, 0.39f * u)]);
        float r = (dot is null ? DotRadius : DotRadius * 1.3f) * u;
        using var brush = new SolidBrush(dot ?? color);
        g.FillEllipse(brush, DotX * u - r, DotY * u - r, 2 * r, 2 * r);
    }
}
