using System.Globalization;
using System.Text.Json;
using PingMonitor.Data;
using PingMonitor.Models;
using PingMonitor.Services;

namespace PingMonitor.Cli;

/// <summary>CLI 与桌面界面共用采样、数据库及统计实现。</summary>
public static class CommandLine
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            PrintHelp();
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        var allowedOptions = command switch
        {
            "monitor" => new[] { "target", "mode", "interval", "timeout", "count", "export", "export-path", "db" },
            "analyze" => ["from", "to", "target", "batch", "details", "json", "export", "export-path", "db"],
            "batches" => ["json", "db"],
            "delete-batch" => ["batch", "db"],
            _ => throw new ArgumentException($"未知命令：{args[0]}。运行 PingMonitor.exe help 查看用法。")
        };
        var options = ParseOptions(args[1..], allowedOptions);
        ValidateExportOptions(options, command);
        var database = new MonitorDatabase(options.GetValueOrDefault("db", DatabasePaths.Default));
        await database.InitializeAsync();

        return command switch
        {
            "monitor" => await MonitorAsync(options, database),
            "analyze" => await AnalyzeAsync(options, database),
            "batches" => await ListBatchesAsync(options, database),
            "delete-batch" => await DeleteBatchAsync(options, database),
            _ => throw new InvalidOperationException()
        };
    }

    private static async Task<int> MonitorAsync(Dictionary<string, string> options, MonitorDatabase database)
    {
        var target = Required(options, "target");
        var mode = options.GetValueOrDefault("mode", "ping").ToLowerInvariant();
        if (mode is not ("ping" or "trace")) throw new ArgumentException("--mode 必须为 ping 或 trace。");
        var intervalSeconds = ParseInt(options, "interval", 1, 1, 86400);
        var timeoutMs = ParseInt(options, "timeout", 1000, 100, 60000);
        var sampleCount = ParseOptionalInt(options, "count", 1, 1_000_000);
        var service = new MonitorService(database, new ProbeRunner());
        long? batchNumber = null;
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) => { eventArgs.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancelHandler;
        try
        {
            Console.WriteLine($"正在监测 {target}，模式 {mode}，间隔 {intervalSeconds}s。按 Ctrl+C 停止。\n数据库：{database.DatabasePath}");
            await service.RunAsync(target, mode, TimeSpan.FromSeconds(intervalSeconds), timeoutMs,
                PrintSample, stop.Token, sampleCount, batch =>
                {
                    batchNumber = batch;
                    Console.WriteLine($"批次号：{batch}");
                });
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { Console.CancelKeyPress -= cancelHandler; }
        if (options.ContainsKey("export") && batchNumber.HasValue)
        {
            var samples = await database.GetSamplesBetweenAsync(null, null, batchNumber: batchNumber);
            await ExportAsync(options, samples, $"批次：{batchNumber} · 目标：{target} · 模式：{mode}");
        }
        return 0;
    }

    private static async Task<int> AnalyzeAsync(Dictionary<string, string> options, MonitorDatabase database)
    {
        var now = DateTimeOffset.Now;
        var batch = ParseBatchNumber(options);
        var from = ParseDate(options, "from", batch.HasValue ? null : now.AddHours(-1));
        var to = ParseDate(options, "to", batch.HasValue ? null : now);
        if (from > to) throw new ArgumentException("--from 必须早于或等于 --to。");
        var selectedTarget = options.TryGetValue("target", out var targetFilter) ? targetFilter : null;
        var samples = await database.GetSamplesBetweenAsync(from, to, selectedTarget, batch);
        var metrics = Statistics.Calculate(samples);
        var scope = BuildAnalysisScope(from, to, selectedTarget, batch);
        if (options.ContainsKey("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new { from, to, target = selectedTarget, batchNumber = batch, metrics, samples }, JsonOptions));
        }
        else
        {
            Console.WriteLine($"时间范围：{from?.ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "不限"} 至 {to?.ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "不限"}");
            Console.WriteLine($"批次：{batch?.ToString() ?? "全部"}    目标：{selectedTarget ?? "全部目标"}    样本：{metrics.Total}    成功：{metrics.Successful} ({metrics.SuccessPercent:F2}%)    丢包：{metrics.Lost} ({metrics.LossPercent:F2}%)");
            Console.WriteLine($"时延 ms  最小 {Show(metrics.MinMs)}  平均 {Show(metrics.AverageMs)}  中位数 {Show(metrics.MedianMs)}  P95 {Show(metrics.P95Ms)}  P99 {Show(metrics.P99Ms)}  最大 {Show(metrics.MaxMs)}  标准差 {Show(metrics.StandardDeviationMs)}  抖动 {Show(metrics.JitterMs)}");
            Console.WriteLine($"最长连续丢包：{metrics.LongestLossStreak} 次");
            Console.WriteLine($"覆盖时长：{metrics.Span?.ToString("c") ?? "—"}");
            if (options.ContainsKey("details"))
            {
                Console.WriteLine("时间(UTC)                    批次    目标                 状态    时延(ms)  地址             错误");
                foreach (var sample in samples)
                    Console.WriteLine($"{sample.Timestamp:yyyy-MM-dd HH:mm:ss.fff}  {sample.BatchNumber,-7} {sample.Target,-20} {(sample.Success ? "成功" : "丢包"),-4}  {Show(sample.LatencyMs),8}  {sample.ResolvedAddress,-16} {sample.Error}");
            }
        }
        if (options.ContainsKey("export")) await ExportAsync(options, samples, scope, metrics);
        return 0;
    }

    private static async Task ExportAsync(Dictionary<string, string> options, IReadOnlyList<ProbeSample> samples, string scope, SummaryMetrics? metrics = null)
    {
        var format = options["export"];
        var path = Path.GetFullPath(options["export-path"]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (format == "csv")
        {
            await Task.Run(() => ReportExporter.ExportCsv(path, samples));
        }
        else
        {
            metrics ??= Statistics.Calculate(samples);
            var chartPath = format == "markdown" ? Path.ChangeExtension(path, ".png") : Path.Combine(Path.GetTempPath(), $"PingMonitor-{Guid.NewGuid():N}.png");
            try
            {
                await File.WriteAllBytesAsync(chartPath, RenderChartPng(samples));
                await Task.Run(() =>
                {
                    if (format == "pdf") ReportExporter.ExportPdf(path, scope, metrics, chartPath);
                    else ReportExporter.ExportMarkdown(path, scope, metrics, chartPath);
                });
            }
            finally
            {
                if (format == "pdf" && File.Exists(chartPath)) File.Delete(chartPath);
            }
        }
        var message = format == "markdown" ? $"已导出 Markdown：{path}（图表：{Path.ChangeExtension(path, ".png")}）" : $"已导出 {format.ToUpperInvariant()}：{path}";
        (options.ContainsKey("json") ? Console.Error : Console.Out).WriteLine(message);
    }

    private static byte[] RenderChartPng(IReadOnlyList<ProbeSample> samples)
    {
        byte[]? image = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { image = SampleChart.RenderPng(samples, 1200, 360); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException("无法生成趋势图。", failure);
        return image!;
    }

    private static string BuildAnalysisScope(DateTimeOffset? from, DateTimeOffset? to, string? target, long? batch) =>
        $"时间：{from?.ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "不限"} 至 {to?.ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "不限"} · 批次：{batch?.ToString() ?? "全部"} · 目标：{target ?? "全部目标"}";

    private static void ValidateExportOptions(Dictionary<string, string> options, string command)
    {
        if (!options.ContainsKey("export") && !options.ContainsKey("export-path")) return;
        if (command is not ("monitor" or "analyze")) throw new ArgumentException("仅 monitor 和 analyze 支持导出。");
        if (!options.TryGetValue("export", out var format) || !options.TryGetValue("export-path", out var path))
            throw new ArgumentException("导出需要同时指定 --export 格式 和 --export-path 文件路径。");
        format = format.ToLowerInvariant();
        if (format is not ("pdf" or "markdown" or "csv")) throw new ArgumentException("--export 必须为 pdf、markdown 或 csv。");
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("--export-path 不能为空。");
        options["export"] = format;
    }

    private static async Task<int> ListBatchesAsync(Dictionary<string, string> options, MonitorDatabase database)
    {
        var batches = await database.GetBatchesAsync();
        if (options.ContainsKey("json"))
            Console.WriteLine(JsonSerializer.Serialize(batches, JsonOptions));
        else
        {
            Console.WriteLine("批次    目标                 模式    样本数    状态    开始时间(本地)");
            foreach (var batch in batches)
            {
                var state = batch.IsRunning ? "运行中" : batch.EndedAt.HasValue ? "已结束" : "已中断";
                Console.WriteLine($"{batch.BatchNumber,-7} {batch.Target,-20} {batch.Mode,-7} {batch.SampleCount,-9} {state}    {batch.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
            }
        }
        return 0;
    }

    private static async Task<int> DeleteBatchAsync(Dictionary<string, string> options, MonitorDatabase database)
    {
        var batch = ParseBatchNumber(options) ?? throw new ArgumentException("缺少必需参数 --batch。");
        var count = await database.DeleteBatchAsync(batch);
        Console.WriteLine($"已删除批次 #{batch} 及其 {count} 条样本。");
        return 0;
    }

    private static long? ParseBatchNumber(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("batch", out var text)) return null;
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var batch) || batch <= 0)
            throw new ArgumentException("--batch 需要正整数批次号。");
        return batch;
    }

    private static Dictionary<string, string> ParseOptions(string[] args, string[] allowedOptions)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < args.Length; index++)
        {
            var key = args[index];
            if (!key.StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"无法识别的参数：{key}");
            key = key[2..].ToLowerInvariant();
            if (!allowedOptions.Contains(key)) throw new ArgumentException($"无法识别的参数：--{key}");
            if (options.ContainsKey(key)) throw new ArgumentException($"参数 --{key} 重复。");
            if (key == "json" || key == "details") { options[key] = "true"; continue; }
            if (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]) || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"参数 --{key} 需要一个值。");
            options[key] = args[++index];
        }
        return options;
    }

    private static DateTimeOffset? ParseDate(Dictionary<string, string> options, string key, DateTimeOffset? fallback)
    {
        if (!options.TryGetValue(key, out var value)) return fallback;
        if (!DateTimeOffset.TryParse(value, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var result))
            throw new ArgumentException($"无法解析 --{key} 时间：{value}");
        return result;
    }

    private static int ParseInt(Dictionary<string, string> options, string key, int fallback, int minimum, int maximum)
    {
        if (!options.TryGetValue(key, out var text)) return fallback;
        if (!int.TryParse(text, out var value) || value < minimum || value > maximum)
            throw new ArgumentException($"--{key} 的有效范围是 {minimum} 到 {maximum}。");
        return value;
    }

    private static int? ParseOptionalInt(Dictionary<string, string> options, string key, int minimum, int maximum)
    {
        if (!options.TryGetValue(key, out var text)) return null;
        if (!int.TryParse(text, out var value) || value < minimum || value > maximum)
            throw new ArgumentException($"--{key} 的有效范围是 {minimum} 到 {maximum}。");
        return value;
    }

    private static string Required(Dictionary<string, string> options, string key) =>
        options.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"缺少必需参数 --{key}。");

    private static string Show(double? value) => value.HasValue ? value.Value.ToString("F2", CultureInfo.InvariantCulture) : "—";

    private static void PrintSample(ProbeSample sample) =>
        Console.WriteLine($"{sample.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss}  {(sample.Success ? $"{sample.LatencyMs:F0} ms" : "超时")}  {sample.ResolvedAddress}  {sample.Error}");

    private static void PrintHelp()
    {
        Console.WriteLine("PingMonitor - Windows 持续 ping 与历史分析\n\n" +
            "  PingMonitor.exe gui [--db 文件]\n" +
            "  PingMonitor.exe monitor --target <域名或 IP> [--mode ping|trace] [--interval 秒] [--timeout 毫秒] [--count 次数] [--export pdf|markdown|csv --export-path 文件] [--db 文件]\n" +
            "  PingMonitor.exe batches [--json] [--db 文件]\n" +
            "  PingMonitor.exe analyze [--batch 批次号] [--from 时间] [--to 时间] [--target 域名或 IP] [--details] [--json] [--export pdf|markdown|csv --export-path 文件] [--db 文件]\n" +
            "  PingMonitor.exe delete-batch --batch 批次号 [--db 文件]\n\n" +
            "时间可用本地时间或带时区的 ISO 8601。指定批次时默认查询整批，否则默认最近一小时。\n" +
            $"默认数据库：{DatabasePaths.Default}\n" +
            "trace 模式对每次 ping 附加一次最多 12 跳的 Windows tracert。按 Ctrl+C 停止监测。");
    }
}
