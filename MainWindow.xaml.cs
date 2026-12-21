using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MahApps.Metro.Controls;
using PingMonitor.Data;
using PingMonitor.Models;
using PingMonitor.Services;

namespace PingMonitor;

public partial class MainWindow : MetroWindow
{
    private readonly MonitorDatabase _database;
    private readonly MonitorService _monitor;
    private readonly ObservableCollection<SampleRow> _liveRows = [];
    private readonly List<ProbeSample> _liveSamples = [];
    private IReadOnlyList<ProbeSample> _analysisSamples = Array.Empty<ProbeSample>();
    private SummaryMetrics? _analysisMetrics;
    private string _analysisScope = string.Empty;
    private CancellationTokenSource? _monitorCancellation;
    private Task? _monitorTask;
    private long? _liveBatchNumber;
    private bool _closing;
    private bool _isAnalyzing;
    private bool _updatingFilters;
    private IReadOnlyList<SampleRow> _analysisRows = Array.Empty<SampleRow>();
    private IReadOnlyList<SampleRow> _visibleAnalysisRows = Array.Empty<SampleRow>();

    private IReadOnlyList<MonitorBatch> SelectedBatches =>
        BatchFilter.SelectedItems.OfType<BatchChoice>()
            .Where(choice => choice.Batch is not null)
            .Select(choice => choice.Batch!)
            .ToArray();

    private IReadOnlyList<string> SelectedTargets =>
        TargetFilter.SelectedItems.OfType<string>()
            .Where(target => !string.Equals(target, "全部目标", StringComparison.Ordinal))
            .ToArray();

