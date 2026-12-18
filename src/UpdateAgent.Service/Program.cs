using System.Net.Http;
using Microsoft.Extensions.Options;
using Serilog;
using UpdateAgent.Core.Comms;
using UpdateAgent.Core.Maestro;
using UpdateAgent.Core.Orchestration;
using UpdateAgent.Core.Preflight;
using UpdateAgent.Core.Reboot;
using UpdateAgent.Core.Sessions;
using UpdateAgent.Core.Storage;
using UpdateAgent.Core.Windows;
using UpdateAgent.Core.Windows.AutoLogon;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Service;
using UpdateAgent.Service.Commands;
using UpdateAgent.Service.Comms;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Service.Overlay;
using UpdateAgent.Service.Scheduling;
using UpdateAgent.Service.Sessions;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Models;

var dataDirectory = UpdateAgentConstants.DataDirectory;
Directory.CreateDirectory(dataDirectory);
Directory.CreateDirectory(Path.Combine(dataDirectory, "logs"));

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .Enrich.FromLogContext()
    .WriteTo.Console(
        outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
    .WriteTo.File(
        Path.Combine(dataDirectory, "logs", "service-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 30,
        fileSizeLimitBytes: 50 * 1024 * 1024,
        rollOnFileSizeLimit: true,
        shared: true,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

try
{
    Log.Information("UpdateAgent.Service 구성 중...");

    // 명령줄 인자는 구성 공급자에 넣지 않는다. 설정은 appsettings/agent.json/환경 변수에서만 읽는다.
    var builder = Host.CreateApplicationBuilder();

    // MSI 배포용 머신 설정: %ProgramData%\UpdateAgent\agent.json
    // appsettings.json보다 우선하고, 환경 변수보다는 낮은 우선순위를 유지한다.
    // reloadOnChange=true: 서버 주소 없이 설치한 에이전트에서 트레이로 주소를 넣으면
    // 서비스를 재시작하지 않고 IOptionsMonitor 소비자가 새 설정을 읽는다.
    builder.Configuration
        .AddJsonFile(UpdateAgentConstants.ConfigFilePath, optional: true, reloadOnChange: true)
        .AddEnvironmentVariables();

    builder.Services.Configure<AgentOptions>(
        builder.Configuration.GetSection(AgentOptions.SectionName));
    builder.Services.AddSingleton<IValidateOptions<AgentOptions>, AgentOptionsValidator>();

    builder.Services.AddWindowsService(options =>
    {
        options.ServiceName = UpdateAgentConstants.ServiceName;
    });

    builder.Services.AddSerilog(Log.Logger, dispose: false);

    builder.Services.AddHttpClient("LabManager", client =>
    {
        client.Timeout = TimeSpan.FromSeconds(15);
        client.DefaultRequestHeaders.Add("User-Agent", $"UpdateAgent/{UpdateAgentConstants.AgentVersion}");
    })
    // 실습실 LAN 주소는 시스템 프록시를 거치면 안 된다. 프록시가 설정된 PC에서도
    // 교사 PC IP:5080으로 직접 연결하도록 명명된 클라이언트 핸들러를 고정한다.
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
    });

    // Windows Update / 로컬 인프라
    builder.Services.AddSingleton<IWuaClient, WuaClient>();
    builder.Services.AddSingleton<IJobStore, SqliteJobStore>();
    builder.Services.AddSingleton<IPreflightChecker>(sp => new WindowsPreflightChecker(
        sp.GetRequiredService<IWuaClient>(),
        sp.GetRequiredService<IOptions<AgentOptions>>().Value.DryRun));
    builder.Services.AddSingleton<IRestorationProvider, ManualMaestroProvider>();
    builder.Services.AddSingleton<IRebootManager, WindowsRebootManager>();
    builder.Services.AddSingleton<IUserSessionProbe, UserSessionProbe>();
    builder.Services.AddSingleton<SessionLauncher>();

    // 오버레이
    builder.Services.AddSingleton<OverlayPipeServer>();
    builder.Services.AddSingleton<OverlayJobProgressSink>();
    builder.Services.AddSingleton<IJobProgressSink>(
        sp => sp.GetRequiredService<OverlayJobProgressSink>());

    // 작업 러너
    builder.Services.AddSingleton(sp => new UpdateJobRunner(
        sp.GetRequiredService<IWuaClient>(),
        sp.GetRequiredService<IJobStore>(),
        sp.GetRequiredService<IPreflightChecker>(),
        sp.GetRequiredService<IRestorationProvider>(),
        sp.GetRequiredService<IRebootManager>(),
        sp.GetRequiredService<IUserSessionProbe>(),
        sp.GetRequiredService<IJobProgressSink>(),
        sp.GetRequiredService<ILogger<UpdateJobRunner>>(),
        new UpdateJobRunnerOptions
        {
            DryRun = sp.GetRequiredService<IOptions<AgentOptions>>().Value.DryRun,
        }));

    // 원격 관리 + 학생용 앱 로컬 제어
    builder.Services.AddSingleton<IInstalledUpdateManager>(
        sp => new InstalledUpdateManager(sp.GetRequiredService<IWuaClient>()));
    // 세션 조회 실패는 사용자가 있는 것으로 취급한다(HasInteractiveUser의 fail-closed 규칙).
    builder.Services.AddSingleton(sp => new SelfUpdateConfirmationService(
        sp.GetRequiredService<IUserSessionProbe>().HasInteractiveUser));
    builder.Services.AddSingleton<ServerPolicyProvider>();
    builder.Services.AddSingleton<LabManagerClient>();
    builder.Services.AddSingleton<CommandExecutor>();
    builder.Services.AddSingleton<AgentServerConfigStore>();
    builder.Services.AddSingleton<LabManagerAutoDiscoveryService>();
    builder.Services.AddSingleton<IAutoLogonPlatform>(_ => new WinlogonAutoLogonPlatform());
    builder.Services.AddSingleton<AutoLogonService>();
    builder.Services.AddSingleton<PowerScheduleStore>();
    builder.Services.AddHostedService<PowerScheduleWorker>();
    builder.Services.AddSingleton<SessionWatcherService>();
    builder.Services.AddSingleton(sp =>
    {
        var runner = sp.GetRequiredService<UpdateJobRunner>();
        var overlay = sp.GetRequiredService<OverlayJobProgressSink>();
        var selfUpdateConfirmation = sp.GetRequiredService<SelfUpdateConfirmationService>();
        var serverConfig = sp.GetRequiredService<AgentServerConfigStore>();
        var trigger = new LocalUpdateTrigger(
            (policy, confirmed, by, ct) => runner.StartAsync(policy, confirmed, by, null, ct),
            sp.GetRequiredService<ServerPolicyProvider>(),
            sp.GetRequiredService<ILogger<LocalUpdateTrigger>>(),
            (force, ct) => runner.CancelAsync(force, ct),
            (notice, jobId, ct) => overlay.HideAsync(notice, jobId, ct),
            null,
            (reason, ct) => runner.PauseAsync(reason, ct),
            selfUpdateConfirmation,
            ct => runner.ResumeFromPauseAsync(ct),
            sp.GetRequiredService<AutoLogonService>(),
            serverConfig,
            sp.GetRequiredService<IOptionsMonitor<AgentOptions>>());
        return new LocalControlPipeServer((request, ct) =>
        {
            if (string.Equals(request.Action, LocalControlActions.GetStatus, StringComparison.OrdinalIgnoreCase))
            {
                var currentSummary = runner.Current?.Summary;
                return Task.FromResult(new LocalControlResponse
                {
                    Success = true,
                    Message = "서버 연결 상태",
                    Connection = sp.GetRequiredService<LabManagerClient>().GetConnectionStatus(),
                    SelfUpdateConfirmation = selfUpdateConfirmation.GetPendingInfo(),
                    JobId = currentSummary?.JobId,
                    ActiveJobState = currentSummary?.State.ToString(),
                    WindowsUpdatePausedUntil = WindowsUpdatePause.GetPausedUntil(),
                    WindowsUpdateMaxPauseDays = WindowsUpdatePause.GetMaxPauseDays(
                        WindowsOsInfoProvider.GetCurrent()),
                    AutoLogon = sp.GetRequiredService<AutoLogonService>().GetStatus(),
                    AutoApproveAppUpdate = sp.GetRequiredService<IOptionsMonitor<AgentOptions>>()
                        .CurrentValue.AutoApproveAppUpdate,
                });
            }

            return trigger.HandleAsync(request, ct);
        });
    });

    builder.Services.AddHostedService<Worker>();

    var host = builder.Build();

    if (host.Services.GetRequiredService<IOptions<AgentOptions>>().Value.DryRun)
    {
        Log.Warning("DryRun이 켜져 있습니다. 실제 설치와 재부팅 없이 흐름만 시뮬레이션합니다.");
    }

    await host.RunAsync();
    return 0;
}
catch (Exception ex)
{
    Log.Fatal(ex, "UpdateAgent.Service가 비정상 종료되었습니다.");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync();
}
