using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using UpdateAgent.Guards;
using UpdateAgent.Service.Configuration;
using UpdateAgent.Shared;
using UpdateAgent.Shared.Comms;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Service.Comms;

/// <summary>교사 PC의 LabManager와 통신하는 HTTP 클라이언트.</summary>
public sealed class LabManagerClient
{
    private static readonly Regex UrlCredentialsPattern = new(
        @"(?<=://)[^/@\s]+:[^/@\s]+(?=@)",
        RegexOptions.CultureInvariant);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptionsMonitor<AgentOptions> _options;
    private readonly ILogger<LabManagerClient> _logger;

    public LabManagerClient(
        IHttpClientFactory httpClientFactory,
        IOptionsMonitor<AgentOptions> options,
        ILogger<LabManagerClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _logger = logger;
    }

    public string? LastError { get; private set; }
    public DateTimeOffset? LastSuccess { get; private set; }

    /// <summary>연속 체크인 실패 횟수. 성공 시 0으로 초기화되고 최대 10으로 제한된다.</summary>
    public int ConsecutiveFailures { get; private set; }

    /// <summary>가장 최근 체크인 실패 시각. 성공 시 null로 초기화된다.</summary>
    public DateTimeOffset? LastFailureAt { get; private set; }

    /// <summary>
    /// 서버 시각과 로컬 시각의 차이. 명령 만료 판정은 로컬 시계가 아니라
    /// 이 오프셋을 적용한 서버 기준 시각을 사용한다.
    /// </summary>
    public TimeSpan ServerTimeOffset { get; private set; }

    /// <summary>
    /// 상태 앱/트레이에 표시할 현재 연결 상태를 만든다. 체크인 루프가 갱신하는
    /// 메모리 상태만 읽으므로 추가 네트워크 호출을 하지 않는다.
    /// </summary>
    public LabManagerConnectionStatus GetConnectionStatus()
    {
        var options = _options.CurrentValue;
        var hasConfiguredUrl = !string.IsNullOrWhiteSpace(options.LabManagerUrl);
        var hasValidUrl = TryCreateBaseAddress(options.LabManagerUrl, out var baseAddress) && baseAddress is not null;

        return new LabManagerConnectionStatus
        {
            State = LabManagerConnectionResolver.Resolve(
                options.CheckInEnabled,
                hasConfiguredUrl,
                hasValidUrl,
                LastSuccess,
                ConsecutiveFailures,
                DateTimeOffset.UtcNow,
                Math.Max(90, options.EffectivePollSeconds * 3)),
            CheckInEnabled = options.CheckInEnabled,
            LabManagerUrl = hasValidUrl ? SafeEndpoint(baseAddress!) : null,
            LastSuccess = LastSuccess,
            LastFailureAt = LastFailureAt,
            ConsecutiveFailures = ConsecutiveFailures,
            LastError = LastError,
        };
    }

    /// <summary>서버 응답 시각과 현재 로컬 시각의 차이를 계산한다.</summary>
    public static TimeSpan ComputeServerTimeOffset(
        DateTimeOffset serverTime,
        DateTimeOffset localNow) => serverTime - localNow;

    /// <summary>설정값을 요청에 안전하게 쓸 수 있는 기본 주소로 정규화한다. 사용자 정보는 제거하지 않고 거부한다.</summary>
    public static bool TryCreateBaseAddress(string? value, out Uri? baseAddress)
    {
        baseAddress = null;
        if (!UrlGuard.IsHttpUrl(value, out var parsed) || parsed is null) return false;

        baseAddress = new UriBuilder(parsed)
        {
            Path = "/",
            Query = string.Empty,
            Fragment = string.Empty,
        }.Uri;
        return true;
    }

    /// <summary>로그에 남길 수 있는 host:port 문자열. 경로·쿼리·사용자 정보를 제거한다.</summary>
    public static string SafeEndpoint(Uri baseAddress) =>
        new UriBuilder(baseAddress)
        {
            Path = string.Empty,
            Query = string.Empty,
            Fragment = string.Empty,
            UserName = "",
            Password = "",
        }.Uri.GetLeftPart(UriPartial.Authority);

    public async Task<AgentCheckInResponse?> CheckInAsync(
        AgentCheckInRequest request,
        CancellationToken cancellationToken = default)
    {
        var options = _options.CurrentValue;
        if (!options.RemoteEnabled) return null;

        if (!TryCreateBaseAddress(options.LabManagerUrl, out var baseAddress) || baseAddress is null)
        {
            RecordFailure(
                "LabManagerUrl은 사용자 정보가 없는 http(s) 절대 주소여야 합니다.",
                "LabManager 주소 오류");
            return null;
        }
        var endpoint = SafeEndpoint(baseAddress);

        try
        {
            var client = _httpClientFactory.CreateClient("LabManager");
            // 공유 HttpClient의 BaseAddress를 바꾸면 두 번째 요청부터 예외가 발생한다.
            // 매번 절대 URI를 만들어 설정 변경도 즉시 반영한다.
            var requestUri = new Uri(baseAddress, "api/agents/checkin");

            using var response = await client.PostAsJsonAsync(
                requestUri,
                request,
                UpdateAgentJson.Options,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                RecordFailure(
                    $"LabManager 응답 {(int)response.StatusCode} {response.ReasonPhrase}",
                    "체크인 실패");
                return null;
            }

            var result = await response.Content.ReadFromJsonAsync<AgentCheckInResponse>(
                UpdateAgentJson.Options,
                cancellationToken);

            // HTTP 응답을 받은 시점부터는 실패 연쇄가 끊긴다. 응답 본문이 비어 있어도
            // 서버에 닿은 것은 사실이므로 연결 성공 시각으로 기록한다.
            var previousFailures = ConsecutiveFailures;
            ConsecutiveFailures = 0;
            LastFailureAt = null;
            LastError = previousFailures > 0
                ? $"오프라인 복구: 이전 체크인 실패 {previousFailures}회"
                : null;
            LastSuccess = DateTimeOffset.Now;

            if (result is not null)
            {
                // 응답의 ServerTime은 서버가 요청을 처리한 시각이다. 네트워크 지연만큼
                // 오차가 있지만, 로컬 시계가 크게 틀어진 경우보다 안전하다.
                ServerTimeOffset = ComputeServerTimeOffset(result.ServerTime, DateTimeOffset.Now);
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            RecordFailure($"{endpoint} 요청 시간 초과(15초).", "LabManager 연결 오류");
            return null;
        }
        catch (HttpRequestException ex)
        {
            RecordFailure($"{endpoint} 연결 실패: {ex.Message}", "LabManager 연결 오류");
            return null;
        }
        catch (Exception ex)
        {
            RecordFailure(ex.Message, "LabManager 체크인 오류");
            return null;
        }
    }

    private void RecordFailure(string message, string logPrefix)
    {
        ConsecutiveFailures = Math.Min(ConsecutiveFailures + 1, CheckInRetryPolicy.MaxExponent);
        LastFailureAt = DateTimeOffset.Now;
        LastError = Redact(message);
        _logger.LogWarning("{LogPrefix}: {Error}", logPrefix, LastError);
    }

    /// <summary>오류/로그에 URL 자격 증명이 섞이지 않도록 제거한다.</summary>
    private static string? Redact(string? message)
    {
        if (string.IsNullOrEmpty(message)) return message;
        return UrlCredentialsPattern.Replace(message, "[redacted]");
    }
}
