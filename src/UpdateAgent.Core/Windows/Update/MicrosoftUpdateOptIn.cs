using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace UpdateAgent.Core.Windows.Update;

/// <summary>
/// Windows의 "다른 Microsoft 제품에 대한 업데이트 받기" 등록을 적용한다.
/// UX 레지스트리 값을 켜고 Microsoft Update 서비스를 Automatic Updates에 등록한다.
/// 끔은 건드리지 않는다(사용자가 설정에서 직접 켠 상태를 이 도구가 되돌리지 않기 위함).
/// </summary>
public static class MicrosoftUpdateOptIn
{
    public const string SettingsKeyPath = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
    public const string ValueName = "AllowMUUpdateService";

    /// <summary>Microsoft Update 서비스의 GUID.</summary>
    public const string MicrosoftUpdateServiceId = "7971f918-a847-4430-9279-4a52d1efe18d";

    /// <summary>Microsoft 제품 업데이트 받기를 켠다. 실패해도 예외를 올리지 않는다.</summary>
    public static bool EnsureRegistered()
    {
        var registered = false;
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(SettingsKeyPath, writable: true);
            if (key is not null)
            {
                key.SetValue(ValueName, 1, RegistryValueKind.DWord);
                registered = true;
            }
        }
        catch
        {
            // 레지스트리 적용 실패는 그대로 둔다. 서비스 등록만으로 검색에 포함될 수 있다.
        }

        try
        {
            var type = Type.GetTypeFromProgID("Microsoft.Update.ServiceManager");
            if (type is not null)
            {
                dynamic serviceManager = Activator.CreateInstance(type)!;
                try { serviceManager.ClientApplicationID = "UpdateAgent"; } catch { /* 무시한다. */ }
                // 이미 등록돼 있으면 COM 예외가 날 수 있으므로 실패해도 레지스트리 적용을 유지한다.
                try { serviceManager.AddService2(MicrosoftUpdateServiceId, 7, ""); }
                catch (COMException) { /* 이미 등록된 경우 등 */ }
                registered = true;
            }
        }
        catch
        {
            // COM 서비스 관리자를 만들 수 없으면 레지스트리 적용 결과만 쓴다.
        }

        return registered;
    }
}
