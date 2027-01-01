using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using Serilog;
using UpdateAgent.LabManager.Auth;
using UpdateAgent.LabManager.Configuration;
using UpdateAgent.LabManager.Live;
using UpdateAgent.LabManager.Models;
using UpdateAgent.LabManager.Observability;
using UpdateAgent.LabManager.Services;
using UpdateAgent.LabManager.Storage;
using UpdateAgent.Guards;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Compatibility;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;
using UpdateAgent.Shared.Updates;
using WinAutoUpdate.PowerController.Core.Data;
using WinAutoUpdate.PowerController.Core.Models;

// --headless/--no-window는 런처가 서버를 조용히 띄울 때 전달하는 플래그다.
// 서버는 웹 대시보드와 API를 함께 제공하고, 교사용 창은 브라우저 앱 모드로 연다.
var hostArgs = args
    .Where(argument =>
        !argument.StartsWith("--headless", StringComparison.OrdinalIgnoreCase) &&
        !argument.StartsWith("--no-window", StringComparison.OrdinalIgnoreCase))
    .ToArray();

var builder = WebApplication.CreateBuilder(hostArgs);

// 서비스는 SYSTEM 프로필을 사용하므로 데이터 경로를 설정에서 먼저 읽는다.
// 설치된 제품은 %PROGRAMDATA%\UpdateAgent\LabManager를 지정하고, 개발 실행은 기본값을 사용한다.
var startupOptions = builder.Configuration
    .GetSection(LabManagerOptions.SectionName)
    .Get<LabManagerOptions>() ?? new LabManagerOptions();

// 체크인 본문은 정상적으로 수백 KB를 넘지 않는다. 큰 본문을 반복 전송해
// 메모리/DB를 팽창시키지 않도록 상한을 둔다. HTTPS가 켜지면 Urls의 HTTP 대신
// PFX 인증서로 같은(또는 지정한) 포트만 TLS로 바인딩한다.
var httpsPort = 0;
if (startupOptions.Https.Enabled)
{
    startupOptions.Https.ValidateForStartup(builder.Configuration["Urls"], AppContext.BaseDirectory);
    httpsPort = startupOptions.Https.ResolvePort(builder.Configuration["Urls"]);
    var certificatePath = startupOptions.Https.ResolveCertificatePath(AppContext.BaseDirectory);
    var certificatePassword = string.IsNullOrEmpty(startupOptions.Https.CertificatePassword)
        ? null
        : startupOptions.Https.CertificatePassword;
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.Limits.MaxRequestBodySize = 4 * 1024 * 1024;
        options.ListenAnyIP(httpsPort, listen => listen.UseHttps(certificatePath, certificatePassword));
    });
}
else
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.Limits.MaxRequestBodySize = 4 * 1024 * 1024;
    });
}

// SCM에서 실행될 때만 Windows 서비스 수명 주기/콘텐츠 루트를 사용한다.
// 로그온 작업이나 런처가 --headless로 띄우는 일반 프로세스 경로는 그대로 유지한다.
if (WindowsServiceHelpers.IsWindowsService())
{
    builder.Host.UseWindowsService();
}

var dataDirectory = startupOptions.ResolveDataDirectory();
var logDirectory = Path.Combine(dataDirectory, "logs");
Directory.CreateDirectory(logDirectory);

// 구조화 관측 로그는 기존 콘솔/파일 로깅에 추가한다. 쓰기 실패는 기록기 내부에서 흡수한다.
var observability = new JsonLineLogWriter(Path.Combine(
    logDirectory,
    "observability.jsonl"));

