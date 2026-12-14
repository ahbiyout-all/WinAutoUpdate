using Microsoft.Data.Sqlite;
using UpdateAgent.Guards;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Core.Storage;

public interface IJobStore
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task SaveJobAsync(JobDetail detail, CancellationToken cancellationToken = default);
    Task<JobDetail?> GetJobAsync(string jobId, CancellationToken cancellationToken = default);
    Task<JobDetail?> GetActiveJobAsync(string agentId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<JobSummary>> GetRecentJobsAsync(string agentId, int limit = 20, CancellationToken cancellationToken = default);
    Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default);
    Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default);
}

/// <summary>에이전트 로컬 SQLite 저장소. LabManager가 원본이고 이곳은 캐시다.</summary>
public sealed class SqliteJobStore : IJobStore
{
    /// <summary>
    /// 에이전트 DB에 보존하는 종료 작업 수. 이보다 오래된 종료 작업부터 지워
    /// 서비스가 오래 돌아도 DB가 무한히 커지지 않게 한다. 진행 중 작업은 대상이 아니다.
    /// </summary>
    public const int MaxTerminalJobs = 50;

    private readonly string _connectionString;

    public SqliteJobStore(string? databasePath = null)
    {
        var path = databasePath ?? Path.Combine(UpdateAgent.Shared.UpdateAgentConstants.DataDirectory, "agent.db");
        // 파일 이름만 전달되면 GetDirectoryName이 빈 문자열을 반환하므로 생성하지 않는다.
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            // 비공유 캐시는 같은 프로세스의 연결이 테이블 잠금으로 즉시 실패하는 것을 막는다(WAL 전제).
            Cache = SqliteCacheMode.Private,
            Pooling = true,
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA busy_timeout=5000;

            CREATE TABLE IF NOT EXISTS jobs (
                job_id TEXT PRIMARY KEY,
                agent_id TEXT NOT NULL,
                state INTEGER NOT NULL,
                updated_at TEXT NOT NULL,
                job_json TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_jobs_agent_state ON jobs(agent_id, state);
            CREATE INDEX IF NOT EXISTS ix_jobs_updated ON jobs(updated_at DESC);

            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task SaveJobAsync(JobDetail detail, CancellationToken cancellationToken = default)
    {
        await ExecuteWithBusyRetryAsync(async () =>
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO jobs(job_id, agent_id, state, updated_at, job_json)
                VALUES($id, $agent, $state, $updated, $json)
                ON CONFLICT(job_id) DO UPDATE SET
                    agent_id = excluded.agent_id,
                    state = excluded.state,
                    updated_at = excluded.updated_at,
                    job_json = excluded.job_json;
                """;
            command.Parameters.AddWithValue("$id", detail.Summary.JobId);
            command.Parameters.AddWithValue("$agent", detail.Summary.AgentId);
            command.Parameters.AddWithValue("$state", (int)detail.Summary.State);
            command.Parameters.AddWithValue("$updated", UtcClock.Format(detail.Summary.UpdatedAt));
            command.Parameters.AddWithValue("$json", UpdateAgentJson.Serialize(detail));
            await command.ExecuteNonQueryAsync(cancellationToken);

            // 종료 작업이 저장될 때만 오래된 이력을 정리한다. 진행 중 작업은
            // state 조건으로 제외되므로 어떤 경우에도 지워지지 않는다.
            if (detail.Summary.IsTerminal)
            {
                await using var prune = connection.CreateCommand();
                prune.CommandText = """
                    DELETE FROM jobs
                    WHERE state IN ($completed, $failed, $cancelled)
                      AND job_id NOT IN (
                          SELECT job_id FROM jobs
                          WHERE state IN ($completed, $failed, $cancelled)
                          ORDER BY updated_at DESC
                          LIMIT $keep
                      );
                    """;
                prune.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
                prune.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
                prune.Parameters.AddWithValue("$cancelled", (int)UpdateJobState.Cancelled);
                prune.Parameters.AddWithValue("$keep", MaxTerminalJobs);
                await prune.ExecuteNonQueryAsync(cancellationToken);
            }
        }, cancellationToken);
    }

    public async Task<JobDetail?> GetJobAsync(string jobId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT job_json FROM jobs WHERE job_id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", jobId);
        var json = await command.ExecuteScalarAsync(cancellationToken) as string;
        return json is null ? null : UpdateAgentJson.Deserialize<JobDetail>(json);
    }

    public async Task<JobDetail?> GetActiveJobAsync(string agentId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT job_json FROM jobs
            WHERE agent_id = $agent AND state NOT IN (8, 9, 10)
            ORDER BY updated_at DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$agent", agentId);
        var json = await command.ExecuteScalarAsync(cancellationToken) as string;
        return json is null ? null : UpdateAgentJson.Deserialize<JobDetail>(json);
    }

    public async Task<IReadOnlyList<JobSummary>> GetRecentJobsAsync(
        string agentId,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT job_json FROM jobs
            WHERE agent_id = $agent
            ORDER BY updated_at DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$agent", agentId);
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<JobSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var detail = UpdateAgentJson.Deserialize<JobDetail>(reader.GetString(0));
            if (detail is not null) results.Add(detail.Summary);
        }

        return results;
    }

    public async Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key = $key LIMIT 1;";
        command.Parameters.AddWithValue("$key", key);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    /// <summary>현재 값이 기대값과 같을 때만 비운다. 그 사이 새로 저장된 값을 지우지 않는다.</summary>
    public async Task<bool> ClearSettingIfUnchangedAsync(
        string key, string expectedValue, CancellationToken cancellationToken = default)
    {
        var cleared = false;
        await ExecuteWithBusyRetryAsync(async () =>
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE settings SET value = '', updated_at = $ts WHERE key = $key AND value = $expected;";
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$expected", expectedValue);
            command.Parameters.AddWithValue("$ts", UtcClock.FormatNow());
            cleared = await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }, cancellationToken);
        return cleared;
    }

    public async Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        await ExecuteWithBusyRetryAsync(async () =>
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO settings(key, value, updated_at) VALUES($key, $value, $ts)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at;
                """;
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", value);
            command.Parameters.AddWithValue("$ts", UtcClock.FormatNow());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
    }

    /// <summary>SQLite BUSY/LOCKED에 짧은 백오프로 재시도한다. 그 외 예외는 그대로 전파한다.</summary>
    private static async Task ExecuteWithBusyRetryAsync(
        Func<Task> action,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await action();
                return;
            }
            catch (SqliteException ex) when (attempt < 3 && ex.SqliteErrorCode is 5 or 6)
            {
                var delayMs = attempt switch { 0 => 100, 1 => 300, _ => 900 };
                await Task.Delay(delayMs, cancellationToken);
            }
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        try
        {
            // busy_timeout은 연결별 설정이라 매 연결마다 적용한다(데스크톱/CLI 동시 접속 대비).
            await using var pragma = connection.CreateCommand();
            pragma.CommandText = "PRAGMA busy_timeout=5000;";
            await pragma.ExecuteNonQueryAsync(cancellationToken);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
