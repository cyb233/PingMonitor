namespace PingMonitor.Data;

public static class DatabasePaths
{
    /// <summary>默认数据库与客户端同目录，包括单文件发布版。</summary>
    public static string Default => Path.Combine(AppContext.BaseDirectory, "monitor.db");
}