builder.Host.UseSerilog((context, logger) => logger
    .ReadFrom.Configuration(context.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.Sink(new JsonLineLogSink(observability))
    .WriteTo.File(
        Path.Combine(logDirectory, "labmanager-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 30,
        shared: true));

builder.Services.Configure<LabManagerOptions>(
    builder.Configuration.GetSection(LabManagerOptions.SectionName));

builder.Services.ConfigureHttpJsonOptions(options =>
{
    var serializer = options.SerializerOptions;
    serializer.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    serializer.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
    serializer.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    serializer.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
});

builder.Services.AddSingleton(sp =>
{
    var options = sp.GetRequiredService<IOptions<LabManagerOptions>>().Value;
    return new LabStore(options.ResolveDatabasePath(), options.OnlineThresholdSeconds);
});
builder.Services.AddSingleton<WakeOnLanService>();
builder.Services.AddHttpClient("github", client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<UpdateCheckService>();
builder.Services.AddSingleton<LiveEventBus>();
builder.Services.AddSingleton<AgentPolicyService>();
// 기대 버전이 설정되지 않으면 null을 유지해 화면이 버전 일치를 추정하지 않게 한다.
builder.Services.AddSingleton(sp => new AgentIntegrityService(
    sp.GetRequiredService<LabStore>(),
    sp.GetRequiredService<IOptions<LabManagerOptions>>().Value.ExpectedAgentVersion));
builder.Services.AddSingleton(observability);
builder.Services.AddSingleton(new AdminAuthenticator(startupOptions.AdminAuth.ResolveToken()));
builder.Services.AddSingleton<JobStartService>();
builder.Services.AddSingleton<CheckinGateRegistry>();

// 저장된 배치 예약을 읽어 도래한 StartJob을 발급한다. 기본 설정에서는 할 일이 없어 동작하지 않는다.
builder.Services.AddHostedService<JobRolloutDispatcherService>();
// 유지보수 창이 끝난 뒤에도 진행 중인 작업을 자동으로 일시정지한다.
builder.Services.AddHostedService<MaintenanceWindowPauseService>();

var app = builder.Build();

// 기본 배포는 평문 HTTP다. 원격 명령이 LAN에 노출된다는 사실을 운영 로그에 남긴다.
// 실제 차단은 TLS 역방향 프록시 또는 LabManager:Https(Kestrel HTTPS) 설정으로 수행한다.
var configuredUrls = builder.Configuration["Urls"] ?? "";
var configuredUrlList = configuredUrls.Split(
    ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
var listensHttps = startupOptions.Https.Enabled ||
    (configuredUrlList.Length > 0 &&
     configuredUrlList.All(url => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)));
if (!startupOptions.Https.Enabled &&
    configuredUrlList.Any(url => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                                 !url.Contains("localhost", StringComparison.OrdinalIgnoreCase) &&
                                 !url.Contains("127.0.0.1", StringComparison.Ordinal)))
{
    app.Logger.LogWarning(
        "LabManager가 평문 HTTP로 수신합니다. 원격 명령이 LAN에 노출될 수 있으므로 " +
        "운영에서는 HTTPS 역방향 프록시 또는 Kestrel 인증서를 사용하세요.");
}
if (startupOptions.Https.Enabled)
{
    app.Logger.LogInformation("LabManager가 HTTPS(포트 {Port})로 수신합니다.", httpsPort);
}

var adminAuthenticator = app.Services.GetRequiredService<AdminAuthenticator>();
if (adminAuthenticator.IsEnabled)
{
    app.Logger.LogInformation(
        "관리자 인증이 활성화되었습니다. /api/admin/* 요청에는 {Header} 또는 " +
        "Authorization: Bearer 토큰이 필요합니다.", AdminAuthOptions.HeaderName);
    if (!listensHttps)
    {
        app.Logger.LogWarning(
            "관리자 토큰이 HTTPS가 아닌 평문 HTTP로 전송될 수 있습니다. " +
            "LabManager:Https를 활성화하거나 TLS 역방향 프록시를 사용하세요.");
    }
}

app.UseSerilogRequestLogging(options =>
{
    options.MessageTemplate = "{RequestMethod} {RequestPath} → {StatusCode} ({Elapsed:0.0} ms)";
});

// 본문 역직렬화 전에 전역 동시 체크인 수를 제한한다. PC별 게이트는 본문 처리 뒤라
// 서로 다른 ID의 동시 대량 요청이 메모리 상한 전에 먼저 도착하는 것을 막지 못한다.
using var checkInGate = new SemaphoreSlim(32, 32);
app.Use(async (context, next) =>
{
    var isCheckIn = string.Equals(context.Request.Method, "POST", StringComparison.OrdinalIgnoreCase) &&
                    context.Request.Path.Equals("/api/agents/checkin", StringComparison.OrdinalIgnoreCase);
    if (!isCheckIn)
    {
        await next(context);
        return;
    }

    if (!checkInGate.Wait(0))
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        return;
    }

    try
    {
        await next(context);
    }
    finally
    {
        checkInGate.Release();
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseMiddleware<AdminAuthMiddleware>();

var store = app.Services.GetRequiredService<LabStore>();
await store.InitializeAsync();

app.MapGet("/api/health", (HttpContext context, AdminAuthenticator auth) =>
{
    var port = context.Connection.LocalPort;
    return Results.Ok(new
    {
        status = "ok",
        product = UpdateAgentConstants.ProductName,
        version = UpdateAgentConstants.AgentVersion,
        serverTime = DateTimeOffset.UtcNow,
        port,
        portPreset = port > 0 ? LabManagerPortPresets.DescribePort(port) : null,
        adminAuthRequired = auth.IsEnabled,
    });
});

// 로그인 화면이 토큰을 검증할 때 사용한다. 인증이 켜져 있으면 미들웨어가 401로 막는다.
app.MapGet("/api/admin/auth/check", (AdminAuthenticator auth) =>
    Results.Ok(new
    {
        authenticated = true,
        adminAuthRequired = auth.IsEnabled,
    }));

// ---------------- 앱 업데이트 확인 ----------------

app.MapGet("/api/admin/update", async (
    bool? force,
    string? product,
    UpdateCheckService updateCheck,
    CancellationToken cancellationToken) =>
{
    var parsedProduct = string.IsNullOrWhiteSpace(product) ||
                        product.Equals("labmanager", StringComparison.OrdinalIgnoreCase)
        ? UpdateProduct.LabManager
        : product.Equals("agent", StringComparison.OrdinalIgnoreCase)
            ? UpdateProduct.Agent
            : (UpdateProduct?)null;
    if (parsedProduct is null)
    {
        return Results.BadRequest(new { error = "제품은 agent 또는 labmanager여야 합니다." });
    }

    var info = await updateCheck.GetAsync(parsedProduct.Value, force == true, cancellationToken);
    return Results.Ok(info);
});

// ---------------- 에이전트 체크인 ----------------

app.MapPost("/api/agents/checkin", async (
    AgentCheckInRequest? request,
    LabStore labStore,
    AgentPolicyService agentPolicies,
    LiveEventBus liveEvents,
    CheckinGateRegistry gates,
    AgentIntegrityService integrity,
    CancellationToken cancellationToken) =>
{
    if (request is null)
    {
        return Results.BadRequest(new { error = "체크인 본문이 올바르지 않습니다." });
    }

    var result = await AgentCheckInHandler.ProcessAsync(
        request, labStore, agentPolicies, liveEvents, gates, cancellationToken, integrity);

    // 거부된 명령 결과가 있어도 200 + outcomes로 응답해야 에이전트 큐가 막히지 않는다.
    // 잘못된 에이전트 ID/텔레메트리 불일치/다른 에이전트 결과는 여전히 400이다.
    return result.StatusCode switch
    {
        StatusCodes.Status200OK when result.Response is not null => Results.Ok(result.Response),
        StatusCodes.Status429TooManyRequests => Results.StatusCode(StatusCodes.Status429TooManyRequests),
        _ => Results.BadRequest(new { error = result.Error ?? "체크인 요청이 올바르지 않습니다." }),
    };
});

// ---------------- 대시보드 ----------------

app.MapGet("/api/admin/overview", async (LabStore labStore, CancellationToken cancellationToken) =>
{
    var agents = await labStore.GetAgentsAsync(cancellationToken);
    var active = await labStore.CountActiveJobsAsync(cancellationToken);
    var (completed, failed) = await labStore.CountFinishedJobsAsync(cancellationToken);
    var snapshotAt = UtcTimestamps.Now;
    var thresholdSeconds = labStore.OnlineThresholdSeconds;

    return Results.Ok(new OverviewResponse
    {
        AgentCount = agents.Count,
        OnlineCount = agents.Count(a => !LiveSnapshot.IsStale(a.LastSeen, snapshotAt, thresholdSeconds)),
        BusyCount = agents.Count(a => UpdateAgent.Guards.JobStateRules.IsBusy(a.Telemetry.State.ToString())),
        ActiveJobs = active,
        CompletedJobs = completed,
        FailedJobs = failed,
        SnapshotAt = snapshotAt,
        StaleCount = agents.Count(a => LiveSnapshot.IsStale(a.LastSeen, snapshotAt, thresholdSeconds)),
        StaleThresholdSeconds = thresholdSeconds,
    });
});

// ---------------- 실시간 작업 현황 (SSE) ----------------

// 모니터 페이지는 fetch 스트림으로 실시간 스냅샷을 받는다.
// 스트림은 오래 유지되므로 동시 연결 수를 제한해 메모리/DB 커넥션을 보호한다.
using var liveConnectionGate = new SemaphoreSlim(10, 10);

app.MapGet("/api/admin/live", async (
    HttpContext context,
    LabStore labStore,
    LiveEventBus liveEvents,
    AgentIntegrityService integrity,
    CancellationToken cancellationToken) =>
{
    if (!await liveConnectionGate.WaitAsync(TimeSpan.Zero, cancellationToken))
    {
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }
    try
    {
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.Connection = "keep-alive";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        await context.Response.WriteAsync(": connected\n\n", cancellationToken);
        await context.Response.Body.FlushAsync(cancellationToken);

        while (!cancellationToken.IsCancellationRequested)
        {
            // 신호를 먼저 캡처해야 스냅샷을 만드는 동안 온 변경을 놓치지 않는다.
            var version = liveEvents.Version;
            var snapshot = await LiveSnapshotBuilder.BuildAsync(
                labStore, integrity, cancellationToken, busVersion: version);
            await context.Response.WriteAsync(
                $"event: snapshot\ndata: {UpdateAgentJson.Serialize(snapshot)}\n\n",
                cancellationToken);
            await context.Response.Body.FlushAsync(cancellationToken);

            // 변경 시 즉시, 없으면 15초마다 한 번 다시 보낸다(오프라인 전환 반영).
            // 대기 작업 하나를 취소해서 재사용하므로 하트비트마다 대기가 쌓이지 않는다.
            using var waitTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            waitTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            var changed = false;
            try
            {
                await liveEvents.WaitAsync(version, waitTimeout.Token);
                changed = true;
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested) break;
                // 타임아웃 = 하트비트. 아래에서 최신 스냅샷을 다시 보낸다.
            }

            if (changed)
            {
                // 체크인 버스트에서는 300ms 안에 온 신호를 한 번의 재구축으로 합친다.
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        return Results.Empty;
    }
    finally
    {
        liveConnectionGate.Release();
    }
});

app.MapGet("/api/admin/agents", async (
    LabStore labStore,
    AgentIntegrityService integrity,
    CancellationToken cancellationToken) =>
    Results.Ok(await WithIntegrityAsync(labStore, integrity, cancellationToken)));

app.MapDelete("/api/admin/agents/{agentId}", async (
    string agentId,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    var deleted = await labStore.DeleteAgentAsync(agentId, cancellationToken);
    if (!deleted) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    var canonicalId = AgentIdGuard.Canonical(agentId);
    await labStore.AddAuditAsync(
        "teacher", "agent-delete", $"{agent?.Agent.MachineName ?? canonicalId}/{canonicalId}",
        "PC 등록 해제", cancellationToken);
    return Results.NoContent();
});

// 리터럴 경로는 {agentId} 라우트보다 먼저 등록해야 한다.
app.MapGet("/api/admin/agents/policies", async (
    AgentPolicyService agentPolicies,
    CancellationToken cancellationToken) =>
    Results.Ok(await agentPolicies.GetSummariesAsync(cancellationToken)));

app.MapGet("/api/admin/agents/{agentId}/policy", async (
    string agentId,
    LabStore labStore,
    AgentPolicyService agentPolicies,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    var effective = await agentPolicies.GetEffectiveAsync(agentId, agent.Agent.Os, cancellationToken);
    return Results.Ok(new AgentPolicyResponse
    {
        AgentId = agentId,
        Policy = effective.Policy,
        HasOverride = effective.HasOverride,
        Source = effective.Source,
        Os = agent.Agent.Os,
    });
});

app.MapPut("/api/admin/agents/{agentId}/policy", async (
    string agentId,
    UpdateAgentPolicyRequest request,
    LabStore labStore,
    AgentPolicyService agentPolicies,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    if (!RolloutConfiguration.TryCreate(request.Policy, out _, out var rolloutErrors))
    {
        return Results.BadRequest(new
        {
            error = rolloutErrors.FirstOrDefault(),
            errors = rolloutErrors,
        });
    }

    if (!request.Policy.HasAnyUpdateCategory)
    {
        return Results.BadRequest(new { error = "업데이트 범위를 하나 이상 선택하세요." });
    }

    var effective = await agentPolicies.SaveAsync(agentId, request.Policy, agent.Agent.Os, cancellationToken);
    await labStore.AddAuditAsync(
        "teacher", "agent-policy", $"{agent.Agent.MachineName}/{agentId}",
        "PC별 업데이트 옵션 저장", cancellationToken);
    return Results.Ok(new AgentPolicyResponse
    {
        AgentId = agentId,
        Policy = effective.Policy,
        HasOverride = true,
        Source = effective.Source,
        Os = agent.Agent.Os,
    });
});

app.MapDelete("/api/admin/agents/{agentId}/policy", async (
    string agentId,
    LabStore labStore,
    AgentPolicyService agentPolicies,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    await agentPolicies.DeleteAsync(agentId, cancellationToken);
    await labStore.AddAuditAsync(
        "teacher", "agent-policy-reset", $"{agent.Agent.MachineName}/{agentId}",
        "PC별 업데이트 옵션을 기본값으로 재설정", cancellationToken);
    return Results.NoContent();
});

// 교사가 변경을 확인한 뒤 현재 지문을 새 기준선으로 삼는다.
app.MapPost("/api/admin/agents/{agentId}/integrity/baseline", async (
    string agentId,
    LabStore labStore,
    AgentIntegrityService integrity,
    LiveEventBus liveEvents,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    var state = await integrity.AcknowledgeAsync(agentId, cancellationToken);
    if (state is null) return Results.NotFound(new { error = "무결성 기준선이 없습니다." });

    liveEvents.Signal();
    return Results.Ok(state);
});

// 설치된 업데이트 목록은 마지막으로 확인한 스냅샷을 돌려준다. 아직 확인한 적이 없으면
// 빈 목록과 null 확인 시각으로 응답해 화면이 "확인 안 됨"을 표시할 수 있게 한다.
app.MapGet("/api/admin/agents/{agentId}/installed-updates", async (
    string agentId,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    var snapshot = await labStore.GetInstalledUpdatesSnapshotAsync(agentId, cancellationToken);
    return Results.Ok(snapshot ?? new InstalledUpdatesSnapshot
    {
        AgentId = agent.Agent.AgentId,
        ScannedAt = null,
        Items = [],
    });
});

// 설치 목록 확인을 에이전트에 요청한다. 이미 확인 요청이 미확정 상태면 중복 발급하지 않는다.
app.MapPost("/api/admin/agents/{agentId}/installed-updates/scan", async (
    string agentId,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    if (!CommandCapabilities.Supports(agent.Agent, CommandType.ListInstalledUpdates))
    {
        return Results.Conflict(new
        {
            error = "이 에이전트는 설치 업데이트 목록 확인을 지원하지 않습니다. 에이전트 업데이트가 필요합니다.",
        });
    }

    if (await labStore.HasPendingCommandOfTypeAsync(
            agentId, CommandType.ListInstalledUpdates, cancellationToken))
    {
        return Results.Conflict(new { error = "이미 설치 내역을 확인하고 있습니다. 잠시 후 새로고침하세요." });
    }

    var command = NewCommand(agentId, CommandType.ListInstalledUpdates, "{}");
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "installed-updates-scan", agent.Agent.MachineName,
        "설치된 업데이트 목록 확인 요청", cancellationToken);
    return Results.Ok(command);
});

// 선택한 설치 업데이트의 제거를 지시한다. 목록에 없거나 제거 불가로 표시된 항목은 발급하지 않고,
// 에이전트도 실행 전에 현재 상태를 다시 검증한다.
app.MapPost("/api/admin/agents/{agentId}/installed-updates/remove", async (
    string agentId,
    RemoveInstalledUpdatesCommandPayload request,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    if (!CommandCapabilities.Supports(agent.Agent, CommandType.RemoveInstalledUpdates))
    {
        return Results.Conflict(new
        {
            error = "이 에이전트는 설치 업데이트 제거를 지원하지 않습니다. 에이전트 업데이트가 필요합니다.",
        });
    }

    var requested = request?.Items ?? [];
    if (requested.Count == 0)
        return Results.BadRequest(new { error = "제거할 업데이트를 선택하세요." });
    if (requested.Count > InstalledUpdateLimits.MaxRemovalItems)
    {
        return Results.BadRequest(new
        {
            error = $"한 번에 제거할 수 있는 업데이트가 {InstalledUpdateLimits.MaxRemovalItems}건을 초과합니다.",
        });
    }

    var snapshot = await labStore.GetInstalledUpdatesSnapshotAsync(agentId, cancellationToken);
    if (snapshot?.ScannedAt is null)
    {
        return Results.Conflict(new { error = "먼저 설치 내역을 확인한 뒤 제거할 업데이트를 선택하세요." });
    }

    var normalized = new List<RemoveInstalledUpdateItem>();
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var item in requested)
    {
        if (item is null || !TextGuard.IsSafeIdentifier(item.UpdateId))
            return Results.BadRequest(new { error = "잘못된 업데이트 ID가 포함되어 있습니다." });

        var key = item.UpdateId + "|" + (item.RevisionNumber ?? "");
        if (!seen.Add(key))
            return Results.BadRequest(new { error = "제거 대상에 중복된 업데이트가 있습니다." });

        var found = snapshot.Items.FirstOrDefault(candidate =>
            string.Equals(candidate.UpdateId, item.UpdateId, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(item.RevisionNumber) ||
             string.Equals(candidate.RevisionNumber, item.RevisionNumber, StringComparison.OrdinalIgnoreCase)));
        if (found is null)
        {
            return Results.BadRequest(new
            {
                error = $"현재 설치 목록에 없는 업데이트입니다: {TextGuard.Truncate(item.UpdateId, 64)}",
            });
        }
        if (!found.IsRemovable)
        {
            return Results.BadRequest(new
            {
                error = $"제거할 수 없는 업데이트가 포함되어 있습니다: {found.KbLabel}",
            });
        }

        normalized.Add(new RemoveInstalledUpdateItem
        {
            UpdateId = found.UpdateId,
            RevisionNumber = found.RevisionNumber,
            KbArticleIds = found.KbArticleIds,
        });
    }

    var payload = UpdateAgentJson.Serialize(new RemoveInstalledUpdatesCommandPayload
    {
        Items = normalized,
    });
    var labels = string.Join(", ", normalized.Select(item =>
        item.KbArticleIds.Count == 0 ? "KB-" : string.Join(", ", item.KbArticleIds.Select(kb => $"KB{kb}"))));
    var command = NewCommand(agentId, CommandType.RemoveInstalledUpdates, payload);
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "installed-updates-remove", agent.Agent.MachineName,
        TextGuard.Truncate($"설치 업데이트 제거 요청 {normalized.Count}건: {labels}", TextGuard.MaxAuditTextLength),
        cancellationToken);
    return Results.Ok(command);
});

// Windows 자체 업데이트 일시중지/재개. 우리 작업 일시중지와 달리 기기의 Windows Update 오퍼를 멈춘다.
// 실제 최대 일수는 에이전트가 읽은 숨은 상한(FlightSettingsMaxPauseDays)을 쓴다.
app.MapPost("/api/admin/agents/{agentId}/windows-update/pause", async (
    string agentId,
    PauseWindowsUpdateCommandPayload request,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    if (!CommandCapabilities.Supports(agent.Agent, CommandType.PauseWindowsUpdate))
    {
        return Results.Conflict(new
        {
            error = "이 에이전트는 Windows 업데이트 일시중지를 지원하지 않습니다. 에이전트 업데이트가 필요합니다.",
        });
    }

    var days = Math.Max(0, request?.Days ?? 0);
    var payload = UpdateAgentJson.Serialize(new PauseWindowsUpdateCommandPayload { Days = days });
    var command = NewCommand(agentId, CommandType.PauseWindowsUpdate, payload);
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "windows-update-pause", agent.Agent.MachineName,
        days <= 0
            ? "Windows 업데이트 일시중지 요청(OS별 숨은 최대 일수)"
            : $"Windows 업데이트 일시중지 요청({days}일)",
        cancellationToken);
    return Results.Ok(command);
});

app.MapPost("/api/admin/agents/{agentId}/windows-update/resume", async (
    string agentId,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    if (!CommandCapabilities.Supports(agent.Agent, CommandType.ResumeWindowsUpdate))
    {
        return Results.Conflict(new
        {
            error = "이 에이전트는 Windows 업데이트 일시중지 해제를 지원하지 않습니다. 에이전트 업데이트가 필요합니다.",
        });
    }

    var command = NewCommand(agentId, CommandType.ResumeWindowsUpdate, "{}");
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "windows-update-resume", agent.Agent.MachineName,
        "Windows 업데이트 일시중지 해제 요청", cancellationToken);
    return Results.Ok(command);
});

// Windows 부팅 자동 로그온. 암호는 이 응답/감사/명령 목록에 남기지 않고,
// DPAPI로 보호해 배달 직전에만 복호화한다. 에이전트는 LSA 비밀과 DPAPI 파일에만 저장한다.
app.MapPost("/api/admin/agents/{agentId}/auto-logon/configure", async (
    string agentId,
    ConfigureAutoLogonRequest request,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    if (!CommandCapabilities.Supports(agent.Agent, CommandType.ConfigureAutoLogon))
    {
        return Results.Conflict(new
        {
            error = "이 에이전트는 Windows 자동 로그온을 지원하지 않습니다. 에이전트 업데이트가 필요합니다.",
        });
    }

    var userName = (request?.UserName ?? "").Trim();
    var domain = (request?.Domain ?? "").Trim();
    var password = request?.Password ?? "";
    var skipIfConfigured = request?.SkipIfConfigured == true;
    if (userName.Length == 0 || userName.Length > 256)
    {
        return Results.BadRequest(new { error = "Windows 사용자 이름을 1~256자로 입력하세요." });
    }
    if (domain.Length > 256)
    {
        return Results.BadRequest(new { error = "도메인 이름이 너무 깁니다." });
    }
    if (password.Length > 256 ||
        password.IndexOfAny(['\0', '\r', '\n']) >= 0)
    {
        return Results.BadRequest(new { error = "Windows 암호를 1~256자로 입력하세요." });
    }
    var passwordError = AutoLogonRequestPolicy.GetPasswordError(
        password,
        skipIfConfigured,
        agent.Telemetry.AutoLogon,
        userName,
        domain,
        agent.Agent.MachineName);
    if (passwordError is not null)
    {
        return Results.BadRequest(new { error = passwordError });
    }
    if (password.Length == 0)
    {
        // "자동로그인 설정됨 암호요구 제외" 옵션: 마지막 체크인 기준으로 이미 구성됐고
        // 계정까지 같으면 새 명령을 보내지 않고 현재 구성을 그대로 유지한다.
        // 계정이 다르면 기존 암호를 재사용할 수 없으므로 위 정책에서 거부한다.
        var current = agent.Telemetry.AutoLogon!;
        await labStore.AddAuditAsync(
            "teacher", "auto-logon-skip", agent.Agent.MachineName,
            $"이미 설정된 Windows 자동 로그온 유지(암호 요구 제외): " +
            $"{current.Domain ?? agent.Agent.MachineName}\\{current.UserName}",
            cancellationToken);
        return Results.Ok(new
        {
            skipped = true,
            message = "이미 Windows 자동 로그온이 설정되어 있어 암호를 요구하지 않았습니다.",
        });
    }

    // 명령 자체에는 암호를 싣지 않고, DPAPI 보호 payload는 배달 전까지만 보관한다.
    var payload = UpdateAgentJson.Serialize(new AutoLogonCommandPayload
    {
        UserName = userName,
        Domain = domain.Length == 0 ? null : domain,
        Password = password,
    });
    var command = NewCommand(agentId, CommandType.ConfigureAutoLogon, "{}");
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "auto-logon-configure", agent.Agent.MachineName,
        $"Windows 자동 로그온 설정 요청: {(domain.Length == 0 ? agent.Agent.MachineName : domain)}\\{userName}",
        cancellationToken,
        supersedeTypes: [CommandType.ConfigureAutoLogon, CommandType.ClearAutoLogon],
        supersedeMessage: "새 Windows 자동 로그온 명령으로 대체됨",
        secretPayload: payload);

    return Results.Ok(command);
});

