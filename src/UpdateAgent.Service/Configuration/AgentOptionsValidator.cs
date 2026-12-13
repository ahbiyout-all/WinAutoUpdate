using Microsoft.Extensions.Options;
using UpdateAgent.Guards;
using UpdateAgent.Shared.Comms;

namespace UpdateAgent.Service.Configuration;

/// <summary>폴링 간격, LabManager 주소, 명령 상한 같은 원격 관리 설정을 시작 시점에 검증한다.</summary>
public sealed class AgentOptionsValidator : IValidateOptions<AgentOptions>
{
    public ValidateOptionsResult Validate(string? name, AgentOptions options)
    {
        if (options is null)
        {
            return ValidateOptionsResult.Fail("Agent 설정이 없습니다.");
        }

        // 체크인 백오프 상한(300초)보다 큰 폴링 간격은 Worker의 지연 계산을 무력화한다.
        if (options.PollIntervalSeconds > CheckInRetryPolicy.DefaultMaxDelaySeconds)
        {
            return ValidateOptionsResult.Fail(
                $"PollIntervalSeconds는 {CheckInRetryPolicy.DefaultMaxDelaySeconds}초 이하여야 합니다.");
        }

        // 로컬 전용 모드(CheckInEnabled=false)에서는 주소가 필요하지 않다.
        if (!options.CheckInEnabled)
        {
            return ValidateOptionsResult.Success;
        }

        // 주소가 비어 있으면 서버 없이 설치된 경우로 보고 로컬 전용 모드로 동작한다.
        // 원격 체크인은 RemoteEnabled가 false라 수행되지 않고, 이후 설정으로 주소를 넣으면 다시 시작된다.
        if (string.IsNullOrWhiteSpace(options.LabManagerUrl))
        {
            return ValidateOptionsResult.Success;
        }

        if (!UrlGuard.IsHttpUrl(options.LabManagerUrl, out var uri) ||
            uri is null ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return ValidateOptionsResult.Fail(
                "LabManagerUrl은 사용자 정보가 없는 http(s) 절대 주소여야 합니다.");
        }

        // 음수/0이면 Worker의 Take()가 예외를 던져 원격 명령을 영구히 처리하지 못한다.
        if (options.MaxCommandsPerCheckIn is < 1 or > 100)
        {
            return ValidateOptionsResult.Fail("MaxCommandsPerCheckIn은 1~100이어야 합니다.");
        }

        return ValidateOptionsResult.Success;
    }
}
