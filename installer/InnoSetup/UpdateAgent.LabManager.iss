; ============================================================================
;  UpdateAgent LabManager - Inno Setup 6 installer (교사 PC)
;
;  설치 흐름
;    0) 일반 설치: 각 단계 시작 전 안내 화면을 표시하고 몇 초 후 자동 진행
;    1) 실행 중인 기존 앱 강제 종료
;    2) 라이선스 고지
;    3) 설치 직전 기존 설치 자동 감지 후 무인 제거(설정 파일은 백업/복원)
;    4) 개별 파일(Unpacked Multi-File) 설치
;    5) 바탕화면 바로가기 선택
;    6) 방화벽 규칙(기본 이름/버전 이름) 등록
;    7) 앱 실행
;
;  무인 설치(/VERYSILENT)에서는 안내 화면과 대기 시간을 생략한다.
;
;  무인 설치
;    UpdateAgent.LabManager-Setup-<version>-x64.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
;
;  AppId는 제품 고유 값이며 절대 변경하지 않는다.
; ============================================================================

#ifndef AppVersion
  #define AppVersion "0.1.112"
#endif
#ifndef StageRoot
  #define StageRoot "..\..\artifacts\inno\stage\labmanager"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts\inno"
#endif
#ifndef NoticeRtf
  #define NoticeRtf "..\UpdateAgent.Agent.Installer\payload\notice.ko.rtf"
#endif
#ifndef NoticeDelaySeconds
  #define NoticeDelaySeconds 5
#endif

