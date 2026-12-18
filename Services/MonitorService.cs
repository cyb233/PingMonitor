using System.Diagnostics;
using PingMonitor.Data;
using PingMonitor.Models;

namespace PingMonitor.Services;

/// <summary>串行采样，确保一次较慢的 trace 完成后再发起下一次请求。</summary>
public sealed class MonitorService(MonitorDatabase database, ProbeRunner probeRunner)
{
    public async Task RunAsync(
        string target, string mode, TimeSpan interval, int timeoutMs,
        Action<ProbeSample> onSample, CancellationToken cancellationToken, int? maxSamples = null,
        Action<long>? onBatchStarted = null)
    {
        // 即使用户立刻停止，本次启动也应保留一个可查询的批次。
        var batchNumber = await database.StartBatchAsync(target, mode);
        var sampleCount = 0;
        try
        {
            onBatchStarted?.Invoke(batchNumber);
            while (!cancellationToken.IsCancellationRequested)
            {
                var probeStartedAt = Stopwatch.GetTimestamp();
                var sample = await probeRunner.ProbeAsync(batchNumber, target, mode, timeoutMs, cancellationToken);
                // 完整返回的探测结果即使恰逢用户点停止，也应先可靠写入历史。
                await database.SaveSampleAsync(sample);
                onSample(sample);
                if (maxSamples.HasValue && ++sampleCount >= maxSamples.Value) break;

                // 按每轮开始时间控制间隔，慢速 trace 超过间隔时不再额外等待。
                var remaining = interval - Stopwatch.GetElapsedTime(probeStartedAt);
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, cancellationToken);
            }
        }
        finally
        {
            await database.EndBatchAsync(batchNumber);
        }
    }
}
