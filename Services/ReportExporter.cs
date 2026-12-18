using System.Globalization;
using System.Text;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PingMonitor.Models;

namespace PingMonitor.Services;

/// <summary>导出历史查询结果的汇总报告和原始明细。</summary>
public static class ReportExporter
{
    public static void ExportPdf(string path, string scope, SummaryMetrics metrics, string chartPath)
    {
        var document = new Document();
        document.Info.Title = "PingMonitor 历史分析报告";
        var normalStyle = document.Styles[StyleNames.Normal]!;
        normalStyle.Font.Name = GetReportFontFamily();
        normalStyle.Font.Size = 10;
        var section = document.AddSection();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.TopMargin = Unit.FromCentimeter(1.6);
        section.PageSetup.BottomMargin = Unit.FromCentimeter(1.6);
        section.AddParagraph("PingMonitor 历史分析报告", "Title");
        section.AddParagraph("查询条件：" + scope);
        section.AddParagraph("生成时间：" + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        section.AddParagraph("汇总指标", "Heading2");
        var table = section.AddTable();
        table.Borders.Color = Colors.LightGray;
        table.Borders.Width = 0.5;
        table.AddColumn(Unit.FromCentimeter(5));
        table.AddColumn(Unit.FromCentimeter(11));
        var header = table.AddRow();
        header.Shading.Color = Color.FromRgb(230, 239, 250);
        header.Cells[0].AddParagraph("指标");
        header.Cells[1].AddParagraph("数值");
        foreach (var metric in GetMetrics(metrics))
        {
            var row = table.AddRow();
            row.Cells[0].AddParagraph(metric.Name);
            row.Cells[1].AddParagraph(metric.Value);
        }
        section.AddParagraph("时延趋势", "Heading2");
        var image = section.AddImage(chartPath);
        image.Width = Unit.FromCentimeter(17);
        image.LockAspectRatio = true;
        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        renderer.PdfDocument.Save(path);
    }

    public static void ExportMarkdown(string path, string scope, SummaryMetrics metrics, string chartPath)
    {
        var lines = new List<string>
        {
            "# PingMonitor 历史分析报告", string.Empty,
            "- 查询条件：" + scope,
            "- 生成时间：" + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            string.Empty, "## 汇总指标", string.Empty, "| 指标 | 数值 |", "| --- | ---: |"
        };
        foreach (var metric in GetMetrics(metrics))
            lines.Add("| " + EscapeMarkdown(metric.Name) + " | " + EscapeMarkdown(metric.Value) + " |");
        lines.AddRange([string.Empty, "## 时延趋势", string.Empty,
            "![时延趋势](" + Uri.EscapeDataString(Path.GetFileName(chartPath)) + ")"]);
        File.WriteAllText(path, string.Join(Environment.NewLine, lines), new UTF8Encoding(true));
    }

    public static void ExportCsv(string path, IReadOnlyList<ProbeSample> samples)
    {
        var csv = new StringBuilder("时间(本地),批次,目标,状态,时延(ms),解析地址,错误,Trace输出" + Environment.NewLine);
        foreach (var sample in samples)
        {
            var values = new[]
            {
                sample.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture),
                sample.BatchNumber.ToString(CultureInfo.InvariantCulture), sample.Target ?? string.Empty,
                sample.Success ? "成功" : "丢包", sample.LatencyMs?.ToString("F2", CultureInfo.InvariantCulture) ?? string.Empty,
                sample.ResolvedAddress ?? string.Empty, sample.Error ?? string.Empty, sample.TraceOutput ?? string.Empty
            };
            csv.AppendLine(string.Join(",", values.Select(value => "\"" + value.Replace("\"", "\"\"") + "\"")));
        }
        File.WriteAllText(path, csv.ToString(), new UTF8Encoding(true));
    }

    private static IReadOnlyList<(string Name, string Value)> GetMetrics(SummaryMetrics metrics) =>
    [
        ("总样本", metrics.Total.ToString("N0", CultureInfo.InvariantCulture)),
        ("成功样本", metrics.Successful.ToString("N0", CultureInfo.InvariantCulture)),
        ("成功率", metrics.SuccessPercent.ToString("F2", CultureInfo.InvariantCulture) + "%"),
        ("丢包样本", metrics.Lost.ToString("N0", CultureInfo.InvariantCulture)),
        ("丢包率", metrics.LossPercent.ToString("F2", CultureInfo.InvariantCulture) + "%"),
        ("最小值", FormatMs(metrics.MinMs)), ("最大值", FormatMs(metrics.MaxMs)),
        ("平均值", FormatMs(metrics.AverageMs)), ("中位数", FormatMs(metrics.MedianMs)),
        ("P95", FormatMs(metrics.P95Ms)), ("P99", FormatMs(metrics.P99Ms)),
        ("标准差", FormatMs(metrics.StandardDeviationMs)), ("抖动", FormatMs(metrics.JitterMs)),
        ("最长连续丢包", metrics.LongestLossStreak.ToString(CultureInfo.InvariantCulture)),
        ("观测跨度", metrics.Span?.ToString("c") ?? "—")
    ];

    private static string FormatMs(double? value) =>
        value.HasValue ? value.Value.ToString("F2", CultureInfo.InvariantCulture) + " ms" : "—";

    private static string EscapeMarkdown(string value) =>
        value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    private static string GetReportFontFamily()
    {
        var fontDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        // Prefer an installed CJK OpenType font that PDFsharp can resolve directly.
        return File.Exists(Path.Combine(fontDirectory, "Noto Sans SC (TrueType).otf")) ? "Noto Sans SC" : "Arial";
    }

}

