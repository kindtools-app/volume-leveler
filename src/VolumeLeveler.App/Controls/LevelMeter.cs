using System.Windows;
using System.Windows.Media;

namespace VolumeLeveler.Controls;

/// <summary>
/// Lightweight horizontal level meter: a faint bar for the app's own level (before leveling) and
/// a solid bar for what you actually hear (after leveling). Values are 0..1.
/// </summary>
public sealed class LevelMeter : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(LevelMeter), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InputValueProperty = DependencyProperty.Register(
        nameof(InputValue), typeof(double), typeof(LevelMeter), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BarBrushProperty = DependencyProperty.Register(
        nameof(BarBrush), typeof(Brush), typeof(LevelMeter), new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InputBrushProperty = DependencyProperty.Register(
        nameof(InputBrush), typeof(Brush), typeof(LevelMeter), new FrameworkPropertyMetadata(Brushes.LightGray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(LevelMeter), new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double InputValue
    {
        get => (double)GetValue(InputValueProperty);
        set => SetValue(InputValueProperty, value);
    }

    public Brush BarBrush
    {
        get => (Brush)GetValue(BarBrushProperty);
        set => SetValue(BarBrushProperty, value);
    }

    public Brush InputBrush
    {
        get => (Brush)GetValue(InputBrushProperty);
        set => SetValue(InputBrushProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 100 : availableSize.Width, 6);

    protected override void OnRender(DrawingContext drawingContext)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double r = h / 2;
        drawingContext.DrawRoundedRectangle(TrackBrush, null, new Rect(0, 0, w, h), r, r);
        DrawBar(drawingContext, InputBrush, InputValue, w, h, r);
        DrawBar(drawingContext, BarBrush, Value, w, h, r);
    }

    private static void DrawBar(DrawingContext drawingContext, Brush brush, double value, double w, double h, double r)
    {
        if (!double.IsFinite(value) || value <= 0.002) return;
        double width = Math.Max(h, Math.Min(1, value) * w);
        drawingContext.DrawRoundedRectangle(brush, null, new Rect(0, 0, width, h), r, r);
    }
}
