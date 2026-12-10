using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using UpdateAgent.Shared;

namespace UpdateAgent.Core.Windows.AutoLogon;

/// <summary>
/// Winlogon 레지스트리 + LSA 비밀 + DPAPI 보호 파일을 사용하는 실제 구현.
/// 서비스(LocalSystem) 권한으로 실행되어야 하며, 암호는 평문 레지스트리에 남기지 않는다.
/// </summary>
public sealed class WinlogonAutoLogonPlatform : IAutoLogonPlatform
{
    public const string WinlogonKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
    public const string AutoAdminLogonValueName = "AutoAdminLogon";
    public const string DefaultUserNameValueName = "DefaultUserName";
    public const string DefaultDomainNameValueName = "DefaultDomainName";
    public const string DefaultPasswordValueName = "DefaultPassword";

    /// <summary>ClickOnce/Sysinternals Autologon과 같은 LSA 비밀 이름.</summary>
    public const string LsaSecretName = "DefaultPassword";

    private const uint PolicyCreateSecret = 0x00000020;

    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("UpdateAgent.AutoLogon.v1");

    private readonly string _recordPath;

    public WinlogonAutoLogonPlatform(string? recordPath = null)
    {
        _recordPath = recordPath
                      ?? Path.Combine(UpdateAgentConstants.DataDirectory, "autologon.dat");
    }

    public string MachineName => Environment.MachineName;

    public AutoLogonRegistryState ReadRegistry()
    {
        using var key = Registry.LocalMachine.OpenSubKey(WinlogonKeyPath);
        if (key is null) return AutoLogonRegistryState.Empty;

        return new AutoLogonRegistryState(
            IsTruthy(key.GetValue(AutoAdminLogonValueName)),
            ReadString(key, DefaultUserNameValueName),
            ReadString(key, DefaultDomainNameValueName),
            key.GetValue(DefaultPasswordValueName) is not null);
    }

    public void ApplyRegistry(string userName, string domain)
    {
        using var key = Registry.LocalMachine.CreateSubKey(WinlogonKeyPath, writable: true)
                        ?? throw new InvalidOperationException("Winlogon 레지스트리 키를 열 수 없습니다.");

        key.SetValue(AutoAdminLogonValueName, "1", RegistryValueKind.String);
        key.SetValue(DefaultUserNameValueName, userName, RegistryValueKind.String);
        key.SetValue(DefaultDomainNameValueName, domain, RegistryValueKind.String);
        // 평문 암호는 남기지 않는다. Winlogon은 LSA 비밀(DefaultPassword)에서 읽는다.
        key.DeleteValue(DefaultPasswordValueName, throwOnMissingValue: false);
    }

    public void ClearRegistry()
    {
        using var key = Registry.LocalMachine.OpenSubKey(WinlogonKeyPath, writable: true);
        if (key is null) return;

        key.SetValue(AutoAdminLogonValueName, "0", RegistryValueKind.String);
        DeleteValue(key, DefaultUserNameValueName);
        DeleteValue(key, DefaultDomainNameValueName);
        DeleteValue(key, DefaultPasswordValueName);
    }

    public void StorePassword(string password) => StoreSecret(password);

    public void ClearPassword() => StoreSecret(null);

