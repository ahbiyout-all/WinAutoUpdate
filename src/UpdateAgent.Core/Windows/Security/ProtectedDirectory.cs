using System.Security.AccessControl;
using System.Security.Principal;

namespace UpdateAgent.Core.Windows.Security;

/// <summary>
/// 서비스가 SYSTEM 권한으로 실행하는 파일을 두는 폴더를 보호한다.
/// 표준 사용자가 설치 파일을 미리 만들거나 바꿔치기하지 못하도록 상속 ACL을 끊고
/// SYSTEM/Administrators에만 쓰기 권한을 준다.
/// </summary>
public static class ProtectedDirectory
{
    /// <summary>
    /// 폴더의 상속 ACL을 제거하고 SYSTEM·Administrators 전체 권한, Users 읽기/실행만 남긴다.
    /// 권한 적용에 실패하면 false를 돌려주며, 계속 진행할지는 호출자가 판단한다.
    /// </summary>
    public static bool TryProtect(string path)
    {
        try
        {
            var directory = new DirectoryInfo(path);
            if (!directory.Exists) directory.Create();

            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            AddRule(security, WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl);
            AddRule(security, WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl);
            // 읽기/실행은 남겨 둔다. 내용은 해시로 고정되므로 읽어도 위험하지 않다.
            AddRule(security, WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute);
            directory.SetAccessControl(security);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void AddRule(
        DirectorySecurity security,
        WellKnownSidType sidType,
        FileSystemRights rights) =>
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(sidType, null),
            rights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
}
