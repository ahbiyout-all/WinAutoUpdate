using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using UpdateAgent.Guards;
using UpdateAgent.LabManager.Observability;
using UpdateAgent.LabManager.Services;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.LabManager.Storage;

public sealed record AgentRecord
{
    public required AgentInfo Agent { get; init; }
    public required AgentTelemetry Telemetry { get; init; }
    public bool Online { get; init; }
    public DateTimeOffset LastSeen { get; init; }

    /// <summary>교사 대시보드가 표시하는 무결성/이탈 판정. 계산하지 않은 경로에서는 null이다.</summary>
    public AgentIntegrityView? Integrity { get; init; }
}

public sealed record LabJobRecord
{
    public required JobSummary Summary { get; init; }
    public JobDetail? Detail { get; init; }
    public string MachineName { get; init; } = "";

    /// <summary>서버가 발급한 상관관계 ID. 이전 작업은 null이며 화면에는 "없음"으로 표시한다.</summary>
    public string? CorrelationId { get; init; }
}

public sealed record AuditEntry
{
    public long Id { get; init; }
    public DateTimeOffset Timestamp { get; init; }
    public string Actor { get; init; } = "";
    public string Action { get; init; } = "";
    public string Target { get; init; } = "";
    public string Detail { get; init; } = "";
    public string? CorrelationId { get; init; }
}

/// <summary>
/// 감사 로그 조회 조건. 비어 있는 항목은 필터하지 않으며, 행위자·동작·대상은 부분 일치한다.
/// FromUtc/ToUtc는 저장된 UTC 시각 문자열과 같은 형식으로 비교한다.
/// </summary>
public sealed record AuditQuery
{
    public int Limit { get; init; } = 200;
    public string? Actor { get; init; }
    public string? Action { get; init; }
    public string? Target { get; init; }
    public DateTimeOffset? FromUtc { get; init; }
    public DateTimeOffset? ToUtc { get; init; }
}

/// <summary>명령 이력 조회 조건. Statuses가 null이거나 비면 상태를 가리지 않는다.</summary>
public sealed record CommandQuery
{
    public string? AgentId { get; init; }
    public int Limit { get; init; } = 200;
    public IReadOnlyList<CommandStatus>? Statuses { get; init; }
    public DateTimeOffset? FromUtc { get; init; }
    public DateTimeOffset? ToUtc { get; init; }
}

/// <summary>작업 상태/명령 전이 한 건. DedupeKey가 같으면 한 번만 저장된다.</summary>
public sealed record JobTransition
{
    public long Id { get; init; }
    public string JobId { get; init; } = "";
    public DateTimeOffset Timestamp { get; init; }
    public string Event { get; init; } = "";
    public string? FromState { get; init; }
    public string? ToState { get; init; }
    public string Phase { get; init; } = "";
    public string Message { get; init; } = "";
    public string Actor { get; init; } = "";
    public string? CorrelationId { get; init; }
    public string DedupeKey { get; init; } = "";
}

/// <summary>리포트용 전이 요약. 기록이 없으면 Count=0, 시각=null이다.</summary>
public sealed record JobTransitionSummary(
    int Count,
    DateTimeOffset? FirstAt,
    DateTimeOffset? LastAt);

/// <summary>리포트용 작업 행. 값이 없으면 빈 문자열 대신 null로 둔다.</summary>
public sealed record JobReportRow(
    string JobId,
    string? AgentId,
    string? MachineName,
    string State,
    string? Phase,
    string? Message,
    DateTimeOffset? StartedAt,
    DateTimeOffset? UpdatedAt,
    string? CorrelationId);

/// <summary>
/// 배치별 예약 상태. 작업 상세 JSON과 분리해 에이전트 체크인이 덮어쓰지 않도록 보존한다.
/// </summary>
public sealed record JobRolloutSchedule
{
    public required string JobId { get; init; }
    public required string AgentId { get; init; }
    public string MachineName { get; init; } = "";
    public int BatchIndex { get; init; }
    public int BatchCount { get; init; }
    public int IntervalSeconds { get; init; }
    public DateTimeOffset DueAt { get; init; }
    public string PayloadJson { get; init; } = "{}";
    public DateTimeOffset? DispatchedAt { get; init; }
    public DateTimeOffset? CancelledAt { get; init; }
}

/// <summary>교사 PC의 LabManager SQLite 저장소. 작업 상태의 원본이다.</summary>
public sealed class LabStore
{
    /// <summary>
    /// 실시간 스냅샷과 단일 에이전트가 만들 수 있는 비종료 작업의 상한.
    /// 상한을 넘으면 최신 작업만 표시하고 나머지는 "확인 불가"로 처리한다.
    /// </summary>
    public const int MaxActiveJobs = 500;

    /// <summary>PC별로 보존하는 종료 작업의 최대 개수. 오래된 종료 작업부터 정리한다.</summary>
    public const int MaxRetainedTerminalJobsPerAgent = 200;

    /// <summary>
    /// VACUUM으로 공간을 회수할 최소 DB 크기(페이지, 4KB 기준 8MB).
    /// 작은 DB는 압축 이득이 적고 잠금만 오래 잡을 수 있다.
    /// </summary>
    internal const long ReclaimMinPages = 2048;

    private readonly int _onlineThresholdSeconds;
    private readonly string _connectionString;

    /// <summary>온라인/오래됨 판정에 사용하는 체크인 기준 간격(초).</summary>
    public int OnlineThresholdSeconds => _onlineThresholdSeconds;

    // JSON으로 저장되는 모델의 시각도 UTC로 맞춘다. TEXT 컬럼과 비교 시 오프셋이 섞이지 않게 한다.
    private static AgentInfo ToUtc(AgentInfo agent) => agent with
    {
        FirstSeen = agent.FirstSeen.ToUniversalTime(),
        LastSeen = agent.LastSeen.ToUniversalTime(),
    };

    private static AgentTelemetry ToUtc(AgentTelemetry telemetry) => telemetry with
    {
        Timestamp = telemetry.Timestamp.ToUniversalTime(),
        CurrentJob = telemetry.CurrentJob is { } job ? ToUtc(job) : null,
        CurrentJobDetail = telemetry.CurrentJobDetail is { } detail ? ToUtc(detail) : null,
    };

    private static JobSummary ToUtc(JobSummary summary) => summary with
    {
        StartedAt = summary.StartedAt.ToUniversalTime(),
        UpdatedAt = summary.UpdatedAt.ToUniversalTime(),
        ReportedAt = summary.ReportedAt?.ToUniversalTime(),
        CompletedAt = summary.CompletedAt?.ToUniversalTime(),
        PauseUntil = summary.PauseUntil?.ToUniversalTime(),
    };

    private static JobDetail ToUtc(JobDetail detail) => detail with { Summary = ToUtc(detail.Summary) };

    private static MaestroChecklist ToUtc(MaestroChecklist checklist) => checklist with
    {
        ProtectionSuspendedConfirmedAt = checklist.ProtectionSuspendedConfirmedAt?.ToUniversalTime(),
        ProtectionRestoredConfirmedAt = checklist.ProtectionRestoredConfirmedAt?.ToUniversalTime(),
        MarkerVerifiedAt = checklist.MarkerVerifiedAt?.ToUniversalTime(),
    };