    public string? ReadRecord()
    {
        if (!File.Exists(_recordPath)) return null;

        try
        {
            var protectedBytes = File.ReadAllBytes(_recordPath);
            var plain = ProtectedData.Unprotect(
                protectedBytes, DpapiEntropy, DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("자동 로그온 자격 증명을 복호화하지 못했습니다.", ex);
        }
    }

    public void WriteRecord(string json)
    {
        var directory = Path.GetDirectoryName(_recordPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var plain = Encoding.UTF8.GetBytes(json);
        var protectedBytes = ProtectedData.Protect(
            plain, DpapiEntropy, DataProtectionScope.LocalMachine);

        var tempPath = _recordPath + ".tmp";
        try
        {
            File.WriteAllBytes(tempPath, protectedBytes);
            RestrictToAdministrators(tempPath);
            File.Move(tempPath, _recordPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch { /* 임시 파일 정리 실패는 무시한다. */ }
            }
        }
    }

    public void DeleteRecord()
    {
        if (!File.Exists(_recordPath)) return;

        try
        {
            File.SetAttributes(_recordPath, FileAttributes.Normal);
            File.Delete(_recordPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("자동 로그온 자격 증명 파일을 삭제하지 못했습니다.", ex);
        }
    }

    private static bool IsTruthy(object? value) => value switch
    {
        string text => text.Trim() is "1"
            || string.Equals(text.Trim(), "true", StringComparison.OrdinalIgnoreCase),
        int number => number != 0,
        long number => number != 0,
        _ => false,
    };

    private static string? ReadString(RegistryKey key, string name) =>
        key.GetValue(name) as string is { Length: > 0 } text ? text : null;

    private static void DeleteValue(RegistryKey key, string name)
    {
        try
        {
            key.DeleteValue(name, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw;
        }
    }

    /// <summary>DPAPI 파일은 SYSTEM과 관리자만 읽을 수 있게 상속을 끊고 최소 권한만 준다.</summary>
    private static void RestrictToAdministrators(string path)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl,
            AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
    }

    // ---------------- LSA private secret ----------------

    private static void StoreSecret(string? password)
    {
        var objectAttributes = new LsaObjectAttributes
        {
            Length = Marshal.SizeOf<LsaObjectAttributes>(),
        };
        var keyName = CreateLsaString(LsaSecretName);
        var dataString = default(LsaUnicodeString);
        var dataBlock = IntPtr.Zero;

        try
        {
            var status = LsaOpenPolicy(
                IntPtr.Zero, ref objectAttributes, PolicyCreateSecret, out var policyHandle);
            if (status != 0)
            {
                throw CreateLsaException("LSA 정책을 열지 못했습니다.", status);
            }

            try
            {
                if (password is not null)
                {
                    dataString = CreateLsaString(password);
                    dataBlock = Marshal.AllocHGlobal(Marshal.SizeOf<LsaUnicodeString>());
                    Marshal.StructureToPtr(dataString, dataBlock, fDeleteOld: false);
                }

                // dataBlock이 NULL이면 LsaStorePrivateData는 비밀을 삭제한다.
                var storeStatus = LsaStorePrivateData(policyHandle, ref keyName, dataBlock);
                if (storeStatus != 0)
                {
                    throw CreateLsaException(
                        password is null
                            ? "LSA 비밀을 삭제하지 못했습니다."
                            : "LSA 비밀을 저장하지 못했습니다.",
                        storeStatus);
                }
            }
            finally
            {
                LsaClose(policyHandle);
            }
        }
        finally
        {
            if (dataBlock != IntPtr.Zero) Marshal.FreeHGlobal(dataBlock);
            FreeLsaString(ref dataString);
            FreeLsaString(ref keyName);
        }
    }

    private static LsaUnicodeString CreateLsaString(string value)
    {
        var byteLength = value.Length * sizeof(char);
        return new LsaUnicodeString
        {
            Length = checked((ushort)byteLength),
            MaximumLength = checked((ushort)(byteLength + sizeof(char))),
            Buffer = Marshal.StringToHGlobalUni(value),
        };
    }

    private static void FreeLsaString(ref LsaUnicodeString value)
    {
        if (value.Buffer == IntPtr.Zero) return;
        Marshal.FreeHGlobal(value.Buffer);
        value.Buffer = IntPtr.Zero;
        value.Length = 0;
        value.MaximumLength = 0;
    }

    private static Win32Exception CreateLsaException(string message, uint status)
    {
        var error = LsaNtStatusToWinError(status);
        return new Win32Exception((int)error, $"{message} (NTSTATUS 0x{status:X8})");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaUnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public int Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint LsaOpenPolicy(
        IntPtr systemName,
        ref LsaObjectAttributes objectAttributes,
        uint desiredAccess,
        out IntPtr policyHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint LsaStorePrivateData(
        IntPtr policyHandle,
        ref LsaUnicodeString keyName,
        IntPtr privateData);

    [DllImport("advapi32.dll")]
    private static extern uint LsaClose(IntPtr objectHandle);

    [DllImport("advapi32.dll")]
    private static extern uint LsaNtStatusToWinError(uint status);
}