app.MapPost("/api/admin/agents/{agentId}/auto-logon/clear", async (
    string agentId,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 PC입니다." });

    if (!CommandCapabilities.Supports(agent.Agent, CommandType.ClearAutoLogon))
    {
        return Results.Conflict(new
        {
            error = "이 에이전트는 Windows 자동 로그온 해제를 지원하지 않습니다. 에이전트 업데이트가 필요합니다.",
        });
    }

    var command = NewCommand(agentId, CommandType.ClearAutoLogon, "{}");
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "auto-logon-clear", agent.Agent.MachineName,
        "Windows 자동 로그온 해제 요청",
        cancellationToken,
        supersedeTypes: [CommandType.ConfigureAutoLogon, CommandType.ClearAutoLogon],
        supersedeMessage: "새 Windows 자동 로그온 명령으로 대체됨");
    return Results.Ok(command);
});

app.MapGet("/api/admin/agents/{agentId}", async (
    string agentId,
    LabStore labStore,
    AgentIntegrityService integrity,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound();

    var state = await integrity.GetAsync(agentId, cancellationToken);
    return Results.Ok(agent with
    {
        Integrity = integrity.Evaluate(state, agent.Agent, UtcTimestamps.Now, agent.LastSeen),
    });
});

// 명령 이력 조회. `status`로 상태를 좁히고(`active`=대기+전달), 기간·건수 제한과 CSV 내보내기를 지원한다.
app.MapGet("/api/admin/agents/{agentId}/commands", async (
    string agentId,
    int? limit,
    string? status,
    string? from,
    string? to,
    string? format,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    if (!HistoryReportBuilder.TryParseStatuses(status, out var statuses, out var statusError))
    {
        return Results.BadRequest(new { error = statusError });
    }
    if (!JobReportBuilder.TryParseRange(from, to, out var fromUtc, out var toUtc, out var rangeError))
    {
        return Results.BadRequest(new { error = rangeError });
    }

    var csv = HistoryReportBuilder.IsCsv(format);
    var normalized = HistoryReportBuilder.NormalizeLimit(limit, csv);
    var query = new CommandQuery
    {
        AgentId = agentId,
        Limit = normalized,
        Statuses = statuses,
        FromUtc = fromUtc,
        ToUtc = toUtc,
    };
    var commands = await labStore.GetCommandsAsync(query, cancellationToken);

    if (csv)
    {
        var total = await labStore.CountCommandsAsync(query, cancellationToken);
        return Results.Text(
            HistoryReportBuilder.ToCommandsCsv(commands, total, status, fromUtc, toUtc, normalized),
            "text/csv; charset=utf-8");
    }
    return Results.Ok(commands);
});

