using PingMonitor.Models;

namespace PingMonitor.Services;

/// <summary>对成功样本计算时延分位数，对全部样本计算丢包。</summary>
public static class Statistics
{
    public static SummaryMetrics Calculate(IReadOnlyList<ProbeSample> samples)
    {
        var successful = samples.Where(sample => sample.Success && sample.LatencyMs.HasValue)
            .Select(sample => sample.LatencyMs!.Value).Order().ToArray();
        var lost = samples.Count - successful.Length;
        double? average = successful.Length == 0 ? null : successful.Average();
        double? standardDeviation = average is null ? null : Math.Sqrt(
            successful.Select(value => Math.Pow(value - average.Value, 2)).Average());
        var jitterValues = samples.Where(sample => sample.Success && sample.LatencyMs.HasValue)
            .Select(sample => sample.LatencyMs!.Value).ToArray();
        double? jitter = jitterValues.Length < 2 ? null :
            jitterValues.Zip(jitterValues.Skip(1), (first, next) => Math.Abs(next - first)).Average();
        var longestLossStreak = 0;
        var currentLossStreak = 0;
        foreach (var sample in samples)
        {
            if (sample.Success && sample.LatencyMs.HasValue) currentLossStreak = 0;
            else currentLossStreak++;
            longestLossStreak = Math.Max(longestLossStreak, currentLossStreak);
        }

        return new SummaryMetrics(
            samples.Count, successful.Length, lost,
            samples.Count == 0 ? 0 : lost * 100d / samples.Count,
            samples.Count == 0 ? 0 : successful.Length * 100d / samples.Count,
            successful.Length == 0 ? null : successful[0],
            successful.Length == 0 ? null : successful[^1],
            average,
            Percentile(successful, 50), Percentile(successful, 95), Percentile(successful, 99),
            standardDeviation, jitter, longestLossStreak,
            samples.Count == 0 ? null : samples[0].Timestamp,
            samples.Count == 0 ? null : samples[^1].Timestamp,
            samples.Count < 2 ? TimeSpan.Zero : samples[^1].Timestamp - samples[0].Timestamp);
    }

    /// <summary>使用线性插值计算分位数，便于小样本下获得平滑且可解释的估计。</summary>
    private static double? Percentile(double[] sortedValues, double percentile)
    {
        if (sortedValues.Length == 0) return null;
        var rank = (sortedValues.Length - 1) * percentile / 100d;
        var lowerIndex = (int)Math.Floor(rank);
        var upperIndex = (int)Math.Ceiling(rank);
        var fraction = rank - lowerIndex;
        return sortedValues[lowerIndex] + (sortedValues[upperIndex] - sortedValues[lowerIndex]) * fraction;
    }
}
