namespace PingMonitor.Models;

/// <summary>每次点击“开始”或执行一次 monitor 命令都会创建一个独立批次。</summary>
public sealed record MonitorBatch(
    long BatchNumber, string Target, string Mode, DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt, long SampleCount, bool IsRunning);

/// <summary>一次采样的原始结果。超时样本的 LatencyMs 为 null，仍计入丢包率。</summary>
public sealed record ProbeSample(
    long Id, long SessionId, DateTimeOffset Timestamp, bool Success, double? LatencyMs,
    string? ResolvedAddress, string? Error, string? TraceOutput, string? Target = null)
{
    // SessionId 继续出现在旧版 CLI JSON 中，两者指向同一个 SQLite 主键。
    public long BatchNumber => SessionId;
}

public sealed record SummaryMetrics(
    int Total, int Successful, int Lost, double LossPercent, double SuccessPercent,
    double? MinMs, double? MaxMs, double? AverageMs, double? MedianMs, double? P95Ms,
    double? P99Ms, double? StandardDeviationMs, double? JitterMs, int LongestLossStreak,
    DateTimeOffset? FirstAt, DateTimeOffset? LastAt, TimeSpan? Span);