    public MainWindow(MonitorDatabase database)
    {
        InitializeComponent();
        _database = database;
        _monitor = new MonitorService(database, new ProbeRunner());
        LiveGrid.ItemsSource = _liveRows;
        var informationalVersion = typeof(MainWindow).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        VersionLabel.Text = $"v{informationalVersion?.Split('+')[0] ?? "未知版本"}";
        DatabaseLabel.Text = $"SQLite · {System.IO.Path.GetFileName(database.DatabasePath)}";
        DatabaseLabel.ToolTip = database.DatabasePath;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await RefreshBatchFiltersAsync();
        }
        catch (Exception ex) { StatusText.Text = $"数据库读取失败：{ex.Message}"; }
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        var target = TargetBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(target)) { StatusText.Text = "请输入域名或 IP 地址。"; return; }
        if (!int.TryParse(IntervalBox.Text, out var interval) || interval < 1 || interval > 86400)
        { StatusText.Text = "间隔须为 1 到 86400 秒。"; return; }
        if (!int.TryParse(TimeoutBox.Text, out var timeout) || timeout < 100 || timeout > 60000)
        { StatusText.Text = "超时须为 100 到 60000 毫秒。"; return; }

        var mode = ModeBox.SelectedIndex == 1 ? "trace" : "ping";
        using var cancellation = new CancellationTokenSource();
        _monitorCancellation = cancellation;
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        TargetBox.IsEnabled = false;
        StatusText.Text = $"正在创建 {target} 的监测批次…";
        _monitorTask = Task.Run(() => _monitor.RunAsync(target, mode, TimeSpan.FromSeconds(interval), timeout,
            sample => Dispatcher.Invoke(() => AddLiveSample(sample)), cancellation.Token,
            onBatchStarted: batch => Dispatcher.Invoke(() =>
            {
                ResetLiveBatch(batch);
                AddTargetToHistory(target);
                StatusText.Text = $"正在监测 {target} · 批次 #{batch}";
            })));
        try { await _monitorTask; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { StatusText.Text = $"监测失败：{ex.Message}"; }
        finally
        {
            _monitorCancellation = null;
            _monitorTask = null;
            StopButton.IsEnabled = false;
            if (!_closing)
            {
                StartButton.IsEnabled = true;
                TargetBox.IsEnabled = true;
                if (cancellation.IsCancellationRequested) StatusText.Text = "监测已停止。";
                await TryRefreshBatchFiltersAsync();
            }
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _monitorCancellation?.Cancel();

    private void AddLiveSample(ProbeSample sample)
    {
        _liveSamples.Add(sample);
        _liveRows.Add(new SampleRow(sample));
        while (_liveSamples.Count > 100) _liveSamples.RemoveAt(0);
        while (_liveRows.Count > 100) _liveRows.RemoveAt(0);
        LiveGrid.ScrollIntoView(LiveGrid.Items[^1]);
        SampleChart.Draw(LiveChart, _liveSamples);
        UpdateLiveSummary();
    }

    private void UpdateLiveSummary()
    {
        if (_liveBatchNumber is not { } batch)
        {
            LiveSummary.Text = "当前窗口暂无监测批次";
            return;
        }

        var metrics = Statistics.Calculate(_liveSamples);
        LiveSummary.Text = $"批次 #{batch} · 最近 {_liveSamples.Count} 次 · 成功 {metrics.SuccessPercent:F2}% · 丢包 {metrics.LossPercent:F2}% · " +
            $"平均 {Show(metrics.AverageMs)} ms · P95 {Show(metrics.P95Ms)} ms · 最大 {Show(metrics.MaxMs)} ms";
    }

    // 实时页缓存当前窗口的采样回调数据，停止后保留本批次的最后 100 条。
    private void ResetLiveBatch(long? batchNumber)
    {
        _liveBatchNumber = batchNumber;
        _liveSamples.Clear();
        _liveRows.Clear();
        SampleChart.Draw(LiveChart, _liveSamples);
        UpdateLiveSummary();
    }

    private async void LastMinute_Click(object sender, RoutedEventArgs e) => await SetQuickRangeAsync(TimeSpan.FromMinutes(1));
    private async void LastFiveMinutes_Click(object sender, RoutedEventArgs e) => await SetQuickRangeAsync(TimeSpan.FromMinutes(5));
    private async void LastHour_Click(object sender, RoutedEventArgs e) => await SetQuickRangeAsync(TimeSpan.FromHours(1));
    private async void LastSixHours_Click(object sender, RoutedEventArgs e) => await SetQuickRangeAsync(TimeSpan.FromHours(6));
    private async void LastSevenDays_Click(object sender, RoutedEventArgs e) => await SetQuickRangeAsync(TimeSpan.FromDays(7));

    private async Task SetQuickRangeAsync(TimeSpan range)
    {
        var end = DateTime.Now;
        end = end.AddTicks(-(end.Ticks % TimeSpan.TicksPerSecond));
        FromDateTime.SelectedDateTime = end.Subtract(range);
        ToDateTime.SelectedDateTime = end;
        await AnalyzeAsync();
    }

    private async void Today_Click(object sender, RoutedEventArgs e)
    {
        var end = DateTime.Now;
        end = end.AddTicks(-(end.Ticks % TimeSpan.TicksPerSecond));
        FromDateTime.SelectedDateTime = end.Date;
        ToDateTime.SelectedDateTime = end;
        await AnalyzeAsync();
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e) => await AnalyzeAsync();

    private void ClearFromDateTime_Click(object sender, RoutedEventArgs e) => FromDateTime.SelectedDateTime = null;
    private void ClearToDateTime_Click(object sender, RoutedEventArgs e) => ToDateTime.SelectedDateTime = null;

    private async Task AnalyzeAsync()
    {
        if (_isAnalyzing) return;

        var from = ToLocalOffset(FromDateTime.SelectedDateTime);
        var to = ToLocalOffset(ToDateTime.SelectedDateTime);
        if (from.HasValue && to.HasValue && from > to)
        {
            StatusText.Text = "开始时间必须早于或等于结束时间。";
            return;
        }

        var batchNumbers = SelectedBatches.Select(batch => batch.BatchNumber).ToArray();
        var targets = SelectedTargets.ToArray();
        _isAnalyzing = true;
        QueryBusyOverlay.Visibility = Visibility.Visible;
        AnalyzeButton.IsEnabled = false;
        AnalysisScope.Text = "正在读取并计算匹配的历史记录…";

        try
        {
            // Give WPF a chance to paint the progress overlay before the query starts.
            await Dispatcher.Yield(DispatcherPriority.Background);
            var result = await Task.Run(async () =>
            {
                var samples = await _database.GetSamplesBetweenAsync(
                    from, to?.AddTicks(TimeSpan.TicksPerSecond - 1),
                    targets.Length == 0 ? null : targets,
                    batchNumbers.Length == 0 ? null : batchNumbers);
                var rows = samples.Select(sample => new SampleRow(sample)).ToArray();
                var metrics = Statistics.Calculate(samples);
                var targetMetrics = samples
                    .GroupBy(sample => sample.Target ?? "（未知目标）", StringComparer.OrdinalIgnoreCase)
                    .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(group => new TargetMetrics(group.Key, Statistics.Calculate(group.ToArray())))
                    .ToArray();
                return new AnalysisResult(samples, rows, metrics, targetMetrics);
            });

            _analysisSamples = result.Samples;
            _analysisMetrics = result.Metrics;
            _analysisRows = result.Rows;
            _visibleAnalysisRows = result.Rows;
            _analysisScope = DescribeScope(from, to, targets, batchNumbers);
            DetailFilterBox.Text = string.Empty;
            AnalysisGrid.ItemsSource = result.Rows;
            SampleChart.Draw(AnalysisChart, result.Samples);
            ShowMetrics(result.Metrics, result.TargetMetrics);
            AnalysisScope.Text = _analysisScope;
            SetExportButtonsEnabled(true);
            StatusText.Text = $"查询完成，共 {result.Samples.Count:N0} 条记录。";
        }
        catch (Exception ex)
        {
            AnalysisScope.Text = "查询失败";
            _analysisMetrics = null;
            _analysisRows = Array.Empty<SampleRow>();
            _visibleAnalysisRows = Array.Empty<SampleRow>();
            MetricsTabs.Items.Clear();
            AnalysisGrid.ItemsSource = null;
            SetExportButtonsEnabled(false);
            StatusText.Text = $"历史数据查询失败：{ex.Message}";
        }
        finally
        {
            QueryBusyOverlay.Visibility = Visibility.Collapsed;
            AnalyzeButton.IsEnabled = true;
            _isAnalyzing = false;
        }
    }

    private static DateTimeOffset? ToLocalOffset(DateTime? selected)
    {
        if (selected is not { } value) return null;
        var local = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }

    private static string DescribeScope(DateTimeOffset? from, DateTimeOffset? to,
        IReadOnlyList<string> targets, IReadOnlyList<long> batchNumbers)
    {
        var conditions = new List<string>
        {
            batchNumbers.Count == 0 ? "全部批次" : $"批次 #{string.Join(", #", batchNumbers)}",
            targets.Count == 0 ? "全部目标" : string.Join(", ", targets),
            from?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "不限开始时间",
            to?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "不限结束时间"
        };
        return string.Join(" · ", conditions);
    }

    private void ShowMetrics(SummaryMetrics overall, IReadOnlyList<TargetMetrics> targetMetrics)
    {
        MetricsTabs.Items.Clear();
        AddMetricsTab("全部目标", overall);
        foreach (var target in targetMetrics)
            AddMetricsTab(target.Target, target.Metrics);
    }

    private void AddMetricsTab(string header, SummaryMetrics metrics)
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserSortColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            Background = Brushes.White,
            Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
            GridLinesVisibility = DataGridGridLinesVisibility.All,
            HorizontalGridLinesBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
            VerticalGridLinesBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
            ItemsSource = CreateMetricRows(metrics)
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "指标", Binding = new System.Windows.Data.Binding(nameof(MetricRow.SampleMetric)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "值", Binding = new System.Windows.Data.Binding(nameof(MetricRow.SampleValue)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "指标", Binding = new System.Windows.Data.Binding(nameof(MetricRow.LatencyMetric)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "值", Binding = new System.Windows.Data.Binding(nameof(MetricRow.LatencyValue)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "指标", Binding = new System.Windows.Data.Binding(nameof(MetricRow.VariationMetric)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "值", Binding = new System.Windows.Data.Binding(nameof(MetricRow.VariationValue)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        MetricsTabs.Items.Add(new TabItem { Header = header, Content = grid });
    }

    private static MetricRow[] CreateMetricRows(SummaryMetrics metrics) =>
    [
        new("总样本", metrics.Total.ToString(CultureInfo.InvariantCulture), "最小值", Show(metrics.MinMs), "P95", Show(metrics.P95Ms)),
        new("成功 / 成功率", $"{metrics.Successful} / {metrics.SuccessPercent:F2}%", "平均值", Show(metrics.AverageMs), "P99", Show(metrics.P99Ms)),
        new("丢包 / 丢包率", $"{metrics.Lost} / {metrics.LossPercent:F2}%", "中位数", Show(metrics.MedianMs), "标准差", Show(metrics.StandardDeviationMs)),
        new("最长连续丢包", metrics.LongestLossStreak.ToString(CultureInfo.InvariantCulture), "最大值", Show(metrics.MaxMs), "抖动", Show(metrics.JitterMs)),
        new("观测跨度", metrics.Span?.ToString("c") ?? "—")
    ];

    private void ApplyDetailFilter_Click(object sender, RoutedEventArgs e) => ApplyDetailFilter();

    private void DetailFilterBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        ApplyDetailFilter();
        e.Handled = true;
    }

    private void ApplyDetailFilter()
    {
        try
        {
            var terms = ParseDetailFilter(DetailFilterBox.Text);
            var rows = _analysisRows.Where(row => terms.All(term => MatchesFilter(row, term))).ToArray();
            _visibleAnalysisRows = rows;
            AnalysisGrid.ItemsSource = rows;
            StatusText.Text = $"明细过滤完成，显示 {rows.Length:N0} / {_analysisRows.Count:N0} 条记录。";
        }
        catch (FormatException ex) { StatusText.Text = ex.Message; }
    }

    private static FilterTerm[] ParseDetailFilter(string text)
    {
        var terms = new List<FilterTerm>();
        foreach (var token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = token.IndexOf(':');
            if (separator <= 0) { terms.Add(new FilterTerm("text", token)); continue; }
            var field = token[..separator].ToLowerInvariant();
            var value = token[(separator + 1)..];
            if (value.Length == 0 || field is not ("target" or "batch" or "status" or "latency" or "time" or "address" or "error"))
                throw new FormatException($"过滤条件格式无效：{token}");
            terms.Add(new FilterTerm(field, value));
        }
        return terms.ToArray();
    }

    private static bool MatchesFilter(SampleRow row, FilterTerm term)
    {
        var value = term.Value;
        return term.Field switch
        {
            "target" => Contains(row.Target, value),
            "batch" => row.BatchNumber.ToString(CultureInfo.InvariantCulture).Contains(value, StringComparison.OrdinalIgnoreCase),
            "status" => Contains(row.Status, value),
            "time" => Contains(row.LocalTime, value),
            "address" => Contains(row.ResolvedAddress, value),
            "error" => Contains(row.Error, value),
            "latency" => MatchesLatency(row.Sample.LatencyMs, value),
            _ => Contains($"{row.LocalTime} {row.BatchNumber} {row.Target} {row.Status} {row.Latency} {row.ResolvedAddress} {row.Error} {row.TraceOutput}", value)
        };
    }

    private static bool MatchesLatency(double? latency, string expression)
    {
        if (expression == "lost") return !latency.HasValue;
        foreach (var op in new[] { ">=", "<=", ">", "<", "=" })
        {
            if (!expression.StartsWith(op, StringComparison.Ordinal)) continue;
            if (!double.TryParse(expression[op.Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold))
                throw new FormatException($"时延过滤值无效：{expression}");
            return latency.HasValue && (op switch
            {
                ">=" => latency.Value >= threshold,
                "<=" => latency.Value <= threshold,
                ">" => latency.Value > threshold,
                "<" => latency.Value < threshold,
                _ => Math.Abs(latency.Value - threshold) < 0.005
            });
        }
        if (!double.TryParse(expression, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact))
            throw new FormatException($"时延过滤值无效：{expression}");
        return latency.HasValue && Math.Abs(latency.Value - exact) < 0.005;
    }

    private static bool Contains(string? source, string value) =>
        source?.Contains(value, StringComparison.OrdinalIgnoreCase) == true;

    private async void ExportPdf_Click(object sender, RoutedEventArgs e)
    {
        if (_analysisMetrics is not { } metrics) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出历史分析 PDF", Filter = "PDF 文件 (*.pdf)|*.pdf",
            DefaultExt = ".pdf", AddExtension = true, FileName = "PingMonitor-历史分析.pdf"
        };
        if (dialog.ShowDialog(this) != true) return;

        var scope = _analysisScope;
        var chartBytes = CaptureAnalysisChart();
        await RunExportAsync("PDF", async () =>
        {
            var chartPath = Path.Combine(Path.GetTempPath(), $"PingMonitor-chart-{Guid.NewGuid():N}.png");
            try
            {
                await File.WriteAllBytesAsync(chartPath, chartBytes);
                await Task.Run(() => ReportExporter.ExportPdf(dialog.FileName, scope, metrics, chartPath));
            }
            finally { TryDeleteFile(chartPath); }
        });
    }

    private async void ExportMarkdown_Click(object sender, RoutedEventArgs e)
    {
        if (_analysisMetrics is not { } metrics) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出历史分析 Markdown", Filter = "Markdown 文件 (*.md)|*.md",
            DefaultExt = ".md", AddExtension = true, FileName = "PingMonitor-历史分析.md"
        };
        if (dialog.ShowDialog(this) != true) return;

        var chartPath = Path.ChangeExtension(dialog.FileName, ".png");
        if (File.Exists(chartPath) && MessageBox.Show(this,
            $"图表文件已存在，是否覆盖？\n{chartPath}", "确认覆盖图表", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        var scope = _analysisScope;
        var chartBytes = CaptureAnalysisChart();
        await RunExportAsync("Markdown", async () =>
        {
            await File.WriteAllBytesAsync(chartPath, chartBytes);
            await Task.Run(() => ReportExporter.ExportMarkdown(dialog.FileName, scope, metrics, chartPath));
        });
    }

    private async void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_analysisMetrics is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出筛选后的明细 CSV", Filter = "CSV 文件 (*.csv)|*.csv",
            DefaultExt = ".csv", AddExtension = true, FileName = "PingMonitor-明细.csv"
        };
        if (dialog.ShowDialog(this) != true) return;

        var samples = _visibleAnalysisRows.Select(row => row.Sample).ToArray();
        await RunExportAsync("CSV", () => Task.Run(() => ReportExporter.ExportCsv(dialog.FileName, samples)));
    }

    private byte[] CaptureAnalysisChart()
    {
        const int width = 1200;
        const int height = 360;
        var chart = new Canvas { Width = width, Height = height, Background = Brushes.White };
        chart.Measure(new Size(width, height));
        chart.Arrange(new Rect(0, 0, width, height));
        SampleChart.Draw(chart, _analysisSamples);
        chart.UpdateLayout();

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(chart);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private async Task RunExportAsync(string format, Func<Task> export)
    {
        SetExportButtonsEnabled(false);
        StatusText.Text = $"正在生成 {format} 导出文件…";
        try
        {
            await export();
            StatusText.Text = $"{format} 导出完成。";
        }
        catch (Exception ex) { StatusText.Text = $"{format} 导出失败：{ex.Message}"; }
        finally { SetExportButtonsEnabled(_analysisMetrics is not null); }
    }

    private void SetExportButtonsEnabled(bool enabled)
    {
        ExportPdfButton.IsEnabled = enabled;
        ExportMarkdownButton.IsEnabled = enabled;
        ExportCsvButton.IsEnabled = enabled;
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task RefreshBatchFiltersAsync()
    {
        var batches = await _database.GetBatchesAsync();
        var currentTarget = TargetBox.Text;
        var targetHistory = batches
            .GroupBy(batch => batch.Target, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First().Target)
            .Where(target => !string.IsNullOrWhiteSpace(target))
            .ToArray();
        TargetBox.ItemsSource = targetHistory;
        TargetBox.Text = string.IsNullOrWhiteSpace(currentTarget) ? "1.1.1.1" : currentTarget;
        var selectedTargets = SelectedTargets.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedBatchNumbers = SelectedBatches.Select(batch => batch.BatchNumber).ToHashSet();
        var targetValues = new[] { "全部目标" }.Concat(batches.Select(batch => batch.Target).Distinct(StringComparer.OrdinalIgnoreCase).Order()).ToArray();
        var choices = new List<BatchChoice> { new(null) };
        choices.AddRange(batches.Select(batch => new BatchChoice(batch)));
        _updatingFilters = true;
        try
        {
            TargetFilter.ItemsSource = targetValues;
            BatchFilter.ItemsSource = choices;
            TargetFilter.SelectedItems.Clear();
            BatchFilter.SelectedItems.Clear();
            if (selectedTargets.Count == 0)
                TargetFilter.SelectedItems.Add(targetValues[0]);
            else
            {
                foreach (var target in targetValues.Skip(1).Where(value => selectedTargets.Contains(value)))
                    TargetFilter.SelectedItems.Add(target);
            }

            var matchingChoices = choices.Skip(1).Where(choice => choice.Batch is not null && selectedBatchNumbers.Contains(choice.Batch.BatchNumber)).ToArray();
            if (matchingChoices.Length == 0)
                BatchFilter.SelectedItems.Add(choices[0]);
            else
                foreach (var choice in matchingChoices) BatchFilter.SelectedItems.Add(choice);
        }
        finally { _updatingFilters = false; }
    }

    private void AddTargetToHistory(string target)
    {
        var history = (TargetBox.ItemsSource as IEnumerable<string> ?? []).ToList();
        if (!history.Contains(target, StringComparer.OrdinalIgnoreCase)) history.Add(target);
        TargetBox.ItemsSource = history;
        TargetBox.Text = target;
    }

    private async Task TryRefreshBatchFiltersAsync()
    {
        try { await RefreshBatchFiltersAsync(); }
        catch (Exception ex) { StatusText.Text = $"读取批次失败：{ex.Message}"; }
    }

    private void BatchFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingFilters)
        {
            _updatingFilters = true;
            try
            {
                var allChoice = BatchFilter.Items.OfType<BatchChoice>().FirstOrDefault(choice => choice.Batch is null);
                if (allChoice is not null && e.AddedItems.Contains(allChoice))
                {
                    foreach (var choice in BatchFilter.SelectedItems.OfType<BatchChoice>().Where(choice => choice.Batch is not null).ToArray())
                        BatchFilter.SelectedItems.Remove(choice);
                }
                else if (e.AddedItems.OfType<BatchChoice>().Any(choice => choice.Batch is not null) && BatchFilter.SelectedItems.Contains(allChoice))
                {
                    BatchFilter.SelectedItems.Remove(allChoice);
                }
            }
            finally { _updatingFilters = false; }
        }
        DeleteBatchButton.IsEnabled = SelectedBatches.Count == 1 && SelectedBatches[0].IsRunning == false;
    }

    private void TargetFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingFilters) return;
        if (TargetFilter.SelectedItems.Contains("全部目标") && e.AddedItems.Contains("全部目标"))
        {
            _updatingFilters = true;
            try
            {
                foreach (var target in TargetFilter.SelectedItems.OfType<string>().Where(target => target != "全部目标").ToArray())
                    TargetFilter.SelectedItems.Remove(target);
            }
            finally { _updatingFilters = false; }
        }
        else if (e.AddedItems.OfType<string>().Any(target => target != "全部目标") && TargetFilter.SelectedItems.Contains("全部目标"))
        {
            _updatingFilters = true;
            try { TargetFilter.SelectedItems.Remove("全部目标"); }
            finally { _updatingFilters = false; }
        }
    }

    private async void DeleteBatch_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedBatches.Count != 1 || SelectedBatches[0].IsRunning) return;
        var batch = SelectedBatches[0];
        if (MessageBox.Show(this, $"删除批次 #{batch.BatchNumber}（{batch.Target}）及其全部样本？",
            "删除批次", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        try
        {
            var deleted = await _database.DeleteBatchAsync(batch.BatchNumber);
            if (_liveBatchNumber == batch.BatchNumber) ResetLiveBatch(null);
            _analysisSamples = Array.Empty<ProbeSample>();
            _analysisMetrics = null;
            _analysisScope = string.Empty;
            SetExportButtonsEnabled(false);
            AnalysisGrid.ItemsSource = null;
            SampleChart.Draw(AnalysisChart, _analysisSamples);
            AnalysisScope.Text = "批次、目标、开始时间和结束时间均可单独使用或组合。";
            MetricsTabs.Items.Clear();
            _analysisRows = Array.Empty<SampleRow>();
            _visibleAnalysisRows = Array.Empty<SampleRow>();
            await RefreshBatchFiltersAsync();
            StatusText.Text = $"已删除批次 #{batch.BatchNumber} 及其 {deleted} 条样本。";
        }
        catch (Exception ex) { StatusText.Text = $"删除批次失败：{ex.Message}"; }
    }

    private void Samples_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is DataGrid { SelectedItem: SampleRow row })
            StatusText.Text = row.Sample.TraceOutput is { Length: > 0 } trace ? trace : row.Sample.Error ?? string.Empty;
    }

    private void LiveChart_SizeChanged(object sender, SizeChangedEventArgs e) => SampleChart.Draw(LiveChart, _liveSamples);
    private void AnalysisChart_SizeChanged(object sender, SizeChangedEventArgs e) => SampleChart.Draw(AnalysisChart, _analysisSamples);

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != MainTabs) return;
        if (MainTabs.SelectedIndex == 0) SampleChart.Draw(LiveChart, _liveSamples);
        if (MainTabs.SelectedIndex == 1)
        {
            _ = TryRefreshBatchFiltersAsync();
            SampleChart.Draw(AnalysisChart, _analysisSamples);
        }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_closing)
        {
            e.Cancel = true;
            return;
        }
        if (_monitorTask is not { } monitor) return;

        e.Cancel = true;
        if (MessageBox.Show(this, "当前监测批次尚未结束。是否停止监测并退出 PingMonitor？",
            "确认退出", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        _closing = true;
        StatusText.Text = "正在结束监测并退出…";
        _monitorCancellation?.Cancel();
        try { await monitor; }
        catch { /* Start_Click 已处理采样任务的异常。 */ }
        // 等待第一次 Closing 返回，再发起真正的关闭。
        await Dispatcher.Yield(DispatcherPriority.Background);
        _closing = false;
        Close();
    }

    private static string Show(double? value) => value.HasValue ? value.Value.ToString("F2", CultureInfo.InvariantCulture) : "—";

    private sealed class SampleRow
    {
        public SampleRow(ProbeSample sample) => Sample = sample;

        public ProbeSample Sample { get; }
        public long BatchNumber => Sample.BatchNumber;
        public string LocalTime => Sample.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");
        public string Status => Sample.Success ? "成功" : "丢包";
        public string Latency => Sample.LatencyMs.HasValue ? Sample.LatencyMs.Value.ToString("F2", CultureInfo.InvariantCulture) : "—";
        public string? ResolvedAddress => Sample.ResolvedAddress;
        public string? Error => Sample.Error;
        public string? TraceOutput => Sample.TraceOutput;
        public string? Target => Sample.Target;
    }

    private sealed record MetricRow(string SampleMetric, string SampleValue, string LatencyMetric = "", string LatencyValue = "",
        string VariationMetric = "", string VariationValue = "");

    private sealed record AnalysisResult(
        IReadOnlyList<ProbeSample> Samples, IReadOnlyList<SampleRow> Rows, SummaryMetrics Metrics,
        IReadOnlyList<TargetMetrics> TargetMetrics);

    private sealed record TargetMetrics(string Target, SummaryMetrics Metrics);
    private sealed record FilterTerm(string Field, string Value);

    private sealed record BatchChoice(MonitorBatch? Batch)
    {
        public override string ToString()
        {
            if (Batch is null) return "全部批次";
            var state = Batch.IsRunning ? "运行中" : Batch.EndedAt.HasValue ? "已结束" : "已中断";
            return $"#{Batch.BatchNumber} · {Batch.Target} · {Batch.Mode} · {Batch.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {Batch.SampleCount} 条 · {state}";
        }
    }
}

