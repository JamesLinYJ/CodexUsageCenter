using System.Numerics;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace CodexUsageCenter.Controls;

public sealed record DonutChartSegment(
    string Label,
    ulong Value,
    double Percentage,
    Color Color);

public sealed partial class ModelDonutChart : UserControl
{
    private const float GapRadians = 0.025f;

    public ModelDonutChart()
    {
        InitializeComponent();
    }

    public IReadOnlyList<DonutChartSegment> Segments
    {
        get => (IReadOnlyList<DonutChartSegment>?)GetValue(SegmentsProperty) ?? [];
        set => SetValue(SegmentsProperty, value);
    }

    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments),
        typeof(IReadOnlyList<DonutChartSegment>),
        typeof(ModelDonutChart),
        new PropertyMetadata(null, OnVisualPropertyChanged));

    public string TotalText
    {
        get => (string?)GetValue(TotalTextProperty) ?? "0";
        set => SetValue(TotalTextProperty, value);
    }

    public static readonly DependencyProperty TotalTextProperty = DependencyProperty.Register(
        nameof(TotalText),
        typeof(string),
        typeof(ModelDonutChart),
        new PropertyMetadata("0"));

    public string AccessibleSummary
    {
        get => (string?)GetValue(AccessibleSummaryProperty) ?? "当前区间没有模型分布数据";
        set => SetValue(AccessibleSummaryProperty, value);
    }

    public static readonly DependencyProperty AccessibleSummaryProperty = DependencyProperty.Register(
        nameof(AccessibleSummary),
        typeof(string),
        typeof(ModelDonutChart),
        new PropertyMetadata("当前区间没有模型分布数据"));

    private static void OnVisualPropertyChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs _)
    {
        if (dependencyObject is ModelDonutChart chart)
        {
            chart.DonutCanvas?.Invalidate();
        }
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var width = (float)sender.ActualWidth;
        var height = (float)sender.ActualHeight;
        var radius = Math.Max(4, Math.Min(width, height) / 2 - 16);
        var strokeWidth = Math.Clamp(radius * 0.24f, 14, 28);
        var center = new Vector2(width / 2, height / 2);

        args.DrawingSession.DrawCircle(
            center,
            radius - (strokeWidth / 2),
            GetApplicationColor(
                "ChartGridBrush",
                Color.FromArgb(28, 255, 255, 255)),
            strokeWidth);

        var drawableSegments = Segments.Where(segment => segment.Value > 0).ToList();
        var total = drawableSegments.Aggregate(0UL, (current, segment) => checked(current + segment.Value));
        if (total == 0)
        {
            return;
        }

        var startAngle = -(float)Math.PI / 2;
        foreach (var segment in drawableSegments)
        {
            var sweep = (float)(Math.Tau * ((double)segment.Value / total));
            var actualSweep = Math.Max(0.002f, sweep - GapRadians);
            using var builder = new CanvasPathBuilder(sender);
            var pathStart = new Vector2(
                center.X + ((radius - strokeWidth / 2) * MathF.Cos(startAngle)),
                center.Y + ((radius - strokeWidth / 2) * MathF.Sin(startAngle)));
            builder.BeginFigure(pathStart);
            builder.AddArc(
                center,
                radius - strokeWidth / 2,
                radius - strokeWidth / 2,
                startAngle,
                actualSweep);
            builder.EndFigure(CanvasFigureLoop.Open);
            using var geometry = CanvasGeometry.CreatePath(builder);
            args.DrawingSession.DrawGeometry(geometry, segment.Color, strokeWidth);
            startAngle += sweep;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs eventArgs)
    {
        DonutCanvas.RemoveFromVisualTree();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        DonutCanvas.Invalidate();
    }

    private static Color GetApplicationColor(string key, Color fallback)
    {
        if (Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(
                key,
                out var resource))
        {
            if (resource is SolidColorBrush brush)
            {
                return brush.Color;
            }

            if (resource is Color color)
            {
                return color;
            }
        }

        return fallback;
    }
}