// "왜 멈췄나"를 한 번에 보여주기 위해 체크인·작업·명령을 서버에서 함께 판정한다.
// 읽기 전용이며 어떤 상태도 바꾸지 않는다.
app.MapGet("/api/admin/agents/{agentId}/diagnosis", async (
    string agentId,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 에이전트입니다." });

    var job = await labStore.GetLatestJobForAgentAsync(agentId, cancellationToken);
    var commands = await labStore.GetCommandsAsync(agentId, 50, cancellationToken);
    var now = UtcClock.Now;
    var findings = StallDiagnosis.Analyze(agent, job, commands, now);
    return Results.Ok(new
    {
        agentId = agent.Agent.AgentId,
        machineName = agent.Agent.MachineName,
        online = agent.Online,
        lastSeen = agent.LastSeen,
        generatedAt = now,
        jobId = job?.Summary.JobId,
        jobState = job?.Summary.State,
        jobStateLabel = job?.Summary.StateLabel,
        findings,
    });
});

app.MapPost("/api/admin/agents/{agentId}/commands/{commandId}/cancel", async (
    string agentId,
    string commandId,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "에이전트를 찾을 수 없습니다." });

    var cancelled = await labStore.CancelPendingCommandAsync(
        agentId, commandId, "교사가 대기 명령을 취소했습니다.", cancellationToken);
    if (!cancelled)
    {
        return Results.Conflict(new { error = "이미 완료·만료됐거나 대기 중이 아닌 명령입니다." });
    }

    await labStore.AddAuditAsync(
        "teacher", "command-cancel", agent.Agent.MachineName, commandId, cancellationToken);
    return Results.Ok(new { cancelled = true });
});

app.MapPost("/api/admin/agents/{agentId}/commands", async (
    string agentId,
    CommandRequest request,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "에이전트를 찾을 수 없습니다." });

    // 새 명령 타입을 모르는 구버전 에이전트에 보내면 체크인 응답 전체 역직렬화가
    // 실패해 원격 관리가 멈춘다. 에이전트가 보고한 지원 목록으로 먼저 거른다.
    if (!CommandCapabilities.Supports(agent.Agent, request.Type))
    {
        return Results.Conflict(new
        {
            error = "이 에이전트는 해당 명령을 지원하지 않습니다. 에이전트 업데이트가 필요합니다.",
        });
    }

    // 자동 로그온 암호가 일반 명령 테이블/목록에 평문으로 저장되지 않게 전용 API만 허용한다.
    if (request.Type == CommandType.ConfigureAutoLogon)
    {
        return Results.BadRequest(new
        {
            error = "Windows 자동 로그온 설정은 /auto-logon/configure API를 사용하세요.",
        });
    }

    // 작업 시작/에이전트 업데이트/설치 제거는 전용 API의 검증(범위·해시·스냅샷 확인)을 거친 것만 허용한다.
    if (request.Type is CommandType.StartJob or CommandType.UpdateAgent or CommandType.RemoveInstalledUpdates)
    {
        return Results.BadRequest(new
        {
            error = "작업 시작/에이전트 업데이트/설치 제거는 전용 API를 사용하세요.",
        });
    }

    var payloadJson = request.Payload is { } payload
        ? payload.GetRawText()
        : "{}";
    if (payloadJson.Length > 64 * 1024)
    {
        return Results.BadRequest(new { error = "명령 payload가 너무 큽니다." });
    }

    if (await labStore.CountPendingCommandsAsync(agentId, cancellationToken) >= 500)
    {
        return Results.Conflict(new { error = "대기 중인 명령이 너무 많습니다. 에이전트 체크인을 확인하세요." });
    }

    // 일반 명령 API로 예약 전원을 보내도 전용 API와 같은 desired-state 규칙을 적용한다.
    var supersedeTypes = request.Type is CommandType.ApplyPowerSchedule or CommandType.ClearPowerSchedule
        ? new CommandType[] { CommandType.ApplyPowerSchedule, CommandType.ClearPowerSchedule }
        : null;
    var command = NewCommand(agentId, request.Type, payloadJson);
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher",
        "command",
        $"{agent.Agent.MachineName}/{agentId}",
        $"{request.Type} 명령 발급",
        cancellationToken,
        supersedeTypes: supersedeTypes);

    return Results.Ok(command);
});

app.MapPost("/api/admin/agents/{agentId}/wake", async (
    string agentId,
    LabStore labStore,
    WakeOnLanService wol,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "에이전트를 찾을 수 없습니다." });

    var results = await wol.WakeAsync(
        agent.Agent.MacAddresses,
        agent.Agent.IpAddress,
        cancellationToken);

    await labStore.AddAuditAsync(
        "teacher",
        "wake",
        agent.Agent.MachineName,
        results.Count == 0
            ? "MAC 주소 없음"
            : string.Join(", ", results.Select(r => $"{r.MacAddress}:{(r.Sent ? "전송" : "실패")}")),
        cancellationToken);

    return Results.Ok(new WakeResponse { Results = results });
});

// 예약 전원은 기존 체크인 명령 채널로 배포한다. 새 수신 포트나 별도 서비스는 사용하지 않는다.
app.MapPost("/api/admin/agents/{agentId}/power-schedule", async (
    string agentId,
    PowerScheduleRequest request,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "에이전트를 찾을 수 없습니다." });
    if (!CommandCapabilities.Supports(agent.Agent, CommandType.ApplyPowerSchedule))
    {
        return Results.Conflict(new
        {
            error = "이 에이전트는 예약 전원을 지원하지 않습니다. 에이전트 업데이트가 필요합니다.",
        });
    }

    var rules = PowerScheduleRules.Validate(request.Rules, out var error);
    if (rules.Count == 0) return Results.BadRequest(new { error });

    var payload = UpdateAgentJson.Serialize(new PowerSchedulePayload
    {
        Overwrite = request.Overwrite,
        Rules = rules,
    });
    // 같은 PC의 이전 Apply/Clear가 아직 전달되지 않았다면 새 명령으로 대체한다.
    var command = NewCommand(agentId, CommandType.ApplyPowerSchedule, payload);
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "power-schedule", agent.Agent.MachineName,
        $"예약 전원 규칙 {rules.Count}건 배포",
        cancellationToken,
        supersedeTypes: [CommandType.ApplyPowerSchedule, CommandType.ClearPowerSchedule]);
    return Results.Ok(command);
});

app.MapPost("/api/admin/agents/{agentId}/power-schedule/clear", async (
    string agentId,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "에이전트를 찾을 수 없습니다." });
    if (!CommandCapabilities.Supports(agent.Agent, CommandType.ClearPowerSchedule))
    {
        return Results.Conflict(new
        {
            error = "이 에이전트는 예약 전원을 지원하지 않습니다. 에이전트 업데이트가 필요합니다.",
        });
    }

    var command = NewCommand(agentId, CommandType.ClearPowerSchedule, "{}");
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "power-schedule", agent.Agent.MachineName, "예약 전원 규칙 삭제",
        cancellationToken,
        supersedeTypes: [CommandType.ApplyPowerSchedule, CommandType.ClearPowerSchedule]);
    return Results.Ok(command);
});

app.MapGet("/api/admin/power/profiles", () =>
{
    return Results.Ok(LabProfiles.Profiles.Keys.OrderBy(name => name, StringComparer.Ordinal)
        .Select(name => new
        {
            Name = name,
            RuleCount = LabProfiles.Profiles[name].Count,
            SupportedRuleCount = LabProfiles.Profiles[name].Count(rule => PowerScheduleRules.IsAllowedMode(rule.Mode)),
        }));
});

