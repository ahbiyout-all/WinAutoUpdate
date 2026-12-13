using UpdateAgent.Core.Storage;
using UpdateAgent.Shared.Models;
using UpdateAgent.Shared.Serialization;

namespace UpdateAgent.Agent.Desktop.Services;

/// <summary>
/// 서비스 로컬 DB에 캐시된 교사 정책을 읽는다. 학생용 앱은 로컬 설정만 읽는다.
/// 캐시된 정책이 없을 때만 기본 정책을 쓰고, 읽기 실패는 호출자에게 그대로 전파한다.
/// (실패를 기본 정책으로 숨기면 화면의 적용 범위가 실제와 달라진다.)
/// </summary>
public sealed class LocalPolicyReader
{
    public async Task<UpdatePolicy> ReadAsync(CancellationToken cancellationToken = default)
    {
        var store = new SqliteJobStore();
        await store.InitializeAsync(cancellationToken).ConfigureAwait(false);
        var json = await store
            .GetSettingAsync(UpdateAgent.Shared.UpdateAgentConstants.ServerPolicySettingKey, cancellationToken)
            .ConfigureAwait(false);

        return string.IsNullOrWhiteSpace(json)
            ? UpdatePolicy.Default
            : UpdateAgentJson.Deserialize<UpdatePolicy>(json) ?? UpdatePolicy.Default;
    }
}
