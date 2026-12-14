using System.Security.AccessControl;
using System.Security.Principal;
using UpdateAgent.Core.Windows.Security;

namespace UpdateAgent.Tests;

/// <summary>
/// 셀프 업데이트 설치 파일을 두는 폴더의 ACL을 고정한다.
/// 표준 사용자가 SYSTEM이 실행할 EXE를 바꿔치기할 수 없어야 한다.
/// </summary>
public sealed class ProtectedDirectoryTests
{
    [Fact]
    public void Protect_LeavesWriteAccessOnlyToSystemAndAdministrators()
    {
        var path = Path.Combine(
            Path.GetTempPath(), "UpdateAgentAclTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        var directory = new DirectoryInfo(path);
        var original = directory.GetAccessControl();
        try
        {
            Assert.True(ProtectedDirectory.TryProtect(path));

            var security = directory.GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);

            var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Where(r => r.AccessControlType == AccessControlType.Allow)
                .ToList();
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

            Assert.Contains(rules, r => system.Equals(r.IdentityReference) &&
                r.FileSystemRights.HasFlag(FileSystemRights.FullControl));
            Assert.Contains(rules, r => admins.Equals(r.IdentityReference) &&
                r.FileSystemRights.HasFlag(FileSystemRights.FullControl));
            Assert.Contains(rules, r => users.Equals(r.IdentityReference) &&
                (r.FileSystemRights & FileSystemRights.ReadAndExecute) == FileSystemRights.ReadAndExecute &&
                (r.FileSystemRights & FileSystemRights.Write) == 0);
            Assert.DoesNotContain(rules, r =>
                !system.Equals(r.IdentityReference) && !admins.Equals(r.IdentityReference) &&
                (r.FileSystemRights & FileSystemRights.Write) != 0);
        }
        finally
        {
            // 보호된 ACL을 원래대로 돌려야 테스트 폴더를 지울 수 있다.
            directory.SetAccessControl(original);
            Directory.Delete(path, recursive: true);
        }
    }

    [Fact]
    public void Protect_ReturnsFalseInsteadOfThrowing()
    {
        var file = Path.Combine(Path.GetTempPath(), $"UpdateAgentAclTest-{Guid.NewGuid():N}.tmp");
        File.WriteAllText(file, "x");
        try
        {
            Assert.False(ProtectedDirectory.TryProtect(file));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
