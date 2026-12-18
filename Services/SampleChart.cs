using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.IO;
using PingMonitor.Models;

namespace PingMonitor.Services;

/// <summary>用 WPF 内置图元绘制时延折线和丢包标记，不引入额外绘图库。</summary>
public static class SampleChart
{
    public static byte[] RenderPng(IReadOnlyList<ProbeSample> samples, int width, int height)
    {
        var canvas = new System.Windows.Controls.Canvas
        {
            Width = width,
            Height = height,
            Background = Brushes.White
        };
        canvas.Measure(new Size(width, height));
        canvas.Arrange(new Rect(0, 0, width, height));
        Draw(canvas, samples);
        canvas.UpdateLayout();

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    public static void Draw(FrameworkElement host, IReadOnlyList<ProbeSample> samples)
    {
        if (host is not System.Windows.Controls.Canvas canvas ||
            canvas.ActualWidth < 20 || canvas.ActualHeight < 20) return;
        samples = ReduceForDisplay(samples);
        canvas.Children.Clear();
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        const double left = 52;
        const double right = 12;
        const double top = 28;
        const double bottom = 34;
        var plotWidth = Math.Max(1, width - left - right);
        var plotHeight = Math.Max(1, height - top - bottom);
        var valid = samples.Where(sample => sample.Success && sample.LatencyMs.HasValue)
            .Select(sample => sample.LatencyMs!.Value).ToArray();
        var maximum = valid.Length == 0 ? 0 : valid.Max();
        var ceiling = NiceCeiling(maximum);
        var timestamps = samples.Select(sample => sample.Timestamp).ToArray();
        var firstTimestamp = timestamps.Length == 0 ? DateTimeOffset.MinValue : timestamps[0];
        var lastTimestamp = timestamps.Length < 2 ? firstTimestamp.AddSeconds(1) : timestamps[^1];
        var timeSpan = Math.Max(1, (lastTimestamp - firstTimestamp).TotalSeconds);

        for (var tick = 0; tick <= 4; tick++)
        {
            var value = ceiling * tick / 4;
            var y = top + plotHeight * (4 - tick) / 4;
            canvas.Children.Add(new Line
            {
                X1 = left, X2 = width - right, Y1 = y, Y2 = y,
                Stroke = new SolidColorBrush(Color.FromRgb(226, 232, 240)), StrokeThickness = 1
            });
            AddLabel(canvas, FormatAxisValue(value), 0, y - 9, left - 8, TextAlignment.Right);
        }

        for (var tick = 0; tick <= 4; tick++)
        {
            var ratio = tick / 4d;
            var x = left + plotWidth * ratio;
            canvas.Children.Add(new Line
            {
                X1 = x, X2 = x, Y1 = top, Y2 = top + plotHeight,
                Stroke = new SolidColorBrush(Color.FromRgb(241, 245, 249)), StrokeThickness = 1
            });
            var timestamp = firstTimestamp.AddSeconds(timeSpan * ratio).ToLocalTime();
            var pattern = lastTimestamp - firstTimestamp >= TimeSpan.FromDays(1) ? "MM-dd HH:mm" : "HH:mm:ss";
            AddLabel(canvas, timestamp.ToString(pattern), x - 38, top + plotHeight + 6, 76, TextAlignment.Center);
        }

        var series = samples
            .GroupBy(sample => sample.Target ?? $"批次 #{sample.BatchNumber}", StringComparer.OrdinalIgnoreCase)
            .ToArray();
        for (var index = 0; index < series.Length; index++)
        {
            var color = SeriesColors[index % SeriesColors.Length];
            AddLegend(canvas, series[index].Key, color, index);
            DrawSeries(canvas, series[index], color, left, top, plotWidth, plotHeight,
                ceiling, firstTimestamp, timeSpan);
        }
    }

    private static readonly Color[] SeriesColors =
    [
        Color.FromRgb(37, 99, 235),
        Color.FromRgb(5, 150, 105),
        Color.FromRgb(234, 88, 12),
        Color.FromRgb(124, 58, 237),
        Color.FromRgb(219, 39, 119),
        Color.FromRgb(14, 116, 144),
        Color.FromRgb(161, 98, 7),
        Color.FromRgb(71, 85, 105)
    ];

    private static void DrawSeries(
        Canvas canvas, IEnumerable<ProbeSample> samples, Color color,
        double left, double top, double plotWidth, double plotHeight,
        double ceiling, DateTimeOffset firstTimestamp, double timeSpan)
    {
        var segment = CreateSeriesLine(color);
        var points = new List<Point>();
        var seriesSamples = samples.ToArray();
        foreach (var sample in seriesSamples)
        {
            var xRatio = Math.Clamp((sample.Timestamp - firstTimestamp).TotalSeconds / timeSpan, 0, 1);
            var x = left + plotWidth * xRatio;
            if (sample.Success && sample.LatencyMs.HasValue)
            {
                points.Add(new Point(x, top + plotHeight - Math.Min(sample.LatencyMs.Value, ceiling) / ceiling * plotHeight));
                continue;
            }

            AddSegment(canvas, segment, points);
            segment = CreateSeriesLine(color);
            points.Clear();
            var loss = new Ellipse { Width = 8, Height = 8, Fill = Brushes.IndianRed };
            Canvas.SetLeft(loss, x - 4);
            Canvas.SetTop(loss, top + plotHeight - 4);
            canvas.Children.Add(loss);
        }
        AddSegment(canvas, segment, points);
    }

    private static Polyline CreateSeriesLine(Color color) => new()
    {
        Stroke = new SolidColorBrush(color),
        StrokeThickness = 2,
        StrokeLineJoin = PenLineJoin.Round
    };

    private static void AddLegend(Canvas canvas, string text, Color color, int index)
    {
        const double itemWidth = 170;
        var item = new StackPanel { Orientation = Orientation.Horizontal, Width = itemWidth, Height = 20 };
        item.Children.Add(new Rectangle
        {
            Width = 18,
            Height = 3,
            Fill = new SolidColorBrush(color),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 5, 0)
        });
        item.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        Canvas.SetLeft(item, 56 + index * itemWidth);
        Canvas.SetTop(item, 2);
        canvas.Children.Add(item);
    }

