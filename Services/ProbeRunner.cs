using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net;
using System.Text;
using System.Globalization;
using PingMonitor.Models;

namespace PingMonitor.Services;

/// <summary>使用系统 ICMP API 测量往返时间，按需附加 Windows tracert 路由信息。</summary>
public sealed class ProbeRunner
{
    static ProbeRunner()
    {
        // Windows 系统命令通常使用 OEM 代码页输出本地化文本，例如简体中文的 936。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public async Task<ProbeSample> ProbeAsync(
        long sessionId, string target, string mode, int timeoutMs, CancellationToken cancellationToken)
    {
        var timestamp = DateTimeOffset.UtcNow;
        try
        {
            using var ping = new Ping();
            var addresses = await Dns.GetHostAddressesAsync(target, cancellationToken);
            if (addresses.Length == 0) throw new PingException("目标域名没有解析到 IP 地址。");
            var reply = await ping.SendPingAsync(addresses[0], TimeSpan.FromMilliseconds(timeoutMs),
                new byte[32], new PingOptions(64, true), cancellationToken);
            var success = reply.Status == IPStatus.Success;
            var trace = mode == "trace" ? await TraceAsync(target, timeoutMs, cancellationToken) : null;
            return new ProbeSample(0, sessionId, timestamp, success,
                success ? reply.RoundtripTime : null, reply.Address?.ToString(),
                success ? null : reply.Status.ToString(), trace);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ProbeSample(0, sessionId, timestamp, false, null, null, ex.Message, null);
        }
    }

    private static async Task<string> TraceAsync(string target, int timeoutMs, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "tracert.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = GetWindowsCommandEncoding(),
                StandardErrorEncoding = GetWindowsCommandEncoding()
            },
            EnableRaisingEvents = true
        };
        process.StartInfo.ArgumentList.Add("-d");
        process.StartInfo.ArgumentList.Add("-h");
        process.StartInfo.ArgumentList.Add("12");
        process.StartInfo.ArgumentList.Add("-w");
        process.StartInfo.ArgumentList.Add(Math.Clamp(timeoutMs, 100, 5000).ToString());
        process.StartInfo.ArgumentList.Add(target);
        process.Start();
        using var registration = cancellationToken.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            var output = await outputTask;
            var error = await errorTask;
            return string.IsNullOrWhiteSpace(error) ? output.Trim() : $"{output.Trim()}\n{error.Trim()}";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
    }

    private static Encoding GetWindowsCommandEncoding()
    {
        var codePage = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
        return Encoding.GetEncoding(codePage);
    }
}