app.MapPost("/api/admin/power/profiles/apply", async (
    PowerProfileRequest request,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var profile = LabProfiles.Get((request.Profile ?? "").Trim());
    if (profile is null) return Results.BadRequest(new { error = "알 수 없는 교실 프리셋입니다." });

    // 사용자 세션이 필요한 alarm/lock 규칙은 제외하고 서비스에서 안전한 동작만 배포한다.
    var supported = profile.Where(rule => PowerScheduleRules.IsAllowedMode(rule.Mode)).ToList();
    var rules = PowerScheduleRules.Validate(supported.Select(ToSharedPowerRule), out var error);
    if (rules.Count == 0) return Results.BadRequest(new { error });

    var agents = await labStore.GetAgentsAsync(cancellationToken);
    var requestedIds = request.AgentIds ?? [];
    var targets = requestedIds.Count > 0
        ? agents.Where(agent => requestedIds.Contains(agent.Agent.AgentId, StringComparer.OrdinalIgnoreCase)).ToList()
        : agents.ToList();
    if (targets.Count == 0) return Results.NotFound(new { error = "대상 에이전트를 찾을 수 없습니다." });

    // 새 명령 타입을 모르는 구버전 에이전트는 건너뛰고 응답에 명시한다.
    var unsupported = targets
        .Where(agent => !CommandCapabilities.Supports(agent.Agent, CommandType.ApplyPowerSchedule))
        .ToList();
    targets = targets
        .Where(agent => CommandCapabilities.Supports(agent.Agent, CommandType.ApplyPowerSchedule))
        .ToList();
    if (targets.Count == 0)
    {
        return Results.Conflict(new
        {
            error = "선택한 에이전트가 예약 전원을 지원하지 않습니다. 에이전트 업데이트가 필요합니다.",
            unsupported = unsupported.Count,
        });
    }

    var payload = UpdateAgentJson.Serialize(new PowerSchedulePayload
    {
        Overwrite = request.Overwrite,
        Rules = rules,
    });

    var issued = 0;
    var failed = 0;
    foreach (var target in targets)
    {
        try
        {
            var command = NewCommand(target.Agent.AgentId, CommandType.ApplyPowerSchedule, payload);
            await labStore.AddCommandWithAuditAsync(
                command,
                "teacher", "power-profile", target.Agent.MachineName,
                $"{request.Profile} 프리셋 적용 (규칙 {rules.Count}건)",
                cancellationToken,
                supersedeTypes: [CommandType.ApplyPowerSchedule, CommandType.ClearPowerSchedule]);
            issued++;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            failed++;
        }
    }

    return Results.Ok(new
    {
        Issued = issued,
        Failed = failed,
        Rules = rules.Count,
        Skipped = profile.Count - supported.Count,
        Unsupported = unsupported.Count,
        UnsupportedAgents = unsupported.Select(agent => agent.Agent.AgentId).ToList(),
    });
});

app.MapPost("/api/admin/power/wake-roster", async (
    RosterWakeRequest request,
    LabStore labStore,
    WakeOnLanService wol,
    CancellationToken cancellationToken) =>
{
    var csv = request.Csv ?? "";
    if (csv.Length > LabRosterParser.MaxCsvLength)
        return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
    var devices = LabRosterParser.Parse(csv);
    if (devices.Count == 0) return Results.BadRequest(new { error = "명단에서 유효한 행을 찾을 수 없습니다." });
    if (devices.Count > LabRosterParser.MaxRows)
        return Results.BadRequest(new { error = $"명단은 최대 {LabRosterParser.MaxRows}대까지 처리할 수 있습니다." });

    var results = new List<WakeResult>();
    using var rosterDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    rosterDeadline.CancelAfter(TimeSpan.FromSeconds(60));
    try
    {
        foreach (var device in devices.Where(device =>
                     !string.IsNullOrWhiteSpace(device.Mac) && !string.IsNullOrWhiteSpace(device.Ip)))
        {
            if (rosterDeadline.IsCancellationRequested) break;
            var sent = await wol.WakeAsync([device.Mac], device.Ip, cancellationToken, rosterDeadline.Token);
            results.AddRange(sent);
        }
    }
    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
        // 명단 전체 제한 시간 초과. 지금까지 보낸 결과로 응답한다.
    }

    await labStore.AddAuditAsync(
        "teacher", "wake-roster", $"{devices.Count}대",
        $"명단 WOL 전송 {results.Count(result => result.Sent)}건 / 실패 {results.Count(result => !result.Sent)}건",
        cancellationToken);
    return Results.Ok(new WakeResponse { Results = results });
});

app.MapPost("/api/admin/agents/{agentId}/reboot", async (
    string agentId,
    RebootRequest request,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "에이전트를 찾을 수 없습니다." });

    var delaySeconds = RebootDelay.Normalize(request.DelaySeconds);
    var payload = UpdateAgentJson.Serialize(new RebootCommandPayload
    {
        DelaySeconds = delaySeconds,
        Reason = TextGuard.Truncate(request.Reason, TextGuard.MaxAuditTextLength),
    });

    var command = NewCommand(agentId, CommandType.Reboot, payload);
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "reboot", agent.Agent.MachineName,
        $"{delaySeconds}초 후 재부팅 명령", cancellationToken);

    return Results.Ok(command);
});

app.MapPost("/api/admin/agents/{agentId}/shutdown", async (
    string agentId,
    ShutdownRequest request,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "에이전트를 찾을 수 없습니다." });

    var delaySeconds = RebootDelay.Normalize(request.DelaySeconds);
    var payload = UpdateAgentJson.Serialize(new ShutdownCommandPayload
    {
        DelaySeconds = delaySeconds,
        Reason = TextGuard.Truncate(request.Reason, TextGuard.MaxAuditTextLength),
    });

    var command = NewCommand(agentId, CommandType.Shutdown, payload);
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "shutdown", agent.Agent.MachineName,
        $"{delaySeconds}초 후 종료 명령", cancellationToken);

    return Results.Ok(command);
});

app.MapPost("/api/admin/agents/{agentId}/unlock", async (
    string agentId,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "에이전트를 찾을 수 없습니다." });

    var command = NewCommand(agentId, CommandType.UnlockInput, "{}");
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "unlock", agent.Agent.MachineName, "입력 잠금 해제", cancellationToken);

    return Results.Ok(command);
});

app.MapPost("/api/admin/agents/{agentId}/restart-service", async (
    string agentId,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "에이전트를 찾을 수 없습니다." });

    var command = NewCommand(agentId, CommandType.RestartAgentService, "{}");
    await labStore.AddCommandWithAuditAsync(
        command,
        "teacher", "restart-service", agent.Agent.MachineName,
        "에이전트 서비스 재시작", cancellationToken);

    return Results.Ok(command);
});

// 에이전트가 수집한 진단 ZIP을 받아 디스크에 보관한다. 인증이 없는 랩 LAN 전제는
// 다른 /api/agents/* 경로와 같다. 파일 이름은 서버가 만든다(경로 주입 차단).
const int maxDiagnosticsBytes = 32 * 1024 * 1024;
app.MapPost("/api/agents/diagnostics", async (
    HttpRequest http,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var agentIdRaw = http.Headers["X-Agent-Id"].ToString();
    if (string.IsNullOrWhiteSpace(agentIdRaw))
        return Results.BadRequest(new { error = "에이전트 ID가 없습니다." });

    var agentId = AgentIdGuard.Canonical(agentIdRaw);
    if (!IsSafeAgentIdSegment(agentId)) return Results.BadRequest(new { error = "에이전트 ID 형식이 올바르지 않습니다." });
    var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
    if (agent is null) return Results.NotFound(new { error = "등록되지 않은 에이전트입니다." });

    // 전역 Kestrel 상한(4MB)은 체크인용이다. 진단 ZIP만 이 요청에 한해 더 허용한다.
    if (http.HttpContext.Features
            .Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()
        is { IsReadOnly: false } sizeFeature)
    {
        sizeFeature.MaxRequestBodySize = maxDiagnosticsBytes;
    }
    if (http.ContentLength > maxDiagnosticsBytes) return Results.StatusCode(413);

    using var buffer = new MemoryStream();
    var chunk = new byte[81920];
    int read;
    while ((read = await http.Body.ReadAsync(chunk, cancellationToken)) > 0)
    {
        if (buffer.Length + read > maxDiagnosticsBytes) return Results.StatusCode(413);
        buffer.Write(chunk, 0, read);
    }
    if (buffer.Length == 0) return Results.BadRequest(new { error = "진단 자료가 비어 있습니다." });

    var agentDirectory = Path.Combine(dataDirectory, "diagnostics", agentId);
    Directory.CreateDirectory(agentDirectory);
    var fileName = $"diag-{UtcTimestamps.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}.zip";
    await File.WriteAllBytesAsync(
        Path.Combine(agentDirectory, fileName), buffer.ToArray(), cancellationToken);

    // 오래된 진단 파일은 PC별 최신 10개만 남긴다(디스크 무한 증가 방지).
    foreach (var old in new DirectoryInfo(agentDirectory)
                 .EnumerateFiles("diag-*.zip")
                 .OrderByDescending(file => file.LastWriteTimeUtc)
                 .Skip(10))
    {
        try { old.Delete(); }
        catch { /* 사용 중인 파일은 다음 업로드에서 다시 시도한다. */ }
    }

    await labStore.AddAuditAsync(
        "agent", "diagnostics-upload", agent.Agent.MachineName,
        $"{fileName} ({buffer.Length / 1024}KB)", cancellationToken);

    return Results.Ok(new { fileName });
});