[Setup]
AppId={{A4D7F1C3-2E85-4B60-9C1A-7F3E5D8B2A94}
AppName=UpdateAgent LabManager
AppVersion={#AppVersion}
AppVerName=UpdateAgent LabManager {#AppVersion}
AppPublisher=AhBiYout
AppPublisherURL=https://github.com/ahbiyout-all/WinAutoUpdate
AppSupportURL=https://github.com/ahbiyout-all/WinAutoUpdate/issues
AppUpdatesURL=https://github.com/ahbiyout-all/WinAutoUpdate/releases
AppCopyright=Copyright (C) AhBiYout
VersionInfoCompany=AhBiYout
VersionInfoDescription=UpdateAgent LabManager Installer
VersionInfoCopyright=Copyright (C) AhBiYout
VersionInfoVersion={#AppVersion}.0
DefaultDirName={autopf}\UpdateAgent\LabManager
DefaultGroupName=UpdateAgent
DisableProgramGroupPage=yes
DisableWelcomePage=yes
AllowNoIcons=yes
LicenseFile={#NoticeRtf}
OutputDir={#OutputDir}
OutputBaseFilename=UpdateAgent.LabManager-Setup-{#AppVersion}-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.14393
Uninstallable=yes
UninstallDisplayName=UpdateAgent LabManager {#AppVersion}
UninstallDisplayIcon={app}\UpdateAgent.LabManager.Desktop.exe
CloseApplications=no
RestartApplications=no
RestartIfNeededByRun=no
DirExistsWarning=no
UsePreviousAppDir=yes
SetupLogging=yes
SetupIconFile=..\..\assets\icons\UpdateAgent.LabManager.ico
ShowLanguageDialog=no
LanguageDetectionMethod=none

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Tasks]
Name: "desktopicon"; Description: "바탕화면에 UpdateAgent LabManager 바로가기 만들기"; GroupDescription: "바로가기:"; Flags: checkedonce

[Files]
; 헤드리스 API 서버와 브라우저 앱 모드 런처를 같은 폴더에 설치한다.
; wwwroot(대시보드)도 서버가 제공하므로 함께 설치된다.
; 문서/심볼/압축 파일은 스테이징에서 제거된다.
Source: "{#StageRoot}\*"; DestDir: "{app}"; Excludes: "appsettings.json,powercontroller,powercontroller\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#StageRoot}\appsettings.json"; DestDir: "{app}"; Flags: onlyifdoesntexist

[InstallDelete]
; Remove all stale files and directories from earlier upgrades, not just wwwroot.
; appsettings.json is backed up in PrepareToInstall and restored in ssPostInstall;
; the backup in the temp folder is not touched by these entries.
Type: filesandordirs; Name: "{app}\wwwroot"
Type: filesandordirs; Name: "{app}\*"

[Icons]
Name: "{group}\UpdateAgent LabManager"; Filename: "{app}\UpdateAgent.LabManager.Desktop.exe"; WorkingDir: "{app}"; IconFilename: "{app}\UpdateAgent.LabManager.Desktop.exe"
Name: "{group}\UpdateAgent LabManager 제거"; Filename: "{uninstallexe}"
Name: "{autodesktop}\UpdateAgent LabManager"; Filename: "{app}\UpdateAgent.LabManager.Desktop.exe"; WorkingDir: "{app}"; IconFilename: "{app}\UpdateAgent.LabManager.Desktop.exe"; Tasks: desktopicon
; 모든 사용자 로그온 시 트레이 아이콘을 시작한다(세션별 중복 실행은 앱이 방지).
Name: "{commonstartup}\UpdateAgent LabManager"; Filename: "{app}\Tray\UpdateAgent.Tray.exe"; Parameters: "--mode=labmanager"; WorkingDir: "{app}\Tray"; IconFilename: "{app}\Tray\UpdateAgent.LabManager.ico"

[Run]
Filename: "{app}\UpdateAgent.LabManager.Desktop.exe"; WorkingDir: "{app}"; Description: "UpdateAgent LabManager 실행"; Flags: postinstall nowait skipifsilent
Filename: "{app}\Tray\UpdateAgent.Tray.exe"; Parameters: "--mode=labmanager"; WorkingDir: "{app}\Tray"; Description: "UpdateAgent LabManager 트레이 아이콘"; Flags: postinstall nowait skipifsilent

[Code]
var
  OldInnoUninstall: String;
  LabManagerConfigFile: String;
  LabManagerConfigBackup: String;
  LabManagerConfigRestoreNeeded: Boolean;
  FirewallPort: String;
  RunHiddenStarted: Boolean;
  LabManagerServiceRecoveryDisabled: Boolean;
  StepNoticePage: TOutputProgressWizardPage;
  LastAclDetail: String;
  LastBackupCleanupError: String;

const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall';
  FirewallGroup = 'UpdateAgent LabManager';
  LabManagerServiceName = 'UpdateAgentLabManager';
  LabManagerServiceDisplayName = 'UpdateAgent LabManager Service';
  NoticeSeconds = {#NoticeDelaySeconds};

function ReplaceAllText(const S, OldPat, NewPat: String): String; forward;
function FindTextNoCase(const Text, Pattern: String): Integer; forward;
procedure FindLabManagerObject(const Text: String; var StartPos, EndPos: Integer; var Found: Boolean); forward;
function SetJsonStringValueAnywhere(var Text: String; const Key, Value: String): Boolean; forward;
function EnsureWritableConfigFile(const Path: String): Boolean; forward;

procedure InitializeWizard;
begin
  StepNoticePage := CreateOutputProgressPage('UpdateAgent LabManager 설치', '단계 안내');
end;

function BoolText(const Value: Boolean): String;
begin
  if Value then Result := 'true' else Result := 'false';
end;

function RunHidden(const FileName, Params: String): Integer;
var
  Code: Integer;
begin
  { Exec가 실패하면 Code는 0으로 남으므로 별도로 성공 여부를 기록한다. }
  RunHiddenStarted := Exec(FileName, Params, '', SW_HIDE, ewWaitUntilTerminated, Code);
  if not RunHiddenStarted then Code := -1;
  Result := Code;
end;

{ whoami /user /fo csv /nh 출력에서 두 번째 필드(SID)만 추출한다.
  계정 이름을 하드코딩하지 않고 설치를 실행한 교사 계정을 사용한다. }
function ParseCurrentUserSid(const Line: String): String;
var
  P, StartPos: Integer;
begin
  Result := '';
  { 예: "DOMAIN\teacher","S-1-5-21-1234567890-1234567890-1234567890-1001" }
  P := Pos('","', Line);
  if P = 0 then Exit;
  StartPos := P + 3;
  P := StartPos;
  while (P <= Length(Line)) and (Line[P] <> '"') do Inc(P);
  if P > Length(Line) then Exit;
  Result := Copy(Line, StartPos, P - StartPos);
  if Copy(Result, 1, 4) <> 'S-1-' then Result := '';
end;

function GetCurrentUserSid: String;
var
  OutFile, Cmd: String;
  Lines: TArrayOfString;
  I: Integer;
begin
  Result := '';
  OutFile := AddBackslash(GetTempDir) + 'UpdateAgent.LabManager.current-sid.txt';
  DeleteFile(OutFile);
  { cmd /c는 첫/마지막 따옴표를 제거하므로 명령 전체를 한 쌍의 따옴표로 감싼다.
    IsProcessRunning과 같은 형태를 사용하지 않으면 whoami 경로는 깨지고
    SID를 얻지 못해 appsettings.json ACL 제한이 실패한다. }
  Cmd := '/c ""' + ExpandConstant('{sys}\whoami.exe') + '" /user /fo csv /nh > "' +
    OutFile + '" 2>&1"';
  RunHidden(ExpandConstant('{sys}\cmd.exe'), Cmd);
  if not LoadStringsFromFile(OutFile, Lines) then Exit;
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    Result := ParseCurrentUserSid(Lines[I]);
    if Result <> '' then Exit;
  end;
end;

{ 설정이 들어 있는 appsettings.json은 Administrators, SYSTEM,
  설치를 실행한 교사 계정만 읽도록 제한한다. 실패하면 호출자가 설치를 중단한다. }
function RestrictLabManagerConfigAcl(const Path: String): Boolean;
var
  Sid, Params: String;
  Code, Attempt: Integer;
begin
  Result := False;
  LastAclDetail := '';
  Sid := GetCurrentUserSid;
  if Sid = '' then
  begin
    LastAclDetail := '현재 사용자 SID를 확인하지 못했습니다.';
    Log('Could not determine the current teacher account SID for appsettings.json ACL.');
    Exit;
  end;

  Params := '"' + Path + '" /inheritance:r /grant:r "*S-1-5-32-544:(F)" "*S-1-5-18:(F)" "*' +
    Sid + ':(F)"';
  Log('Restricting LabManager appsettings.json ACL (values hidden): ' + Path);
  { 서버가 설정 파일을 잠깐 열어 두는 경우를 대비해 짧게 재시도한다. }
  for Attempt := 1 to 3 do
  begin
    Code := RunHidden(ExpandConstant('{sys}\icacls.exe'), Params);
    if Code = 0 then
    begin
      Result := True;
      Exit;
    end;
    LastAclDetail := 'icacls 종료 코드 ' + IntToStr(Code) + ' (시도 ' + IntToStr(Attempt) + ')';
    Log('Failed to restrict LabManager appsettings.json ACL: ' + LastAclDetail);
    Sleep(250);
  end;
end;

{ Non-modal notice with a countdown. The caller's next statement is the step
  that the notice describes, so the wizard advances automatically when the
  countdown ends. WizardSilent keeps unattended installs delay-free. }
procedure ShowStepNotice(const ACaption, AMessage, ASubMessage: String);
var
  I, Remaining: Integer;
begin
  if WizardSilent then Exit;
  if StepNoticePage = nil then Exit;

  StepNoticePage.Caption := ACaption;
  StepNoticePage.Description := '잠시 후 다음 단계로 자동 진행합니다.';
  StepNoticePage.SetText(AMessage, ASubMessage + ' (' + IntToStr(NoticeSeconds) + '초 후 자동 진행)');
  StepNoticePage.SetProgress(0, NoticeSeconds);
  StepNoticePage.Show;
  try
    for I := 1 to NoticeSeconds do
    begin
      Sleep(1000);
      Remaining := NoticeSeconds - I;
      StepNoticePage.SetProgress(I, NoticeSeconds);
      if Remaining > 0 then
        StepNoticePage.SetText(AMessage, ASubMessage + ' (' + IntToStr(Remaining) + '초 후 자동 진행)')
      else
        StepNoticePage.SetText(AMessage, '이제 진행합니다...');
      StepNoticePage.Msg1Label.Refresh;
      StepNoticePage.Msg2Label.Refresh;
    end;
  finally
    StepNoticePage.Hide;
  end;
end;

{ [Code] cannot capture stdout, so tasklist output is redirected to a temp file. }
function IsProcessRunning(const ImageName: String): Boolean;
var
  Cmd, OutFile, Needle: String;
  Lines: TArrayOfString;
  I: Integer;
begin
  Result := False;
  OutFile := AddBackslash(GetTempDir) + 'UpdateAgent.LabManager.process.check.txt';
  DeleteFile(OutFile);
  { CSV keeps the full image name; the default table view truncates it to
    25 characters, which hides UpdateAgent.LabManager.Desktop.exe and others. }
  Cmd := '/c ""' + ExpandConstant('{sys}\tasklist.exe') + '" /FI "IMAGENAME eq ' +
    ImageName + '" /NH /FO CSV > "' + OutFile + '" 2>&1"';
  RunHidden(ExpandConstant('{sys}\cmd.exe'), Cmd);
  if not LoadStringsFromFile(OutFile, Lines) then Exit;
  Needle := '"' + Uppercase(ImageName) + '"';
  for I := 0 to GetArrayLength(Lines) - 1 do
  begin
    if Pos(Needle, Uppercase(Lines[I])) > 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

{ taskkill은 한 번의 호출이 실패하거나 대상이 다시 실행될 수 있다.
  프로세스가 사라질 때까지 주기적으로 종료를 다시 시도한다.
  서비스 종료 시에는 /T를 쓰지 않는다. 서비스가 설치 프로그램을 자식 프로세스로
  실행하는 경우 /T를 쓰면 설치 프로그램 자신까지 종료된다. }
function KillAndWait(const ImageName: String; KillTree: Boolean): Boolean;
var
  I: Integer;
  KillArgs: String;
begin
  Result := True;
  if not IsProcessRunning(ImageName) then Exit;
  Log('Terminating running app: ' + ImageName);
  if KillTree then
    KillArgs := '/F /T /IM "' + ImageName + '"'
  else
    KillArgs := '/F /IM "' + ImageName + '"';
  for I := 0 to 29 do
  begin
    if not IsProcessRunning(ImageName) then Exit;
    RunHidden(ExpandConstant('{sys}\taskkill.exe'), KillArgs);
    Sleep(500);
  end;
  Result := not IsProcessRunning(ImageName);
  if not Result then
    Log('Failed to terminate running app: ' + ImageName);
end;

procedure DisableLabManagerServiceRecovery;
var
  Sc: String;
begin
  { Stop the SCM from restarting the service while it is being killed. }
  Sc := ExpandConstant('{sys}\sc.exe');
  RunHidden(Sc, 'failure ' + LabManagerServiceName + ' reset= 0 actions= none');
  RunHidden(Sc, 'failureflag ' + LabManagerServiceName + ' 0');
  LabManagerServiceRecoveryDisabled := True;
end;

{ 복구 설정 복원은 두 명령이 모두 성공해야 완료된다. 실패하면 플래그를 유지해
  DeinitializeSetup에서 다시 시도한다. }
function RestoreLabManagerServiceRecovery: Boolean;
var
  Sc: String;
  FailureCode, FlagCode: Integer;
begin
  if not LabManagerServiceRecoveryDisabled then
  begin
    Result := True;
    Exit;
  end;

  Sc := ExpandConstant('{sys}\sc.exe');
  FailureCode := RunHidden(Sc, 'failure ' + LabManagerServiceName +
    ' reset= 86400 actions= restart/60000/restart/60000/restart/60000');
  FlagCode := RunHidden(Sc, 'failureflag ' + LabManagerServiceName + ' 1');
  Result := (FailureCode = 0) and (FlagCode = 0);
  if Result then
    LabManagerServiceRecoveryDisabled := False
  else
    Log('Failed to restore UpdateAgentLabManager recovery (failure=' +
      IntToStr(FailureCode) + ', failureflag=' + IntToStr(FlagCode) + ').');
end;

function WaitForLabManagerServiceStopped: Boolean;
var
  I, J: Integer;
  Sc, Cmd, StatusFile: String;
  Lines: TArrayOfString;
begin
  Result := False;
  Sc := ExpandConstant('{sys}\sc.exe');
  StatusFile := AddBackslash(GetTempDir) + 'UpdateAgent.LabManager.status.txt';
  for I := 0 to 39 do
  begin
    { 프로세스 자체가 사라졌으면 SCM 상태 보고가 늦어도 종료된 것으로 본다. }
    if not IsProcessRunning('UpdateAgent.LabManager.exe') then
    begin
      Result := True;
      DeleteFile(StatusFile);
      Exit;
    end;
    DeleteFile(StatusFile);
    Cmd := '/c ""' + Sc + '" query ' + LabManagerServiceName + ' > "' + StatusFile + '" 2>&1"';
    RunHidden(ExpandConstant('{sys}\cmd.exe'), Cmd);
    if LoadStringsFromFile(StatusFile, Lines) then
    begin
      for J := 0 to GetArrayLength(Lines) - 1 do
      begin
        { 1060 means the service is not registered, which is also a stopped state. }
        if (Pos('1060', Lines[J]) > 0) or (Pos(': 1 ', Lines[J]) > 0) or
           (Pos('STOPPED', Uppercase(Lines[J])) > 0) then
        begin
          Result := True;
          DeleteFile(StatusFile);
          Exit;
        end;
      end;
    end;
    Sleep(500);
  end;
  Log('UpdateAgentLabManager did not report STOPPED before file replacement.');
  DeleteFile(StatusFile);
end;

{ 서비스는 SYSTEM 프로필을 사용하므로 데이터/로그를 공유 경로로 옮긴다. }
function LabManagerDataDirectory: String;
begin
  Result := ExpandConstant('{commonappdata}\UpdateAgent\LabManager');
end;

function EnsureLabManagerDataDirectoryConfig: Boolean;
var
  Path, Text, DataDir: String;
  Lines: TArrayOfString;
  I: Integer;
begin
  Result := False;
  Path := ExpandConstant('{app}\appsettings.json');
  if not LoadStringsFromFile(Path, Lines) then Exit;

  Text := '';
  for I := 0 to GetArrayLength(Lines) - 1 do
    Text := Text + Lines[I] + #13#10;

  DataDir := LabManagerDataDirectory;
  if not SetJsonStringValueAnywhere(Text, 'DataDirectory', DataDir) then Exit;

  SetArrayLength(Lines, 1);
  Lines[0] := Text;
  if not EnsureWritableConfigFile(Path) then Exit;
  Result := SaveStringsToUTF8File(Path, Lines, False);
end;

{ 구버전이 교사 사용자 %LOCALAPPDATA%에 둔 DB/데이터를 한 번만 복사한다.
  대상에 이미 DB가 있으면 덮어쓰지 않고 마커만 만들어 재설치 시 중복 복사를 막는다. }
function MigrateLabManagerDataDirectory: Boolean;
var
  OldDir, NewDir, Marker, Cmd, Params, Sid: String;
  Lines: TArrayOfString;
begin
  Result := False;
  NewDir := LabManagerDataDirectory;
  if not ForceDirectories(NewDir) then Exit;

  Marker := NewDir + '\migrated-from-localappdata';
  if FileExists(Marker) then
  begin
    Result := True;
    Exit;
  end;

  OldDir := ExpandConstant('{localappdata}\UpdateAgent\LabManager');
  if DirExists(OldDir) and (not FileExists(NewDir + '\labmanager.db')) then
  begin
    Cmd := '/c ""' + ExpandConstant('{sys}\xcopy.exe') + '" "' + OldDir +
      '\*" "' + NewDir + '" /E /I /H /Y /C > nul"';
    if RunHidden(ExpandConstant('{sys}\cmd.exe'), Cmd) <> 0 then
    begin
      Log('Failed to migrate LabManager data from ' + OldDir);
      Exit;
    end;
  end;

  SetArrayLength(Lines, 1);
  Lines[0] := 'migrated';
  if not SaveStringsToUTF8File(Marker, Lines, False) then Exit;

  { 구버전 런타임 토큰 재정의는 사용자 폴더에 남기지 않는다. }
  if FileExists(OldDir + '\runtime-admin-token.json') and
     (not DeleteFile(OldDir + '\runtime-admin-token.json')) then
  begin
    Log('Could not remove the legacy runtime admin token override: ' + OldDir);
    Exit;
  end;

  Sid := GetCurrentUserSid;
  if Sid = '' then Exit;
  Params := '"' + NewDir + '" /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)(F)" ' +
    '"*S-1-5-18:(OI)(CI)(F)" "*' + Sid + ':(OI)(CI)(F)"';
  Result := RunHidden(ExpandConstant('{sys}\icacls.exe'), Params) = 0;
end;

function EnsureLabManagerService: Boolean;
var
  ServiceExe, Sc: String;
  Code, FailureCode, FlagCode: Integer;
begin
  Result := False;
  ServiceExe := ExpandConstant('{app}\UpdateAgent.LabManager.exe');
  Sc := ExpandConstant('{sys}\sc.exe');

  if RunHidden(Sc, 'query ' + LabManagerServiceName) <> 0 then
    Code := RunHidden(Sc, 'create ' + LabManagerServiceName + ' binPath= "' + ServiceExe +
      ' --headless" start= auto DisplayName= "' + LabManagerServiceDisplayName + '"')
  else
    Code := RunHidden(Sc, 'config ' + LabManagerServiceName + ' binPath= "' + ServiceExe +
      ' --headless" start= auto DisplayName= "' + LabManagerServiceDisplayName + '"');

  if Code <> 0 then
  begin
    Log('Failed to create/configure UpdateAgentLabManager (code ' + IntToStr(Code) + ')');
    Exit;
  end;

  RunHidden(Sc, 'description ' + LabManagerServiceName +
    ' "LabManager API server for computer labs"');
  FailureCode := RunHidden(Sc, 'failure ' + LabManagerServiceName +
    ' reset= 86400 actions= restart/60000/restart/60000/restart/60000');
  FlagCode := RunHidden(Sc, 'failureflag ' + LabManagerServiceName + ' 1');
  if (FailureCode = 0) and (FlagCode = 0) then
    LabManagerServiceRecoveryDisabled := False
  else
    Log('Failed to restore UpdateAgentLabManager recovery (failure=' +
      IntToStr(FailureCode) + ', failureflag=' + IntToStr(FlagCode) + ').');
  Result := True;
end;

{ 구버전 로그온 예약 작업이 남아 있으면 서비스와 두 서버가 동시에 뜬다. }
function RemoveLegacyLabManagerScheduledTask: Boolean;
var
  Code: Integer;
  TaskName: String;
begin
  Result := False;
  TaskName := 'UpdateAgent LabManager (headless)';
  Code := RunHidden(ExpandConstant('{sys}\schtasks.exe'),
    '/Delete /TN "' + TaskName + '" /F');
  { 1은 작업이 없다는 뜻이므로 중복 자동 시작이 없는 상태로 간주한다. }
  if (Code = 0) or (Code = 1) then
  begin
    Result := True;
    Exit;
  end;
  Log('Failed to remove legacy LabManager scheduled task (code ' + IntToStr(Code) + ')');
end;

function WaitForLabManagerServiceRunning: Boolean;
var
  I, J: Integer;
  OutputFile, Output: String;
  Strings: TArrayOfString;
begin
  Result := False;
  OutputFile := ExpandConstant('{tmp}\updateagent-labmanager-sc-query.txt');
  for I := 0 to 30 do
  begin
    DeleteFile(OutputFile);
    RunHidden(ExpandConstant('{sys}\cmd.exe'),
      '/c ""' + ExpandConstant('{sys}\sc.exe') + '" query "' + LabManagerServiceName +
      '" > "' + OutputFile + '" 2>&1"');
    if FileExists(OutputFile) and LoadStringsFromFile(OutputFile, Strings) then
    begin
      Output := '';
      for J := 0 to GetArrayLength(Strings) - 1 do
        Output := Output + Strings[J];
      if Pos('RUNNING', Uppercase(Output)) > 0 then
      begin
        Result := True;
        Exit;
      end;
    end;
    Sleep(1000);
  end;
end;

function TerminateLabManagerApps: Boolean;
var
  Sc: String;
begin
  DisableLabManagerServiceRecovery;
  Sc := ExpandConstant('{sys}\sc.exe');
  { SCM이 파일 교체 중 서비스를 다시 시작하지 않도록 먼저 중지한다. }
  RunHidden(Sc, 'stop ' + LabManagerServiceName);
  Sleep(800);

  Result := True;
  { 서버 프로세스를 먼저 확실히 내린 뒤 나머지 앱을 정리한다.
    서비스가 설치 프로그램을 자식으로 실행할 수 있으므로 /T는 쓰지 않는다. }
  if not KillAndWait('UpdateAgent.LabManager.exe', False) then Result := False;
  if not WaitForLabManagerServiceStopped then Result := False;
  if not KillAndWait('UpdateAgent.Tray.exe', True) then Result := False;
  if not KillAndWait('UpdateAgent.LabManager.Desktop.exe', True) then Result := False;
end;

function ExtractExePath(const Command: String): String;
var
  P: Integer;
begin
  if Copy(Command, 1, 1) = '"' then
  begin
    P := Pos('"', Copy(Command, 2, Length(Command) - 1));
    if P > 0 then
      Result := Copy(Command, 2, P - 1)
    else
      Result := RemoveQuotes(Command);
  end
  else
  begin
    P := Pos(' ', Command);
    if P > 0 then
      Result := Copy(Command, 1, P - 1)
    else
      Result := Command;
  end;
end;

function FindInnoUninstallString: String;
var
  Value: String;
begin
  Result := '';
  if RegQueryStringValue(HKLM64, UninstallKey + '\{A4D7F1C3-2E85-4B60-9C1A-7F3E5D8B2A94}_is1', 'UninstallString', Value) then
    Result := Value
  else if RegQueryStringValue(HKLM32, UninstallKey + '\{A4D7F1C3-2E85-4B60-9C1A-7F3E5D8B2A94}_is1', 'UninstallString', Value) then
    Result := Value;
end;

function WaitForInnoUninstallComplete: Boolean;
var
  I: Integer;
  KeyExists: Boolean;
begin
  Result := True;
  for I := 0 to 40 do
  begin
    KeyExists :=
      RegKeyExists(HKLM64, UninstallKey + '\{A4D7F1C3-2E85-4B60-9C1A-7F3E5D8B2A94}_is1') or
      RegKeyExists(HKLM32, UninstallKey + '\{A4D7F1C3-2E85-4B60-9C1A-7F3E5D8B2A94}_is1');
    if not KeyExists then Exit;
    Sleep(250);
  end;
  Result := not KeyExists;
end;

function InitializeSetup: Boolean;
begin
  { 종료 → 언인스톨 → 설치 순서는 PrepareToInstall에서 안내와 함께 수행한다. }
  OldInnoUninstall := FindInnoUninstallString;
  Result := True;
end;

function JsonEscape(const Value: String): String;
var
  I: Integer;
  Ch: Char;
begin
  Result := '';
  for I := 1 to Length(Value) do
  begin
    Ch := Value[I];
    if Ch = '\' then
      Result := Result + '\\'
    else if Ch = '"' then
      Result := Result + '\"'
    else if Ch = #9 then
      Result := Result + '\t'
    else if Ch = #10 then
      Result := Result + '\n'
    else if Ch = #13 then
      Result := Result + '\r'
    else
      Result := Result + Ch;
  end;
end;

{ 대소문자를 구분하지 않는 부분 문자열 검색. 원본 텍스트의 인덱스를 그대로 반환하므로
  값에 유니코드 문자가 있어도 위치가 밀리지 않는다. }
function FindTextNoCase(const Text, Pattern: String): Integer;
var
  I: Integer;
begin
  Result := 0;
  if (Pattern = '') or (Length(Text) < Length(Pattern)) then Exit;
  for I := 1 to Length(Text) - Length(Pattern) + 1 do
  begin
    if CompareText(Copy(Text, I, Length(Pattern)), Pattern) = 0 then
    begin
      Result := I;
      Exit;
    end;
  end;
end;

{ "LabManager" 개체의 시작/끝 위치를 찾는다. 문자열 리터럴 안의 중괄호는 무시한다. }
procedure FindLabManagerObject(const Text: String; var StartPos, EndPos: Integer; var Found: Boolean);
var
  KeyPos, I, Depth: Integer;
  Ch: Char;
  InString, Escaped: Boolean;
begin
  Found := False;
  KeyPos := FindTextNoCase(Text, '"LabManager"');
  if KeyPos = 0 then Exit;

  I := KeyPos + Length('"LabManager"');
  while (I <= Length(Text)) and (Text[I] <> '{') do Inc(I);
  if I > Length(Text) then Exit;

  StartPos := I;
  Depth := 0;
  InString := False;
  Escaped := False;
  for I := StartPos to Length(Text) do
  begin
    Ch := Text[I];
    if InString then
    begin
      if Escaped then Escaped := False
      else if Ch = '\' then Escaped := True
      else if Ch = '"' then InString := False;
    end
    else if Ch = '"' then InString := True
    else if Ch = '{' then Inc(Depth)
    else if Ch = '}' then
    begin
      Dec(Depth);
      if Depth = 0 then
      begin
        EndPos := I;
        Found := True;
        Exit;
      end;
    end;
  end;
end;

{ LabManager 개체의 문자열 속성을 교체하거나, 구버전 설정에 없으면 추가한다.
  업그레이드에서 DataDirectory 키가 없는 이전 appsettings.json도 그대로 갱신되어야 한다. }
function SetJsonStringValueAnywhere(var Text: String; const Key, Value: String): Boolean;
var
  P, ColonPos, ValueEnd, StartPos, EndPos, I: Integer;
  Obj, KeyPattern, NewValue: String;
  Found, Escaped: Boolean;
begin
  Result := False;
  FindLabManagerObject(Text, StartPos, EndPos, Found);
  if not Found then Exit;

  Obj := Copy(Text, StartPos, EndPos - StartPos + 1);
  KeyPattern := '"' + Key + '"';
  NewValue := '"' + JsonEscape(Value) + '"';
  P := FindTextNoCase(Obj, KeyPattern);

  if P > 0 then
  begin
    ColonPos := P + Length(KeyPattern);
    while (ColonPos <= Length(Obj)) and (Obj[ColonPos] <> ':') do Inc(ColonPos);
    if ColonPos > Length(Obj) then Exit;
    Inc(ColonPos);
    while (ColonPos <= Length(Obj)) and
          (Obj[ColonPos] in [' ', #9, #13, #10]) do Inc(ColonPos);
    if (ColonPos > Length(Obj)) or (Obj[ColonPos] <> '"') then Exit;

    ValueEnd := ColonPos + 1;
    Escaped := False;
    while ValueEnd <= Length(Obj) do
    begin
      if Escaped then Escaped := False
      else if Obj[ValueEnd] = '\' then Escaped := True
      else if Obj[ValueEnd] = '"' then Break;
      Inc(ValueEnd);
    end;
    if ValueEnd > Length(Obj) then Exit;

    Obj := Copy(Obj, 1, ColonPos - 1) + NewValue +
      Copy(Obj, ValueEnd + 1, Length(Obj) - ValueEnd);
  end
  else
  begin
    I := Length(Obj);
    while (I > 0) and (Obj[I] <> '}') do Dec(I);
    if I = 0 then Exit;
    if Trim(Copy(Obj, 2, I - 2)) = '' then
      Obj := '{' + KeyPattern + ':' + NewValue + '}'
    else
      Obj := Copy(Obj, 1, I - 1) + ',' + KeyPattern + ':' + NewValue +
        Copy(Obj, I, Length(Obj) - I + 1);
  end;

  Text := Copy(Text, 1, StartPos - 1) + Obj +
    Copy(Text, EndPos + 1, Length(Text) - EndPos);
  Result := True;
end;

{ CopyFile는 원본 파일 속성을 유지한다. 백업본이 읽기 전용이면 복원된
  appsettings.json도 읽기 전용이 되어 설정 저장이 실패하므로 먼저 해제한다. }
function EnsureWritableConfigFile(const Path: String): Boolean;
begin
  Result := True;
  if not FileExists(Path) then Exit;
  if RunHidden(ExpandConstant('{sys}\attrib.exe'), '-R "' + Path + '"') <> 0 then
  begin
    Log('Could not clear read-only attribute on LabManager config: ' + Path);
    Result := False;
  end;
end;

{ 백업본에는 이전 설정이 들어 있다. 성공 경로와 중단 경로 모두에서
  읽기 전용 속성을 해제하고 여러 번 시도해 반드시 정리한다. }
function RemoveLabManagerConfigBackup(const Path: String): Boolean;
var
  Attempt: Integer;
begin
  Result := False;
  LastBackupCleanupError := '';
  if (Path = '') or (not FileExists(Path)) then
  begin
    Result := True;
    Exit;
  end;
  EnsureWritableConfigFile(Path);
  for Attempt := 1 to 3 do
  begin
    if DeleteFile(Path) and (not FileExists(Path)) then
    begin
      Result := True;
      Exit;
    end;
    Sleep(200);
  end;
  LastBackupCleanupError := '임시 LabManager 설정 백업을 삭제하지 못했습니다: ' + Path;
  Log(LastBackupCleanupError);
end;

function FailWithLabManagerBackupCleanup(const Message: String): String;
begin
  Result := Message;
  if (LabManagerConfigBackup <> '') and
     (not RemoveLabManagerConfigBackup(LabManagerConfigBackup)) then
    Result := Result + ' ' + LastBackupCleanupError;
  LabManagerConfigRestoreNeeded := False;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  UninstallExe: String;
begin
  Result := '';

  { 언인스톨보다 먼저 모든 실행 중인 앱을 종료한다. 종료 실패 시 설치를 중단한다. }
  ShowStepNotice('기존 앱 종료',
    '실행 중인 UpdateAgent LabManager 앱을 종료합니다.',
    '대시보드 창과 서버를 정리한 뒤 언인스톨을 준비합니다.');
  if not TerminateLabManagerApps then
  begin
    { 설치를 중단하더라도 기존 서비스를 다시 시작해 반쪽 상태로 두지 않는다. }
    Log('Restarting UpdateAgentLabManager after failed termination.');
    RunHidden(ExpandConstant('{sys}\sc.exe'), 'start ' + LabManagerServiceName);
    Result := '기존 UpdateAgent LabManager 앱을 종료하지 못해 설치를 중단합니다. ' +
      '대시보드 창과 LabManager 서버를 닫은 뒤 다시 실행해 주세요.';
    Exit;
  end;

  { 레지스트리 흔적이 없어도 설치 폴더와 제거 프로그램이 남아 있으면 기존 설치로 본다.
    새 파일을 쓰기 전에 반드시 이 언인스톨을 먼저 끝낸다. }
  if (OldInnoUninstall = '') and FileExists(ExpandConstant('{app}\appsettings.json')) then
  begin
    UninstallExe := ExpandConstant('{app}\unins000.exe');
    if FileExists(UninstallExe) then
      OldInnoUninstall := '"' + UninstallExe + '"';
  end;

  ShowStepNotice('기존 설치 제거',
    '기존 UpdateAgent LabManager 설치를 먼저 완전히 제거합니다.',
    '언인스톨이 끝난 뒤에만 새 설치를 진행하며, ' +
    'appsettings.json의 기존 설정은 백업에서 복원됩니다.');

  { 이전 제거 프로그램/InstallDelete가 appsettings.json을 지우므로 먼저 백업한다. }
  LabManagerConfigFile := ExpandConstant('{app}\appsettings.json');
  LabManagerConfigBackup := AddBackslash(GetTempDir) + 'UpdateAgent.LabManager.appsettings.json.bak';
  LabManagerConfigRestoreNeeded := False;
  DeleteFile(LabManagerConfigBackup);
  if FileExists(LabManagerConfigFile) then
  begin
    Log('Backing up LabManager appsettings.json: ' + LabManagerConfigFile + ' -> ' + LabManagerConfigBackup);
    if not CopyFile(LabManagerConfigFile, LabManagerConfigBackup, False) then
    begin
      Result := '기존 LabManager appsettings.json 백업에 실패해 설치를 중단합니다: ' + LabManagerConfigBackup;
      Exit;
    end;
    LabManagerConfigRestoreNeeded := True;
  end;

  if OldInnoUninstall <> '' then
  begin
    UninstallExe := ExtractExePath(OldInnoUninstall);
    if (UninstallExe = '') or not FileExists(UninstallExe) then
    begin
      { 언인스톨을 건너뛰고 새 파일을 덮어쓰면 이전 설치 잔해가 남는다.
        반드시 제거를 먼저 수행해야 하므로 중단한다. }
      Result := FailWithLabManagerBackupCleanup(
        '기존 UpdateAgent LabManager 제거 프로그램을 찾지 못해 설치를 중단합니다: ' +
        OldInnoUninstall);
      Exit;
    end;

    Code := -1;
    if not Exec(UninstallExe, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '',
        SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    begin
      Result := FailWithLabManagerBackupCleanup(
        '기존 UpdateAgent LabManager 제거에 실패했습니다. (code ' +
        IntToStr(Code) + ') 설치를 중단합니다.');
      Exit;
    end;

    if not WaitForInnoUninstallComplete then
    begin
      Result := FailWithLabManagerBackupCleanup(
        '기존 UpdateAgent LabManager 제거가 완료되지 않아 설치를 중단합니다.');
      Exit;
    end;
    Log('Existing LabManager uninstall completed before installing new files.');
  end;

  { 설정 복원은 InstallDelete/[Files]가 끝난 뒤 ssPostInstall에서 수행한다.
    주소·로깅 등 기존 설정은 백업에서 복원된다. }
end;

{ 교사 PC 방화벽은 복원된 appsettings.json의 Urls 첫 항목 포트(기본 5080, 프리셋 5080-5084 또는
  커스텀 1025-65535)를 Domain/Private 프로필로 연다. 파싱할 수 없는 값은 5080으로 되돌린다.
  여러 URL을 바인딩하는 설정은 첫 항목만 방화벽 규칙으로 열므로, 포트 프리셋 운용에서는
  Urls에 단일 항목만 두는 것을 권장한다. }
function GetConfiguredFirewallPort: String;
var
  Lines: TArrayOfString;
  I, J, KeyPos, ColonPos, RelPos, QuoteStart, QuoteEnd, SemiPos, SchemeEnd, AuthEnd, PortPos, DefaultPort, PortValue: Integer;
  Text, UpperText, Entry, LowerEntry, Digits: String;
begin
  Result := '5080';
  if not LoadStringsFromFile(LabManagerConfigFile, Lines) then Exit;
  Text := '';
  for I := 0 to GetArrayLength(Lines) - 1 do
    Text := Text + ' ' + Lines[I];
  UpperText := Uppercase(Text);
  KeyPos := Pos('"URLS"', UpperText);
  if KeyPos = 0 then Exit;
  RelPos := Pos(':', Copy(Text, KeyPos + 6, Length(Text)));
  if RelPos = 0 then Exit;
  ColonPos := KeyPos + 6 + RelPos - 1;
  RelPos := Pos('"', Copy(Text, ColonPos + 1, Length(Text)));
  if RelPos = 0 then Exit;
  QuoteStart := ColonPos + RelPos;
  RelPos := Pos('"', Copy(Text, QuoteStart + 1, Length(Text)));
  if RelPos = 0 then Exit;
  QuoteEnd := QuoteStart + RelPos;
  Entry := Trim(Copy(Text, QuoteStart + 1, QuoteEnd - QuoteStart - 1));
  SemiPos := Pos(';', Entry);
  if SemiPos > 0 then Entry := Copy(Entry, 1, SemiPos - 1);
  LowerEntry := Lowercase(Entry);
  DefaultPort := 80;
  SchemeEnd := 1;
  if Pos('https://', LowerEntry) = 1 then
  begin
    DefaultPort := 443;
    SchemeEnd := 9;
  end
  else if Pos('http://', LowerEntry) = 1 then
    SchemeEnd := 8
  else if Pos('://', Entry) > 0 then
    Exit;
  AuthEnd := Length(Entry);
  PortPos := Pos('/', Copy(Entry, SchemeEnd, Length(Entry)));
  if PortPos > 0 then AuthEnd := SchemeEnd + PortPos - 2;
  PortValue := DefaultPort;
  Digits := '';
  if Copy(Entry, SchemeEnd, 1) = '[' then
  begin
    PortPos := Pos(']', Entry);
    if PortPos = 0 then Exit;
    if (PortPos < AuthEnd) and (Copy(Entry, PortPos + 1, 1) = ':') then
    begin
      J := PortPos + 2;
      while (J <= AuthEnd) and (Entry[J] >= '0') and (Entry[J] <= '9') do
      begin
        Digits := Digits + Entry[J];
        J := J + 1;
      end;
      if J <= AuthEnd then Exit;
      PortValue := StrToIntDef(Digits, 0);
    end;
  end
  else
  begin
    PortPos := 0;
    for J := SchemeEnd to AuthEnd do
      if Entry[J] = ':' then PortPos := J;
    if PortPos > 0 then
    begin
      J := PortPos + 1;
      while (J <= AuthEnd) and (Entry[J] >= '0') and (Entry[J] <= '9') do
      begin
        Digits := Digits + Entry[J];
        J := J + 1;
      end;
      if J <= AuthEnd then Exit;
      PortValue := StrToIntDef(Digits, 0);
    end;
  end;
  if (PortValue >= 1025) and (PortValue <= 65535) then
    Result := IntToStr(PortValue);
end;

function PsLiteral(const Value: String): String;
begin
  Result := '''' + ReplaceAllText(Value, '''', '''''') + '''';
end;

{ netsh는 group= 인자를 지원하지 않아 그룹 규칙을 만들지 못한다.
  PowerShell NetSecurity cmdlet으로 Domain/Private TCP 규칙을 등록한다. }
function ApplyFirewallRules: Boolean;
var
  ScriptPath, PowerShellExe: String;
  Lines: TArrayOfString;
  Code: Integer;
begin
  { 복원된 설정의 포트를 따른다. 잘못된 값이면 GetConfiguredFirewallPort가 5080으로 되돌린다. }
  FirewallPort := GetConfiguredFirewallPort;
  ScriptPath := ExpandConstant('{tmp}\UpdateAgentLabManagerFirewall.ps1');
  SetArrayLength(Lines, 4);
  Lines[0] := '$ErrorActionPreference = ''Stop''';
  Lines[1] := 'Get-NetFirewallRule -Group ' + PsLiteral(FirewallGroup) +
    ' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction Stop';
  Lines[2] := 'New-NetFirewallRule -DisplayName ''UpdateAgent LabManager'' -Direction Inbound' +
    ' -Action Allow -Protocol TCP -LocalPort ' + FirewallPort +
    ' -Enabled True -Profile Domain,Private -Group ' + PsLiteral(FirewallGroup) +
    ' -Description ''UpdateAgent LabManager dashboard/API'' -ErrorAction Stop | Out-Null';
  Lines[3] := 'New-NetFirewallRule -DisplayName ' + PsLiteral('UpdateAgent LabManager {#AppVersion}') +
    ' -Direction Inbound -Action Allow -Protocol TCP -LocalPort ' + FirewallPort +
    ' -Enabled True -Profile Domain,Private -Group ' + PsLiteral(FirewallGroup) +
    ' -Description ''UpdateAgent LabManager (versioned rule)'' -ErrorAction Stop | Out-Null';

  if not SaveStringsToUTF8File(ScriptPath, Lines, True) then
  begin
    Log('Could not create the firewall setup script: ' + ScriptPath);
    Result := False;
    Exit;
  end;

  PowerShellExe := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
  Code := RunHidden(PowerShellExe,
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ScriptPath + '"');
  Result := RunHiddenStarted and (Code = 0);
  if not Result then
    Log('Failed to configure LabManager firewall rules (started=' +
      BoolText(RunHiddenStarted) + ', code ' + IntToStr(Code) + ')');
end;

procedure RemoveFirewallRules;
var
  ScriptPath, PowerShellExe: String;
  Lines: TArrayOfString;
begin
  ScriptPath := ExpandConstant('{tmp}\UpdateAgentLabManagerFirewallRemove.ps1');
  SetArrayLength(Lines, 2);
  Lines[0] := '$ErrorActionPreference = ''SilentlyContinue''';
  Lines[1] := 'Get-NetFirewallRule -Group ' + PsLiteral(FirewallGroup) +
    ' | Remove-NetFirewallRule -ErrorAction SilentlyContinue';
  if not SaveStringsToUTF8File(ScriptPath, Lines, True) then Exit;
  PowerShellExe := ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
  RunHidden(PowerShellExe,
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ScriptPath + '"');
end;

{ Replace all occurrences of OldPat with NewPat without relying on StringReplace. }
function ReplaceAllText(const S, OldPat, NewPat: String): String;
var
  P, StartPos: Integer;
begin
  Result := S;
  StartPos := 1;
  while StartPos <= Length(Result) do
  begin
    P := Pos(OldPat, Copy(Result, StartPos, Length(Result) - StartPos + 1));
    if P = 0 then Break;
    P := P + StartPos - 1;
    Result := Copy(Result, 1, P - 1) + NewPat +
      Copy(Result, P + Length(OldPat), Length(Result) - P - Length(OldPat) + 1);
    StartPos := P + Length(NewPat);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep = ssInstall then
  begin
    ShowStepNotice('새 버전 설치',
      'UpdateAgent LabManager 새 버전 설치를 시작합니다.',
      '파일 교체·방화벽 설정까지 자동으로 진행합니다.');
    { 언인스톨이 끝난 뒤 파일 교체 직전에도 남은 프로세스가 없음을 보장한다. }
    if not TerminateLabManagerApps then
      RaiseException('기존 UpdateAgent LabManager 앱을 종료하지 못해 설치를 중단합니다.');
  end
  else if CurStep = ssPostInstall then
  begin
    { InstallDelete/[Files]가 끝난 뒤에 설정을 복원해야 덮어써지지 않는다. }
    if LabManagerConfigRestoreNeeded then
    begin
      Log('Restoring LabManager appsettings.json: ' + LabManagerConfigBackup + ' -> ' + LabManagerConfigFile);
      ForceDirectories(ExtractFileDir(LabManagerConfigFile));
      EnsureWritableConfigFile(LabManagerConfigFile);
      { [Files] may have created appsettings.json with onlyifdoesntexist; overwrite with the backup. }
      if not CopyFile(LabManagerConfigBackup, LabManagerConfigFile, False) then
        RaiseException('기존 LabManager appsettings.json 복원에 실패해 설치를 중단합니다. 백업: ' + LabManagerConfigBackup);
    end;

    { 서비스 계정(SYSTEM)에서도 같은 데이터를 쓰도록 공유 경로를 설정하고 구 데이터를 한 번 복사한다. }
    if not EnsureLabManagerDataDirectoryConfig then
      RaiseException('LabManager 데이터 경로를 appsettings.json에 설정하지 못해 설치를 중단합니다.');
    if not MigrateLabManagerDataDirectory then
      RaiseException('기존 LabManager 데이터를 공유 폴더로 옮기지 못해 설치를 중단합니다.');

    { 설정 파일은 Administrators, SYSTEM, 설치를 실행한 교사 계정만 읽도록 제한한다. }
    if not RestrictLabManagerConfigAcl(LabManagerConfigFile) then
      RaiseException('appsettings.json 접근 권한을 제한하지 못해 설치를 중단합니다. ' + LastAclDetail);

    { 설정 복원이 성공한 뒤에만 백업을 삭제한다. 삭제가 실패하면 fail closed한다. }
    if LabManagerConfigRestoreNeeded then
    begin
      if not RemoveLabManagerConfigBackup(LabManagerConfigBackup) then
        RaiseException('임시 LabManager 설정 백업을 삭제하지 못해 설치를 중단합니다. ' +
          LastBackupCleanupError);
      LabManagerConfigRestoreNeeded := False;
    end;

    if not ApplyFirewallRules then
      RaiseException('LabManager 방화벽 규칙을 등록하지 못해 설치를 중단합니다. ' +
        'Setup 로그와 Windows Defender 방화벽 상태를 확인하세요.');

    { 서비스 등록 전에 구 로그온 예약 작업을 제거해 중복 기동을 막는다. }
    if not RemoveLegacyLabManagerScheduledTask then
      RaiseException('기존 LabManager 로그온 예약 작업을 제거하지 못해 설치를 중단합니다.');

    { 설정과 방화벽이 준비된 뒤 서버를 Windows 서비스로 등록한다. }
    if not EnsureLabManagerService then
      RaiseException('UpdateAgentLabManager 서비스 등록/설정에 실패해 설치를 중단합니다.');

    Code := RunHidden(ExpandConstant('{sys}\sc.exe'), 'start ' + LabManagerServiceName);
    if (Code <> 0) and (Code <> 1056) then
      RaiseException('UpdateAgentLabManager 서비스 시작에 실패했습니다(sc ' + IntToStr(Code) + ').');
    if not WaitForLabManagerServiceRunning then
      RaiseException('UpdateAgentLabManager 서비스가 RUNNING 상태가 되지 못했습니다. ' +
        'Setup 로그와 이벤트 로그를 확인하세요.');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Terminated: Boolean;
  Code: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    Terminated := TerminateLabManagerApps;
    if not Terminated then
      RaiseException('기존 UpdateAgent LabManager 앱을 종료하지 못해 제거를 중단합니다.');
    RemoveFirewallRules;
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    Code := RunHidden(ExpandConstant('{sys}\sc.exe'), 'delete ' + LabManagerServiceName);
    if (Code <> 0) and (Code <> 1060) then
      RaiseException('UpdateAgentLabManager 서비스 삭제에 실패했습니다(sc ' + IntToStr(Code) + ').');
  end;
end;

procedure DeinitializeSetup;
var
  Restored: Boolean;
begin
  { Restore SCM recovery if the install aborted after termination. }
  Restored := RestoreLabManagerServiceRecovery;
  if not Restored then
    Log('UpdateAgentLabManager recovery is still disabled; check sc.exe failure settings.');
end;
