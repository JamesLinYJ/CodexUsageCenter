using System.Globalization;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace CodexUsageCenter.Controls;

public sealed record TrendChartPoint(
    string Label,
    decimal EstimatedCost,
    ulong TotalTokens,
    double CacheHitRate);

public sealed partial class UsageTrendChart : UserControl
{
    private Rect _plotRect;
    private int _highlightedIndex = -1;

    public UsageTrendChart()
    {
        InitializeComponent();
    }

    public IReadOnlyList<TrendChartPoint> Points
    {
        get => (IReadOnlyList<TrendChartPoint>?)GetValue(PointsProperty) ?? [];
        set => SetValue(PointsProperty, value);
    }

    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points),
        typeof(IReadOnlyList<TrendChartPoint>),
        typeof(UsageTrendChart),
        new PropertyMetadata(null, OnVisualPropertyChanged));

    public string CurrencyCode
    {
        get => (string?)GetValue(CurrencyCodeProperty) ?? "USD";
        set => SetValue(CurrencyCodeProperty, value);
    }

    public static readonly DependencyProperty CurrencyCodeProperty = DependencyProperty.Register(
        nameof(CurrencyCode),
        typeof(string),
        typeof(UsageTrendChart),
        new PropertyMetadata("USD", OnVisualPropertyChanged));

    public string AccessibleSummary
    {
        get => (string?)GetValue(AccessibleSummaryProperty) ?? "当前区间没有趋势数据";
        set => SetValue(AccessibleSummaryProperty, value);
    }

    public static readonly DependencyProperty AccessibleSummaryProperty = DependencyProperty.Register(
        nameof(AccessibleSummary),
        typeof(string),
        typeof(UsageTrendChart),
        new PropertyMetadata("当前区间没有趋势数据"));

    private static void OnVisualPropertyChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs _)
    {
        if (dependencyObject is UsageTrendChart chart)
        {
            chart._highlightedIndex = -1;
            chart.Tooltip.Visibility = Visibility.Collapsed;
            chart.ChartCanvas?.Invalidate();
        }
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var width = (float)sender.ActualWidth;
        var height = (float)sender.ActualHeight;
        if (width < 180 || height < 140)
        {
            return;
        }

        var left = width < 520 ? 14f : 54f;
        var right = width < 520 ? 14f : 62f;
        const float top = 16f;
        const float bottom = 34f;
        _plotRect = new Rect(left, top, Math.Max(1, width - left - right), Math.Max(1, height - top - bottom));

        var drawingSession = args.DrawingSession;
        var palette = ResolvePalette();
        DrawGrid(drawingSession, width, palette.Grid);

        if (Points.Count == 0)
        {
            using var emptyFormat = new CanvasTextFormat
            {
                FontFamily = "Segoe UI Variable",
                FontSize = 13,
                HorizontalAlignment = CanvasHorizontalAlignment.Center,
                VerticalAlignment = CanvasVerticalAlignment.Center,
            };
            drawingSession.DrawText(
                "该时段没有可解析记录",
                new Rect(_plotRect.X, _plotRect.Y, _plotRect.Width, _plotRect.Height),
                palette.Label,
                emptyFormat);
            return;
        }

        var maxCost = Math.Max(Points.Max(point => point.EstimatedCost), 0.01m);
        var maxTokens = Math.Max(Points.Max(point => point.TotalTokens), 1UL);

        var costPoints = BuildSeriesPoints(
            point => (double)(point.EstimatedCost / maxCost));
        var tokenPoints = BuildSeriesPoints(
            point => (double)point.TotalTokens / maxTokens);
        var cachePoints = BuildSeriesPoints(
            point => Math.Clamp(point.CacheHitRate, 0, 1));

        DrawArea(
            drawingSession,
            sender,
            costPoints,
            Color.FromArgb(26, palette.Cost.R, palette.Cost.G, palette.Cost.B));
        DrawArea(
            drawingSession,
            sender,
            cachePoints,
            Color.FromArgb(16, palette.Cache.R, palette.Cache.G, palette.Cache.B));
        DrawSeries(
            drawingSession,
            costPoints,
            palette.Cost,
            palette.MarkerOutline,
            2.4f,
            3.1f);
        DrawSeries(
            drawingSession,
            tokenPoints,
            palette.Token,
            palette.MarkerOutline,
            2.1f,
            2.7f);
        DrawSeries(
            drawingSession,
            cachePoints,
            palette.Cache,
            palette.MarkerOutline,
            2.1f,
            2.7f);

        DrawAxisLabels(drawingSession, width, maxCost, maxTokens, palette.Label);
        DrawBucketLabels(drawingSession, palette.Label);

        if (_highlightedIndex >= 0 && _highlightedIndex < costPoints.Count)
        {
            var x = costPoints[_highlightedIndex].X;
            drawingSession.DrawLine(
                new Vector2(x, (float)_plotRect.Top),
                new Vector2(x, (float)_plotRect.Bottom),
                palette.Highlight,
                1);
        }
    }

    private void DrawGrid(
        CanvasDrawingSession drawingSession,
        float width,
        Color gridColor)
    {
        for (var index = 0; index <= 4; index++)
        {
            var y = (float)(_plotRect.Top + (_plotRect.Height * index / 4));
            drawingSession.DrawLine(
                new Vector2((float)_plotRect.Left, y),
                new Vector2((float)_plotRect.Right, y),
                gridColor,
                1);
        }

        if (width >= 520)
        {
            for (var index = 0; index <= 6; index++)
            {
                var x = (float)(_plotRect.Left + (_plotRect.Width * index / 6));
                drawingSession.DrawLine(
                    new Vector2(x, (float)_plotRect.Top),
                    new Vector2(x, (float)_plotRect.Bottom),
                    gridColor,
                    1);
            }
        }
    }

    private List<Vector2> BuildSeriesPoints(Func<TrendChartPoint, double> valueSelector)
    {
        var result = new List<Vector2>(Points.Count);
        for (var index = 0; index < Points.Count; index++)
        {
            var x = Points.Count == 1
                ? (float)(_plotRect.Left + (_plotRect.Width / 2))
                : (float)(_plotRect.Left + (_plotRect.Width * index / (Points.Count - 1)));
            var normalized = Math.Clamp(valueSelector(Points[index]), 0, 1);
            var y = (float)(_plotRect.Bottom - (_plotRect.Height * normalized));
            result.Add(new Vector2(x, y));
        }

        return result;
    }

    private void DrawArea(
        CanvasDrawingSession drawingSession,
        CanvasControl resourceCreator,
        IReadOnlyList<Vector2> points,
        Color fill)
    {
        if (points.Count < 2)
        {
            return;
        }

        using var pathBuilder = new CanvasPathBuilder(resourceCreator);
        pathBuilder.BeginFigure(new Vector2(points[0].X, (float)_plotRect.Bottom));
        foreach (var point in points)
        {
            pathBuilder.AddLine(point);
        }

        pathBuilder.AddLine(new Vector2(points[^1].X, (float)_plotRect.Bottom));
        pathBuilder.EndFigure(CanvasFigureLoop.Closed);
        using var geometry = CanvasGeometry.CreatePath(pathBuilder);
        drawingSession.FillGeometry(geometry, fill);
    }

    private static void DrawSeries(
        CanvasDrawingSession drawingSession,
        IReadOnlyList<Vector2> points,
        Color color,
        Color markerOutline,
        float strokeWidth,
        float markerRadius)
    {
        for (var index = 1; index < points.Count; index++)
        {
            drawingSession.DrawLine(points[index - 1], points[index], color, strokeWidth);
        }

        foreach (var point in points)
        {
            drawingSession.FillCircle(point, markerRadius + 1.2f, markerOutline);
            drawingSession.FillCircle(point, markerRadius, color);
        }
    }

    private void DrawAxisLabels(
        CanvasDrawingSession drawingSession,
        float width,
        decimal maxCost,
        ulong maxTokens,
        Color labelColor)
    {
        if (width < 520)
        {
            return;
        }

        using var labelFormat = new CanvasTextFormat
        {
            FontFamily = "Segoe UI Variable",
            FontSize = 11,
            VerticalAlignment = CanvasVerticalAlignment.Center,
        };

        for (var index = 0; index <= 4; index++)
        {
            var ratio = 1m - (index / 4m);
            var y = (float)(_plotRect.Top + (_plotRect.Height * index / 4));
            var costLabel = FormatCompactDecimal(maxCost * ratio);
            drawingSession.DrawText(
                costLabel,
                new Vector2(2, y - 7),
                labelColor,
                labelFormat);

            var tokenValue = (ulong)((decimal)maxTokens * ratio);
            drawingSession.DrawText(
                FormatCompactTokens(tokenValue),
                new Vector2((float)_plotRect.Right + 8, y - 7),
                labelColor,
                labelFormat);
        }
    }

    private void DrawBucketLabels(
        CanvasDrawingSession drawingSession,
        Color labelColor)
    {
        using var labelFormat = new CanvasTextFormat
        {
            FontFamily = "Segoe UI Variable",
            FontSize = 11,
            HorizontalAlignment = CanvasHorizontalAlignment.Center,
        };

        var stride = Points.Count <= 6 ? 1 : Math.Max(1, (int)Math.Ceiling(Points.Count / 6d));
        for (var index = 0; index < Points.Count; index += stride)
        {
            DrawBucketLabelAt(index, drawingSession, labelFormat, labelColor);
        }

        if ((Points.Count - 1) % stride != 0)
        {
            DrawBucketLabelAt(
                Points.Count - 1,
                drawingSession,
                labelFormat,
                labelColor);
        }
    }

    private void DrawBucketLabelAt(
        int index,
        CanvasDrawingSession drawingSession,
        CanvasTextFormat labelFormat,
        Color labelColor)
    {
        var x = Points.Count == 1
            ? (float)(_plotRect.Left + (_plotRect.Width / 2))
            : (float)(_plotRect.Left + (_plotRect.Width * index / (Points.Count - 1)));
        drawingSession.DrawText(
            Points[index].Label,
            new Rect(x - 35, _plotRect.Bottom + 9, 70, 22),
            labelColor,
            labelFormat);
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        Tooltip.Visibility = Visibility.Collapsed;
        _highlightedIndex = -1;
        ChartCanvas.Invalidate();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs eventArgs)
    {
        if (Points.Count == 0 || _plotRect.Width <= 0)
        {
            return;
        }

        var position = eventArgs.GetCurrentPoint(ChartCanvas).Position;
        if (!_plotRect.Contains(position))
        {
            Tooltip.Visibility = Visibility.Collapsed;
            _highlightedIndex = -1;
            ChartCanvas.Invalidate();
            return;
        }

        var ratio = (position.X - _plotRect.Left) / _plotRect.Width;
        var index = Points.Count == 1
            ? 0
            : (int)Math.Round(ratio * (Points.Count - 1));
        index = Math.Clamp(index, 0, Points.Count - 1);
        var point = Points[index];

        TooltipLabel.Text = point.Label;
        TooltipCost.Text = $"估算费用  {CurrencyCode} {point.EstimatedCost:N2}";
        TooltipTokens.Text = $"总 Tokens  {point.TotalTokens:N0}";
        TooltipCache.Text = $"缓存命中率  {point.CacheHitRate:P1}";
        TooltipTransform.X = Math.Clamp(position.X + 14, 8, Math.Max(8, ActualWidth - 220));
        TooltipTransform.Y = Math.Clamp(position.Y - 76, 8, Math.Max(8, ActualHeight - 112));
        Tooltip.Visibility = Visibility.Visible;

        if (_highlightedIndex != index)
        {
            _highlightedIndex = index;
            ChartCanvas.Invalidate();
        }
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs eventArgs)
    {
        Tooltip.Visibility = Visibility.Collapsed;
        _highlightedIndex = -1;
        ChartCanvas.Invalidate();
    }

    private void OnUnloaded(object sender, RoutedEventArgs eventArgs)
    {
        ChartCanvas.RemoveFromVisualTree();
    }

    private ChartPalette ResolvePalette()
    {
        var isLight = ActualTheme == ElementTheme.Light;
        var label = GetApplicationColor(
            "MutedForegroundBrush",
            isLight
                ? Color.FromArgb(220, 38, 68, 89)
                : Color.FromArgb(220, 233, 244, 252));
        var grid = GetApplicationColor(
            "ChartGridBrush",
            isLight
                ? Color.FromArgb(42, 18, 45, 66)
                : Color.FromArgb(38, 255, 255, 255));
        var markerOutline = GetApplicationColor(
            "PageForegroundBrush",
            isLight
                ? Color.FromArgb(235, 16, 41, 61)
                : Color.FromArgb(235, 245, 250, 255));

        if (IsHighContrastEnabled())
        {
            var windowText = GetApplicationColor(
                "SystemColorWindowTextColor",
                Color.FromArgb(255, 255, 255, 255));
            var window = GetApplicationColor(
                "SystemColorWindowColor",
                Color.FromArgb(255, 0, 0, 0));
            var highlight = GetApplicationColor(
                "SystemColorHighlightColor",
                windowText);
            var hotlight = GetApplicationColor(
                "SystemColorHotlightColor",
                windowText);
            var grayText = GetApplicationColor(
                "SystemColorGrayTextColor",
                windowText);

            return new ChartPalette(
                highlight,
                hotlight,
                windowText,
                windowText,
                windowText,
                grayText,
                window);
        }

        return isLight
            ? new ChartPalette(
                Color.FromArgb(255, 0, 120, 212),
                Color.FromArgb(255, 112, 70, 200),
                Color.FromArgb(255, 0, 125, 101),
                grid,
                label,
                Color.FromArgb(110, markerOutline.R, markerOutline.G, markerOutline.B),
                markerOutline)
            : new ChartPalette(
                Color.FromArgb(255, 93, 196, 255),
                Color.FromArgb(255, 188, 124, 255),
                Color.FromArgb(255, 69, 235, 202),
                grid,
                label,
                Color.FromArgb(95, markerOutline.R, markerOutline.G, markerOutline.B),
                markerOutline);
    }

    private static bool IsHighContrastEnabled()
    {
        try
        {
            return new AccessibilitySettings().HighContrast;
        }
        catch
        {
            return false;
        }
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

    private readonly record struct ChartPalette(
        Color Cost,
        Color Token,
        Color Cache,
        Color Grid,
        Color Label,
        Color Highlight,
        Color MarkerOutline);

    private static string FormatCompactTokens(ulong value)
    {
        return value switch
        {
            >= 1_000_000_000UL => $"{value / 1_000_000_000d:0.#}B",
            >= 1_000_000UL => $"{value / 1_000_000d:0.#}M",
            >= 1_000UL => $"{value / 1_000d:0.#}K",
            _ => value.ToString("N0", CultureInfo.CurrentCulture),
        };
    }

    private static string FormatCompactDecimal(decimal value)
    {
        return value switch
        {
            >= 1_000_000m => $"{value / 1_000_000m:0.#}M",
            >= 1_000m => $"{value / 1_000m:0.#}K",
            >= 100m => value.ToString("0", CultureInfo.CurrentCulture),
            _ => value.ToString("0.##", CultureInfo.CurrentCulture),
        };
    }
}