    private static double NiceCeiling(double maximum)
    {
        if (maximum <= 0) return 10;
        var rawStep = maximum / 4;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(rawStep)));
        var fraction = rawStep / magnitude;
        var niceFraction = fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10;
        return niceFraction * magnitude * 4;
    }

    private static string FormatAxisValue(double value) =>
        value >= 100 ? value.ToString("0") : value >= 10 ? value.ToString("0.#") : value.ToString("0.##");

    private static void AddLabel(Canvas canvas, string text, double left, double top, double width, TextAlignment alignment)
    {
        var label = new TextBlock
        {
            Text = text,
            Width = width,
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            TextAlignment = alignment,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Canvas.SetLeft(label, left);
        Canvas.SetTop(label, top);
        canvas.Children.Add(label);
    }

    // 保留每段中的首尾、最高最低时延和丢包点，避免大型查询把 UI 线程压在绘图上。
    private static IReadOnlyList<ProbeSample> ReduceForDisplay(IReadOnlyList<ProbeSample> samples)
    {
        const int maximumBuckets = 500;
        if (samples.Count <= maximumBuckets * 4) return samples;

        var bucketSize = (samples.Count + maximumBuckets - 1) / maximumBuckets;
        var reduced = new List<ProbeSample>(maximumBuckets * 4);
        for (var start = 0; start < samples.Count; start += bucketSize)
        {
            var end = Math.Min(start + bucketSize, samples.Count);
            var minimum = -1;
            var maximum = -1;
            var firstLoss = -1;
            for (var index = start; index < end; index++)
            {
                var sample = samples[index];
                if (!sample.Success || !sample.LatencyMs.HasValue)
                {
                    if (firstLoss < 0) firstLoss = index;
                    continue;
                }

                if (minimum < 0 || sample.LatencyMs < samples[minimum].LatencyMs) minimum = index;
                if (maximum < 0 || sample.LatencyMs > samples[maximum].LatencyMs) maximum = index;
            }

            var indices = new[] { start, minimum, maximum, firstLoss, end - 1 }
                .Where(index => index >= start)
                .Distinct()
                .Order();
            foreach (var index in indices) reduced.Add(samples[index]);
        }
        return reduced;
    }

    private static void AddSegment(System.Windows.Controls.Canvas canvas, Polyline segment, List<Point> points)
    {
        if (points.Count < 1) return;
        foreach (var point in points) segment.Points.Add(point);
        canvas.Children.Add(segment);
    }
}