    public LabStore(string databasePath, int onlineThresholdSeconds = 90)
    {
        if (onlineThresholdSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(onlineThresholdSeconds));
        _onlineThresholdSeconds = onlineThresholdSeconds;
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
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

            CREATE TABLE IF NOT EXISTS agents (
                agent_id TEXT PRIMARY KEY,
                machine_name TEXT NOT NULL,
                state INTEGER NOT NULL,
                last_seen TEXT NOT NULL,
                info_json TEXT NOT NULL,
                telemetry_json TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS jobs (
                job_id TEXT PRIMARY KEY,
                agent_id TEXT NOT NULL,
                machine_name TEXT NOT NULL,
                state INTEGER NOT NULL,
                phase TEXT NOT NULL,
                progress INTEGER NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                summary_json TEXT NOT NULL,
                detail_json TEXT,
                policy_json TEXT,
                maintenance_paused_at TEXT
            );

            CREATE INDEX IF NOT EXISTS ix_jobs_agent ON jobs(agent_id, updated_at DESC);
            CREATE INDEX IF NOT EXISTS ix_jobs_updated ON jobs(updated_at DESC);

            CREATE TABLE IF NOT EXISTS commands (
                command_id TEXT PRIMARY KEY,
                agent_id TEXT NOT NULL,
                type INTEGER NOT NULL,
                status INTEGER NOT NULL,
                payload_json TEXT NOT NULL,
                issued_by TEXT NOT NULL,
                created_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                result_message TEXT,
                completed_at TEXT
            );

            CREATE INDEX IF NOT EXISTS ix_commands_agent_status ON commands(agent_id, status);

            -- 자동 로그온 암호처럼 평문으로 두면 안 되는 명령 payload. DPAPI로 보호해
            -- 배달 전까지만 보관하고, 결과 확정/만료/거부 시 즉시 삭제한다.
            CREATE TABLE IF NOT EXISTS command_secrets (
                command_id TEXT PRIMARY KEY,
                protected_payload TEXT NOT NULL,
                created_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS audit (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                ts TEXT NOT NULL,
                actor TEXT NOT NULL,
                action TEXT NOT NULL,
                target TEXT NOT NULL,
                detail TEXT NOT NULL
            );

            -- 기존 ix_audit_ts는 PK인 id를 다시 인덱싱했다. 시간순 조회용 인덱스를 별도로 추가한다.
            CREATE INDEX IF NOT EXISTS ix_audit_ts_v2 ON audit(ts DESC);

            CREATE TABLE IF NOT EXISTS maestro (
                job_id TEXT PRIMARY KEY,
                checklist_json TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            -- 단계적 롤아웃 예약 상태. dispatched_at/cancelled_at이 null인 행만 발송 대상이다.
            CREATE TABLE IF NOT EXISTS job_rollout (
                job_id TEXT PRIMARY KEY,
                agent_id TEXT NOT NULL,
                machine_name TEXT NOT NULL,
                batch_index INTEGER NOT NULL,
                batch_count INTEGER NOT NULL,
                interval_seconds INTEGER NOT NULL,
                due_at TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                dispatched_at TEXT,
                cancelled_at TEXT
            );

            CREATE INDEX IF NOT EXISTS ix_job_rollout_due
                ON job_rollout(dispatched_at, cancelled_at, due_at);

            -- 작업 타임라인. dedupe_key로 같은 전이를 여러 번 기록하지 않는다.
            CREATE TABLE IF NOT EXISTS job_transitions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                job_id TEXT NOT NULL,
                ts TEXT NOT NULL,
                event TEXT NOT NULL,
                from_state TEXT,
                to_state TEXT,
                phase TEXT NOT NULL,
                message TEXT NOT NULL,
                actor TEXT NOT NULL,
                correlation_id TEXT,
                dedupe_key TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_job_transitions_job
                ON job_transitions(job_id, ts, id);
            CREATE UNIQUE INDEX IF NOT EXISTS ux_job_transitions_dedupe
                ON job_transitions(job_id, dedupe_key);

            -- PC별 마지막 설치 업데이트 목록. 에이전트 행(telemetry)과 분리해 대시보드 목록이
            -- 목록 본문까지 매번 싣지 않게 하고, 오래된 스냅샷이 최신 목록을 덮지 않게 한다.
            CREATE TABLE IF NOT EXISTS installed_updates (
                agent_id TEXT PRIMARY KEY,
                scanned_at TEXT NOT NULL,
                snapshot_json TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            -- 이전 릴리스에서 대소문자만 다른 에이전트/정책 키가 저장될 수 있었다.
            -- 최신 행 하나만 남기고 모두 소문자로 정규화해 중복 PC와 정책 키 충돌을 제거한다.
            WITH ranked AS (
                SELECT agent_id,
                       ROW_NUMBER() OVER (
                           PARTITION BY lower(agent_id)
                           ORDER BY last_seen DESC, agent_id) AS rn
                FROM agents
            )
            DELETE FROM agents WHERE agent_id IN (SELECT agent_id FROM ranked WHERE rn > 1);
            UPDATE agents SET agent_id = lower(agent_id) WHERE agent_id <> lower(agent_id);

            WITH ranked AS (
                SELECT key,
                       ROW_NUMBER() OVER (
                           PARTITION BY lower(key)
                           ORDER BY updated_at DESC, key) AS rn
                FROM settings WHERE key LIKE 'agent-policy:%'
            )
            DELETE FROM settings WHERE key IN (SELECT key FROM ranked WHERE rn > 1);
            UPDATE settings SET key = lower(key)
                WHERE key LIKE 'agent-policy:%' AND key <> lower(key);

            UPDATE jobs SET agent_id = lower(agent_id) WHERE agent_id <> lower(agent_id);
            UPDATE commands SET agent_id = lower(agent_id) WHERE agent_id <> lower(agent_id);
            UPDATE job_rollout SET agent_id = lower(agent_id) WHERE agent_id <> lower(agent_id);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);

        // 기존 DB도 상관관계 ID 컬럼을 갖도록 한다. 값이 없는 이전 작업은 null로 남는다.
        await EnsureColumnAsync(connection, "jobs", "correlation_id", cancellationToken);
        await EnsureColumnAsync(connection, "audit", "correlation_id", cancellationToken);
        // 작업 시작 시 적용한 정책과 유지보수 창 자동 일시정지 여부를 보관한다.
        // 이전 작업은 null이며, 자동 일시정지 판정 시 상세/예약 payload에서 보완한다.
        await EnsureColumnAsync(connection, "jobs", "policy_json", cancellationToken);
        await EnsureColumnAsync(connection, "jobs", "maintenance_paused_at", cancellationToken);
    }

    private static async Task EnsureColumnAsync(
        SqliteConnection connection,
        string table,
        string column,
        CancellationToken cancellationToken)
    {
        var exists = false;
        await using (var check = connection.CreateCommand())
        {
            check.CommandText = $"PRAGMA table_info({table});";
            await using var reader = await check.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
        }
        if (exists) return;

        await using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} TEXT;";
        await alter.ExecuteNonQueryAsync(cancellationToken);
    }

    // ---------- Agents ----------

    public async Task UpsertAgentAsync(
        AgentInfo agent,
        AgentTelemetry telemetry,
        CancellationToken cancellationToken = default)
    {
        // 대소문자만 다른 hostname 재등록은 별도 PC가 아니라 같은 PC로 저장한다.
        var canonicalId = AgentIdGuard.Canonical(agent.AgentId);
        // 체크인 본문은 클라이언트 입력이다. DB/대시보드가 큰 문자열로 팽창하지 않도록
        // 저장 직전에 한 번 더 길이를 제한한다(핸들러 검증을 우회하는 호출부 방어).
        agent = agent with
        {
            AgentId = canonicalId,
            MachineName = TextGuard.Truncate(agent.MachineName, TextGuard.MaxLabelLength),
            AgentVersion = TextGuard.Truncate(agent.AgentVersion, 32),
            SupportedCommandTypes = (agent.SupportedCommandTypes ?? [])
                .Distinct()
                .Take(64)
                .ToList(),
            IpAddress = agent.IpAddress is null
                ? null
                : TextGuard.Truncate(agent.IpAddress, 64),
            MacAddresses = (agent.MacAddresses ?? [])
                .Where(mac => !string.IsNullOrWhiteSpace(mac))
                .Take(32)
                .Select(mac => TextGuard.Truncate(mac, 64))
                .ToList(),
            ConfigFingerprint = agent.ConfigFingerprint is null
                ? null
                : TextGuard.Truncate(agent.ConfigFingerprint, 128),
        };
        telemetry = telemetry with
        {
            AgentId = canonicalId,
            CurrentPhase = telemetry.CurrentPhase is null
                ? null
                : TextGuard.Truncate(telemetry.CurrentPhase, TextGuard.MaxLabelLength),
            LastError = telemetry.LastError is null
                ? null
                : TextGuard.Truncate(telemetry.LastError, TextGuard.MaxAuditTextLength),
        };

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO agents(agent_id, machine_name, state, last_seen, info_json, telemetry_json)
            VALUES($id, $name, $state, $seen, $info, $telemetry)
            ON CONFLICT(agent_id) DO UPDATE SET
                machine_name = excluded.machine_name,
                state = excluded.state,
                last_seen = excluded.last_seen,
                info_json = excluded.info_json,
                telemetry_json = excluded.telemetry_json;
            """;
        command.Parameters.AddWithValue("$id", canonicalId);
        command.Parameters.AddWithValue("$name", agent.MachineName);
        command.Parameters.AddWithValue("$state", (int)telemetry.State);
        command.Parameters.AddWithValue("$seen", UtcTimestamps.FormatNow());
        command.Parameters.AddWithValue("$info", UpdateAgentJson.Serialize(ToUtc(agent)));
        // 설치 목록은 별도 표가 원본이므로 에이전트 행에는 싣지 않고,
        // 표시 이름(LoggedOnUsers)도 개인정보라 저장하지 않는다.
        command.Parameters.AddWithValue("$telemetry",
            UpdateAgentJson.Serialize(ToUtc(telemetry) with { LoggedOnUsers = [], InstalledUpdates = null }));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>재이미징/폐기된 PC를 목록에서 제거한다. 작업 이력은 보존한다.</summary>
    public async Task<bool> DeleteAgentAsync(string agentId, CancellationToken cancellationToken = default)
    {
        var canonicalId = AgentIdGuard.Canonical(agentId);
        await using var connection = await OpenAsync(cancellationToken);

        // 중간에 끊기면 같은 ID 재등록 시 옛 명령/롤아웃이 살아날 수 있어 한 트랜잭션으로 묶는다.
        await using (var begin = connection.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            await begin.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            bool deleted;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "DELETE FROM agents WHERE agent_id = $id;";
                command.Parameters.AddWithValue("$id", canonicalId);
                deleted = await command.ExecuteNonQueryAsync(cancellationToken) > 0;
            }

            await using (var settingCommand = connection.CreateCommand())
            {
                settingCommand.CommandText = "DELETE FROM settings WHERE key = $key;";
                settingCommand.Parameters.AddWithValue("$key", "agent-policy:" + canonicalId);
                await settingCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            // 무결성 기준선도 함께 지운다. 같은 ID 재등록 시 옛 지문과 비교해 허위 "설정 변경"이 뜨면 안 된다.
            await using (var integrityCommand = connection.CreateCommand())
            {
                integrityCommand.CommandText = "DELETE FROM settings WHERE key = $key;";
                integrityCommand.Parameters.AddWithValue("$key", "agent-integrity:" + canonicalId);
                await integrityCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            // 폐기한 PC의 설치 목록도 함께 지운다. 같은 ID 재등록 시 옛 목록이 되살아나면 안 된다.
            await using (var installedCleanup = connection.CreateCommand())
            {
                installedCleanup.CommandText = "DELETE FROM installed_updates WHERE agent_id = $id;";
                installedCleanup.Parameters.AddWithValue("$id", canonicalId);
                await installedCleanup.ExecuteNonQueryAsync(cancellationToken);
            }

            // 폐기/재이미징된 PC의 미전달 명령이 같은 ID로 다시 등록된 PC에 실행되지 않게 한다.
            await using (var commandCleanup = connection.CreateCommand())
            {
                commandCleanup.CommandText = """
                    DELETE FROM command_secrets
                    WHERE command_id IN (
                        SELECT command_id FROM commands
                        WHERE agent_id = $id AND status IN ($pending, $delivered));
                    DELETE FROM commands
                    WHERE agent_id = $id AND status IN ($pending, $delivered);
                    """;
                commandCleanup.Parameters.AddWithValue("$id", canonicalId);
                commandCleanup.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
                commandCleanup.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
                await commandCleanup.ExecuteNonQueryAsync(cancellationToken);
            }

            // 아직 발송되지 않은 단계적 롤아웃도 취소한다. 그대로 두면 같은 ID로
            // 재등록된 PC에 예약된 StartJob이 나중에 발급될 수 있다.
            await using (var rolloutCleanup = connection.CreateCommand())
            {
                rolloutCleanup.CommandText = """
                    UPDATE job_rollout
                    SET cancelled_at = $now
                    WHERE agent_id = $id AND dispatched_at IS NULL AND cancelled_at IS NULL;
                    """;
                rolloutCleanup.Parameters.AddWithValue("$id", canonicalId);
                rolloutCleanup.Parameters.AddWithValue("$now", UtcTimestamps.FormatNow());
                await rolloutCleanup.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var commit = connection.CreateCommand())
            {
                commit.CommandText = "COMMIT;";
                await commit.ExecuteNonQueryAsync(cancellationToken);
            }

            return deleted;
        }
        catch
        {
            try
            {
                await using var rollback = connection.CreateCommand();
                rollback.CommandText = "ROLLBACK;";
                await rollback.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // 이미 커밋됐거나 트랜잭션이 없을 때의 롤백 실패는 무시한다.
            }

            throw;
        }
    }

    public async Task<IReadOnlyList<AgentRecord>> GetAgentsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT info_json, telemetry_json, last_seen FROM agents
            ORDER BY machine_name COLLATE NOCASE;
            """;

        var results = new List<AgentRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var record = ReadAgent(reader);
            if (record is not null) results.Add(record);
        }

        return results;
    }

    /// <summary>단일 에이전트만 조회한다. 체크인마다 전체 목록을 읽지 않도록 직접 SQL을 사용한다.</summary>
    public async Task<AgentRecord?> GetAgentAsync(string agentId, CancellationToken cancellationToken = default)
    {
        var canonicalId = AgentIdGuard.Canonical(agentId);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT info_json, telemetry_json, last_seen FROM agents
            WHERE agent_id = $id COLLATE NOCASE
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", canonicalId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadAgent(reader);
    }

    private AgentRecord? ReadAgent(SqliteDataReader reader)
    {
        var info = UpdateAgentJson.Deserialize<AgentInfo>(reader.GetString(0));
        var telemetry = UpdateAgentJson.Deserialize<AgentTelemetry>(reader.GetString(1));
        if (info is null || telemetry is null) return null;

        info = ToUtc(info);
        telemetry = ToUtc(telemetry) with { LoggedOnUsers = [] };

        var lastSeen = DateTimeOffset.TryParse(reader.GetString(2), out var parsed)
            ? parsed.ToUniversalTime()
            : info.LastSeen;

        return new AgentRecord
        {
            Agent = info,
            Telemetry = telemetry,
            LastSeen = lastSeen,
            Online = UtcTimestamps.Now - lastSeen < TimeSpan.FromSeconds(_onlineThresholdSeconds),
        };
    }

    public async Task<int> CountAgentsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM agents;";
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result ?? 0);
    }

    // ---------- Jobs ----------

    public async Task SaveJobAsync(
        JobDetail detail,
        string machineName,
        CancellationToken cancellationToken = default,
        string? correlationId = null)
    {
        // 상세는 에이전트 입력이다. null 항목/과도한 문자열이 대시보드와 DB에 들어가지 않게 한다.
        detail = JobDetailGuard.Sanitize(detail);
        var canonicalId = AgentIdGuard.Canonical(detail.Summary.AgentId);
        var summary = ToUtc(detail.Summary with { AgentId = canonicalId });
        detail = ToUtc(detail with { Summary = detail.Summary with { AgentId = canonicalId } });
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO jobs(job_id, agent_id, machine_name, state, phase, progress,
                             created_at, updated_at, summary_json, detail_json, correlation_id,
                             policy_json)
            VALUES($id, $agent, $machine, $state, $phase, $progress, $created, $updated, $summary, $detail, $correlation,
                   $policy)
            ON CONFLICT(job_id) DO UPDATE SET
                machine_name = excluded.machine_name,
                state = excluded.state,
                phase = excluded.phase,
                progress = excluded.progress,
                updated_at = excluded.updated_at,
                summary_json = excluded.summary_json,
                detail_json = COALESCE(excluded.detail_json, jobs.detail_json),
                correlation_id = COALESCE(excluded.correlation_id, jobs.correlation_id),
                policy_json = COALESCE(jobs.policy_json, excluded.policy_json);
            """;
        command.Parameters.AddWithValue("$id", summary.JobId);
        command.Parameters.AddWithValue("$agent", summary.AgentId);
        command.Parameters.AddWithValue("$machine", machineName);
        command.Parameters.AddWithValue("$state", (int)summary.State);
        command.Parameters.AddWithValue("$phase", summary.Phase);
        command.Parameters.AddWithValue("$progress", summary.ProgressPercent);
        command.Parameters.AddWithValue("$created", UtcTimestamps.Format(summary.StartedAt));
        command.Parameters.AddWithValue("$updated", UtcTimestamps.Format(summary.UpdatedAt));
        command.Parameters.AddWithValue("$summary", UpdateAgentJson.Serialize(summary));
        command.Parameters.AddWithValue("$detail", UpdateAgentJson.Serialize(detail));
        command.Parameters.AddWithValue("$correlation", string.IsNullOrWhiteSpace(correlationId) ? DBNull.Value : correlationId);
        command.Parameters.AddWithValue("$policy", UpdateAgentJson.Serialize(detail.Policy));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task SaveJobSummaryAsync(
        JobSummary summary,
        string machineName,
        CancellationToken cancellationToken = default,
        string? correlationId = null,
        UpdatePolicy? policy = null)
    {
        summary = ToUtc(summary with { AgentId = AgentIdGuard.Canonical(summary.AgentId) });
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO jobs(job_id, agent_id, machine_name, state, phase, progress,
                             created_at, updated_at, summary_json, detail_json, correlation_id,
                             policy_json)
            VALUES($id, $agent, $machine, $state, $phase, $progress, $created, $updated, $summary, NULL, $correlation,
                   $policy)
            ON CONFLICT(job_id) DO UPDATE SET
                machine_name = excluded.machine_name,
                state = excluded.state,
                phase = excluded.phase,
                progress = excluded.progress,
                updated_at = excluded.updated_at,
                summary_json = excluded.summary_json,
                correlation_id = COALESCE(excluded.correlation_id, jobs.correlation_id),
                policy_json = COALESCE(excluded.policy_json, jobs.policy_json);
            """;
        command.Parameters.AddWithValue("$id", summary.JobId);
        command.Parameters.AddWithValue("$agent", summary.AgentId);
        command.Parameters.AddWithValue("$machine", machineName);
        command.Parameters.AddWithValue("$state", (int)summary.State);
        command.Parameters.AddWithValue("$phase", summary.Phase);
        command.Parameters.AddWithValue("$progress", summary.ProgressPercent);
        command.Parameters.AddWithValue("$created", UtcTimestamps.Format(summary.StartedAt));
        command.Parameters.AddWithValue("$updated", UtcTimestamps.Format(summary.UpdatedAt));
        command.Parameters.AddWithValue("$summary", UpdateAgentJson.Serialize(summary));
        command.Parameters.AddWithValue("$correlation", string.IsNullOrWhiteSpace(correlationId) ? DBNull.Value : correlationId);
        command.Parameters.AddWithValue("$policy", policy is null ? DBNull.Value : UpdateAgentJson.Serialize(policy));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// 저장된 작업 상태가 기대값일 때만 요약을 갱신한다. 그 사이 에이전트가 상태를
    /// 진행시켰으면 덮어쓰지 않고 false를 돌려준다.
    /// </summary>
    public async Task<bool> TrySaveJobSummaryIfStateAsync(
        JobSummary summary,
        string machineName,
        UpdateJobState expectedState,
        CancellationToken cancellationToken = default,
        string? correlationId = null)
    {
        summary = ToUtc(summary with { AgentId = AgentIdGuard.Canonical(summary.AgentId) });
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO jobs(job_id, agent_id, machine_name, state, phase, progress,
                             created_at, updated_at, summary_json, detail_json, correlation_id)
            VALUES($id, $agent, $machine, $state, $phase, $progress, $created, $updated, $summary, NULL, $correlation)
            ON CONFLICT(job_id) DO UPDATE SET
                machine_name = excluded.machine_name,
                state = excluded.state,
                phase = excluded.phase,
                progress = excluded.progress,
                updated_at = excluded.updated_at,
                summary_json = excluded.summary_json,
                correlation_id = COALESCE(excluded.correlation_id, jobs.correlation_id)
            WHERE jobs.state = $expected;
            """;
        command.Parameters.AddWithValue("$id", summary.JobId);
        command.Parameters.AddWithValue("$agent", summary.AgentId);
        command.Parameters.AddWithValue("$machine", machineName);
        command.Parameters.AddWithValue("$state", (int)summary.State);
        command.Parameters.AddWithValue("$phase", summary.Phase);
        command.Parameters.AddWithValue("$progress", summary.ProgressPercent);
        command.Parameters.AddWithValue("$created", UtcTimestamps.Format(summary.StartedAt));
        command.Parameters.AddWithValue("$updated", UtcTimestamps.Format(summary.UpdatedAt));
        command.Parameters.AddWithValue("$summary", UpdateAgentJson.Serialize(summary));
        command.Parameters.AddWithValue("$correlation", string.IsNullOrWhiteSpace(correlationId) ? DBNull.Value : correlationId);
        command.Parameters.AddWithValue("$expected", (int)expectedState);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    /// <summary>저장된 작업 상태가 기대값일 때만 상세를 갱신한다(요약 조건부 저장의 상세판).</summary>
    public async Task<bool> TrySaveJobDetailIfStateAsync(
        JobDetail detail,
        string machineName,
        UpdateJobState expectedState,
        CancellationToken cancellationToken = default,
        string? correlationId = null)
    {
        detail = JobDetailGuard.Sanitize(detail);
        var canonicalId = AgentIdGuard.Canonical(detail.Summary.AgentId);
        var summary = ToUtc(detail.Summary with { AgentId = canonicalId });
        detail = ToUtc(detail with { Summary = detail.Summary with { AgentId = canonicalId } });
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO jobs(job_id, agent_id, machine_name, state, phase, progress,
                             created_at, updated_at, summary_json, detail_json, correlation_id,
                             policy_json)
            VALUES($id, $agent, $machine, $state, $phase, $progress, $created, $updated, $summary, $detail, $correlation,
                   $policy)
            ON CONFLICT(job_id) DO UPDATE SET
                machine_name = excluded.machine_name,
                state = excluded.state,
                phase = excluded.phase,
                progress = excluded.progress,
                updated_at = excluded.updated_at,
                summary_json = excluded.summary_json,
                detail_json = COALESCE(excluded.detail_json, jobs.detail_json),
                correlation_id = COALESCE(excluded.correlation_id, jobs.correlation_id),
                policy_json = COALESCE(jobs.policy_json, excluded.policy_json)
            WHERE jobs.state = $expected;
            """;
        command.Parameters.AddWithValue("$id", summary.JobId);
        command.Parameters.AddWithValue("$agent", summary.AgentId);
        command.Parameters.AddWithValue("$machine", machineName);
        command.Parameters.AddWithValue("$state", (int)summary.State);
        command.Parameters.AddWithValue("$phase", summary.Phase);
        command.Parameters.AddWithValue("$progress", summary.ProgressPercent);
        command.Parameters.AddWithValue("$created", UtcTimestamps.Format(summary.StartedAt));
        command.Parameters.AddWithValue("$updated", UtcTimestamps.Format(summary.UpdatedAt));
        command.Parameters.AddWithValue("$summary", UpdateAgentJson.Serialize(summary));
        command.Parameters.AddWithValue("$detail", UpdateAgentJson.Serialize(detail));
        command.Parameters.AddWithValue("$correlation", string.IsNullOrWhiteSpace(correlationId) ? DBNull.Value : correlationId);
        command.Parameters.AddWithValue("$policy", UpdateAgentJson.Serialize(detail.Policy));
        command.Parameters.AddWithValue("$expected", (int)expectedState);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    /// <summary>
    /// 비종료 작업 상한을 확인하고 새 요약만 같은 트랜잭션에서 저장한다.
    /// 상한에 도달했으면 저장하지 않고 false를 돌려준다.
    /// </summary>
    public async Task<bool> TrySaveNewJobSummaryAsync(
        JobSummary summary,
        string machineName,
        CancellationToken cancellationToken = default,
        string? correlationId = null)
    {
        summary = ToUtc(summary with { AgentId = AgentIdGuard.Canonical(summary.AgentId) });
        await using var connection = await OpenAsync(cancellationToken);
        await using (var begin = connection.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            await begin.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            await using (var count = connection.CreateCommand())
            {
                count.CommandText = """
                    SELECT COUNT(*) FROM jobs
                    WHERE agent_id = $agent COLLATE NOCASE
                      AND state NOT IN ($completed, $failed, $cancelled);
                    """;
                count.Parameters.AddWithValue("$agent", summary.AgentId);
                count.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
                count.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
                count.Parameters.AddWithValue("$cancelled", (int)UpdateJobState.Cancelled);
                var active = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken) ?? 0);
                if (active >= MaxActiveJobs)
                {
                    await using var rollback = connection.CreateCommand();
                    rollback.CommandText = "ROLLBACK;";
                    await rollback.ExecuteNonQueryAsync(CancellationToken.None);
                    return false;
                }
            }

            await using (var insert = connection.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO jobs(job_id, agent_id, machine_name, state, phase, progress,
                                     created_at, updated_at, summary_json, detail_json, correlation_id)
                    VALUES($id, $agent, $machine, $state, $phase, $progress, $created, $updated, $summary, NULL, $correlation)
                    ON CONFLICT(job_id) DO UPDATE SET
                        machine_name = excluded.machine_name,
                        state = excluded.state,
                        phase = excluded.phase,
                        progress = excluded.progress,
                        updated_at = excluded.updated_at,
                        summary_json = excluded.summary_json,
                        correlation_id = COALESCE(excluded.correlation_id, jobs.correlation_id);
                    """;
                insert.Parameters.AddWithValue("$id", summary.JobId);
                insert.Parameters.AddWithValue("$agent", summary.AgentId);
                insert.Parameters.AddWithValue("$machine", machineName);
                insert.Parameters.AddWithValue("$state", (int)summary.State);
                insert.Parameters.AddWithValue("$phase", summary.Phase);
                insert.Parameters.AddWithValue("$progress", summary.ProgressPercent);
                insert.Parameters.AddWithValue("$created", UtcTimestamps.Format(summary.StartedAt));
                insert.Parameters.AddWithValue("$updated", UtcTimestamps.Format(summary.UpdatedAt));
                insert.Parameters.AddWithValue("$summary", UpdateAgentJson.Serialize(summary));
                insert.Parameters.AddWithValue("$correlation", string.IsNullOrWhiteSpace(correlationId) ? DBNull.Value : correlationId);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var commit = connection.CreateCommand();
            commit.CommandText = "COMMIT;";
            await commit.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }
        catch
        {
            try
            {
                await using var rollback = connection.CreateCommand();
                rollback.CommandText = "ROLLBACK;";
                await rollback.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // 이미 커밋됐거나 트랜잭션이 없을 때의 롤백 실패는 무시한다.
            }

            throw;
        }
    }

    /// <summary>비종료 작업 상한을 확인하고 새 상세만 같은 트랜잭션에서 저장한다.</summary>
    public async Task<bool> TrySaveNewJobAsync(
        JobDetail detail,
        string machineName,
        CancellationToken cancellationToken = default,
        string? correlationId = null)
    {
        detail = JobDetailGuard.Sanitize(detail);
        var canonicalId = AgentIdGuard.Canonical(detail.Summary.AgentId);
        var summary = ToUtc(detail.Summary with { AgentId = canonicalId });
        detail = ToUtc(detail with { Summary = detail.Summary with { AgentId = canonicalId } });
        await using var connection = await OpenAsync(cancellationToken);
        await using (var begin = connection.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            await begin.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            await using (var count = connection.CreateCommand())
            {
                count.CommandText = """
                    SELECT COUNT(*) FROM jobs
                    WHERE agent_id = $agent COLLATE NOCASE
                      AND state NOT IN ($completed, $failed, $cancelled);
                    """;
                count.Parameters.AddWithValue("$agent", summary.AgentId);
                count.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
                count.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
                count.Parameters.AddWithValue("$cancelled", (int)UpdateJobState.Cancelled);
                var active = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken) ?? 0);
                if (active >= MaxActiveJobs)
                {
                    await using var rollback = connection.CreateCommand();
                    rollback.CommandText = "ROLLBACK;";
                    await rollback.ExecuteNonQueryAsync(CancellationToken.None);
                    return false;
                }
            }

            await using (var insert = connection.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO jobs(job_id, agent_id, machine_name, state, phase, progress,
                                     created_at, updated_at, summary_json, detail_json, correlation_id,
                                     policy_json)
                    VALUES($id, $agent, $machine, $state, $phase, $progress, $created, $updated, $summary, $detail, $correlation,
                           $policy)
                    ON CONFLICT(job_id) DO UPDATE SET
                        machine_name = excluded.machine_name,
                        state = excluded.state,
                        phase = excluded.phase,
                        progress = excluded.progress,
                        updated_at = excluded.updated_at,
                        summary_json = excluded.summary_json,
                        detail_json = COALESCE(excluded.detail_json, jobs.detail_json),
                        correlation_id = COALESCE(excluded.correlation_id, jobs.correlation_id),
                        policy_json = COALESCE(jobs.policy_json, excluded.policy_json);
                    """;
                insert.Parameters.AddWithValue("$id", summary.JobId);
                insert.Parameters.AddWithValue("$agent", summary.AgentId);
                insert.Parameters.AddWithValue("$machine", machineName);
                insert.Parameters.AddWithValue("$state", (int)summary.State);
                insert.Parameters.AddWithValue("$phase", summary.Phase);
                insert.Parameters.AddWithValue("$progress", summary.ProgressPercent);
                insert.Parameters.AddWithValue("$created", UtcTimestamps.Format(summary.StartedAt));
                insert.Parameters.AddWithValue("$updated", UtcTimestamps.Format(summary.UpdatedAt));
                insert.Parameters.AddWithValue("$summary", UpdateAgentJson.Serialize(summary));
                insert.Parameters.AddWithValue("$detail", UpdateAgentJson.Serialize(detail));
                insert.Parameters.AddWithValue("$correlation", string.IsNullOrWhiteSpace(correlationId) ? DBNull.Value : correlationId);
                insert.Parameters.AddWithValue("$policy", UpdateAgentJson.Serialize(detail.Policy));
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var commit = connection.CreateCommand();
            commit.CommandText = "COMMIT;";
            await commit.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }
        catch
        {
            try
            {
                await using var rollback = connection.CreateCommand();
                rollback.CommandText = "ROLLBACK;";
                await rollback.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // 이미 커밋됐거나 트랜잭션이 없을 때의 롤백 실패는 무시한다.
            }

            throw;
        }
    }

    public async Task<IReadOnlyList<LabJobRecord>> GetJobsAsync(
        int limit = 100,
        CancellationToken cancellationToken = default,
        bool includeDetails = true)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var detailColumn = includeDetails ? "detail_json" : "NULL";
        command.CommandText = $"""
            SELECT summary_json, {detailColumn}, machine_name, correlation_id FROM jobs
            ORDER BY updated_at DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<LabJobRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var summary = UpdateAgentJson.Deserialize<JobSummary>(reader.GetString(0));
            if (summary is null) continue;
            summary = ToUtc(summary);

            var detail = reader.IsDBNull(1)
                ? null
                : UpdateAgentJson.Deserialize<JobDetail>(reader.GetString(1));
            if (detail is not null) detail = ToUtc(detail);

            results.Add(new LabJobRecord
            {
                Summary = summary,
                Detail = detail,
                MachineName = reader.GetString(2),
                CorrelationId = reader.IsDBNull(3) ? null : reader.GetString(3),
            });
        }

        return results;
    }

    /// <summary>
    /// 실시간 모니터에 보여줄 활성 작업을 최신순 상한까지만 반환한다.
    /// 전체 개수는 CountActiveJobsAsync가 별도로 제공하므로 누락된 작업은 "확인 불가"로 표시할 수 있다.
    /// </summary>
    public async Task<IReadOnlyList<LabJobRecord>> GetActiveJobsAsync(
        CancellationToken cancellationToken = default,
        bool includeDetails = true)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var detailColumn = includeDetails ? "detail_json" : "NULL";
        command.CommandText = $"""
            SELECT summary_json, {detailColumn}, machine_name, correlation_id FROM jobs
            WHERE state NOT IN ($completed, $failed, $cancelled)
            ORDER BY updated_at DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
        command.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
        command.Parameters.AddWithValue("$cancelled", (int)UpdateJobState.Cancelled);
        command.Parameters.AddWithValue("$limit", MaxActiveJobs);

        var results = new List<LabJobRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var summary = UpdateAgentJson.Deserialize<JobSummary>(reader.GetString(0));
            if (summary is null) continue;
            summary = ToUtc(summary);

            var detail = reader.IsDBNull(1)
                ? null
                : UpdateAgentJson.Deserialize<JobDetail>(reader.GetString(1));
            if (detail is not null) detail = ToUtc(detail);

            results.Add(new LabJobRecord
            {
                Summary = summary,
                Detail = detail,
                MachineName = reader.GetString(2),
                CorrelationId = reader.IsDBNull(3) ? null : reader.GetString(3),
            });
        }

        return results;
    }

    public async Task<LabJobRecord?> GetJobAsync(string jobId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT summary_json, detail_json, machine_name, correlation_id FROM jobs
            WHERE job_id = $id LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", jobId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;

        var summary = UpdateAgentJson.Deserialize<JobSummary>(reader.GetString(0));
        if (summary is null) return null;
        summary = ToUtc(summary);

        var detail = reader.IsDBNull(1)
            ? null
            : UpdateAgentJson.Deserialize<JobDetail>(reader.GetString(1));
        if (detail is not null) detail = ToUtc(detail);

        return new LabJobRecord
        {
            Summary = summary,
            Detail = detail,
            MachineName = reader.GetString(2),
            CorrelationId = reader.IsDBNull(3) ? null : reader.GetString(3),
        };
    }

    /// <summary>이 PC의 가장 최근 작업. 정체 원인 진단이 활성/최근 작업을 고를 때 쓴다.</summary>
    public async Task<LabJobRecord?> GetLatestJobForAgentAsync(
        string agentId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT summary_json, detail_json, machine_name, correlation_id FROM jobs
            WHERE agent_id = $agent COLLATE NOCASE
            ORDER BY updated_at DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(agentId));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;

        var summary = UpdateAgentJson.Deserialize<JobSummary>(reader.GetString(0));
        if (summary is null) return null;
        summary = ToUtc(summary);

        var detail = reader.IsDBNull(1)
            ? null
            : UpdateAgentJson.Deserialize<JobDetail>(reader.GetString(1));
        if (detail is not null) detail = ToUtc(detail);

        return new LabJobRecord
        {
            Summary = summary,
            Detail = detail,
            MachineName = reader.GetString(2),
            CorrelationId = reader.IsDBNull(3) ? null : reader.GetString(3),
        };
    }

    /// <summary>
    /// 이 에이전트에 새 비종료 작업을 배정할 수 있는지. 체크인 경로와 교사 작업 배정
    /// 경로가 같은 상한을 사용하도록 공유 판정으로 둔다.
    /// </summary>
    public async Task<bool> CanAcceptNewJobAsync(
        string agentId,
        CancellationToken cancellationToken = default) =>
        await CountActiveJobsAsync(agentId, cancellationToken) < MaxActiveJobs;

    /// <summary>단일 에이전트가 현재 남긴 비종료 작업 수. 새 작업 상한을 강제할 때 사용한다.</summary>
    public async Task<int> CountActiveJobsAsync(
        string agentId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM jobs
            WHERE agent_id = $agent COLLATE NOCASE
              AND state NOT IN ($completed, $failed, $cancelled);
            """;
        command.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(agentId));
        command.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
        command.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
        command.Parameters.AddWithValue("$cancelled", (int)UpdateJobState.Cancelled);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result ?? 0);
    }

    public async Task<int> CountActiveJobsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM jobs
            WHERE state NOT IN ($completed, $failed, $cancelled);
            """;
        command.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
        command.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
        command.Parameters.AddWithValue("$cancelled", (int)UpdateJobState.Cancelled);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt32(result ?? 0);
    }

    /// <summary>
    /// 완료/실패 작업 수를 전체 테이블에서 센다. 최근 N건만 읽는 GetJobsAsync로 세면
    /// 오래된 랩에서 실제보다 적게 표시된다.
    /// </summary>
    public async Task<(int Completed, int Failed)> CountFinishedJobsAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                SUM(CASE WHEN state = $completed THEN 1 ELSE 0 END),
                SUM(CASE WHEN state = $failed THEN 1 ELSE 0 END)
            FROM jobs;
            """;
        command.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
        command.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return (0, 0);
        return (
            reader.IsDBNull(0) ? 0 : reader.GetInt32(0),
            reader.IsDBNull(1) ? 0 : reader.GetInt32(1));
    }

    /// <summary>
    /// Maestro 확인이 필요한 활성 작업 수를 전체 테이블에서 센다.
    /// 최근 N건으로 세면 오래 정지된 작업이 목록에서 밀려 0으로 표시된다.
    /// </summary>
    public async Task<int> CountAttentionJobsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM jobs
            WHERE state NOT IN ($completed, $failed, $cancelled)
              AND json_extract(summary_json, '$.requiresMaestroAttention') = 1;
            """;
        command.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
        command.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
        command.Parameters.AddWithValue("$cancelled", (int)UpdateJobState.Cancelled);

        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken) ?? 0);
    }

    // ---------- Commands ----------

    public async Task AddCommandAsync(AgentCommand command, CancellationToken cancellationToken = default)
    {
        command = command with { AgentId = AgentIdGuard.Canonical(command.AgentId) };
        await using var connection = await OpenAsync(cancellationToken);
        await using var command2 = connection.CreateCommand();
        command2.CommandText = """
            INSERT INTO commands(command_id, agent_id, type, status, payload_json,
                                 issued_by, created_at, expires_at)
            VALUES($id, $agent, $type, $status, $payload, $issued, $created, $expires);
            """;
        command2.Parameters.AddWithValue("$id", command.CommandId);
        command2.Parameters.AddWithValue("$agent", command.AgentId);
        command2.Parameters.AddWithValue("$type", (int)command.Type);
        command2.Parameters.AddWithValue("$status", (int)command.Status);
        command2.Parameters.AddWithValue("$payload", command.PayloadJson);
        command2.Parameters.AddWithValue("$issued", command.IssuedBy);
        command2.Parameters.AddWithValue("$created", UtcTimestamps.Format(command.CreatedAt));
        command2.Parameters.AddWithValue("$expires", UtcTimestamps.Format(command.ExpiresAt));
        await command2.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// 명령 삽입(+선택적 이전 미전달 명령 대체)과 감사 기록을 한 트랜잭션으로 확정한다.
    /// 중간에 끊겨도 명령만 남거나 감사만 남지 않는다.
    /// </summary>
    public async Task AddCommandWithAuditAsync(
        AgentCommand command,
        string auditActor,
        string auditAction,
        string auditTarget,
        string auditDetail,
        CancellationToken cancellationToken = default,
        string? correlationId = null,
        IReadOnlyList<CommandType>? supersedeTypes = null,
        string supersedeMessage = "새 예약 전원 명령으로 대체됨",
        string? secretPayload = null)
    {
        command = command with { AgentId = AgentIdGuard.Canonical(command.AgentId) };
        await using var connection = await OpenAsync(cancellationToken);
        await using (var begin = connection.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            await begin.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            if (supersedeTypes is { Count: > 0 })
            {
                await using var supersede = connection.CreateCommand();
                var typeParameters = string.Join(", ", supersedeTypes.Distinct().Select((_, index) => $"$type{index}"));
                supersede.CommandText = $"""
                    UPDATE commands
                    SET status = $rejected, result_message = $message, completed_at = $now
                    WHERE agent_id = $agent COLLATE NOCASE
                      AND status IN ($pending, $delivered)
                      AND type IN ({typeParameters});
                    """;
                supersede.Parameters.AddWithValue("$agent", command.AgentId);
                supersede.Parameters.AddWithValue("$rejected", (int)CommandStatus.Rejected);
                supersede.Parameters.AddWithValue("$message", TextGuard.Truncate(supersedeMessage, TextGuard.MaxAuditTextLength));
                supersede.Parameters.AddWithValue("$now", UtcTimestamps.FormatNow());
                supersede.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
                supersede.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
                var distinctTypes = supersedeTypes.Distinct().ToArray();
                for (var i = 0; i < distinctTypes.Length; i++)
                {
                    supersede.Parameters.AddWithValue($"$type{i}", (int)distinctTypes[i]);
                }

                await supersede.ExecuteNonQueryAsync(cancellationToken);

                // 대체된 명령의 민감 payload도 함께 폐기한다.
                await using var purgeSuperseded = connection.CreateCommand();
                purgeSuperseded.CommandText = $"""
                    DELETE FROM command_secrets
                    WHERE command_id IN (
                        SELECT command_id FROM commands
                        WHERE agent_id = $agent AND status = $rejected
                          AND type IN ({typeParameters}));
                    """;
                purgeSuperseded.Parameters.AddWithValue("$agent", command.AgentId);
                purgeSuperseded.Parameters.AddWithValue("$rejected", (int)CommandStatus.Rejected);
                var distinctTypesForPurge = supersedeTypes.Distinct().ToArray();
                for (var i = 0; i < distinctTypesForPurge.Length; i++)
                {
                    purgeSuperseded.Parameters.AddWithValue($"$type{i}", (int)distinctTypesForPurge[i]);
                }
                await purgeSuperseded.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var insert = connection.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO commands(command_id, agent_id, type, status, payload_json,
                                         issued_by, created_at, expires_at)
                    VALUES($id, $agent, $type, $status, $payload, $issued, $created, $expires);
                    """;
                insert.Parameters.AddWithValue("$id", command.CommandId);
                insert.Parameters.AddWithValue("$agent", command.AgentId);
                insert.Parameters.AddWithValue("$type", (int)command.Type);
                insert.Parameters.AddWithValue("$status", (int)command.Status);
                insert.Parameters.AddWithValue("$payload", command.PayloadJson);
                insert.Parameters.AddWithValue("$issued", command.IssuedBy);
                insert.Parameters.AddWithValue("$created", UtcTimestamps.Format(command.CreatedAt));
                insert.Parameters.AddWithValue("$expires", UtcTimestamps.Format(command.ExpiresAt));
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            if (secretPayload is not null)
            {
                await using var secret = connection.CreateCommand();
                secret.CommandText = """
                    INSERT INTO command_secrets(command_id, protected_payload, created_at)
                    VALUES($id, $payload, $now);
                    """;
                secret.Parameters.AddWithValue("$id", command.CommandId);
                secret.Parameters.AddWithValue(
                    "$payload", CommandSecretProtector.Protect(secretPayload));
                secret.Parameters.AddWithValue("$now", UtcTimestamps.FormatNow());
                await secret.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var audit = connection.CreateCommand())
            {
                audit.CommandText = """
                    INSERT INTO audit(ts, actor, action, target, detail, correlation_id)
                    VALUES($ts, $actor, $action, $target, $detail, $correlation);
                    """;
                audit.Parameters.AddWithValue("$ts", UtcTimestamps.FormatNow());
                audit.Parameters.AddWithValue("$actor", TextGuard.Truncate(auditActor, TextGuard.MaxLabelLength));
                audit.Parameters.AddWithValue("$action", TextGuard.Truncate(auditAction, TextGuard.MaxLabelLength));
                audit.Parameters.AddWithValue("$target", TextGuard.Truncate(auditTarget, TextGuard.MaxLabelLength));
                audit.Parameters.AddWithValue(
                    "$detail",
                    TextGuard.Truncate(ObservabilityEvent.MaskSecrets(auditDetail) ?? "", TextGuard.MaxAuditTextLength));
                audit.Parameters.AddWithValue(
                    "$correlation",
                    ObservabilityEvent.MaskSecrets(correlationId) is { } safeCorrelation
                        ? TextGuard.Truncate(safeCorrelation, TextGuard.MaxLabelLength)
                        : DBNull.Value);
                await audit.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var commit = connection.CreateCommand();
            commit.CommandText = "COMMIT;";
            await commit.ExecuteNonQueryAsync(cancellationToken);
        }
        catch
        {
            try
            {
                await using var rollback = connection.CreateCommand();
                rollback.CommandText = "ROLLBACK;";
                await rollback.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // 이미 커밋됐거나 트랜잭션이 없을 때의 롤백 실패는 무시한다.
            }

            throw;
        }
    }

    public async Task<IReadOnlyList<AgentCommand>> TakePendingCommandsAsync(
        string agentId,
        int max,
        CancellationToken cancellationToken = default)
    {
        var now = UtcTimestamps.FormatNow();
        var candidates = new List<AgentCommand>();

        await using var connection = await OpenAsync(cancellationToken);
        // 선택과 전달 표시를 하나의 쓰기 트랜잭션으로 묶는다. 관리자가 그 사이 거부한 명령이
        // 되살아나 전달되지 않도록 BEGIN IMMEDIATE로 쓰기 잠금을 먼저 잡는다.
        await using (var begin = connection.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            await begin.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            await using (var select = connection.CreateCommand())
            {
                select.CommandText = """
                    SELECT command_id, agent_id, type, status, payload_json, issued_by,
                           created_at, expires_at
                    FROM commands
                    WHERE agent_id = $agent COLLATE NOCASE
                      AND status IN ($pending, $delivered)
                      AND expires_at > $now
                    ORDER BY created_at LIMIT $max;
                    """;
                select.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(agentId));
                select.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
                select.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
                select.Parameters.AddWithValue("$now", now);
                select.Parameters.AddWithValue("$max", max);

                await using var reader = await select.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    candidates.Add(new AgentCommand
                    {
                        CommandId = reader.GetString(0),
                        AgentId = reader.GetString(1),
                        Type = (CommandType)reader.GetInt32(2),
                        Status = CommandStatus.Delivered,
                        PayloadJson = reader.GetString(4),
                        IssuedBy = reader.GetString(5),
                        CreatedAt = UtcTimestamps.Parse(reader.GetString(6)),
                        ExpiresAt = UtcTimestamps.Parse(reader.GetString(7)),
                    });
                }
            }

            // DPAPI로 보호해 둔 민감 payload를 배달 직전에만 복호화한다.
            // 복호화할 수 없는 자동 로그온 명령은 "{}"로 내보내지 않고 서버에서 거부한다.
            if (candidates.Count > 0)
            {
                var secretParameters = string.Join(
                    ", ", candidates.Select((_, index) => $"$cid{index}"));
                await using var secretQuery = connection.CreateCommand();
                secretQuery.CommandText = $"""
                    SELECT command_id, protected_payload FROM command_secrets
                    WHERE command_id IN ({secretParameters});
                    """;
                for (var i = 0; i < candidates.Count; i++)
                {
                    secretQuery.Parameters.AddWithValue($"$cid{i}", candidates[i].CommandId);
                }

                var secrets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                await using (var reader = await secretQuery.ExecuteReaderAsync(cancellationToken))
                {
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        var plain = CommandSecretProtector.TryUnprotect(reader.GetString(1));
                        if (plain is not null) secrets[reader.GetString(0)] = plain;
                    }
                }

                for (var i = candidates.Count - 1; i >= 0; i--)
                {
                    var candidate = candidates[i];
                    if (secrets.TryGetValue(candidate.CommandId, out var payload))
                    {
                        candidates[i] = candidate with { PayloadJson = payload };
                        continue;
                    }

                    if (candidate.Type != CommandType.ConfigureAutoLogon) continue;

                    candidates.RemoveAt(i);
                    await using var reject = connection.CreateCommand();
                    reject.CommandText = """
                        UPDATE commands
                        SET status = $rejected,
                            result_message = $message,
                            completed_at = $now
                        WHERE command_id = $id AND status IN ($pending, $delivered);
                        DELETE FROM command_secrets WHERE command_id = $id;
                        """;
                    reject.Parameters.AddWithValue("$rejected", (int)CommandStatus.Rejected);
                    reject.Parameters.AddWithValue(
                        "$message", "자동 로그온 자격 증명을 복호화하지 못해 서버에서 거부됨");
                    reject.Parameters.AddWithValue("$now", now);
                    reject.Parameters.AddWithValue("$id", candidate.CommandId);
                    reject.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
                    reject.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
                    await reject.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            var delivered = new List<AgentCommand>(candidates.Count);
            if (candidates.Count > 0)
            {
                await using var update = connection.CreateCommand();
                update.CommandText = """
                    UPDATE commands SET status = $delivered
                    WHERE command_id = $id
                      AND status IN ($pending, $delivered)
                      AND expires_at > $now;
                    """;
                update.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
                update.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
                update.Parameters.AddWithValue("$now", now);
                var idParam = update.Parameters.Add("$id", SqliteType.Text);

                foreach (var command in candidates)
                {
                    idParam.Value = command.CommandId;
                    if (await update.ExecuteNonQueryAsync(cancellationToken) == 1)
                    {
                        delivered.Add(command);
                    }
                }
            }

            await using (var commit = connection.CreateCommand())
            {
                commit.CommandText = "COMMIT;";
                await commit.ExecuteNonQueryAsync(cancellationToken);
            }

            return delivered;
        }
        catch
        {
            try
            {
                await using var rollback = connection.CreateCommand();
                rollback.CommandText = "ROLLBACK;";
                await rollback.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // 이미 커밋됐거나 연결이 끊긴 경우 롤백 실패는 무시한다.
            }

            throw;
        }
    }

    /// <summary>유효 시간이 지난 Pending/Delivered 명령을 Rejected로 확정하고 돌려준다.</summary>
    public async Task<IReadOnlyList<AgentCommand>> ExpireStaleCommandsAsync(
        DateTimeOffset? now = null,
        int max = 500,
        CancellationToken cancellationToken = default)
    {
        var reference = (now ?? UtcTimestamps.Now).ToUniversalTime();
        var nowText = UtcTimestamps.Format(reference);
        var candidates = new List<AgentCommand>();
        var expired = new List<AgentCommand>();

        await using var connection = await OpenAsync(cancellationToken);
        // 선택~거부 확정~비밀 폐기를 하나의 쓰기 트랜잭션으로 묶는다. 전달(TakePendingCommandsAsync)과
        // 겹쳐 만료 직전 명령이 배달되면서 거부되는 경합을 막는다.
        await using (var begin = connection.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            await begin.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = """
                SELECT command_id, agent_id, type, status, payload_json, issued_by,
                       created_at, expires_at
                FROM commands
                WHERE status IN ($pending, $delivered) AND expires_at <= $now
                ORDER BY expires_at LIMIT $max;
                """;
            select.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
            select.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
            select.Parameters.AddWithValue("$now", nowText);
            select.Parameters.AddWithValue("$max", Math.Clamp(max, 1, 5000));

            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                candidates.Add(new AgentCommand
                {
                    CommandId = reader.GetString(0),
                    AgentId = reader.GetString(1),
                    Type = (CommandType)reader.GetInt32(2),
                    Status = CommandStatus.Rejected,
                    PayloadJson = reader.GetString(4),
                    IssuedBy = reader.GetString(5),
                    CreatedAt = UtcTimestamps.Parse(reader.GetString(6)),
                    ExpiresAt = UtcTimestamps.Parse(reader.GetString(7)),
                });
            }
        }

        expired = new List<AgentCommand>(candidates.Count);
        if (candidates.Count == 0)
        {
            await using (var commit = connection.CreateCommand())
            {
                commit.CommandText = "COMMIT;";
                await commit.ExecuteNonQueryAsync(cancellationToken);
            }
            return expired;
        }

        await using var update = connection.CreateCommand();
        update.CommandText = """
            UPDATE commands
            SET status = $rejected, result_message = $message, completed_at = $now
            WHERE command_id = $id AND status IN ($pending, $delivered);
            """;
        update.Parameters.AddWithValue("$rejected", (int)CommandStatus.Rejected);
        update.Parameters.AddWithValue("$message", "유효 시간이 지나 서버에서 거부됨");
        update.Parameters.AddWithValue("$now", nowText);
        update.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
        update.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
        var idParam = update.Parameters.Add("$id", SqliteType.Text);
        foreach (var command in candidates)
        {
            idParam.Value = command.CommandId;
            if (await update.ExecuteNonQueryAsync(cancellationToken) == 1)
            {
                expired.Add(command);
            }
        }

        // 만료된 명령의 민감 payload는 더 배달될 수 없으므로 즉시 폐기한다.
        if (expired.Count > 0)
        {
            var ids = expired.Select(c => c.CommandId).ToArray();
            await using var purge = connection.CreateCommand();
            purge.CommandText = $"""
                DELETE FROM command_secrets
                WHERE command_id IN ({string.Join(", ", ids.Select((_, index) => $"$id{index}"))});
                """;
            for (var i = 0; i < ids.Length; i++)
            {
                purge.Parameters.AddWithValue($"$id{i}", ids[i]);
            }
            await purge.ExecuteNonQueryAsync(cancellationToken);
        }

            await using (var commit = connection.CreateCommand())
            {
                commit.CommandText = "COMMIT;";
                await commit.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        catch
        {
            try
            {
                await using var rollback = connection.CreateCommand();
                rollback.CommandText = "ROLLBACK;";
                await rollback.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // 이미 커밋됐거나 연결이 끊긴 경우 롤백 실패는 무시한다.
            }

            throw;
        }

        // 만료된 StartJob에 연결된 Pending 작업도 함께 실패로 정리한다.
        // 보존 정리 경로에서 먼저 거부되면 체크인 경로에서는 이미 확정돼 있어
        // 작업이 Pending으로 영원히 남는 것을 막는다.
        foreach (var command in expired.Where(c => c.Type == CommandType.StartJob))
        {
            await FinalizeExpiredStartJobAsync(command, reference, cancellationToken);
        }

        return expired;
    }

    private async Task FinalizeExpiredStartJobAsync(
        AgentCommand command,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = UpdateAgentJson.Deserialize<StartJobCommandPayload>(command.PayloadJson);
            if (payload?.JobId is not { Length: > 0 } jobId) return;

            var job = await GetJobAsync(jobId, cancellationToken);
            if (job is null || job.Summary.State != UpdateJobState.Pending) return;

            var failed = job.Summary with
            {
                State = UpdateJobState.Failed,
                Phase = "시작 실패",
                Message = "명령 유효 시간이 지났습니다.",
                LastError = "명령 유효 시간이 지났습니다.",
                UpdatedAt = now,
                ReportedAt = now,
                CompletedAt = now,
            };
            if (!await TrySaveJobSummaryIfStateAsync(
                    failed, job.MachineName, UpdateJobState.Pending, cancellationToken, job.CorrelationId))
            {
                return;
            }
            await AddJobTransitionAsync(new JobTransition
            {
                JobId = jobId,
                Timestamp = now,
                Event = "job-failed",
                FromState = job.Summary.State.ToString(),
                ToState = UpdateJobState.Failed.ToString(),
                Phase = failed.Phase,
                Message = failed.Message,
                Actor = "system",
                CorrelationId = job.CorrelationId,
                DedupeKey = $"job-failed:{jobId}:{command.CommandId}",
            }, cancellationToken);
            await AddAuditAsync(
                "system", "job-failed", $"{job.MachineName}/{jobId}",
                "시작 명령 거부: 명령 유효 시간이 지났습니다.", cancellationToken, job.CorrelationId);
        }
        catch
        {
            // 확정 자체는 완료됐고, 체크인 경로의 멱등 정리가 다시 시도할 수 있다.
        }
    }

    /// <summary>아직 확정되지 않은(Pending/Delivered) 명령 수.</summary>
    public async Task<int> CountPendingCommandsAsync(
        string agentId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM commands
            WHERE agent_id = $agent COLLATE NOCASE AND status IN ($pending, $delivered);
            """;
        command.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(agentId));
        command.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
        command.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken) ?? 0);
    }

    /// <summary>특정 타입의 미확정 명령이 이미 있는지. 설치 목록 확인 요청 중복을 막는다.</summary>
    public async Task<bool> HasPendingCommandOfTypeAsync(
        string agentId,
        CommandType type,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT 1 FROM commands
            WHERE agent_id = $agent COLLATE NOCASE AND type = $type
              AND status IN ($pending, $delivered)
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(agentId));
        command.Parameters.AddWithValue("$type", (int)type);
        command.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
        command.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    /// <summary>
    /// 설치 업데이트 스냅샷을 저장한다. 기존보다 새 스냅샷만 반영하고,
    /// 실제로 저장소에 있는 스냅샷의 확인 시각을 돌려준다(에이전트 확정 응답용).
    /// </summary>
    public async Task<DateTimeOffset> SaveInstalledUpdatesSnapshotAsync(
        string agentId,
        InstalledUpdatesSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var canonicalId = AgentIdGuard.Canonical(agentId);
        var scannedAt = snapshot.ScannedAt?.ToUniversalTime() ?? UtcTimestamps.Now;
        var normalized = snapshot with
        {
            AgentId = canonicalId,
            ScannedAt = scannedAt,
            Items = snapshot.Items ?? [],
        };

        await using var connection = await OpenAsync(cancellationToken);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT INTO installed_updates(agent_id, scanned_at, snapshot_json, updated_at)
                VALUES($id, $scanned, $snapshot, $now)
                ON CONFLICT(agent_id) DO UPDATE SET
                    scanned_at = excluded.scanned_at,
                    snapshot_json = excluded.snapshot_json,
                    updated_at = excluded.updated_at
                WHERE excluded.scanned_at > installed_updates.scanned_at;
                """;
            command.Parameters.AddWithValue("$id", canonicalId);
            command.Parameters.AddWithValue("$scanned", UtcTimestamps.Format(scannedAt));
            command.Parameters.AddWithValue("$snapshot", UpdateAgentJson.Serialize(normalized));
            command.Parameters.AddWithValue("$now", UtcTimestamps.FormatNow());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var read = connection.CreateCommand();
        read.CommandText = "SELECT scanned_at FROM installed_updates WHERE agent_id = $id;";
        read.Parameters.AddWithValue("$id", canonicalId);
        var stored = await read.ExecuteScalarAsync(cancellationToken) as string;
        return stored is null ? scannedAt : UtcTimestamps.Parse(stored);
    }

    /// <summary>PC 한 대의 최신 설치 업데이트 스냅샷. 확인한 적이 없으면 null이다.</summary>
    public async Task<InstalledUpdatesSnapshot?> GetInstalledUpdatesSnapshotAsync(
        string agentId,
        CancellationToken cancellationToken = default)
    {
        var canonicalId = AgentIdGuard.Canonical(agentId);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT snapshot_json FROM installed_updates
            WHERE agent_id = $id COLLATE NOCASE LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", canonicalId);
        var json = await command.ExecuteScalarAsync(cancellationToken) as string;
        if (string.IsNullOrWhiteSpace(json)) return null;

        var snapshot = UpdateAgentJson.Deserialize<InstalledUpdatesSnapshot>(json);
        if (snapshot is null) return null;
        return snapshot with
        {
            AgentId = canonicalId,
            ScannedAt = snapshot.ScannedAt?.ToUniversalTime(),
            Items = snapshot.Items ?? [],
        };
    }

    /// <summary>
    /// 아직 전달되지 않았거나 결과가 확정되지 않은 특정 타입 명령을 거부한다.
    /// 에이전트가 지원하지 않는 새 명령을 계속 재전송해 체크인 응답 전체가
    /// 역직렬화 실패하는 것을 막는다.
    /// </summary>
    public async Task<int> RejectPendingCommandsAsync(
        string agentId,
        IEnumerable<CommandType> types,
        string message,
        CancellationToken cancellationToken = default)
    {
        var typeList = types.Distinct().ToArray();
        if (typeList.Length == 0) return 0;

        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var typeParameters = string.Join(", ", typeList.Select((_, index) => $"$type{index}"));
        command.CommandText = $"""
            UPDATE commands
            SET status = $rejected, result_message = $message, completed_at = $now
            WHERE agent_id = $agent COLLATE NOCASE
              AND status IN ($pending, $delivered)
              AND type IN ({typeParameters});
            """;
        command.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(agentId));
        command.Parameters.AddWithValue("$rejected", (int)CommandStatus.Rejected);
        command.Parameters.AddWithValue("$message", TextGuard.Truncate(message, TextGuard.MaxAuditTextLength));
        command.Parameters.AddWithValue("$now", UtcTimestamps.FormatNow());
        command.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
        command.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
        for (var i = 0; i < typeList.Length; i++)
        {
            command.Parameters.AddWithValue($"$type{i}", (int)typeList[i]);
        }

        var rejected = await command.ExecuteNonQueryAsync(cancellationToken);
        if (rejected > 0)
        {
            // 거부된 민감 명령 payload도 함께 폐기한다.
            await using var purge = connection.CreateCommand();
            purge.CommandText = $"""
                DELETE FROM command_secrets
                WHERE command_id IN (
                    SELECT command_id FROM commands
                    WHERE agent_id = $agent COLLATE NOCASE
                      AND status = $rejected
                      AND type IN ({typeParameters}));
                """;
            purge.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(agentId));
            purge.Parameters.AddWithValue("$rejected", (int)CommandStatus.Rejected);
            for (var i = 0; i < typeList.Length; i++)
            {
                purge.Parameters.AddWithValue($"$type{i}", (int)typeList[i]);
            }
            await purge.ExecuteNonQueryAsync(cancellationToken);
        }

        return rejected;
    }

    /// <summary>
    /// 아직 전달되지 않았거나 결과가 확정되지 않은 StartJob 명령을 작업 ID로 찾아 거부한다.
    /// 시작 전 작업을 취소했을 때 에이전트가 뒤늦게 업데이트를 시작하는 것을 막는다.
    /// </summary>
    public async Task<int> RejectPendingStartJobCommandsAsync(
        string jobId,
        string agentId,
        CancellationToken cancellationToken = default)
    {
        if (!TextGuard.IsSafeIdentifier(jobId)) return 0;

        await using var connection = await OpenAsync(cancellationToken);
        var commandIds = new List<string>();
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = """
                SELECT command_id, payload_json FROM commands
                WHERE agent_id = $agent COLLATE NOCASE
                  AND type = $type
                  AND status IN ($pending, $delivered);
                """;
            select.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(agentId));
            select.Parameters.AddWithValue("$type", (int)CommandType.StartJob);
            select.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
            select.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);

            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                StartJobCommandPayload? payload;
                try
                {
                    payload = UpdateAgentJson.Deserialize<StartJobCommandPayload>(reader.GetString(1));
                }
                catch (JsonException)
                {
                    continue;
                }

                if (string.Equals(payload?.JobId, jobId, StringComparison.OrdinalIgnoreCase))
                {
                    commandIds.Add(reader.GetString(0));
                }
            }
        }

        if (commandIds.Count == 0) return 0;

        await using var update = connection.CreateCommand();
        update.CommandText = """
            UPDATE commands
            SET status = $rejected, result_message = $message, completed_at = $now
            WHERE command_id = $id AND status IN ($pending, $delivered);
            """;
        update.Parameters.AddWithValue("$rejected", (int)CommandStatus.Rejected);
        update.Parameters.AddWithValue("$message", "작업이 시작 전에 취소됨");
        update.Parameters.AddWithValue("$now", UtcTimestamps.FormatNow());
        update.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
        update.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
        var idParameter = update.Parameters.Add("$id", SqliteType.Text);

        var changed = 0;
        foreach (var commandId in commandIds)
        {
            idParameter.Value = commandId;
            changed += await update.ExecuteNonQueryAsync(cancellationToken);
        }

        return changed;
    }

    /// <summary>실제로 상태가 바뀐(유효한) 명령 ID 집합을 반환한다.</summary>
    public async Task<IReadOnlySet<string>> CompleteCommandResultsAsync(
        string agentId,
        IEnumerable<CommandResult> results,
        CancellationToken cancellationToken = default)
    {
        var accepted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // 다른 PC의 결과, 이미 종료된 명령, 만료된 명령은 거부한다.
        command.CommandText = """
            UPDATE commands SET status = $status, result_message = $message, completed_at = $ts
            WHERE command_id = $id AND agent_id = $agent COLLATE NOCASE
              AND status IN ($pending, $delivered)
              AND expires_at > $now;
            """;
        var statusParam = command.Parameters.Add("$status", SqliteType.Integer);
        var messageParam = command.Parameters.Add("$message", SqliteType.Text);
        var tsParam = command.Parameters.Add("$ts", SqliteType.Text);
        var idParam = command.Parameters.Add("$id", SqliteType.Text);
        var agentParam = command.Parameters.Add("$agent", SqliteType.Text);
        var pendingParam = command.Parameters.Add("$pending", SqliteType.Integer);
        var deliveredParam = command.Parameters.Add("$delivered", SqliteType.Integer);
        var nowParam = command.Parameters.Add("$now", SqliteType.Text);
        agentParam.Value = AgentIdGuard.Canonical(agentId);
        pendingParam.Value = (int)CommandStatus.Pending;
        deliveredParam.Value = (int)CommandStatus.Delivered;
        // 만료 비교와 완료 시각 모두 서버 UTC 시계만 사용한다. 에이전트 보고 시각은 신뢰하지 않는다.
        var serverNow = UtcTimestamps.FormatNow();
        nowParam.Value = serverNow;
        tsParam.Value = serverNow;

        foreach (var result in results)
        {
            statusParam.Value = (int)(result.Success ? CommandStatus.Succeeded : CommandStatus.Failed);
            // 결과 메시지는 에이전트 입력이다. DB/감사 로그가 큰 문자열로 팽창하지 않게 제한한다.
            messageParam.Value = TextGuard.Truncate(result.Message, TextGuard.MaxAuditTextLength);
            idParam.Value = result.CommandId;
            if (await command.ExecuteNonQueryAsync(cancellationToken) > 0)
            {
                accepted.Add(result.CommandId);
            }
        }

        // 결과가 확정된 민감 명령 payload는 서버에 더 남기지 않는다.
        if (accepted.Count > 0)
        {
            var ids = accepted.ToArray();
            await using var purge = connection.CreateCommand();
            purge.CommandText = $"""
                DELETE FROM command_secrets
                WHERE command_id IN ({string.Join(", ", ids.Select((_, index) => $"$id{index}"))});
                """;
            for (var i = 0; i < ids.Length; i++)
            {
                purge.Parameters.AddWithValue($"$id{i}", ids[i]);
            }
            await purge.ExecuteNonQueryAsync(cancellationToken);
        }

        return accepted;
    }

    public async Task<AgentCommand?> GetCommandAsync(
        string commandId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT command_id, agent_id, type, status, payload_json, issued_by,
                   created_at, expires_at, result_message, completed_at
            FROM commands WHERE command_id = $id LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", commandId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;

        return new AgentCommand
        {
            CommandId = reader.GetString(0),
            AgentId = reader.GetString(1),
            Type = (CommandType)reader.GetInt32(2),
            Status = (CommandStatus)reader.GetInt32(3),
            PayloadJson = reader.GetString(4),
            IssuedBy = reader.GetString(5),
            CreatedAt = UtcTimestamps.Parse(reader.GetString(6)),
            ExpiresAt = UtcTimestamps.Parse(reader.GetString(7)),
            ResultMessage = reader.IsDBNull(8) ? null : reader.GetString(8),
            CompletedAt = reader.IsDBNull(9) ? null : UtcTimestamps.Parse(reader.GetString(9)),
        };
    }

    /// <summary>명령 이력 조회. 상태·기간 필터를 SQL에서 적용해 제한 건수 안에서 최신순으로 돌려준다.</summary>
    public Task<IReadOnlyList<AgentCommand>> GetCommandsAsync(
        string? agentId = null,
        int limit = 200,
        CancellationToken cancellationToken = default) =>
        GetCommandsAsync(new CommandQuery { AgentId = agentId, Limit = limit }, cancellationToken);

    public async Task<IReadOnlyList<AgentCommand>> GetCommandsAsync(
        CommandQuery query,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var where = BuildCommandFilter(query, command);
        command.CommandText = $"""
            SELECT command_id, agent_id, type, status, payload_json, issued_by,
                   created_at, expires_at, result_message, completed_at
            FROM commands{where} ORDER BY created_at DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", query.Limit);

        var results = new List<AgentCommand>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new AgentCommand
            {
                CommandId = reader.GetString(0),
                AgentId = reader.GetString(1),
                Type = (CommandType)reader.GetInt32(2),
                Status = (CommandStatus)reader.GetInt32(3),
                PayloadJson = reader.GetString(4),
                IssuedBy = reader.GetString(5),
                CreatedAt = UtcTimestamps.Parse(reader.GetString(6)),
                ExpiresAt = UtcTimestamps.Parse(reader.GetString(7)),
                ResultMessage = reader.IsDBNull(8) ? null : reader.GetString(8),
                CompletedAt = reader.IsDBNull(9) ? null : UtcTimestamps.Parse(reader.GetString(9)),
            });
        }

        return results;
    }

    /// <summary>같은 조건의 전체 명령 수. CSV가 잘린 목록을 전체로 오인하지 않게 한다.</summary>
    public async Task<int> CountCommandsAsync(
        CommandQuery query,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var where = BuildCommandFilter(query, command);
        command.CommandText = $"SELECT COUNT(*) FROM commands{where};";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken) ?? 0);
    }

    private static string BuildCommandFilter(CommandQuery query, SqliteCommand command)
    {
        var clauses = new List<string>();
        if (query.AgentId is not null)
        {
            clauses.Add("agent_id = $agent COLLATE NOCASE");
            command.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(query.AgentId));
        }
        if (query.Statuses is { Count: > 0 } statuses)
        {
            var names = new List<string>(statuses.Count);
            for (var i = 0; i < statuses.Count; i++)
            {
                var name = "$status" + i.ToString(CultureInfo.InvariantCulture);
                names.Add(name);
                command.Parameters.AddWithValue(name, (int)statuses[i]);
            }
            clauses.Add($"status IN ({string.Join(", ", names)})");
        }
        if (query.FromUtc is { } from)
        {
            clauses.Add("created_at >= $from");
            command.Parameters.AddWithValue("$from", UtcTimestamps.Format(from));
        }
        if (query.ToUtc is { } to)
        {
            clauses.Add("created_at <= $to");
            command.Parameters.AddWithValue("$to", UtcTimestamps.Format(to));
        }

        return clauses.Count > 0 ? " WHERE " + string.Join(" AND ", clauses) : "";
    }

    /// <summary>
    /// 아직 에이전트에 전달되지 않은(대기) 명령만 취소 상태로 확정한다.
    /// 전달된 명령은 에이전트가 이미 실행 중일 수 있어 취소 표시가 실제 동작과 어긋나므로
    /// 대상에서 제외하고, 완료·만료된 명령도 바꾸지 않고 false를 돌려준다.
    /// </summary>
    public async Task<bool> CancelPendingCommandAsync(
        string agentId,
        string commandId,
        string message,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE commands SET status = $failed, result_message = $message, completed_at = $now
            WHERE command_id = $id AND agent_id = $agent COLLATE NOCASE
              AND status = $pending;
            """;
        command.Parameters.AddWithValue("$failed", (int)CommandStatus.Failed);
        command.Parameters.AddWithValue("$message", TextGuard.Truncate(message, TextGuard.MaxAuditTextLength));
        command.Parameters.AddWithValue("$now", UtcTimestamps.FormatNow());
        command.Parameters.AddWithValue("$id", commandId);
        command.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(agentId));
        command.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    // ---------- 단계적 롤아웃 ----------

    /// <summary>
    /// 배치 예약을 저장한다. 첫 배치의 명령/감사까지 같은 트랜잭션에 넣어
    /// 재시작 후 같은 작업이 두 번 발급되지 않게 한다. 이미 저장된 작업은 무시한다.
    /// </summary>
    public async Task<bool> SaveRolloutScheduleAsync(
        JobRolloutSchedule schedule,
        AgentCommand? firstCommand,
        CancellationToken cancellationToken = default)
    {
        var agentId = AgentIdGuard.Canonical(schedule.AgentId);
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();

        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT OR IGNORE INTO job_rollout(job_id, agent_id, machine_name, batch_index,
                                              batch_count, interval_seconds, due_at,
                                              payload_json, dispatched_at, cancelled_at)
            VALUES($id, $agent, $machine, $batch, $count, $interval, $due, $payload, $dispatched, NULL);
            """;
        insert.Parameters.AddWithValue("$id", schedule.JobId);
        insert.Parameters.AddWithValue("$agent", agentId);
        insert.Parameters.AddWithValue("$machine", schedule.MachineName);
        insert.Parameters.AddWithValue("$batch", schedule.BatchIndex);
        insert.Parameters.AddWithValue("$count", schedule.BatchCount);
        insert.Parameters.AddWithValue("$interval", schedule.IntervalSeconds);
        insert.Parameters.AddWithValue("$due", UtcTimestamps.Format(schedule.DueAt));
        insert.Parameters.AddWithValue("$payload", schedule.PayloadJson);
        // Microsoft.Data.Sqlite는 null 값에 DBNull.Value를 요구한다(C# null은 바인딩 오류).
        insert.Parameters.AddWithValue(
            "$dispatched",
            firstCommand is null ? DBNull.Value : UtcTimestamps.Format(firstCommand.CreatedAt));

        if (await insert.ExecuteNonQueryAsync(cancellationToken) == 0) return false;

        if (firstCommand is not null)
        {
            await using var commandInsert = connection.CreateCommand();
            commandInsert.Transaction = transaction;
            commandInsert.CommandText = """
                INSERT INTO commands(command_id, agent_id, type, status, payload_json,
                                     issued_by, created_at, expires_at)
                VALUES($id, $agent, $type, $status, $payload, $issued, $created, $expires);
                """;
            commandInsert.Parameters.AddWithValue("$id", firstCommand.CommandId);
            commandInsert.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(firstCommand.AgentId));
            commandInsert.Parameters.AddWithValue("$type", (int)firstCommand.Type);
            commandInsert.Parameters.AddWithValue("$status", (int)firstCommand.Status);
            commandInsert.Parameters.AddWithValue("$payload", firstCommand.PayloadJson);
            commandInsert.Parameters.AddWithValue("$issued", firstCommand.IssuedBy);
            commandInsert.Parameters.AddWithValue("$created", UtcTimestamps.Format(firstCommand.CreatedAt));
            commandInsert.Parameters.AddWithValue("$expires", UtcTimestamps.Format(firstCommand.ExpiresAt));
            await commandInsert.ExecuteNonQueryAsync(cancellationToken);
            // 첫 배치의 감사는 호출부가 기존과 같이 teacher/job-start로 남긴다.
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<JobRolloutSchedule?> GetRolloutScheduleAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT agent_id, machine_name, batch_index, batch_count, interval_seconds,
                   due_at, payload_json, dispatched_at, cancelled_at
            FROM job_rollout WHERE job_id = $id LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", jobId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;

        return new JobRolloutSchedule
        {
            JobId = jobId,
            AgentId = reader.GetString(0),
            MachineName = reader.GetString(1),
            BatchIndex = reader.GetInt32(2),
            BatchCount = reader.GetInt32(3),
            IntervalSeconds = reader.GetInt32(4),
            DueAt = UtcTimestamps.Parse(reader.GetString(5)),
            PayloadJson = reader.GetString(6),
            DispatchedAt = reader.IsDBNull(7) ? null : UtcTimestamps.Parse(reader.GetString(7)),
            CancelledAt = reader.IsDBNull(8) ? null : UtcTimestamps.Parse(reader.GetString(8)),
        };
    }

    /// <summary>
    /// 지금 전송해야 하는 예약 배치를 원자적으로 명령화한다. 명령 삽입과 dispatched_at 갱신이
    /// 같은 트랜잭션이라 중복 틱/재시작/재시도에서도 StartJob이 두 번 생기지 않는다.
    /// </summary>
    public async Task<IReadOnlyList<string>> DispatchDueRolloutJobsAsync(
        DateTimeOffset? now = null,
        int maxJobs = 100,
        CancellationToken cancellationToken = default)
    {
        if (maxJobs <= 0) throw new ArgumentOutOfRangeException(nameof(maxJobs));

        var reference = (now ?? UtcTimestamps.Now).ToUniversalTime();
        var stamp = UtcTimestamps.Format(reference);
        // 유지보수 창은 교사 PC 로컬 시각 기준이다. now가 UTC로 들어와도 로컬로 변환해 비교한다.
        var localNow = (now ?? DateTimeOffset.Now).ToLocalTime();
        var dispatched = new List<string>();

        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();

        var rows = new List<(string JobId, string AgentId, string MachineName, int Batch, int Count, string Payload, int? JobState)>();
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = """
                SELECT r.job_id, r.agent_id, r.machine_name, r.batch_index, r.batch_count,
                       r.payload_json, j.state
                FROM job_rollout r
                LEFT JOIN jobs j ON j.job_id = r.job_id
                WHERE r.dispatched_at IS NULL AND r.cancelled_at IS NULL AND r.due_at <= $now
                ORDER BY r.due_at, r.batch_index, r.job_id
                LIMIT $max;
                """;
            select.Parameters.AddWithValue("$now", stamp);
            // 창 밖이라 건너뛰는 행이 있어도 다른 작업이 굶지 않도록 넉넉히 읽는다.
            // 실제 발급 수는 아래 루프에서 maxJobs로 제한한다.
            select.Parameters.AddWithValue(
                "$max", maxJobs > int.MaxValue / 10 ? int.MaxValue : maxJobs * 10);

            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.GetInt32(4),
                    reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetInt32(6)));
            }
        }

        foreach (var row in rows)
        {
            if (dispatched.Count >= maxJobs) break;

            if (row.JobState is null ||
                row.JobState == (int)UpdateJobState.Cancelled ||
                row.JobState == (int)UpdateJobState.Completed ||
                row.JobState == (int)UpdateJobState.Failed)
            {
                // 취소/종료된 작업은 예약만 정리하고 명령을 만들지 않는다.
                await using var skip = connection.CreateCommand();
                skip.Transaction = transaction;
                skip.CommandText = """
                    UPDATE job_rollout SET cancelled_at = $stamp
                    WHERE job_id = $id AND dispatched_at IS NULL AND cancelled_at IS NULL;
                    """;
                skip.Parameters.AddWithValue("$stamp", stamp);
                skip.Parameters.AddWithValue("$id", row.JobId);
                await skip.ExecuteNonQueryAsync(cancellationToken);
                continue;
            }

            // 유지보수 창은 시작 요청 시점뿐 아니라 예약 배치가 실제로 발급되는 시점에도 적용한다.
            // 창 밖이면 dispatched_at을 남기지 않으므로 창이 열린 뒤 다음 틱에서 다시 시도한다.
            var batchPolicy = UpdateAgentJson
                .Deserialize<StartJobCommandPayload>(row.Payload)?.Policy;
            if (RolloutConfiguration.TryCreate(batchPolicy, out var rollout, out _) &&
                !rollout.IsWithinWindow(localNow))
            {
                continue;
            }

            var commandId = Guid.NewGuid().ToString("N");
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO commands(command_id, agent_id, type, status, payload_json,
                                     issued_by, created_at, expires_at)
                VALUES($id, $agent, $type, $status, $payload, $issued, $created, $expires);
                """;
            insert.Parameters.AddWithValue("$id", commandId);
            insert.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(row.AgentId));
            insert.Parameters.AddWithValue("$type", (int)CommandType.StartJob);
            insert.Parameters.AddWithValue("$status", (int)CommandStatus.Pending);
            insert.Parameters.AddWithValue("$payload", row.Payload);
            insert.Parameters.AddWithValue("$issued", "system");
            insert.Parameters.AddWithValue("$created", stamp);
            insert.Parameters.AddWithValue(
                "$expires",
                UtcTimestamps.Format(CommandPolicy.ExpiresAt(CommandType.StartJob, reference)));
            await insert.ExecuteNonQueryAsync(cancellationToken);

            await using var audit = connection.CreateCommand();
            audit.Transaction = transaction;
            audit.CommandText = """
                INSERT INTO audit(ts, actor, action, target, detail, correlation_id)
                VALUES($ts, $actor, $action, $target, $detail, $correlation);
                """;
            audit.Parameters.AddWithValue("$ts", stamp);
            audit.Parameters.AddWithValue("$actor", "system");
            audit.Parameters.AddWithValue("$action", "rollout-dispatch");
            audit.Parameters.AddWithValue("$target", $"{row.MachineName}/{row.JobId}");
            audit.Parameters.AddWithValue("$detail", $"배치 {row.Batch}/{row.Count} 시작 명령 발급");
            audit.Parameters.AddWithValue(
                "$correlation",
                ReadStringProperty(row.Payload, "correlationId") is { } dispatchCorrelation
                    ? (object)dispatchCorrelation
                    : DBNull.Value);
            await audit.ExecuteNonQueryAsync(cancellationToken);

            await AddJobTransitionAsync(new JobTransition
            {
                JobId = row.JobId,
                Timestamp = reference,
                Event = "rollout-dispatch",
                FromState = row.JobState is { } state && Enum.IsDefined(typeof(UpdateJobState), state)
                    ? ((UpdateJobState)state).ToString()
                    : null,
                Phase = "명령 전달",
                Message = $"배치 {row.Batch}/{row.Count} 시작 명령 발급",
                Actor = "system",
                CorrelationId = ReadStringProperty(row.Payload, "correlationId"),
                DedupeKey = $"rollout:{row.JobId}:{row.Batch}:{commandId}",
            }, connection, transaction, cancellationToken);

            await using var mark = connection.CreateCommand();
            mark.Transaction = transaction;
            mark.CommandText = """
                UPDATE job_rollout SET dispatched_at = $stamp
                WHERE job_id = $id AND dispatched_at IS NULL AND cancelled_at IS NULL;
                """;
            mark.Parameters.AddWithValue("$stamp", stamp);
            mark.Parameters.AddWithValue("$id", row.JobId);
            if (await mark.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                throw new InvalidOperationException("예약 배치 상태를 갱신하지 못했습니다.");
            }

            dispatched.Add(row.JobId);
        }

        await transaction.CommitAsync(cancellationToken);
        return dispatched;
    }

    /// <summary>아직 발송되지 않은 예약을 취소한다. 발송된 배치는 그대로 둔다.</summary>
    public async Task<bool> CancelRolloutAsync(
        string jobId,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        var stamp = UtcTimestamps.Format((now ?? UtcTimestamps.Now).ToUniversalTime());
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE job_rollout SET cancelled_at = $stamp
            WHERE job_id = $id AND dispatched_at IS NULL AND cancelled_at IS NULL;
            """;
        command.Parameters.AddWithValue("$stamp", stamp);
        command.Parameters.AddWithValue("$id", jobId);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    /// <summary>
    /// 유지보수 창이 설정된 작업 중 창 밖에서 아직 진행 중인 작업에 한 번만 자동 일시정지
    /// 명령을 발급한다. 발급 여부는 jobs.maintenance_paused_at으로 원자적으로 확정하므로
    /// 중복 틱·서버 재시작에서도 같은 작업에 두 번 발급하지 않는다.
    /// 아직 발송되지 않은 예약 배치는 디스패처가 창 밖에서 보류하므로 건드리지 않는다.
    /// </summary>
    public async Task<IReadOnlyList<string>> AutoPauseJobsOutsideMaintenanceWindowAsync(
        DateTimeOffset localNow,
        DateTimeOffset utcNow,
        int maxJobs = 100,
        CancellationToken cancellationToken = default)
    {
        if (maxJobs <= 0) throw new ArgumentOutOfRangeException(nameof(maxJobs));

        var reference = utcNow.ToUniversalTime();
        var stamp = UtcTimestamps.Format(reference);
        var paused = new List<string>();

        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();

        var candidates = new List<(
            string JobId,
            string AgentId,
            string MachineName,
            int State,
            string? PolicyJson,
            string? DetailJson,
            string? RolloutPayloadJson,
            string? CorrelationId)>();
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = """
                SELECT j.job_id, j.agent_id, j.machine_name, j.state,
                       j.policy_json, j.detail_json, r.payload_json, j.correlation_id
                FROM jobs j
                LEFT JOIN job_rollout r ON r.job_id = j.job_id
                WHERE j.state NOT IN ($completed, $failed, $cancelled, $paused)
                  AND j.maintenance_paused_at IS NULL
                  AND NOT EXISTS (
                      SELECT 1 FROM job_rollout pending
                      WHERE pending.job_id = j.job_id
                        AND pending.dispatched_at IS NULL
                        AND pending.cancelled_at IS NULL)
                ORDER BY j.updated_at, j.job_id;
                """;
            select.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
            select.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
            select.Parameters.AddWithValue("$cancelled", (int)UpdateJobState.Cancelled);
            select.Parameters.AddWithValue("$paused", (int)UpdateJobState.Paused);

            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                candidates.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7)));
            }
        }

        foreach (var candidate in candidates)
        {
            if (paused.Count >= maxJobs) break;

            var policy = ResolveJobPolicy(
                candidate.PolicyJson, candidate.DetailJson, candidate.RolloutPayloadJson);
            if (policy is null) continue;
            if (!RolloutConfiguration.TryCreate(policy, out var rollout, out _)) continue;
            if (!rollout.HasWindow || rollout.IsWithinWindow(localNow)) continue;

            await using (var claim = connection.CreateCommand())
            {
                claim.Transaction = transaction;
                claim.CommandText = """
                    UPDATE jobs SET maintenance_paused_at = $stamp
                    WHERE job_id = $id
                      AND maintenance_paused_at IS NULL
                      AND state NOT IN ($completed, $failed, $cancelled, $paused);
                    """;
                claim.Parameters.AddWithValue("$stamp", stamp);
                claim.Parameters.AddWithValue("$id", candidate.JobId);
                claim.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
                claim.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
                claim.Parameters.AddWithValue("$cancelled", (int)UpdateJobState.Cancelled);
                claim.Parameters.AddWithValue("$paused", (int)UpdateJobState.Paused);
                if (await claim.ExecuteNonQueryAsync(cancellationToken) != 1) continue;
            }

            var commandId = Guid.NewGuid().ToString("N");
            var payloadJson = UpdateAgentJson.Serialize(new PauseJobCommandPayload
            {
                Reason = PauseReason.MaintenanceWindow,
                CorrelationId = candidate.CorrelationId,
            });
            var detailText =
                $"유지보수 시간({rollout.WindowLabel}) 종료로 자동 일시정지 명령 발급";

            await using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO commands(command_id, agent_id, type, status, payload_json,
                                         issued_by, created_at, expires_at)
                    VALUES($id, $agent, $type, $status, $payload, $issued, $created, $expires);
                    """;
                insert.Parameters.AddWithValue("$id", commandId);
                insert.Parameters.AddWithValue("$agent", AgentIdGuard.Canonical(candidate.AgentId));
                insert.Parameters.AddWithValue("$type", (int)CommandType.PauseJob);
                insert.Parameters.AddWithValue("$status", (int)CommandStatus.Pending);
                insert.Parameters.AddWithValue("$payload", payloadJson);
                insert.Parameters.AddWithValue("$issued", "system");
                insert.Parameters.AddWithValue("$created", stamp);
                insert.Parameters.AddWithValue(
                    "$expires",
                    UtcTimestamps.Format(CommandPolicy.ExpiresAt(CommandType.PauseJob, reference)));
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var audit = connection.CreateCommand())
            {
                audit.Transaction = transaction;
                audit.CommandText = """
                    INSERT INTO audit(ts, actor, action, target, detail, correlation_id)
                    VALUES($ts, $actor, $action, $target, $detail, $correlation);
                    """;
                audit.Parameters.AddWithValue("$ts", stamp);
                audit.Parameters.AddWithValue("$actor", "system");
                audit.Parameters.AddWithValue("$action", "job-maintenance-pause");
                audit.Parameters.AddWithValue(
                    "$target", $"{candidate.MachineName}/{candidate.JobId}");
                audit.Parameters.AddWithValue(
                    "$detail", ObservedAuditText(detailText));
                audit.Parameters.AddWithValue(
                    "$correlation",
                    candidate.CorrelationId is { } correlation
                        ? ObservedAuditText(correlation)
                        : DBNull.Value);
                await audit.ExecuteNonQueryAsync(cancellationToken);
            }

            await AddJobTransitionAsync(new JobTransition
            {
                JobId = candidate.JobId,
                Timestamp = reference,
                Event = "maintenance-window-pause",
                FromState = Enum.IsDefined(typeof(UpdateJobState), candidate.State)
                    ? ((UpdateJobState)candidate.State).ToString()
                    : null,
                Phase = "일시정지 명령 발급",
                Message = detailText,
                Actor = "system",
                CorrelationId = candidate.CorrelationId,
                DedupeKey = $"maintenance-pause:{commandId}",
            }, connection, transaction, cancellationToken);

            paused.Add(candidate.JobId);
        }

        await transaction.CommitAsync(cancellationToken);
        return paused;
    }

    private static UpdatePolicy? ResolveJobPolicy(
        string? policyJson,
        string? detailJson,
        string? rolloutPayloadJson)
    {
        // 손상된 과거 데이터가 한 곳에 있어도 다음 보완 출처를 계속 확인한다.
        var policy = TryDeserializePolicy<UpdatePolicy>(policyJson, value => value);
        if (policy is not null) return policy;

        policy = TryDeserializePolicy<JobDetail>(detailJson, detail => detail.Policy);
        if (policy is not null) return policy;

        return TryDeserializePolicy<StartJobCommandPayload>(
            rolloutPayloadJson, payload => payload.Policy);
    }

    private static UpdatePolicy? TryDeserializePolicy<T>(string? json, Func<T, UpdatePolicy?> select)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            var parsed = UpdateAgentJson.Deserialize<T>(json);
            return parsed is null ? null : select(parsed);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static string ObservedAuditText(string value) =>
        TextGuard.Truncate(ObservabilityEvent.MaskSecrets(value) ?? "", TextGuard.MaxAuditTextLength);

    // ---------- Audit ----------

    public async Task AddAuditAsync(
        string actor,
        string action,
        string target,
        string detail,
        CancellationToken cancellationToken = default,
        string? correlationId = null)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO audit(ts, actor, action, target, detail, correlation_id)
            VALUES($ts, $actor, $action, $target, $detail, $correlation);
            """;
        command.Parameters.AddWithValue("$ts", UtcTimestamps.FormatNow());
        command.Parameters.AddWithValue("$actor", TextGuard.Truncate(actor, TextGuard.MaxLabelLength));
        command.Parameters.AddWithValue("$action", TextGuard.Truncate(action, TextGuard.MaxLabelLength));
        command.Parameters.AddWithValue("$target", TextGuard.Truncate(target, TextGuard.MaxLabelLength));
        command.Parameters.AddWithValue(
            "$detail",
            TextGuard.Truncate(ObservabilityEvent.MaskSecrets(detail) ?? "", TextGuard.MaxAuditTextLength));
        command.Parameters.AddWithValue(
            "$correlation",
            ObservabilityEvent.MaskSecrets(correlationId) is { } safeCorrelation
                ? TextGuard.Truncate(safeCorrelation, TextGuard.MaxLabelLength)
                : DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public Task<IReadOnlyList<AuditEntry>> GetAuditAsync(
        int limit = 200,
        CancellationToken cancellationToken = default) =>
        GetAuditAsync(new AuditQuery { Limit = limit }, cancellationToken);

    public async Task<IReadOnlyList<AuditEntry>> GetAuditAsync(
        AuditQuery query,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT id, ts, actor, action, target, detail, correlation_id FROM audit
            {AuditFilterSql}
            ORDER BY id DESC LIMIT $limit;
            """;
        AddAuditParameters(query, command);
        command.Parameters.AddWithValue("$limit", query.Limit);

        var results = new List<AuditEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new AuditEntry
            {
                Id = reader.GetInt64(0),
                Timestamp = UtcTimestamps.Parse(reader.GetString(1)),
                Actor = reader.GetString(2),
                Action = reader.GetString(3),
                Target = reader.GetString(4),
                Detail = reader.GetString(5),
                CorrelationId = reader.IsDBNull(6) ? null : reader.GetString(6),
            });
        }

        return results;
    }

    /// <summary>같은 조건의 전체 감사 행 수. CSV가 잘린 목록을 전체로 오인하지 않게 한다.</summary>
    public async Task<int> CountAuditAsync(
        AuditQuery query,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT COUNT(*) FROM audit
            {AuditFilterSql};
            """;
        AddAuditParameters(query, command);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken) ?? 0);
    }

    // 부분 일치는 SQLite LIKE(ASCII 대소문자 무시)를 쓴다. 값은 모두 매개변수로만 전달한다.
    // 기간은 저장 형식(UTC ISO-8601 'O')과 같은 문자열로 비교한다.
    private const string AuditFilterSql = """
        WHERE ($actor = '' OR actor LIKE '%' || $actor || '%')
          AND ($action = '' OR action LIKE '%' || $action || '%')
          AND ($target = '' OR target LIKE '%' || $target || '%')
          AND ($from = '' OR ts >= $from)
          AND ($to = '' OR ts <= $to)
        """;

    private static void AddAuditParameters(AuditQuery query, SqliteCommand command)
    {
        command.Parameters.AddWithValue("$actor", query.Actor?.Trim() ?? "");
        command.Parameters.AddWithValue("$action", query.Action?.Trim() ?? "");
        command.Parameters.AddWithValue("$target", query.Target?.Trim() ?? "");
        command.Parameters.AddWithValue("$from", query.FromUtc is { } from ? UtcTimestamps.Format(from) : "");
        command.Parameters.AddWithValue("$to", query.ToUtc is { } to ? UtcTimestamps.Format(to) : "");
    }

    // ---------- 작업 전이 타임라인 ----------

    private const string TransitionInsertSql = """
        INSERT OR IGNORE INTO job_transitions(job_id, ts, event, from_state, to_state,
                                              phase, message, actor, correlation_id, dedupe_key)
        VALUES($job, $ts, $event, $from, $to, $phase, $message, $actor, $correlation, $dedupe);
        """;

    /// <summary>중복 키가 이미 있으면 false를 돌려준다. 타임라인은 한 번만 기록한다.</summary>
    public async Task<bool> AddJobTransitionAsync(
        JobTransition transition,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = TransitionInsertSql;
        BindTransition(command, transition);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    /// <summary>같은 트랜잭션 안에서 전이를 기록할 때 사용한다(예약 배치 발급).</summary>
    private static async Task<bool> AddJobTransitionAsync(
        JobTransition transition,
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = TransitionInsertSql;
        BindTransition(command, transition);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    private static string SafeTransitionText(string? value, int maxLength) =>
        TextGuard.Truncate(ObservabilityEvent.MaskSecrets(value) ?? "", maxLength);

    private static object SafeTransitionValue(string? value, int maxLength) =>
        ObservabilityEvent.MaskSecrets(value) is { } safe
            ? TextGuard.Truncate(safe, maxLength)
            : DBNull.Value;

    private static void BindTransition(SqliteCommand command, JobTransition transition)
    {
        var timestamp = transition.Timestamp == default ? UtcTimestamps.Now : transition.Timestamp;
        command.Parameters.AddWithValue(
            "$job", SafeTransitionText(transition.JobId, TextGuard.MaxIdentifierLength));
        command.Parameters.AddWithValue("$ts", UtcTimestamps.Format(timestamp));
        command.Parameters.AddWithValue(
            "$event", SafeTransitionText(transition.Event, TextGuard.MaxLabelLength));
        command.Parameters.AddWithValue(
            "$from", SafeTransitionValue(transition.FromState, TextGuard.MaxLabelLength));
        command.Parameters.AddWithValue(
            "$to", SafeTransitionValue(transition.ToState, TextGuard.MaxLabelLength));
        command.Parameters.AddWithValue(
            "$phase", SafeTransitionText(transition.Phase, TextGuard.MaxLabelLength));
        command.Parameters.AddWithValue(
            "$message", SafeTransitionText(transition.Message, TextGuard.MaxAuditTextLength));
        command.Parameters.AddWithValue(
            "$actor", SafeTransitionText(transition.Actor, TextGuard.MaxLabelLength));
        command.Parameters.AddWithValue(
            "$correlation", SafeTransitionValue(transition.CorrelationId, TextGuard.MaxLabelLength));
        command.Parameters.AddWithValue(
            "$dedupe", string.IsNullOrWhiteSpace(transition.DedupeKey)
                ? Guid.NewGuid().ToString("N")
                : SafeTransitionText(transition.DedupeKey, TextGuard.MaxAuditTextLength));
    }

    public async Task<IReadOnlyList<JobTransition>> GetTransitionsAsync(
        string jobId,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, job_id, ts, event, from_state, to_state, phase, message, actor, correlation_id
            FROM job_transitions WHERE job_id = $id
            ORDER BY ts ASC, id ASC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$id", jobId);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));

        var results = new List<JobTransition>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new JobTransition
            {
                Id = reader.GetInt64(0),
                JobId = reader.GetString(1),
                Timestamp = UtcTimestamps.Parse(reader.GetString(2)),
                Event = SafeTransitionText(reader.GetString(3), TextGuard.MaxLabelLength),
                FromState = reader.IsDBNull(4)
                    ? null
                    : ObservabilityEvent.MaskSecrets(reader.GetString(4)),
                ToState = reader.IsDBNull(5)
                    ? null
                    : ObservabilityEvent.MaskSecrets(reader.GetString(5)),
                Phase = SafeTransitionText(reader.GetString(6), TextGuard.MaxLabelLength),
                Message = SafeTransitionText(reader.GetString(7), TextGuard.MaxAuditTextLength),
                Actor = SafeTransitionText(reader.GetString(8), TextGuard.MaxLabelLength),
                CorrelationId = reader.IsDBNull(9)
                    ? null
                    : ObservabilityEvent.MaskSecrets(reader.GetString(9)),
            });
        }
        return results;
    }

    // ---------- 작업 리포트 ----------

    /// <summary>
    /// 기간 내 전체 건수와 상한 내 행을 함께 읽는다. 잘린 목록을 전체로 오인하지 않도록
    /// 호출부가 totalCount와 returnedCount를 비교해 생략 건수를 계산한다.
    /// </summary>
    public async Task<(int TotalCount, IReadOnlyList<JobReportRow> Jobs, IReadOnlyDictionary<string, JobTransitionSummary> Transitions)> GetJobReportAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var fromText = UtcTimestamps.Format(from ?? DateTimeOffset.MinValue);
        var toText = UtcTimestamps.Format(to ?? DateTimeOffset.MaxValue);
        await using var connection = await OpenAsync(cancellationToken);

        int totalCount;
        await using (var count = connection.CreateCommand())
        {
            count.CommandText = """
                SELECT COUNT(*) FROM jobs WHERE created_at >= $from AND created_at <= $to;
                """;
            count.Parameters.AddWithValue("$from", fromText);
            count.Parameters.AddWithValue("$to", toText);
            totalCount = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken) ?? 0);
        }

        var rows = new List<JobReportRow>();
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = """
                SELECT job_id, agent_id, machine_name, state, phase, created_at, updated_at,
                       correlation_id, summary_json
                FROM jobs
                WHERE created_at >= $from AND created_at <= $to
                ORDER BY created_at DESC, job_id DESC LIMIT $limit;
                """;
            select.Parameters.AddWithValue("$from", fromText);
            select.Parameters.AddWithValue("$to", toText);
            select.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));

            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var stateValue = reader.GetInt32(3);
                var state = Enum.IsDefined(typeof(UpdateJobState), stateValue)
                    ? ((UpdateJobState)stateValue).ToString()
                    : "확인 불가";
                rows.Add(new JobReportRow(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    state,
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    ReadSummaryMessage(reader.IsDBNull(8) ? null : reader.GetString(8)),
                    TryParseStamp(reader.IsDBNull(5) ? null : reader.GetString(5)),
                    TryParseStamp(reader.IsDBNull(6) ? null : reader.GetString(6)),
                    reader.IsDBNull(7) ? null : reader.GetString(7)));
            }
        }

        var transitions = new Dictionary<string, JobTransitionSummary>(StringComparer.OrdinalIgnoreCase);
        if (rows.Count > 0)
        {
            await using var summary = connection.CreateCommand();
            var jobParameters = string.Join(", ", rows.Select((_, index) => $"$job{index}"));
            summary.CommandText = $"""
                SELECT job_id, COUNT(*), MIN(ts), MAX(ts) FROM job_transitions
                WHERE job_id IN ({jobParameters}) GROUP BY job_id;
                """;
            for (var i = 0; i < rows.Count; i++)
            {
                summary.Parameters.AddWithValue($"$job{i}", rows[i].JobId);
            }

            await using var reader = await summary.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                transitions[reader.GetString(0)] = new JobTransitionSummary(
                    reader.GetInt32(1),
                    TryParseStamp(reader.IsDBNull(2) ? null : reader.GetString(2)),
                    TryParseStamp(reader.IsDBNull(3) ? null : reader.GetString(3)));
            }
        }

        return (totalCount, rows, transitions);
    }

    private static string? ReadSummaryMessage(string? json) => ReadStringProperty(json, "message");

    private static string? ReadStringProperty(string? json, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty(propertyName, out var value) &&
                   value.ValueKind == JsonValueKind.String
                ? ObservabilityEvent.MaskSecrets(value.GetString())
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static DateTimeOffset? TryParseStamp(string? value) =>
        DateTimeOffset.TryParse(
            value,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal |
            System.Globalization.DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;

    // ---------- Maestro checklist ----------

    public async Task SaveChecklistAsync(MaestroChecklist checklist, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO maestro(job_id, checklist_json, updated_at)
            VALUES($id, $json, $ts)
            ON CONFLICT(job_id) DO UPDATE SET
                checklist_json = excluded.checklist_json,
                updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$id", checklist.JobId);
        command.Parameters.AddWithValue("$json", UpdateAgentJson.Serialize(ToUtc(checklist)));
        command.Parameters.AddWithValue("$ts", UtcTimestamps.FormatNow());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<MaestroChecklist?> GetChecklistAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT checklist_json FROM maestro WHERE job_id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", jobId);
        var json = await command.ExecuteScalarAsync(cancellationToken) as string;
        return json is null ? null : UpdateAgentJson.Deserialize<MaestroChecklist>(json);
    }

    // ---------- Settings ----------

    public async Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key = $key LIMIT 1;";
        command.Parameters.AddWithValue("$key", key);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    public async Task SetSettingAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO settings(key, value, updated_at) VALUES($key, $value, $ts)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.Parameters.AddWithValue("$ts", UtcTimestamps.FormatNow());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task DeleteSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM settings WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>PC별 정책처럼 접두어로 묶인 설정을 한 번에 읽는다.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetSettingsByPrefixAsync(
        string prefix,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT key, value FROM settings WHERE key LIKE $pattern;";
        command.Parameters.AddWithValue("$pattern", $"{prefix}%");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetString(0)] = reader.GetString(1);
        }
        return result;
    }

    /// <summary>
    /// 오래된 명령(7일)과 감사 로그(30일)를 정리한다. PC별 종료 작업은 최신 N건만 보존하고,
    /// 명령/롤아웃 없이 1시간 이상 Pending인 고아 작업은 실패로 정리한다.
    /// 반환값은 삭제/정리된 행 수다.
    /// </summary>
    public async Task<int> CleanupRetentionAsync(
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        var reference = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        await ExpireStaleCommandsAsync(reference, cancellationToken: cancellationToken);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // 예약 전원은 "원하는 상태"이므로 아직 유효한 미전달 명령은 나이와 무관하게 보존한다.
        // 새 명령을 발급할 때 이전 미전달 명령을 Rejected로 대체하므로 무한히 쌓이지 않는다.
        // 이미 만료된 예약 명령은 배달될 수 없으므로 정상적으로 정리한다.
        command.CommandText = """
            DELETE FROM commands
            WHERE created_at < $commandCutoff
              AND NOT (type IN ($applyPower, $clearPower)
                       AND status IN ($pending, $delivered)
                       AND expires_at > $now);
            DELETE FROM job_transitions WHERE ts < $auditCutoff;
            DELETE FROM audit WHERE ts < $auditCutoff;
            -- 명령 행이 사라진 민감 payload가 남지 않게 한다.
            DELETE FROM command_secrets
            WHERE command_id NOT IN (SELECT command_id FROM commands);
            """;
        command.Parameters.AddWithValue("$commandCutoff", UtcTimestamps.Format(reference.AddDays(-7)));
        command.Parameters.AddWithValue("$auditCutoff", UtcTimestamps.Format(reference.AddDays(-30)));
        command.Parameters.AddWithValue("$now", UtcTimestamps.Format(reference));
        command.Parameters.AddWithValue("$applyPower", (int)CommandType.ApplyPowerSchedule);
        command.Parameters.AddWithValue("$clearPower", (int)CommandType.ClearPowerSchedule);
        command.Parameters.AddWithValue("$pending", (int)CommandStatus.Pending);
        command.Parameters.AddWithValue("$delivered", (int)CommandStatus.Delivered);
        var removed = await command.ExecuteNonQueryAsync(cancellationToken);

        // PC별 종료 작업은 최신 N건만 보존한다. 완료를 반복 보고해 새 작업을 계속 만드는
        // 에이전트가 DB를 무한히 키우는 것을 막는다(비종료 작업 상한과 별개).
        // 삭제 대상 ID를 임시 테이블에 한 번만 확정해 자식 행까지 같은 집합을 삭제한다.
        await using (var begin = connection.CreateCommand())
        {
            begin.CommandText = "BEGIN IMMEDIATE;";
            await begin.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            await using (var prepare = connection.CreateCommand())
            {
                prepare.CommandText = """
                    CREATE TEMP TABLE prune_jobs(job_id TEXT PRIMARY KEY);
                    INSERT INTO prune_jobs
                    SELECT job_id FROM (
                        SELECT job_id,
                               ROW_NUMBER() OVER (
                                   PARTITION BY agent_id ORDER BY updated_at DESC, job_id DESC) AS rn
                        FROM jobs WHERE state IN ($completed, $failed, $cancelled)
                    ) WHERE rn > $keep;
                    """;
                prepare.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
                prepare.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
                prepare.Parameters.AddWithValue("$cancelled", (int)UpdateJobState.Cancelled);
                prepare.Parameters.AddWithValue("$keep", MaxRetainedTerminalJobsPerAgent);
                await prepare.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var table in new[] { "job_transitions", "maestro", "job_rollout", "jobs" })
            {
                await using var delete = connection.CreateCommand();
                delete.CommandText = $"DELETE FROM {table} WHERE job_id IN (SELECT job_id FROM prune_jobs);";
                removed += await delete.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var drop = connection.CreateCommand())
            {
                drop.CommandText = "DROP TABLE prune_jobs;";
                await drop.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var commit = connection.CreateCommand();
            commit.CommandText = "COMMIT;";
            await commit.ExecuteNonQueryAsync(cancellationToken);
        }
        catch
        {
            try
            {
                await using var rollback = connection.CreateCommand();
                rollback.CommandText = "ROLLBACK;";
                await rollback.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // 이미 커밋됐거나 트랜잭션이 없을 때의 롤백 실패는 무시한다.
            }

            throw;
        }

        // 발급 도중 프로세스가 종료돼 명령/롤아웃 없이 남는 Pending 고아 작업을 정리한다.
        var orphanCutoff = UtcTimestamps.Format(reference.AddHours(-1));
        var orphanCandidates = new List<(string JobId, string SummaryJson, string MachineName)>();
        await using (var select = connection.CreateCommand())
        {
            select.CommandText = """
                SELECT job_id, summary_json, machine_name FROM jobs
                WHERE state = $pending AND created_at < $cutoff;
                """;
            select.Parameters.AddWithValue("$pending", (int)UpdateJobState.Pending);
            select.Parameters.AddWithValue("$cutoff", orphanCutoff);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                orphanCandidates.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        foreach (var candidate in orphanCandidates)
        {
            try
            {
                await using var check = connection.CreateCommand();
                check.CommandText = """
                    SELECT
                        (SELECT COUNT(*) FROM commands
                         WHERE type = $startJob AND payload_json LIKE $pattern) +
                        (SELECT COUNT(*) FROM job_rollout WHERE job_id = $id) AS n;
                    """;
                check.Parameters.AddWithValue("$startJob", (int)CommandType.StartJob);
                check.Parameters.AddWithValue("$pattern", "%" + candidate.JobId + "%");
                check.Parameters.AddWithValue("$id", candidate.JobId);
                var linked = Convert.ToInt32(await check.ExecuteScalarAsync(cancellationToken) ?? 0);
                if (linked > 0) continue;

                var summary = UpdateAgentJson.Deserialize<JobSummary>(candidate.SummaryJson);
                if (summary is null) continue;

                var failed = summary with
                {
                    State = UpdateJobState.Failed,
                    Phase = "시작 실패",
                    Message = "발급되지 않은 대기 작업이 정리됐습니다.",
                    LastError = "발급되지 않은 대기 작업이 정리됐습니다.",
                    UpdatedAt = reference,
                    ReportedAt = reference,
                    CompletedAt = reference,
                };
                await SaveJobSummaryAsync(failed, candidate.MachineName, cancellationToken);
                await AddJobTransitionAsync(new JobTransition
                {
                    JobId = candidate.JobId,
                    Timestamp = reference,
                    Event = "job-failed",
                    FromState = summary.State.ToString(),
                    ToState = UpdateJobState.Failed.ToString(),
                    Phase = failed.Phase,
                    Message = failed.Message,
                    Actor = "system",
                    CorrelationId = null,
                    DedupeKey = $"orphan-swept:{candidate.JobId}",
                }, cancellationToken);
                await AddAuditAsync(
                    "system", "job-failed", $"{candidate.MachineName}/{candidate.JobId}",
                    "발급되지 않은 대기 작업 정리", cancellationToken);
                removed++;
            }
            catch
            {
                // 정리 작업 하나 실패가 전체 보존 정리를 막지 않는다.
            }
        }

        // 삭제만으로는 SQLite 파일이 줄지 않는다. 여유 페이지가 많을 때만 압축해
        // 오래 운영해도 DB 파일이 최대 크기로 고정되지 않게 한다.
        await TryReclaimSpaceAsync(connection, cancellationToken);
        return removed;
    }

    /// <summary>
    /// 감사 로그와 작업 전환 이력을 지금 모두 지운다. 보존 기간을 기다리지 않는 수동 정리이며,
    /// 진행 중 작업의 요약(jobs)은 지우지 않는다. 대시보드의 "로그 정리" 버튼이 호출한다.
    /// </summary>
    /// <returns>삭제한 행 수.</returns>
    public async Task<int> ClearLogsAsync(CancellationToken cancellationToken = default)
    {
        int removed;
        await using (var connection = await OpenAsync(cancellationToken))
        {
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    DELETE FROM audit;
                    DELETE FROM job_transitions;
                    """;
                removed = await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await TryReclaimSpaceAsync(connection, cancellationToken);
        }

        // 정리 사실 자체는 남긴다(지운 직후 화면이 비어 보이지 않게).
        await AddAuditAsync(
            "teacher", "logs-cleared", "all",
            $"감사 로그·작업 전환 이력 수동 정리({removed}건)", cancellationToken);
        return removed;
    }

    /// <summary>
    /// 종료된 작업(완료/실패/취소)의 이력과 자식 행(전환·Maestro·롤아웃)을 지금 모두 지운다.
    /// 진행 중 작업은 유지한다. 대시보드의 "업데이트 작업 정리" 버튼이 호출한다.
    /// </summary>
    /// <returns>삭제한 행 수.</returns>
    public async Task<int> ClearTerminalJobsAsync(CancellationToken cancellationToken = default)
    {
        var removed = 0;
        await using (var connection = await OpenAsync(cancellationToken))
        {
            await using (var begin = connection.CreateCommand())
            {
                begin.CommandText = "BEGIN IMMEDIATE;";
                await begin.ExecuteNonQueryAsync(cancellationToken);
            }

            try
            {
                await using (var prepare = connection.CreateCommand())
                {
                    prepare.CommandText = """
                        CREATE TEMP TABLE clear_jobs(job_id TEXT PRIMARY KEY);
                        INSERT INTO clear_jobs
                        SELECT job_id FROM jobs WHERE state IN ($completed, $failed, $cancelled);
                        """;
                    prepare.Parameters.AddWithValue("$completed", (int)UpdateJobState.Completed);
                    prepare.Parameters.AddWithValue("$failed", (int)UpdateJobState.Failed);
                    prepare.Parameters.AddWithValue("$cancelled", (int)UpdateJobState.Cancelled);
                    await prepare.ExecuteNonQueryAsync(cancellationToken);
                }

                foreach (var table in new[] { "job_transitions", "maestro", "job_rollout", "jobs" })
                {
                    await using var delete = connection.CreateCommand();
                    delete.CommandText =
                        $"DELETE FROM {table} WHERE job_id IN (SELECT job_id FROM clear_jobs);";
                    removed += await delete.ExecuteNonQueryAsync(cancellationToken);
                }

                await using (var drop = connection.CreateCommand())
                {
                    drop.CommandText = "DROP TABLE clear_jobs;";
                    await drop.ExecuteNonQueryAsync(cancellationToken);
                }

                await using var commit = connection.CreateCommand();
                commit.CommandText = "COMMIT;";
                await commit.ExecuteNonQueryAsync(cancellationToken);
            }
            catch
            {
                try
                {
                    await using var rollback = connection.CreateCommand();
                    rollback.CommandText = "ROLLBACK;";
                    await rollback.ExecuteNonQueryAsync(CancellationToken.None);
                }
                catch
                {
                    // 이미 커밋됐거나 트랜잭션이 없을 때의 롤백 실패는 무시한다.
                }

                throw;
            }

            await TryReclaimSpaceAsync(connection, cancellationToken);
        }

        await AddAuditAsync(
            "teacher", "jobs-cleared", "all",
            $"종료 작업 이력 수동 정리({removed}건)", cancellationToken);
        return removed;
    }

    /// <summary>
    /// 여유 페이지가 전체의 1/4 이상일 때 VACUUM으로 파일 크기를 회수한다.
    /// 다른 프로세스(트레이/데스크톱)가 DB를 사용 중이면 실패할 수 있으므로 다음 정리에서 다시 시도한다.
    /// </summary>
    /// <returns>실제로 압축했으면 true.</returns>
    internal async Task<bool> TryReclaimSpaceAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken,
        long minPages = ReclaimMinPages)
    {
        try
        {
            long pageCount;
            long freePages;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA page_count;";
                pageCount = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
            }
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA freelist_count;";
                freePages = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
            }

            if (pageCount < minPages || freePages * 4 < pageCount) return false;

            await using var vacuum = connection.CreateCommand();
            vacuum.CommandText = "VACUUM;";
            vacuum.CommandTimeout = 120;
            await vacuum.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 잠금/디스크 부족 등으로 압축하지 못하면 다음 정리에서 다시 시도한다.
            return false;
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        // busy_timeout은 연결별 설정이라 매 연결마다 적용한다. 초기화 연결에만 걸면
        // 풀에서 재사용되는 다른 연결은 잠금 대기 없이 바로 실패한다.
        await using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000;";
        await pragma.ExecuteNonQueryAsync(cancellationToken);
        return connection;
    }
}