app.MapGet("/api/admin/agents/{agentId}/diagnostics", (string agentId) =>
{
    var canonicalAgentId = AgentIdGuard.Canonical(agentId);
    if (!IsSafeAgentIdSegment(canonicalAgentId)) return Results.BadRequest();
    var agentDirectory = Path.Combine(dataDirectory, "diagnostics", canonicalAgentId);
    if (!Directory.Exists(agentDirectory)) return Results.Ok(Array.Empty<object>());

    var files = new DirectoryInfo(agentDirectory)
        .EnumerateFiles("diag-*.zip")
        .OrderByDescending(file => file.LastWriteTimeUtc)
        .Select(file => new
        {
            fileName = file.Name,
            sizeBytes = file.Length,
            updatedAt = file.LastWriteTimeUtc,
        })
        .ToList();
    return Results.Ok(files);
});

// 경로 조각으로 쓰기 전에 에이전트 ID를 제한한다. Canonical은 정규화만 하므로
// '..\..' 같은 값이 진단 폴더 밖을 가리키지 못하게 문자 집합을 검증한다.
static bool IsSafeAgentIdSegment(string agentId) =>
    agentId.Length is > 0 and <= 64 &&
    agentId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

static bool IsDiagnosticFileName(string value) =>
    System.Text.RegularExpressions.Regex.IsMatch(
        value, @"^diag-\d{8}-\d{6}-[0-9a-f]{8}\.zip$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

app.MapGet("/api/admin/agents/{agentId}/diagnostics/{fileName}", (
    string agentId, string fileName) =>
{
    // 서버가 만든 이름 형식만 허용해 경로 이탈을 막는다.
    if (!IsDiagnosticFileName(fileName)) return Results.BadRequest();

    var canonicalAgentId = AgentIdGuard.Canonical(agentId);
    if (!IsSafeAgentIdSegment(canonicalAgentId)) return Results.BadRequest();
    var path = Path.Combine(dataDirectory, "diagnostics", canonicalAgentId, fileName);
    if (!File.Exists(path)) return Results.NotFound();

    return Results.File(
        File.ReadAllBytes(path), "application/zip", fileName);
});

// 진단 ZIP을 내려받지 않고 서버에서 바로 요약·최근 로그를 확인한다.
// 압축을 풀지 않고 메모리에서만 읽으며 항목 수·용량 상한은 DiagnosticsPreview가 강제한다.
app.MapGet("/api/admin/agents/{agentId}/diagnostics/{fileName}/preview", (
    string agentId, string fileName) =>
{
    if (!IsDiagnosticFileName(fileName))
        return Results.BadRequest(new { error = "진단 파일 이름이 올바르지 않습니다." });

    var canonicalAgentId = AgentIdGuard.Canonical(agentId);
    if (!IsSafeAgentIdSegment(canonicalAgentId))
        return Results.BadRequest(new { error = "에이전트 ID 형식이 올바르지 않습니다." });

    var path = Path.Combine(dataDirectory, "diagnostics", canonicalAgentId, fileName);
    var file = new FileInfo(path);
    if (!file.Exists) return Results.NotFound(new { error = "진단 파일을 찾을 수 없습니다." });

    var updatedAt = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
    if (!DiagnosticsPreview.TryRead(path, fileName, updatedAt, out var preview, out var error))
        return Results.UnprocessableEntity(new { error });

    return Results.Ok(preview);
});

// 브라우저 앱 모드에서는 window.open이 차단되므로, 교사 PC의 상주 트레이를 거쳐
// 모니터 전용 런처(--monitor)로 별도 앱 창을 연다. 트레이가 없으면 409로 알려준다.
app.MapPost("/api/admin/monitor/open", async (
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    string? answer;
    try
    {
        using var pipe = new NamedPipeClientStream(
            ".",
            UpdateAgentConstants.LabManagerTrayPipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
        await pipe.ConnectAsync(3000, cancellationToken);
        var requestBytes = Encoding.UTF8.GetBytes(UpdateAgentConstants.MonitorOpenCommand + "\n");
        await pipe.WriteAsync(requestBytes, cancellationToken);
        await pipe.FlushAsync(cancellationToken);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var buffer = new byte[1];
        var responseBytes = new List<byte>(16);
        while (responseBytes.Count < 64)
        {
            var read = await pipe.ReadAsync(buffer.AsMemory(), timeout.Token);
            if (read == 0 || buffer[0] == (byte)'\n') break;
            responseBytes.Add(buffer[0]);
        }
        answer = Encoding.UTF8.GetString(responseBytes.ToArray()).Trim();
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (Exception)
    {
        return Results.Conflict(new
        {
            error = "모니터 창을 열 수 없습니다. 교사 PC의 트레이 아이콘이 실행 중인지 확인하세요.",
        });
    }

    if (!string.Equals(answer, UpdateAgentConstants.MonitorOpenOk, StringComparison.Ordinal))
    {
        return Results.Conflict(new
        {
            error = "모니터 창을 열지 못했습니다. 교사 PC의 트레이와 브라우저 설치를 확인하세요.",
        });
    }

    await labStore.AddAuditAsync(
        "teacher", "monitor-open", "LabManager", "작업 현황 모니터 창 열기", cancellationToken);
    return Results.Ok(new { opened = true });
});

// 서버에서 최신 에이전트 설치 파일을 골라 선택한 PC에 원격 업데이트 명령을 발급한다.
// 구버전 에이전트(지원 목록 없음)는 명령을 받을 수 없어 건너뜀으로 응답한다.
app.MapPost("/api/admin/agents/update", async (
    AgentUpdateRequest request,
    LabStore labStore,
    UpdateCheckService updateCheck,
    CancellationToken cancellationToken) =>
{
    var agentIds = (request?.AgentIds ?? [])
        .Where(id => !string.IsNullOrWhiteSpace(id))
        .Select(id => id.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
    if (agentIds.Count == 0)
    {
        return Results.BadRequest(new { error = "업데이트할 PC를 한 대 이상 선택하세요." });
    }

    if (agentIds.Count > 500)
    {
        return Results.BadRequest(new { error = "한 번에 최대 500대까지 업데이트할 수 있습니다." });
    }

    var info = await updateCheck.GetAsync(UpdateProduct.Agent, force: true, cancellationToken);
    if (!info.CheckSucceeded)
    {
        return Results.BadRequest(new { error = $"최신 릴리스를 확인할 수 없습니다: {info.Error}" });
    }

    if (string.IsNullOrWhiteSpace(info.AssetUrl) ||
        string.IsNullOrWhiteSpace(info.AssetName) ||
        !info.AssetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
        !info.AssetName.Contains("Setup", StringComparison.OrdinalIgnoreCase))
    {
        return Results.Conflict(new { error = "릴리스에 에이전트 Setup 설치 파일이 없습니다." });
    }

    // 에이전트가 설치 전에 검증하는 계약과 서버 발급 조건을 맞춘다.
    // 주소 구간 수와 태그 구간까지 에이전트와 동일하게 확인해 거부될 명령을 미리 막는다.
    var normalizedLatest = VersionGuard.Normalize(info.LatestVersion);
    var assetSegments = Uri.TryCreate(info.AssetUrl, UriKind.Absolute, out var assetUri) && assetUri is not null
        ? assetUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
        : [];
    var expectedAssetName = $"UpdateAgent.Agent-Setup-{normalizedLatest}-x64.exe";
    if (assetUri is null ||
        !string.Equals(assetUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(assetUri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
        assetSegments.Length != 6 ||
        !string.Equals(assetSegments[0], UpdateAgentConstants.GitHubOwner, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(assetSegments[1], UpdateAgentConstants.GitHubRepositoryName, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(assetSegments[2], "releases", StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(assetSegments[3], "download", StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(assetSegments[4], $"v{normalizedLatest}", StringComparison.Ordinal) ||
        !string.Equals(assetSegments[5], expectedAssetName, StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(info.AssetName, expectedAssetName, StringComparison.OrdinalIgnoreCase) ||
        info.AssetSizeBytes is null or <= 0 or > 512L * 1024 * 1024 ||
        string.IsNullOrWhiteSpace(info.AssetDigest))
    {
        return Results.Conflict(new { error = "릴리스 자산이 원격 업데이트 조건을 만족하지 않습니다." });
    }

    var requireUserConfirmation = request?.RequireUserConfirmation ?? true;
    var payload = UpdateAgentJson.Serialize(new AgentUpdateCommandPayload
    {
        Version = info.LatestVersion,
        DownloadUrl = info.AssetUrl,
        Sha256 = info.AssetDigest,
        SizeBytes = info.AssetSizeBytes,
        RequireUserConfirmation = requireUserConfirmation,
    });

    var results = new List<AgentUpdateResult>();
    foreach (var agentId in agentIds)
    {
        try
        {
        var agent = await labStore.GetAgentAsync(agentId, cancellationToken);
        if (agent is null)
        {
            results.Add(new AgentUpdateResult
            {
                AgentId = agentId,
                Status = "skipped",
                Message = "등록되지 않은 PC입니다.",
            });
            continue;
        }

        var canonicalId = agent.Agent.AgentId;
        if (!CommandCapabilities.Supports(agent.Agent, CommandType.UpdateAgent))
        {
            results.Add(new AgentUpdateResult
            {
                AgentId = canonicalId,
                MachineName = agent.Agent.MachineName,
                Status = "skipped",
                Message = "이 에이전트는 원격 업데이트를 지원하지 않습니다. 설치 파일로 직접 업데이트하세요.",
            });
            continue;
        }

        if (await labStore.CountPendingCommandsAsync(canonicalId, cancellationToken) >= 500)
        {
            results.Add(new AgentUpdateResult
            {
                AgentId = canonicalId,
                MachineName = agent.Agent.MachineName,
                Status = "skipped",
                Message = "대기 중인 명령이 너무 많습니다. 에이전트 체크인을 확인하세요.",
            });
            continue;
        }

        if (!VersionGuard.IsNewer(info.LatestVersion, agent.Agent.AgentVersion))
        {
            results.Add(new AgentUpdateResult
            {
                AgentId = canonicalId,
                MachineName = agent.Agent.MachineName,
                Status = "skipped",
                Message = $"이미 최신 버전입니다 ({agent.Agent.AgentVersion}).",
            });
            continue;
        }

        var command = NewCommand(canonicalId, CommandType.UpdateAgent, payload);
        await labStore.AddCommandWithAuditAsync(
            command,
            "teacher", "agent-update", agent.Agent.MachineName,
            $"에이전트 업데이트 명령 발급 ({info.LatestVersion})" +
                (requireUserConfirmation ? " · 사용자 확인 후 설치" : " · 사용자 확인 없음"),
            cancellationToken,
            supersedeTypes: [CommandType.UpdateAgent],
            supersedeMessage: "새 에이전트 업데이트 명령으로 대체됨");
        results.Add(new AgentUpdateResult
        {
            AgentId = canonicalId,
            MachineName = agent.Agent.MachineName,
            Status = "queued",
            Message = requireUserConfirmation
                ? $"다음 체크인 때 다운로드하고 PC 사용자의 확인 후 {info.LatestVersion}을(를) 설치합니다."
                : $"다음 체크인 때 {info.LatestVersion} 설치를 시작합니다.",
            CommandId = command.CommandId,
        });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            results.Add(new AgentUpdateResult
            {
                AgentId = agentId,
                Status = "skipped",
                Message = TextGuard.Truncate(ex.Message, TextGuard.MaxAuditTextLength),
            });
        }
    }

    return Results.Ok(new AgentUpdateResponse
    {
        LatestVersion = info.LatestVersion,
        AssetName = info.AssetName,
        Results = results,
    });
});

// ---------------- 작업 ----------------

app.MapGet("/api/admin/jobs", async (
    int? limit,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var jobs = await labStore.GetJobsAsync(Math.Clamp(limit ?? 100, 1, 500), cancellationToken);
    return Results.Ok(jobs.Select(j => new
    {
        j.Summary,
        j.MachineName,
    }));
});

app.MapGet("/api/admin/jobs/{jobId}", async (
    string jobId,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var job = await labStore.GetJobAsync(jobId, cancellationToken);
    if (job is null) return Results.NotFound(new { error = "작업을 찾을 수 없습니다." });

    var checklist = await labStore.GetChecklistAsync(jobId, cancellationToken);
    var timeline = await labStore.GetTransitionsAsync(jobId, cancellationToken: cancellationToken);
    return Results.Ok(new
    {
        job.Summary,
        job.Detail,
        job.MachineName,
        job.CorrelationId,
        Timeline = timeline,
        Maestro = checklist,
        BeforeStartMessages = checklist?.BeforeStartMessages ?? [],
        AfterCompleteMessages = checklist?.AfterCompleteMessages ?? [],
    });
});

app.MapPost("/api/admin/jobs/start", async (
    StartJobsRequest request,
    JobStartService jobStarts,
    CancellationToken cancellationToken) =>
{
    var result = await jobStarts.StartAsync(request, cancellationToken);
    if (result.StatusCode != StatusCodes.Status200OK)
    {
        return Results.BadRequest(new
        {
            error = result.Errors.FirstOrDefault(),
            errors = result.Errors,
        });
    }

    return Results.Ok(result.Response);
});

// 교사용 작업 리포트. 민감값 원문은 포함하지 않고, 잘린 목록은 truncated/omittedCount로 밝힌다.
app.MapGet("/api/admin/reports/jobs", async (
    string? from,
    string? to,
    int? limit,
    string? format,
    LabStore labStore,
    JsonLineLogWriter observability,
    CancellationToken cancellationToken) =>
{
    if (!JobReportBuilder.TryParseRange(from, to, out var fromUtc, out var toUtc, out var rangeError))
    {
        return Results.BadRequest(new { error = rangeError });
    }

    var normalizedLimit = JobReportBuilder.NormalizeLimit(limit);
    var (totalCount, rows, transitions) = await labStore.GetJobReportAsync(
        fromUtc, toUtc, normalizedLimit, cancellationToken);
    var report = JobReportBuilder.Build(
        rows, totalCount, transitions, normalizedLimit, fromUtc, toUtc);
    observability.Write(new ObservabilityEvent(
        UtcTimestamps.Now, "Information", "job-report", null, null, null));

    if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
    {
        return Results.Text(JobReportBuilder.ToCsv(report), "text/csv; charset=utf-8");
    }
    return Results.Ok(report);
});

app.MapPost("/api/admin/jobs/{jobId}/pause", async (
    string jobId, LabStore labStore, LiveEventBus liveEvents,
    JsonLineLogWriter observability, CancellationToken cancellationToken) =>
    await SendJobCommandAsync(jobId, CommandType.PauseJob, "{}", "pause", labStore, liveEvents, observability, cancellationToken));

app.MapPost("/api/admin/jobs/{jobId}/resume", async (
    string jobId, LabStore labStore, LiveEventBus liveEvents,
    JsonLineLogWriter observability, CancellationToken cancellationToken) =>
    await SendJobCommandAsync(jobId, CommandType.ResumeJob, "{}", "resume", labStore, liveEvents, observability, cancellationToken));

app.MapPost("/api/admin/jobs/{jobId}/cancel", async (
    string jobId, LabStore labStore, LiveEventBus liveEvents,
    JsonLineLogWriter observability, CancellationToken cancellationToken) =>
    await SendJobCommandAsync(jobId, CommandType.CancelJob, "{}", "cancel", labStore, liveEvents, observability, cancellationToken));

// 개별 수동 업데이트 강제 중단: 예약 재부팅·남은 업데이트·오버레이 잠금을 즉시 해제한다.
app.MapPost("/api/admin/jobs/{jobId}/force-stop", async (
    string jobId, LabStore labStore, LiveEventBus liveEvents,
    JsonLineLogWriter observability, CancellationToken cancellationToken) =>
    await SendJobCommandAsync(
        jobId,
        CommandType.CancelJob,
        UpdateAgentJson.Serialize(new CancelJobCommandPayload { Force = true }),
        "force-stop",
        labStore,
        liveEvents,
        observability,
        cancellationToken));

// ---------------- Maestro 수동 확인 ----------------

app.MapGet("/api/admin/jobs/{jobId}/maestro", async (
    string jobId, LabStore labStore, CancellationToken cancellationToken) =>
{
    var checklist = await labStore.GetChecklistAsync(jobId, cancellationToken);
    return checklist is null
        ? Results.NotFound(new { error = "Maestro 확인 정보가 없습니다." })
        : Results.Ok(checklist);
});

app.MapPost("/api/admin/jobs/{jobId}/maestro/protection-suspended", async (
    string jobId,
    LabStore labStore,
    LiveEventBus liveEvents,
    CancellationToken cancellationToken) =>
{
    var checklist = await labStore.GetChecklistAsync(jobId, cancellationToken);
    if (checklist is null) return Results.NotFound(new { error = "작업을 찾을 수 없습니다." });

    var updated = checklist with
    {
        ProtectionSuspendedConfirmed = true,
        ProtectionSuspendedConfirmedAt = DateTimeOffset.UtcNow,
        ConfirmedBy = "teacher",
    };
    await labStore.SaveChecklistAsync(updated, cancellationToken);
    await labStore.AddAuditAsync(
        "teacher", "maestro-protection-off", jobId,
        "Maestro 복원 보호 해제 확인", cancellationToken);

    liveEvents.Signal();
    return Results.Ok(updated);
});

app.MapPost("/api/admin/jobs/{jobId}/maestro/restored", async (
    string jobId,
    MaestroRestoreRequest request,
    LabStore labStore,
    LiveEventBus liveEvents,
    CancellationToken cancellationToken) =>
{
    var checklist = await labStore.GetChecklistAsync(jobId, cancellationToken);
    if (checklist is null) return Results.NotFound(new { error = "작업을 찾을 수 없습니다." });

    var updated = checklist with
    {
        StateSavedConfirmed = request.StateSaved,
        ProtectionRestoredConfirmed = request.ProtectionRestored,
        ProtectionRestoredConfirmedAt = DateTimeOffset.UtcNow,
    };
    await labStore.SaveChecklistAsync(updated, cancellationToken);
    await labStore.AddAuditAsync(
        "teacher", "maestro-restored", jobId,
        $"현재 상태 저장={request.StateSaved}, 보호 재활성화={request.ProtectionRestored}",
        cancellationToken);

    liveEvents.Signal();
    return Results.Ok(updated);
});

// ---------------- 정책/감사 ----------------

app.MapGet("/api/admin/policy", async (
    AgentPolicyService agentPolicies,
    CancellationToken cancellationToken) =>
    Results.Ok(await agentPolicies.GetDefaultAsync(cancellationToken)));

app.MapPut("/api/admin/policy", async (
    UpdatePolicy policy,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    // 잘못된 롤아웃 값을 저장하면 이후 모든 작업 시작이 fail-closed로 거부되므로 먼저 검증한다.
    if (!RolloutConfiguration.TryCreate(policy, out _, out var rolloutErrors))
    {
        return Results.BadRequest(new
        {
            error = rolloutErrors.FirstOrDefault(),
            errors = rolloutErrors,
        });
    }

    // 빈 범위를 기본 정책으로 저장하면 이후 저장 정책 시작이 모두 거부되므로 저장 시점에 막는다.
    if (!policy.HasAnyUpdateCategory)
    {
        return Results.BadRequest(new { error = "업데이트 범위를 하나 이상 선택하세요." });
    }

    var stored = policy;
    await labStore.SetSettingAsync(
        AgentPolicyService.DefaultSettingKey, UpdateAgentJson.Serialize(stored), cancellationToken);
    await labStore.AddAuditAsync(
        "teacher", "policy", "default", "기본 업데이트 정책 변경", cancellationToken);
    return Results.Ok(stored);
});

// 감사 로그: 기간(from/to)·행위자(actor)·동작(action)·대상(target) 필터와 CSV 내보내기.
// 알 수 없는 기간은 조용히 무시하지 않고 400으로 거부한다.
app.MapGet("/api/admin/audit", async (
    int? limit,
    string? actor,
    string? action,
    string? target,
    string? from,
    string? to,
    string? format,
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    if (!JobReportBuilder.TryParseRange(from, to, out var fromUtc, out var toUtc, out var rangeError))
    {
        return Results.BadRequest(new { error = rangeError });
    }

    var csv = HistoryReportBuilder.IsCsv(format);
    var normalized = HistoryReportBuilder.NormalizeLimit(limit, csv);
    var query = new AuditQuery
    {
        Limit = normalized,
        Actor = actor,
        Action = action,
        Target = target,
        FromUtc = fromUtc,
        ToUtc = toUtc,
    };
    var entries = await labStore.GetAuditAsync(query, cancellationToken);

    if (csv)
    {
        var total = await labStore.CountAuditAsync(query, cancellationToken);
        return Results.Text(
            HistoryReportBuilder.ToAuditCsv(entries, total, fromUtc, toUtc, normalized),
            "text/csv; charset=utf-8");
    }
    return Results.Ok(entries);
});

app.MapPost("/api/admin/logs/clear", async (
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var removed = await labStore.ClearLogsAsync(cancellationToken);
    return Results.Ok(new { removed, message = $"감사 로그·작업 전환 이력 {removed}건을 정리했습니다." });
});

app.MapPost("/api/admin/jobs/clear", async (
    LabStore labStore,
    CancellationToken cancellationToken) =>
{
    var removed = await labStore.ClearTerminalJobsAsync(cancellationToken);
    return Results.Ok(new { removed, message = $"종료된 작업 이력 {removed}건을 정리했습니다." });
});

// 명령(7일)과 감사 로그(30일)를 주기적으로 정리한다. 활성 작업 이력은 보존한다.
using var retentionCts = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
_ = Task.Run(async () =>
{
    using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
    while (!retentionCts.IsCancellationRequested)
    {
        try
        {
            var removed = await store.CleanupRetentionAsync(cancellationToken: retentionCts.Token);
            if (removed > 0)
            {
                app.Logger.LogInformation("오래된 LabManager 데이터 {Count}건을 정리했습니다.", removed);
            }
        }
        catch (OperationCanceledException) when (retentionCts.IsCancellationRequested)
        {
            break;
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "LabManager 데이터 정리 실패");
        }

        try
        {
            await timer.WaitForNextTickAsync(retentionCts.Token);
        }
        catch (OperationCanceledException)
        {
            break;
        }
    }
});

app.Run();
return;

// ---------------- 헬퍼 ----------------

static async Task<IReadOnlyList<AgentRecord>> WithIntegrityAsync(
    LabStore store,
    AgentIntegrityService integrity,
    CancellationToken cancellationToken)
{
    var agents = await store.GetAgentsAsync(cancellationToken);
    var now = UtcTimestamps.Now;
    var result = new List<AgentRecord>(agents.Count);
    foreach (var agent in agents)
    {
        var state = await integrity.GetAsync(agent.Agent.AgentId, cancellationToken);
        result.Add(agent with { Integrity = integrity.Evaluate(state, agent.Agent, now, agent.LastSeen) });
    }
    return result;
}

static AgentCommand NewCommand(string agentId, CommandType type, string payloadJson)
{
    var issuedAt = DateTimeOffset.UtcNow;
    return new AgentCommand
    {
        CommandId = Guid.NewGuid().ToString("N"),
        AgentId = agentId,
        Type = type,
        PayloadJson = payloadJson,
        Status = CommandStatus.Pending,
        IssuedBy = "teacher",
        CreatedAt = issuedAt,
        ExpiresAt = CommandPolicy.ExpiresAt(type, issuedAt),
    };
}

static PowerScheduleRule ToSharedPowerRule(ScheduleRule rule) => new()
{
    Id = rule.Id,
    Label = rule.Label,
    Type = rule.Type,
    Mode = rule.Mode,
    Time = rule.Time,
    Days = [.. rule.Days],
    IntervalMin = rule.IntervalMin,
    IntervalMinutes = rule.IntervalMinutes,
    ForceClose = rule.ForceClose,
    WarningBeep = rule.WarningBeep,
    GracePeriodSec = rule.GracePeriodSec,
    WarningMessage = rule.WarningMessage,
    AllowDelay = rule.AllowDelay,
    IdleOnly = rule.IdleOnly,
    IdleMinutes = rule.IdleMinutes,
    CleanTemp = rule.CleanTemp,
    IsActive = rule.IsActive,
    CreatedAt = rule.CreatedAt,
    LastExecuted = rule.LastExecuted,
};

static async Task<IResult> SendJobCommandAsync(
    string jobId,
    CommandType type,
    string payloadJson,
    string action,
    LabStore store,
    LiveEventBus liveEvents,
    JsonLineLogWriter observability,
    CancellationToken cancellationToken)
{
    var job = await store.GetJobAsync(jobId, cancellationToken);
    if (job is null) return Results.NotFound(new { error = "작업을 찾을 수 없습니다." });

    if (job.Summary.IsTerminal)
    {
        return Results.BadRequest(new { error = "이미 종료된 작업입니다." });
    }

    // 아직 발송되지 않은 예약 작업은 에이전트에 보낼 명령이 순서상 앞서 소비돼 버리므로 거부한다.
    if (type is CommandType.PauseJob or CommandType.ResumeJob)
    {
        var schedule = await store.GetRolloutScheduleAsync(jobId, cancellationToken);
        if (schedule is { DispatchedAt: null, CancelledAt: null })
        {
            return Results.BadRequest(new
            {
                error = "아직 시작되지 않은 예약 작업입니다. 취소로 중단하세요.",
            });
        }
    }

    var previousState = job.Summary.State;

    // 취소/강제 중단은 아직 발송되지 않은 배치도 중단해 이후 StartJob이 나가지 않게 한다.
    var rolloutCancelled = type == CommandType.CancelJob &&
        await store.CancelRolloutAsync(jobId, cancellationToken: cancellationToken);

    // 아직 시작하지 않은 작업은 에이전트 응답을 기다리지 않고 서버에서 즉시 종료한다.
    // 이미 전달된 StartJob이 있으면 뒤이어 보내는 CancelJob이 실행 중 작업을 중단한다.
    var cancelledBeforeStart = type == CommandType.CancelJob &&
        previousState == UpdateJobState.Pending;
    if (cancelledBeforeStart)
    {
        await store.RejectPendingStartJobCommandsAsync(
            jobId, job.Summary.AgentId, cancellationToken);
        var now = UtcTimestamps.Now;
        var cancelled = job.Summary with
        {
            State = UpdateJobState.Cancelled,
            Phase = "취소됨",
            Message = "교사가 시작 전 작업을 취소했습니다.",
            UpdatedAt = now,
            ReportedAt = now,
            CompletedAt = now,
        };
        var cancelledSaved = await store.TrySaveJobSummaryIfStateAsync(
            cancelled, job.MachineName, UpdateJobState.Pending, cancellationToken);
        if (cancelledSaved)
        {
            job = job with { Summary = cancelled };
            // CAS 사이에 롤아웃이 새로 발급한 StartJob이 있으면 한 번 더 거부한다.
            await store.RejectPendingStartJobCommandsAsync(
                jobId, job.Summary.AgentId, cancellationToken);
        }
        else
        {
            // 그 사이 에이전트가 작업을 진행시켰으면 시작 전 취소로 덮어쓰지 않는다.
            cancelledBeforeStart = false;
            job = await store.GetJobAsync(jobId, cancellationToken) ?? job;
        }
    }

    var actionNote = cancelledBeforeStart
        ? " (시작 전 작업 취소)"
        : rolloutCancelled
            ? " (남은 예약 배치 중단)"
            : "";

    var command = NewCommand(job.Summary.AgentId, type, WithCorrelation(payloadJson, job.CorrelationId));
    await store.AddCommandAsync(command, cancellationToken);

    await store.AddAuditAsync(
        "teacher", action, $"{job.MachineName}/{jobId}",
        $"{type} 명령 발급{actionNote}",
        cancellationToken,
        job.CorrelationId);

    await store.AddJobTransitionAsync(new JobTransition
    {
        JobId = jobId,
        Timestamp = command.CreatedAt,
        Event = action,
        FromState = previousState.ToString(),
        ToState = cancelledBeforeStart ? UpdateJobState.Cancelled.ToString() : null,
        Phase = job.Summary.Phase,
        Message = $"{type} 명령 발급{actionNote}",
        Actor = "teacher",
        CorrelationId = job.CorrelationId,
        DedupeKey = $"{action}:{command.CommandId}",
    }, cancellationToken);

    observability.Write(new ObservabilityEvent(
        UtcTimestamps.Now, "Information", $"job-{action}", jobId, job.Summary.AgentId, job.CorrelationId));

    liveEvents.Signal();
    return Results.Ok(new
    {
        queued = true,
        commandType = type.ToString(),
        cancelledBeforeStart,
    });
}

// 에이전트는 새 필드를 무시한다. 기존 payload 형식도 그대로 유지한다.
static string WithCorrelation(string payloadJson, string? correlationId)
{
    if (string.IsNullOrWhiteSpace(correlationId)) return payloadJson;
    try
    {
        var payload = JsonNode.Parse(payloadJson) as JsonObject ?? new JsonObject();
        payload["correlationId"] = correlationId;
        return payload.ToJsonString();
    }
    catch (JsonException)
    {
        return payloadJson;
    }
}
