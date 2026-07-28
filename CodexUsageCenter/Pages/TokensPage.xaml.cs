using System.Collections.Specialized;
using CodexUsageCenter.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel;
using Windows.Foundation;

namespace CodexUsageCenter.Pages;

public sealed partial class TokensPage : Page
{
    private bool _chartRenderQueued;

    public TokensPage()
    {
        ViewModel = DesignMode.DesignModeEnabled
            ? TokensViewModel.CreateDesignTime()
            : App.GetService<TokensViewModel>();
        InitializeComponent();

        Loaded += TokensPage_Loaded;
        ActualThemeChanged += TokensPage_ActualThemeChanged;
        ViewModel.TrendPoints.CollectionChanged += TrendPoints_CollectionChanged;
    }

    public TokensViewModel ViewModel { get; }

    private async void TokensPage_Loaded(object sender, RoutedEventArgs e)
    {
        await ViewModel.InitializeAsync();
        ScheduleChartRender();
    }

    private void TokensPage_ActualThemeChanged(FrameworkElement sender, object args)
    {
        ScheduleChartRender();
    }

    private void TrendPoints_CollectionChanged(
        object? sender,
        NotifyCollectionChangedEventArgs e)
    {
        ScheduleChartRender();
    }

    private void TrendCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ScheduleChartRender();
    }

    private void ScheduleChartRender()
    {
        if (_chartRenderQueued || DispatcherQueue is null)
        {
            return;
        }

        _chartRenderQueued = true;
        DispatcherQueue.TryEnqueue(
            () =>
            {
                _chartRenderQueued = false;
                RenderTrendChart();
            });
    }

    private void RenderTrendChart()
    {
        TrendCanvas.Children.Clear();

        double width = TrendCanvas.ActualWidth;
        double height = TrendCanvas.ActualHeight;
        IReadOnlyList<TokenTrendPoint> points = ViewModel.TrendPoints;

        if (width < 160 || height < 120 || points.Count == 0)
        {
            EmptyTrendMessage.Visibility = Visibility.Visible;
            return;
        }

        ulong maximum = FindMaximum(points);
        if (maximum == 0)
        {
            EmptyTrendMessage.Visibility = Visibility.Visible;
            return;
        }

        EmptyTrendMessage.Visibility = Visibility.Collapsed;

        const double left = 62;
        const double right = 14;
        const double top = 12;
        const double bottom = 36;
        double chartWidth = Math.Max(1, width - left - right);
        double chartHeight = Math.Max(1, height - top - bottom);

        DrawGrid(left, top, chartWidth, chartHeight, maximum);
        DrawXAxisLabels(points, left, top, chartWidth, chartHeight);

        DrawSeries(
            points,
            point => point.InputTokens,
            InputLegendDot.Fill,
            null,
            left,
            top,
            chartWidth,
            chartHeight,
            maximum);

        DrawSeries(
            points,
            point => point.CachedTokens,
            CachedLegendDot.Fill,
            new DoubleCollection { 6, 3 },
            left,
            top,
            chartWidth,
            chartHeight,
            maximum);

        DrawSeries(
            points,
            point => point.OutputTokens,
            OutputLegendDot.Fill,
            new DoubleCollection { 2, 2 },
            left,
            top,
            chartWidth,
            chartHeight,
            maximum);

        DrawSeries(
            points,
            point => point.ReasoningTokens,
            ReasoningLegendDot.Fill,
            new DoubleCollection { 8, 3, 2, 3 },
            left,
            top,
            chartWidth,
            chartHeight,
            maximum);
    }

    private void DrawGrid(
        double left,
        double top,
        double chartWidth,
        double chartHeight,
        ulong maximum)
    {
        Brush gridBrush = GetApplicationBrush("ChartGridBrush", Colors.Gray);
        Brush labelBrush = GetApplicationBrush("MutedForegroundBrush", Colors.Gray);

        for (int index = 0; index <= 4; index++)
        {
            double ratio = index / 4d;
            double y = top + (chartHeight * ratio);

            TrendCanvas.Children.Add(
                new Line
                {
                    X1 = left,
                    X2 = left + chartWidth,
                    Y1 = y,
                    Y2 = y,
                    Stroke = gridBrush,
                    StrokeThickness = index == 4 ? 1.2 : 0.8,
                    IsHitTestVisible = false
                });

            ulong axisValue = ScaleAxisValue(maximum, (uint)(4 - index), 4U);
            TextBlock label = new()
            {
                Text = TokensViewModel.FormatCompact(axisValue),
                FontSize = 11,
                Foreground = labelBrush,
                IsHitTestVisible = false
            };

            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, Math.Max(0, y - 9));
            TrendCanvas.Children.Add(label);
        }
    }

    private void DrawXAxisLabels(
        IReadOnlyList<TokenTrendPoint> points,
        double left,
        double top,
        double chartWidth,
        double chartHeight)
    {
        Brush labelBrush = GetApplicationBrush("MutedForegroundBrush", Colors.Gray);
        HashSet<int> labelIndexes =
        [
            0,
            points.Count / 2,
            points.Count - 1
        ];

        foreach (int index in labelIndexes.Order())
        {
            double x = GetX(index, points.Count, left, chartWidth);
            TextBlock label = new()
            {
                Text = points[index].Label,
                FontSize = 11,
                Foreground = labelBrush,
                IsHitTestVisible = false
            };

            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double labelWidth = label.DesiredSize.Width;
            double desiredLeft = x - (labelWidth / 2);
            double clampedLeft = Math.Clamp(
                desiredLeft,
                left,
                Math.Max(left, left + chartWidth - labelWidth));

            Canvas.SetLeft(label, clampedLeft);
            Canvas.SetTop(label, top + chartHeight + 10);
            TrendCanvas.Children.Add(label);
        }
    }

    private void DrawSeries(
        IReadOnlyList<TokenTrendPoint> points,
        Func<TokenTrendPoint, ulong?> selector,
        Brush brush,
        DoubleCollection? dashArray,
        double left,
        double top,
        double chartWidth,
        double chartHeight,
        ulong maximum)
    {
        Polyline? segment = null;

        for (int index = 0; index < points.Count; index++)
        {
            ulong? value = selector(points[index]);
            if (!value.HasValue)
            {
                CommitSegment(segment);
                segment = null;
                continue;
            }

            segment ??= CreateSeriesLine(brush, dashArray);

            double x = GetX(index, points.Count, left, chartWidth);
            decimal normalized = (decimal)value.Value / maximum;
            double y = top + chartHeight - ((double)normalized * chartHeight);
            segment.Points.Add(new Point(x, y));
        }

        CommitSegment(segment);
    }

    private static Polyline CreateSeriesLine(
        Brush brush,
        DoubleCollection? dashArray)
    {
        Polyline line = new()
        {
            Stroke = brush,
            StrokeThickness = 2.25,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false
        };

        if (dashArray is not null)
        {
            line.StrokeDashArray = dashArray;
        }

        return line;
    }

    private void CommitSegment(Polyline? segment)
    {
        if (segment is null || segment.Points.Count == 0)
        {
            return;
        }

        if (segment.Points.Count == 1)
        {
            Point point = segment.Points[0];
            AddMarker(point.X, point.Y, segment.Stroke);
            return;
        }

        TrendCanvas.Children.Add(segment);
        Point lastPoint = segment.Points[^1];
        AddMarker(lastPoint.X, lastPoint.Y, segment.Stroke);
    }

    private void AddMarker(double x, double y, Brush brush)
    {
        Ellipse marker = new()
        {
            Width = 6,
            Height = 6,
            Fill = brush,
            Stroke = GetApplicationBrush("GlassCardDenseBrush", Colors.Transparent),
            StrokeThickness = 1,
            IsHitTestVisible = false
        };

        Canvas.SetLeft(marker, x - 3);
        Canvas.SetTop(marker, y - 3);
        TrendCanvas.Children.Add(marker);
    }

    private static double GetX(
        int index,
        int count,
        double left,
        double chartWidth)
    {
        return count <= 1
            ? left + (chartWidth / 2)
            : left + (chartWidth * index / (count - 1d));
    }

    private static ulong FindMaximum(IEnumerable<TokenTrendPoint> points)
    {
        ulong maximum = 0;

        foreach (TokenTrendPoint point in points)
        {
            maximum = Math.Max(maximum, point.InputTokens);
            maximum = Math.Max(maximum, point.CachedTokens);
            maximum = Math.Max(maximum, point.OutputTokens);

            if (point.ReasoningTokens.HasValue)
            {
                maximum = Math.Max(maximum, point.ReasoningTokens.Value);
            }
        }

        return maximum;
    }

    private static ulong ScaleAxisValue(
        ulong maximum,
        uint numerator,
        uint denominator)
    {
        // Divide before multiplying so even UInt64.MaxValue remains safe.
        ulong quotient = maximum / denominator;
        ulong remainder = maximum % denominator;

        checked
        {
            return (quotient * numerator) +
                   ((remainder * numerator) / denominator);
        }
    }

    private static Brush GetApplicationBrush(string key, Windows.UI.Color fallback)
    {
        if (Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(
                key,
                out object? resource) &&
            resource is Brush brush)
        {
            return brush;
        }

        return new SolidColorBrush(fallback);
    }
}
