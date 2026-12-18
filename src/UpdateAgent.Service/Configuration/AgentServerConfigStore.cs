using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using UpdateAgent.Guards;
using UpdateAgent.Shared;

namespace UpdateAgent.Service.Configuration;

/// <summary>
/// %ProgramData%\UpdateAgent\agent.json 의 LabManager 서버 주소를 바꾼다.
/// 트레이의 설정 창이 로컬 제어 파이프로 요청하면 서비스(관리자 권한)가 이 저장소를 쓴다.
/// 기존 파일의 다른 설정은 그대로 유지하고, 같은 폴더의 임시 파일을 거쳐 원자적으로 교체한다.
/// </summary>
public sealed class AgentServerConfigStore
{
    private readonly string _configPath;
    private readonly object _gate = new();

    public AgentServerConfigStore()
        : this(UpdateAgentConstants.ConfigFilePath)
    {
    }

    public AgentServerConfigStore(string configPath)
    {
        _configPath = configPath;
    }

    /// <summary>
    /// 서버 주소를 설정한다. null/빈 문자열이면 서버 연결 해제(로컬 전용)로 바꾼다.
    /// 성공 시 appliedUrl은 실제로 저장된 정규화된 주소(해제 시 빈 문자열)이다.
    /// </summary>
    public bool TrySetLabManagerUrl(string? url, out string error, out string appliedUrl)
    {
        error = "";
        appliedUrl = "";

        var trimmed = url?.Trim() ?? "";
        var checkInEnabled = trimmed.Length > 0;
        if (checkInEnabled)
        {
            if (!UrlGuard.IsHttpUrl(trimmed, out var uri) ||
                uri is null ||
                !string.IsNullOrEmpty(uri.UserInfo))
            {
                error = "LabManagerUrl은 사용자 정보가 없는 http(s) 절대 주소여야 합니다.";
                return false;
            }

            appliedUrl = new UriBuilder(uri)
            {
                Path = "/",
                Query = string.Empty,
                Fragment = string.Empty,
            }.Uri.AbsoluteUri.TrimEnd('/');
        }

        lock (_gate)
        {
            try
            {
                var root = LoadRootForUpdate(out error);
                if (root is null) return false;
                if (!TryGetOrCreateAgentSection(root, out var agent, out error)) return false;

                agent![nameof(AgentOptions.LabManagerUrl)] = appliedUrl;
                agent[nameof(AgentOptions.CheckInEnabled)] = checkInEnabled;
                WriteRoot(root);
                return true;
            }
            catch (Exception ex)
            {
                error = $"서버 주소 설정 저장에 실패했습니다: {ex.Message}";
                return false;
            }
        }
    }

    /// <summary>
    /// 앱 자동 업데이트 승인 옵션을 agent.json에 저장한다. 기존 다른 설정은 유지한다.
    /// </summary>
    public bool TrySetAutoApproveAppUpdate(bool approved, out string error)
    {
        error = "";
        lock (_gate)
        {
            try
            {
                var root = LoadRootForUpdate(out error);
                if (root is null) return false;
                if (!TryGetOrCreateAgentSection(root, out var agent, out error)) return false;

                agent![nameof(AgentOptions.AutoApproveAppUpdate)] = approved;
                WriteRoot(root);
                return true;
            }
            catch (Exception ex)
            {
                error = $"앱 자동 업데이트 승인 설정 저장에 실패했습니다: {ex.Message}";
                return false;
            }
        }
    }

    private static bool TryGetOrCreateAgentSection(
        JsonObject root, out JsonObject? agent, out string error)
    {
        error = "";
        agent = null;
        if (root.TryGetPropertyValue(AgentOptions.SectionName, out var agentNode) &&
            agentNode is JsonObject existingAgent)
        {
            agent = existingAgent;
            return true;
        }

        if (agentNode is null && !root.ContainsKey(AgentOptions.SectionName))
        {
            var created = new JsonObject();
            root[AgentOptions.SectionName] = created;
            agent = created;
            return true;
        }

        error = "기존 agent.json의 Agent 설정 형식이 올바르지 않습니다.";
        return false;
    }

    private void WriteRoot(JsonObject root)
    {
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var directory = Path.GetDirectoryName(_configPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = _configPath + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json + "\n");
            ApplyConfigAcl(tempPath);
            File.Move(tempPath, _configPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); }
            catch { /* 정리 실패는 원본 오류를 가리지 않는다. */ }
        }
    }

    /// <summary>교체되는 파일의 ACL을 유지한다(기존 파일이 없으면 관리자 전체/SYSTEM 읽기).</summary>
    private void ApplyConfigAcl(string tempPath)
    {
        try
        {
            if (File.Exists(_configPath))
            {
                new FileInfo(tempPath).SetAccessControl(new FileInfo(_configPath).GetAccessControl());
                return;
            }

            var security = new FileSecurity();
            security.SetAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            security.SetAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.Read,
                AccessControlType.Allow));
            new FileInfo(tempPath).SetAccessControl(security);
        }
        catch
        {
            // ACL 적용 실패가 저장 자체를 막지 않는다(디렉터리 ACL이 상속된다).
        }
    }

    private JsonObject? LoadRootForUpdate(out string error)
    {
        error = "";
        if (!File.Exists(_configPath))
        {
            return new JsonObject();
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(File.ReadAllText(_configPath));
        }
        catch
        {
            error = "기존 agent.json을 읽을 수 없어 서버 주소를 변경하지 않았습니다.";
            return null;
        }

        if (parsed is not JsonObject root)
        {
            error = "기존 agent.json 형식이 올바르지 않아 서버 주소를 변경하지 않았습니다.";
            return null;
        }

        return root;
    }
}
