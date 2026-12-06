using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using UpdateAgent.Core.Comms;
using UpdateAgent.Core.Maestro;
using UpdateAgent.Core.Orchestration;
using UpdateAgent.Core.Preflight;
using UpdateAgent.Core.Reboot;
using UpdateAgent.Core.Sessions;
using UpdateAgent.Core.Storage;
using UpdateAgent.Core.Windows.Update;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Cli;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;

        var command = args.FirstOrDefault()?.ToLowerInvariant() ?? "help";
        var options = ParseOptions(args.Skip(1).ToArray());

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            Console.WriteLine("\n중단 요청됨...");
            cts.Cancel();
        };

        try
        {
            return command switch
            {
                "scan" => await RunScanAsync(options, cts.Token),
                "installed" => await RunInstalledListAsync(options, cts.Token),
                "uninstall" => await RunUninstallAsync(options, args.Skip(1).ToArray(), cts.Token),
                "preflight" => await RunPreflightAsync(options, cts.Token),
                "run" => await RunJobAsync(options, cts.Token),
                "resume" => await RunJobAsync(options, cts.Token, resumeOnly: true),
                "status" => await ShowStatusAsync(cts.Token),
                "maestro" => await ShowMaestroAsync(cts.Token),
                "pause" => await PauseAsync(cts.Token),
                "cancel" => await CancelAsync(cts.Token),
                "help" or "--help" or "-h" => ShowHelp(),
                _ => Unknown(command),
            };
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("취소되었습니다.");
            return 130;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"오류: {ex.Message}");
            return 1;
        }
    }

    private static List<string> _lastKeys = [];

    private static async Task<int> RunScanAsync(Dictionary<string, string?> options, CancellationToken ct)
    {
        using var wua = new WuaClient();
        var scanner = new UpdateScanner(wua);
        var policy = BuildPolicy(options);

        Console.WriteLine($"PC: {Environment.MachineName}");
        Console.WriteLine($"OS: {scanner.Os.SupportSummary}");
        Console.WriteLine("Windows Update 검색 중... (네트워크에 따라 수 분 소요)");
        Console.WriteLine();

        var report = await scanner.ScanAsync(policy, ct);

        Console.WriteLine($"검색 시각: {report.ScannedAt:yyyy-MM-dd HH:mm:ss}");
        Console.WriteLine($"재부팅 필요: {(report.SystemStatus.RebootRequired ? "예" : "아니오")}");
        Console.WriteLine($"WU 사용 중: {(report.SystemStatus.IsBusy ? "예" : "아니오")}");
        Console.WriteLine();

        if (options.ContainsKey("json"))
        {
            Console.WriteLine(UpdateAgentJson.Serialize(report));
            return 0;
        }

        PrintUpdates("설치 대상", report.Selected);
        Console.WriteLine();
        PrintUpdates("제외", report.Excluded);

        if (report.Selected.Count == 0)
        {
            Console.WriteLine("설치할 업데이트가 없습니다.");
        }

        return 0;
    }

    private static async Task<int> RunInstalledListAsync(Dictionary<string, string?> options, CancellationToken ct)
    {
        using var wua = new WuaClient();
        var manager = new InstalledUpdateManager(wua);
        var snapshot = await manager.GetSnapshotAsync(ct);

        if (options.ContainsKey("json"))
        {
            Console.WriteLine(UpdateAgentJson.Serialize(snapshot));
            return 0;
        }

        Console.WriteLine($"PC: {Environment.MachineName}");
        Console.WriteLine($"확인 시각: {snapshot.ScannedAt:yyyy-MM-dd HH:mm:ss}");
        Console.WriteLine($"전체 {snapshot.TotalCount}건 · 제거 가능 {snapshot.RemovableCount}건 · 제거 불가 {snapshot.NonRemovableCount}건");
        Console.WriteLine();
        foreach (var item in snapshot.Items)
        {
            var marker = item.IsRemovable ? "[제거 가능]" : "[제거 불가]";
            var reason = item.IsRemovable || string.IsNullOrWhiteSpace(item.RemovalBlockedReason)
                ? ""
                : $" — {item.RemovalBlockedReason}";
            var installed = item.InstalledAt is { } at ? at.ToString("yyyy-MM-dd") : "-";
            Console.WriteLine($"  {marker} {item.KbLabel,-16} {item.UpdateType,-8} 설치일 {installed,-12} {item.Title}{reason}");
            Console.WriteLine($"      id: {item.UpdateId}");
        }
        return 0;
    }

    private static async Task<int> RunUninstallAsync(
        Dictionary<string, string?> options, string[] rest, CancellationToken ct)
    {
        // 서비스가 떠 있으면 같은 WUA를 두고 다투지 않기 위해 대시보드로 안내한다.
        var serviceProbe = await TrySendLocalControlAsync(LocalControlActions.GetStatus, ct);
        if (serviceProbe is not null)
        {
            Console.Error.WriteLine(
                "UpdateAgent 서비스가 실행 중입니다. 설치 업데이트 제거는 교사 대시보드에서 하거나, " +
                "서비스를 중지한 뒤 CLI로 실행하세요.");
            return 2;
        }

        using var wua = new WuaClient();
        var manager = new InstalledUpdateManager(wua);
        var snapshot = await manager.GetSnapshotAsync(ct);

        var target = options.TryGetValue("id", out var idValue) ? idValue
            : options.TryGetValue("kb", out var kbValue) ? kbValue
            : rest.FirstOrDefault(arg => !arg.StartsWith('-'));
        if (string.IsNullOrWhiteSpace(target))
        {
            Console.Error.WriteLine("제거할 업데이트를 지정하세요. 예: uninstall --kb 5034441 --yes");
            return 2;
        }

        var targetDigits = WusaUninstall.ToKbDigits(target);
        var matches = snapshot.Items.Where(item =>
            string.Equals(item.UpdateId, target, StringComparison.OrdinalIgnoreCase) ||
            (targetDigits.Length > 0 && item.KbArticleIds.Any(kb =>
                string.Equals(WusaUninstall.ToKbDigits(kb), targetDigits, StringComparison.Ordinal)))).ToList();
        if (matches.Count == 0)
        {
            Console.Error.WriteLine($"설치 목록에서 찾지 못했습니다: {target}");
            return 2;
        }
        if (matches.Count > 1)
        {
            Console.Error.WriteLine("같은 KB가 여러 리비전 설치되어 있습니다. 포괄 지정이 아닌 id로 다시 지정하세요:");
            foreach (var match in matches) Console.Error.WriteLine($"  {match.KbLabel} id: {match.UpdateId}");
            return 2;
        }

        var item = matches[0];
        if (!item.IsRemovable)
        {
            Console.Error.WriteLine($"제거할 수 없습니다: {item.KbLabel} — {item.RemovalBlockedReason}");
            return 2;
        }

        if (!options.ContainsKey("yes"))
        {
            Console.Write($"\n{item.KbLabel} · {item.Title}\n정말 제거할까요? (다시 설치해야 복구됩니다) [y/N] ");
            var answer = Console.ReadLine()?.Trim();
            if (!string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("취소했습니다.");
                return 0;
            }
        }

        var report = await manager.RemoveAsync(
            [new RemoveInstalledUpdateItem
            {
                UpdateId = item.UpdateId,
                RevisionNumber = item.RevisionNumber,
                KbArticleIds = item.KbArticleIds,
            }], ct);
        var outcome = report.Outcomes.FirstOrDefault();
        if (outcome is null)
        {
            Console.Error.WriteLine("제거 결과가 없습니다.");
            return 1;
        }
        Console.WriteLine($"[{outcome.StatusLabel}] {outcome.Label} {outcome.Title} — {outcome.Message}");
        if (outcome.RebootRequired) Console.WriteLine("재부팅이 필요합니다.");
        return outcome.Status == InstalledUpdateRemovalStatus.Removed ? 0 : 1;
    }

    private static async Task<int> RunPreflightAsync(Dictionary<string, string?> options, CancellationToken ct)
    {
        using var wua = new WuaClient();
        var runner = CreateRunner(wua, options, NullJobProgressSink.Instance);
        await runner.InitializeAsync(ct);

        var policy = BuildPolicy(options);
        var confirmed = options.ContainsKey("confirm-maestro");
        var result = await runner.RunPreflightAsync(policy, confirmed, ct);

        Console.WriteLine($"OS: {runner.Os?.SupportSummary}");
        foreach (var check in result.Checks)
        {
            var mark = check.Status switch
            {
                PreflightStatus.Pass => "통과",
                PreflightStatus.Warn => "경고",
                _ => "차단",
            };
            Console.WriteLine($"[{mark}] {check.Name}: {check.Message}");
        }

        Console.WriteLine();
        Console.WriteLine(result.CanStart ? "작업을 시작할 수 있습니다." : "작업을 시작할 수 없습니다.");
        return result.CanStart ? 0 : 2;
    }

    private static async Task<int> RunJobAsync(
        Dictionary<string, string?> options,
        CancellationToken ct,
        bool resumeOnly = false)
    {
        // 서비스가 실행 중이면 별도 러너가 같은 DB를 쓰지 않는다. 두 프로세스가 같은 작업을
        // 저장하면 상태가 서로 덮어쓰인다. 서비스가 응답하면 시작/재개를 거부한다.
        var serviceProbe = await TrySendLocalControlAsync(LocalControlActions.GetStatus, ct);
        if (serviceProbe is not null)
        {
            Console.Error.WriteLine(
                "UpdateAgent 서비스가 실행 중입니다. 서비스가 작업을 관리하므로 CLI로 시작/재개하지 않습니다. " +
                "서비스를 중지한 뒤 CLI를 사용하세요.");
            return 2;
        }

        using var wua = new WuaClient();
        var runner = CreateRunner(wua, options, new DelegateJobProgressSink(PrintProgress));
        await runner.InitializeAsync(ct);

        if (resumeOnly)
        {
            var resumed = await runner.ResumeIfNeededAsync(ct);
            if (resumed is null)
            {
                Console.WriteLine("재개할 작업이 없습니다.");
                return 0;
            }

            Console.WriteLine($"작업 재개: {resumed.JobId}");
        }
        else
        {
            var policy = BuildPolicy(options);
            var start = await runner.StartAsync(
                policy,
                options.ContainsKey("confirm-maestro"),
                "cli",
                cancellationToken: ct);

            PrintPreflight(start.Preflight, onlyProblems: true);

            if (!start.Started)
            {
                Console.Error.WriteLine(start.Message);
                return 2;
            }

            Console.WriteLine($"작업 시작: {start.Job?.JobId}");
        }

        // 재부팅이 예약되면 프로세스는 종료된다.
        var lastPausedKey = string.Empty;
        try
        {
        while (true)
        {
            if (ct.IsCancellationRequested)
            {
                await runner.CancelAsync(CancellationToken.None);
                break;
            }

            var current = runner.Current;
            if (current is null)
            {
                await Task.Delay(1000, ct);
                continue;
            }

            if (current.Summary.State == UpdateJobState.Rebooting)
            {
                Console.WriteLine();
                Console.WriteLine("재부팅이 예약되었습니다. 부팅 후 서비스 또는 'resume' 명령으로 자동 재개됩니다.");
                return 0;
            }

            if (current.Summary.State == UpdateJobState.Paused)
            {
                var pauseKey = $"{current.Summary.JobId}|{current.Summary.PauseReason}|" +
                               $"{current.Summary.Message}|{current.Summary.PauseUntil:o}";
                if (pauseKey != lastPausedKey)
                {
                    lastPausedKey = pauseKey;
                    Console.WriteLine();
                    Console.WriteLine($"일시중지: {current.Summary.Message}");
                    if (current.Summary.PauseReason == PauseReason.UserLoggedOn)
                    {
                        Console.WriteLine("사용자 로그오프 후 자동 재개됩니다. 계속 대기하려면 Ctrl+C를 누르세요.");
                    }
                }
            }
            else
            {
                lastPausedKey = string.Empty;
            }

            if (current.Summary.IsTerminal)
            {
                Console.WriteLine();
                Console.WriteLine($"최종 상태: {current.Summary.StateLabel}");
                Console.WriteLine(current.Summary.Message);
                return current.Summary.State == UpdateJobState.Completed ? 0 : 1;
            }

            await Task.Delay(1500, ct);
        }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 폴링 지연 중 Ctrl+C면 루프 상단 검사를 거치지 못하므로 여기서 취소한다.
            try { await runner.CancelAsync(CancellationToken.None); }
            catch { /* 취소 중 예외는 원래 취소 요청을 가리지 않는다. */ }
            Console.WriteLine("취소되었습니다. 작업을 취소했습니다.");
            return 130;
        }

        return 0;
    }

    private static async Task<int> ShowStatusAsync(CancellationToken ct)
    {
        var store = new SqliteJobStore();
        await store.InitializeAsync(ct);
        var detail = await store.GetActiveJobAsync(AgentIdentity.GetAgentId(), ct);

        if (detail is null)
        {
            Console.WriteLine("진행 중인 작업이 없습니다. 최근 작업:");
            var recent = await store.GetRecentJobsAsync(AgentIdentity.GetAgentId(), 10, ct);
            if (recent.Count == 0)
            {
                Console.WriteLine("  (기록 없음)");
                return 0;
            }

            foreach (var job in recent)
            {
                Console.WriteLine(
                    $"  {job.JobId}  {job.StateLabel,-8} {job.ProgressPercent,3}%  {job.UpdatedAt:MM-dd HH:mm}  {job.Message}");
            }

            return 0;
        }

        PrintJobDetail(detail);
        return 0;
    }

    private static async Task<int> ShowMaestroAsync(CancellationToken ct)
    {
        var provider = new ManualMaestroProvider();
        var detection = await provider.DetectAsync(ct);

        var detectionText = detection.DetectionFailed
            ? "확인 불가(감지 오류)"
            : detection.Installed ? "설치됨" : "감지되지 않음";
        Console.WriteLine($"Maestro 감지: {detectionText}");
        foreach (var evidence in detection.Evidence)
        {
            Console.WriteLine($"  - {evidence}");
        }

        var active = new SqliteJobStore();
        await active.InitializeAsync(ct);
        var job = await active.GetActiveJobAsync(AgentIdentity.GetAgentId(), ct);
        if (job is not null && detection.Installed)
        {
            var checklist = await provider.GetChecklistAsync(job.Summary.JobId, ct);
            Console.WriteLine();
            Console.WriteLine("작업 전 확인:");
            foreach (var message in checklist.BeforeStartMessages) Console.WriteLine($"  - {message}");
            Console.WriteLine("작업 후 확인:");
            foreach (var message in checklist.AfterCompleteMessages) Console.WriteLine($"  - {message}");
        }

        return 0;
    }

    private static async Task<int> PauseAsync(CancellationToken ct)
    {
        // 서비스가 실행 중이면 같은 DB를 쓰는 별도 러너가 아니라 서비스 러너로 요청을 보낸다.
        // 별도 프로세스가 상태를 저장하면 실행 중인 서비스가 다음 저장에서 덮어쓸 수 있다.
        var local = await TrySendLocalControlAsync(LocalControlActions.PauseUpdate, ct);
        if (local is not null)
        {
            Console.WriteLine(local.Message);
            return local.Success ? 0 : 1;
        }

        using var wua = new WuaClient();
        var runner = CreateRunner(wua, [], NullJobProgressSink.Instance);
        await runner.InitializeAsync(ct);
        var summary = await runner.PauseAsync(PauseReason.Manual, ct);
        Console.WriteLine(summary is null ? "일시중지할 작업이 없습니다." : "일시중지를 요청했습니다.");
        return 0;
    }

    private static async Task<int> CancelAsync(CancellationToken ct)
    {
        var local = await TrySendLocalControlAsync(LocalControlActions.RequestCancel, ct);
        if (local is not null)
        {
            Console.WriteLine(local.Message);
            return local.Success ? 0 : 1;
        }

        using var wua = new WuaClient();
        var runner = CreateRunner(wua, [], NullJobProgressSink.Instance);
        await runner.InitializeAsync(ct);
        var summary = await runner.CancelAsync(ct);
        Console.WriteLine(summary is null ? "취소할 작업이 없습니다." : "작업을 취소했습니다.");
        return 0;
    }

    /// <summary>
    /// 서비스 로컬 파이프로 제어 요청을 보낸다. 서비스에 연결할 수 없으면 null을 돌려
    /// 호출자가 기존의 직접 실행 경로(서비스 없이 CLI만 사용하는 경우)로 폴백하게 한다.
    /// </summary>
    private static async Task<LocalControlResponse?> TrySendLocalControlAsync(
        string action,
        CancellationToken ct)
    {
        var response = await new LocalControlPipeClient().SendAsync(
            new LocalControlRequest { Action = action }, ct);
        return IsLocalConnectionFailure(response) ? null : response;
    }

    private static bool IsLocalConnectionFailure(LocalControlResponse response) =>
        !response.Success && response.ConnectionFailed;

    private static UpdateJobRunner CreateRunner(
        IWuaClient wua,
        Dictionary<string, string?> options,
        IJobProgressSink sink)
    {
        var store = new SqliteJobStore();
        var dryRun = options.ContainsKey("dry-run");
        var preflight = new WindowsPreflightChecker(wua, dryRun);
        var maestro = new ManualMaestroProvider();
        var reboot = new WindowsRebootManager();
        var sessions = new UserSessionProbe();

        var runnerOptions = new UpdateJobRunnerOptions
        {
            DryRun = dryRun,
        };

        return new UpdateJobRunner(
            wua,
            store,
            preflight,
            maestro,
            reboot,
            sessions,
            sink,
            NullLogger<UpdateJobRunner>.Instance,
            runnerOptions);
    }

    /// <summary>명령줄 옵션을 실행 정책으로 변환한다. 테스트에서도 호출할 수 있도록 internal로 둔다.</summary>
    internal static UpdatePolicy BuildPolicy(Dictionary<string, string?> options)
    {
        var pauseOnUser = options.ContainsKey("pause-on-user");
        var noUserPause = options.ContainsKey("no-user-pause");
        if (pauseOnUser && noUserPause)
        {
            // 모순된 옵션은 추측하지 않고 거부한다(페일 클로즈).
            throw new InvalidOperationException(
                "--pause-on-user와 --no-user-pause는 동시에 지정할 수 없습니다.");
        }

        var policy = UpdatePolicy.Default;

        if (options.TryGetValue("max-reboots", out var maxReboots)
            && int.TryParse(maxReboots, out var max))
        {
            policy = policy with { MaxRebootCount = Math.Max(0, max) };
        }

        if (options.ContainsKey("optional"))
            policy = policy with { IncludeOptional = true };

        if (options.ContainsKey("drivers"))
            policy = policy with { IncludeDrivers = true };

        if (options.ContainsKey("feature-updates") || options.ContainsKey("feature-update"))
            policy = policy with { IncludeFeatureUpdates = true };

        if (options.ContainsKey("latest-updates"))
            policy = policy with { GetLatestUpdatesImmediately = true };

        if (options.ContainsKey("microsoft-products"))
            policy = policy with { ReceiveOtherMicrosoftProductUpdates = true };

        if (noUserPause)
        {
            policy = policy with { PauseOnUserLogon = false };
        }
        else if (pauseOnUser)
        {
            policy = policy with { PauseOnUserLogon = true };
        }

        if (options.ContainsKey("no-overlay"))
            policy = policy with { OverlayEnabled = false };

        if (options.ContainsKey("reboot-never"))
            policy = policy with { RebootPolicy = RebootPolicy.Never };

        if (options.ContainsKey("shutdown"))
            policy = policy with { ShutdownAfterComplete = true };

        return policy;
    }

    private static Task PrintProgress(JobDetail detail, CancellationToken _)
    {
        var summary = detail.Summary;
        var key = $"{summary.State}:{summary.ProgressPercent}:{summary.CurrentKb}:{summary.Phase}";
        if (_lastKeys.Contains(key)) return Task.CompletedTask;
        _lastKeys.Add(key);
        if (_lastKeys.Count > 50) _lastKeys.RemoveAt(0);

        var kb = string.IsNullOrWhiteSpace(summary.CurrentKb) ? "" : $" [{summary.CurrentKb}]";
        Console.WriteLine(
            $"{summary.StateLabel,-10} {summary.ProgressPercent,3}%  " +
            $"설치 {summary.InstalledItems}/{summary.TotalItems}  재부팅 {summary.RebootCount}/{summary.MaxRebootCount}  {summary.Phase}{kb}");

        return Task.CompletedTask;
    }

    private static void PrintPreflight(PreflightResult result, bool onlyProblems)
    {
        foreach (var check in result.Checks)
        {
            if (onlyProblems && check.Status == PreflightStatus.Pass) continue;
            var mark = check.Status switch
            {
                PreflightStatus.Pass => "통과",
                PreflightStatus.Warn => "경고",
                _ => "차단",
            };
            Console.WriteLine($"[{mark}] {check.Name}: {check.Message}");
        }
    }

    private static void PrintUpdates(string title, IReadOnlyList<UpdateItemInfo> updates)
    {
        Console.WriteLine($"== {title}: {updates.Count}건 ==");
        foreach (var update in updates)
        {
            var size = string.IsNullOrWhiteSpace(update.SizeLabel) ? "" : $" {update.SizeLabel,10}";
            Console.WriteLine($"  {update.KbLabel,-16} {update.Category,-12}{size}  {update.Title}");
        }
    }

    private static void PrintJobDetail(JobDetail detail)
    {
        var summary = detail.Summary;
        Console.WriteLine($"작업: {summary.JobId}");
        Console.WriteLine($"상태: {summary.StateLabel} ({summary.ProgressPercent}%)");
        Console.WriteLine($"단계: {summary.Phase}");
        Console.WriteLine($"PC: {summary.AgentName}");
        Console.WriteLine($"시작: {summary.StartedAt:yyyy-MM-dd HH:mm:ss}  갱신: {summary.UpdatedAt:HH:mm:ss}");
        Console.WriteLine($"항목: 전체 {summary.TotalItems}, 설치 {summary.InstalledItems}, 실패/제외 {summary.FailedItems}");
        Console.WriteLine($"재부팅: {summary.RebootCount}/{summary.MaxRebootCount}  복원 검증: {(summary.RestoreVerified ? "통과" : "미검증")}");
        Console.WriteLine($"메시지: {summary.Message}");
        if (!string.IsNullOrWhiteSpace(summary.LastError)) Console.WriteLine($"오류: {summary.LastError}");

        Console.WriteLine();
        foreach (var item in detail.Items)
        {
            var error = string.IsNullOrWhiteSpace(item.Error) ? "" : $" — {item.Error}";
            Console.WriteLine($"  [{item.State,-10}] {item.KbArticleIds,-16} {item.Title}{error}");
        }
    }

    private static Dictionary<string, string?> ParseOptions(string[] args)
    {
        var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith('-')) continue;

            var name = arg.TrimStart('-');
            string? value = null;
            if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
            {
                value = args[i + 1];
                i++;
            }

            options[name] = value;
        }

        return options;
    }

    private static int ShowHelp()
    {
        Console.WriteLine("""
            UpdateAgent CLI

            사용법:
              UpdateAgent.Cli scan       [--drivers] [--optional] [--feature-updates] [--latest-updates] [--microsoft-products] [--json]
              UpdateAgent.Cli installed  [--json]
              UpdateAgent.Cli uninstall  (--kb <번호>|--id <UpdateID>|<KB번호>) [--yes]
              UpdateAgent.Cli preflight  [--confirm-maestro]
              UpdateAgent.Cli run        [--confirm-maestro] [--max-reboots 5] [--dry-run]
                                         [--optional] [--drivers] [--feature-updates] [--latest-updates] [--microsoft-products] [--pause-on-user]
                                         [--no-user-pause] [--no-overlay] [--reboot-never] [--shutdown]
              UpdateAgent.Cli resume
              UpdateAgent.Cli status
              UpdateAgent.Cli maestro
              UpdateAgent.Cli pause
              UpdateAgent.Cli cancel

            주의:
              - Windows Update 설치는 관리자 권한이 필요합니다.
              - Maestro 사용 시 작업 전 '보호 중지/수동 복구' 전환 후 --confirm-maestro를 지정하세요.
              - run은 재부팅이 예약되면 종료됩니다. 부팅 후 서비스 또는 resume으로 이어집니다.
              - --pause-on-user는 사용자 로그온 시 작업을 일시중지하고, --no-user-pause는 기본값(일시중지 안 함)을 명시합니다.
              - 두 플래그는 함께 지정할 수 없습니다.
              - --feature-updates는 OS 업그레이드(기능 업데이트)를 포함합니다. 긴 설치 시간과 여러 번의 재부팅이 발생할 수 있습니다.
            """);
        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"알 수 없는 명령: {command}");
        ShowHelp();
        return 2;
    }
}
