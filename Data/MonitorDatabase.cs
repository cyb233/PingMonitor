using System.Diagnostics;
using Microsoft.Data.Sqlite;
using PingMonitor.Models;

namespace PingMonitor.Data;

/// <summary>使用 SQLite WAL 和短事务协调不同客户端的采样与批次管理。</summary>
public sealed class MonitorDatabase(string databasePath)
{
    private const string SampleQuery = """
        SELECT p.id, p.session_id, p.timestamp, p.success, p.latency_ms,
               p.resolved_address, p.error, p.trace_output, s.target
        FROM samples p JOIN sessions s ON s.id = p.session_id
        """;

    public string DatabasePath { get; } = Path.GetFullPath(databasePath);

    private SqliteConnection CreateConnection() => new(new SqliteConnectionStringBuilder
    {
        DataSource = DatabasePath,
        DefaultTimeout = 10,
        ForeignKeys = true
    }.ToString());

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        await using var connection = CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL";
        await command.ExecuteScalarAsync();

        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        // 原有 session ID 就是批次号。持久化编号上限，删除最大批次后也不会复用编号。
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS sessions (
                id INTEGER PRIMARY KEY, target TEXT NOT NULL, mode TEXT NOT NULL,
                started_at TEXT NOT NULL, ended_at TEXT);
            CREATE TABLE IF NOT EXISTS samples (
                id INTEGER PRIMARY KEY, session_id INTEGER NOT NULL REFERENCES sessions(id),
                timestamp TEXT NOT NULL, success INTEGER NOT NULL, latency_ms REAL,
                resolved_address TEXT, error TEXT, trace_output TEXT);
            CREATE INDEX IF NOT EXISTS ix_samples_time ON samples(timestamp);
            CREATE INDEX IF NOT EXISTS ix_samples_session_time ON samples(session_id, timestamp);
            CREATE TABLE IF NOT EXISTS batch_sequence (
                singleton INTEGER PRIMARY KEY CHECK(singleton = 1), last_number INTEGER NOT NULL);
            INSERT OR IGNORE INTO batch_sequence VALUES (1, 0);
            UPDATE batch_sequence SET last_number = (SELECT MAX(id) FROM sessions)
                WHERE last_number < (SELECT MAX(id) FROM sessions);
            CREATE TABLE IF NOT EXISTS active_batches (
                batch_no INTEGER PRIMARY KEY REFERENCES sessions(id),
                process_id INTEGER NOT NULL, process_started INTEGER NOT NULL);
            """;
        await command.ExecuteNonQueryAsync();
        transaction.Commit();
    }

    public async Task<long> StartBatchAsync(string target, string mode)
    {
        using var process = Process.GetCurrentProcess();
        await using var connection = CreateConnection();
        await connection.OpenAsync();
        using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE batch_sequence SET last_number = last_number + 1;
            INSERT INTO sessions(id, target, mode, started_at)
                SELECT last_number, $target, $mode, $started FROM batch_sequence;
            INSERT INTO active_batches(batch_no, process_id, process_started)
                SELECT last_number, $pid, $processStarted FROM batch_sequence;
            SELECT last_number FROM batch_sequence;
            """;
        command.Parameters.AddWithValue("$target", target);
        command.Parameters.AddWithValue("$mode", mode);
        command.Parameters.AddWithValue("$started", DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("$pid", process.Id);
        command.Parameters.AddWithValue("$processStarted", process.StartTime.ToUniversalTime().Ticks);
        var batchNumber = (long)(await command.ExecuteScalarAsync())!;
        transaction.Commit();
        return batchNumber;
    }

    public async Task EndBatchAsync(long batchNumber)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync();
        using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE sessions SET ended_at = $ended WHERE id = $batch AND ended_at IS NULL;
            DELETE FROM active_batches WHERE batch_no = $batch;
            """;
        command.Parameters.AddWithValue("$ended", DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("$batch", batchNumber);
        await command.ExecuteNonQueryAsync();
        transaction.Commit();
    }

    public async Task SaveSampleAsync(ProbeSample sample)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO samples(session_id, timestamp, success, latency_ms, resolved_address, error, trace_output)
            VALUES ($batch, $time, $success, $latency, $address, $error, $trace)
            """;
        command.Parameters.AddWithValue("$batch", sample.BatchNumber);
        command.Parameters.AddWithValue("$time", sample.Timestamp.ToString("O"));
        command.Parameters.AddWithValue("$success", sample.Success ? 1 : 0);
        command.Parameters.AddWithValue("$latency", (object?)sample.LatencyMs ?? DBNull.Value);
        command.Parameters.AddWithValue("$address", (object?)sample.ResolvedAddress ?? DBNull.Value);
        command.Parameters.AddWithValue("$error", (object?)sample.Error ?? DBNull.Value);
        command.Parameters.AddWithValue("$trace", (object?)sample.TraceOutput ?? DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<IReadOnlyList<MonitorBatch>> GetBatchesAsync()
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.id, s.target, s.mode, s.started_at, s.ended_at,
                   (SELECT COUNT(*) FROM samples WHERE session_id = s.id),
                   a.process_id, a.process_started
            FROM sessions s LEFT JOIN active_batches a ON a.batch_no = s.id
            ORDER BY s.id DESC
            """;
        var batches = new List<MonitorBatch>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var running = !reader.IsDBNull(6) && IsProcessRunning(reader.GetInt32(6), reader.GetInt64(7));
            batches.Add(new MonitorBatch(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                DateTimeOffset.Parse(reader.GetString(3)),
                reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4)), reader.GetInt64(5), running));
        }
        return batches;
    }

    public async Task<long> DeleteBatchAsync(long batchNumber)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync();
        using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$batch", batchNumber);
        command.CommandText = "SELECT process_id, process_started FROM active_batches WHERE batch_no = $batch";
        await using (var reader = await command.ExecuteReaderAsync())
        {
            if (await reader.ReadAsync() && IsProcessRunning(reader.GetInt32(0), reader.GetInt64(1)))
                throw new InvalidOperationException($"批次 #{batchNumber} 正在运行，请停止该批次后再删除。");
        }

        // 旧数据库的外键没有级联删除，显式删除子记录并在同一事务中提交。
        command.CommandText = "DELETE FROM samples WHERE session_id = $batch RETURNING id";
        long deleted = 0;
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync()) deleted++;
        }
        command.CommandText = "DELETE FROM active_batches WHERE batch_no = $batch";
        await command.ExecuteNonQueryAsync();
        command.CommandText = "DELETE FROM sessions WHERE id = $batch";
        if (await command.ExecuteNonQueryAsync() == 0)
            throw new ArgumentException($"批次 #{batchNumber} 不存在。");
        transaction.Commit();
        return deleted;
    }

    public async Task<IReadOnlyList<ProbeSample>> GetSamplesBetweenAsync(
        DateTimeOffset? from, DateTimeOffset? to, string? target = null, long? batchNumber = null)
        => await GetSamplesBetweenAsync(
            from, to,
            target is null ? null : new[] { target },
            batchNumber.HasValue ? new[] { batchNumber.Value } : null);

    public async Task<IReadOnlyList<ProbeSample>> GetSamplesBetweenAsync(
        DateTimeOffset? from, DateTimeOffset? to,
        IReadOnlyCollection<string>? targets,
        IReadOnlyCollection<long>? batchNumbers)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = SampleQuery + "\nWHERE 1 = 1";
        // 只拼接固定 SQL 片段，让 SQLite 能使用批次或时间索引。用户输入始终通过参数传入。
        if (batchNumbers is { Count: > 0 })
        {
            var parameters = batchNumbers.Select((value, index) =>
            {
                var parameter = "$batch" + index;
                command.Parameters.AddWithValue(parameter, value);
                return parameter;
            });
            command.CommandText += " AND p.session_id IN (" + string.Join(",", parameters) + ")";
        }
        if (from.HasValue) AddFilter("p.timestamp >= $from", "$from", from.Value.ToUniversalTime().ToString("O"));
        if (to.HasValue) AddFilter("p.timestamp <= $to", "$to", to.Value.ToUniversalTime().ToString("O"));
        if (targets is { Count: > 0 })
        {
            var parameters = targets.Select((value, index) =>
            {
                var parameter = "$target" + index;
                command.Parameters.AddWithValue(parameter, value);
                return parameter;
            });
            command.CommandText += " AND s.target IN (" + string.Join(",", parameters) + ")";
        }
        command.CommandText += " ORDER BY p.timestamp, p.id";
        return await ReadSamplesAsync(command);

        void AddFilter(string condition, string parameter, object value)
        {
            command.CommandText += " AND " + condition;
            command.Parameters.AddWithValue(parameter, value);
        }
    }

    private static async Task<List<ProbeSample>> ReadSamplesAsync(SqliteCommand command)
    {
        var rows = new List<ProbeSample>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new ProbeSample(reader.GetInt64(0), reader.GetInt64(1), DateTimeOffset.Parse(reader.GetString(2)),
                reader.GetInt64(3) != 0, reader.IsDBNull(4) ? null : reader.GetDouble(4),
                reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetString(8)));
        }
        return rows;
    }

    private static bool IsProcessRunning(int processId, long startedAt)
    {
        // 同时比对启动时间，防止进程退出后 Windows 重用 PID。
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == startedAt;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }
}
