# UpdateAgent

컴퓨터실(랩) 환경을 위한 Windows Update 자동화 에이전트 + 교사용 관리 서버입니다.

- 교사 PC에서 랩 전체(약 50대)의 업데이트 작업을 한 번에 시작합니다.
- 교사 대시보드의 일괄 명령은 **선택한 PC / 현재 필터 PC / 전체 PC**를 대상으로 실행할 수 있습니다. WoL, 정보·설치 내역 새로고침, Windows Update 일시중지/재개, 업데이트 작업 시작, 에이전트 원격 업데이트, 서비스 재시작, 진단 수집, 자동 로그온 해제, 잠금 해제, 재부팅, 종료, 진행 중 작업 일시중지/재개/취소/강제 중단을 지원합니다.
- 교사용 관리 콘솔은 시스템에 설치된 **Edge 또는 Chrome의 `--app=` 단독 창 모드**로 실행됩니다. 주소창/툴바가 없는 별도 창이며, WebView2는 사용하지 않습니다.
- 학생 PC(`UpdateAgentService`)와 교사 PC(`UpdateAgentLabManager`)는 모두 Windows 서비스로 동작합니다.
- 로그온한 각 사용자 세션에는 시스템 트레이 아이콘이 표시되어 서비스 상태를 확인하고 상태 창/대시보드를 열 수 있습니다(Server Core 제외).
- 작업 중에는 선택적으로 진행률 오버레이를 표시합니다. **전체 화면 잠금**(마우스·키보드 차단, 화면의 **업데이트 중지** 버튼과 긴급 단축키만 예외) 또는 **오른쪽 위 알림판**(화면 잠금 없음) 중에서 고를 수 있으며, 수동 업데이트는 실제 시작 전 30초 안내 카운트다운을 먼저 보여줍니다. 오버레이의 **업데이트 중지** 버튼은 서버 명령으로 시작된 작업도 이 PC에서 중지합니다.
- Maestro Network 7은 **수동 모드**로만 연동합니다. 앱이 Maestro 설정을 변경하지 않습니다.
- 기능 업데이트(OS 업그레이드)는 기본 꺼짐이며, 관리자/학생이 명시적으로 선택할 때만 Windows Update 항목으로 설치합니다.
- 교사 대시보드에서 선택한 학생 PC의 에이전트를 최신 GitHub 릴리스 설치 파일로 원격 업데이트할 수 있습니다(지원 목록을 보고하는 에이전트만). 기본값은 학생 PC에 로그온한 사용자의 확인을 받은 뒤에 설치하며, 사용자가 없으면 바로 설치하고 응답이 없으면 보류합니다.
- 교사 대시보드에서 학생 PC에 이미 설치된 업데이트 목록을 확인하고, 제거 가능한 항목만 선택해 제거할 수 있습니다. 제거할 수 없는 항목은 이유와 함께 구분해 표시합니다(드라이버·기능 업데이트·서비스 스택은 제거하지 않습니다).
- 교사 대시보드와 학생 PC 트레이·상태 창에서 Windows 자체 업데이트를 일시중지/재개할 수 있습니다. 일시중지 기간은 그 PC의 Windows 버전이 허용하는 숨은 최대 일수(`FlightSettingsMaxPauseDays`, 없으면 클라이언트 35일·LTSC/Server 30일)를 사용하며, Windows 설정의 일시중지와 같은 장치 설정을 바꿉니다. UpdateAgent 작업 일시중지와는 별개입니다.
- 재부팅 후 자동 로그온이 필요한 랩에서는 학생 PC의 **로컬 Windows 계정**을 대상으로 **Windows 자동 로그온**을 설정할 수 있습니다. 암호는 학생 PC의 LSA 비밀·DPAPI 보호 파일과 LabManager의 DPAPI 보호 `command_secrets`에만 저장하고, 명령 본문·감사 로그·텔레메트리에는 싣지 않습니다. 작업이 완료/실패/취소되면 자동으로 해제됩니다. 이미 설정된 PC는 계정이 같으면 암호를 다시 요구하지 않습니다(교사 대시보드 **자동로그인 설정됨 암호요구 제외** 옵션, 기본 켜짐).
- 업데이트 작업을 시작하면 **재부팅 대기 여부와 무관하게** 검색/설치 전에 항상 먼저 재부팅합니다(교사 요청). Windows가 이미 받아 둔 업데이트도 이 재부팅으로 적용되며, 부팅 후 서비스가 로그온 없이 검색/설치를 이어서 진행합니다. 안내 시간은 **시작 전 재부팅 안내(초)**(기본 30초, 10~600초)로 조정합니다. `DRY RUN`과 **자동 재부팅 안 함(수동)** 정책, 최대 재부팅 횟수가 0이거나 이미 소진된 경우에는 사전 재부팅을 하지 않으며, 수동 정책은 재부팅 후 다시 시작하라는 안내를 표시합니다.
- 업데이트 검색은 WUA `ClientApplicationID`를 설정하고 네트워크/서비스 일시 오류만 선별해 재시도하며, 실패 시 HRESULT와 한국어 원인을 작업 오류에 표시합니다.

## 아키텍처

```
[교사 PC]                                        [학생 PC × N]
UpdateAgent.LabManager.Desktop (런처)               UpdateAgent.Service (SYSTEM)
  - Edge/Chrome 감지 후 --app= 단독 창 실행            - WUA 스캔/다운로드/설치
  - 창 없이 종료, 서버는 계속 실행                    - 재부팅/재개 상태 머신
UpdateAgent.LabManager (Windows 서비스)            - Maestro 마커 검증
  - wwwroot 대시보드 + Minimal API                   - 원격 명령 실행
  - SQLite (작업 원본)                               UpdateAgent.SessionHelper (WPF)
  - Wake-on-LAN                                       전체화면/알림판 오버레이 + 진행률
                                                      UpdateAgent.Tray (사용자 세션)
        │ 로컬 HTTP API                                  - 서비스 상태 아이콘
        ▼                                               - 대시보드/상태 창 열기
UpdateAgent.Tray (사용자 세션) <─ HTTP 체크인 ───────── 학생 PC 체크인
  - UpdateAgentLabManager 상태 표시
  - Edge/Chrome 앱 모드 대시보드 열기

UpdateAgent.LabManager 예약 전원 API ── 기존 체크인 명령 ── UpdateAgent.Service 예약 전원 워커
  - 규칙/프리셋 배포, 명단 MAC 기반 WOL                       - 업데이트/재부팅 대기 중에는 실행 차단
  - 감사 로그·결과 ACK 재사용                                 - shutdown/reboot만 허용, 기존 IRebootManager 사용

WinAutoUpdate.PowerController.Agent/Commander는 와이어 호환 검증용 독립 레퍼런스 도구입니다.
제품 설치 경로에서는 사용하지 않으며, 포트 9988/9985/9986을 열 필요가 없습니다.

런처(`UpdateAgent.LabManager.Desktop.exe`)는 창을 띄우지 않고 로컬 API 서버를 준비한 뒤
Edge를 우선, 없으면 Chrome을 찾아 `--app=http://127.0.0.1:5080/`(기본 프리셋 class-a) 창을 엽니다.
서버가 없으면 같은 폴더의 `UpdateAgent.LabManager.exe --headless`를 자동 실행합니다.
앱 모드 창을 닫아도 서버는 계속 실행되어 학생 PC 체크인을 유지합니다.
전용 브라우저 프로필(`%LOCALAPPDATA%\UpdateAgent\LabManager\browser-profile`)을 사용하므로
일반 브라우저 창/탭과 섞이지 않습니다. 관리자 인증은 기본 비활성이며, `LabManager:AdminAuth:Token`을 설정하면 `/api/admin/*`에 `X-Admin-Token` 또는 `Authorization: Bearer` 인증이 필요합니다.

| 경로 | 설명 |
|---|---|
| `src/UpdateAgent.Guards` | 순수 창작 공통 DLL: URL·UTC·입력 안전 규칙(외부 패키지 없음) |
| `src/UpdateAgent.Shared` | DTO, 정책, 작업 상태, Maestro/오버레이 모델 |
| `src/UpdateAgent.Core` | WUA 연동, 정책 평가, 사전 점검, SQLite 저장소, 재부팅/재개, Maestro 수동 검증, 오버레이 파이프 |
| `src/UpdateAgent.Service` | 학생 PC Windows 서비스 (SYSTEM). 체크인/텔레메트리/원격 명령 + 예약 전원 워커 |
| `src/UpdateAgent.SessionHelper` | 사용자 세션에 표시되는 전체화면 잠금/오른쪽 위 알림판 진행 오버레이 (WPF) |
| `src/UpdateAgent.Tray` | 학생/교사 PC 공용 트레이 아이콘(WinForms, 세션 0 외부에서 실행) |
| `src/UpdateAgent.LabManager` | 교사 PC 웹 대시보드(wwwroot) + HTTP API + SQLite + WoL + Windows 서비스 |
| `src/UpdateAgent.LabManager.Desktop` | 교사 PC 런처. Edge/Chrome 감지 후 `--app=` 창으로 대시보드 실행 |
| `src/UpdateAgent.Agent.Desktop` | 학생 PC 상태 확인 창 (시작 메뉴/바탕화면 바로가기) |
| `src/UpdateAgent.Cli` | 로컬 CLI (scan/preflight/run/status/maestro/pause/cancel) |
| `src/WinAutoUpdate.PowerController.Core` | 재사용 핵심 계층(스케줄 판정·명단 CSV·교실 프리셋·WOL 패킷) |
| `src/WinAutoUpdate.PowerController.Agent` | 와이어 호환 검증용 독립 에이전트(제품 경로 아님, TCP 9988 / UDP 9985·9986) |
| `src/WinAutoUpdate.PowerController.Commander` | 와이어 호환 검증용 독립 CLI(제품 경로 아님) |
| `tests/UpdateAgent.Tests` | xUnit 단위 테스트 |
| `installer/InnoSetup` | Inno Setup 6 설치 스크립트 (권장, 학생/교사 PC) |
| `installer/UpdateAgent.Agent.Installer` | WiX MSI 패키지 (대안, 학생 PC 에이전트) |
| `scripts/` | 파일럿 게시/설치 프로그램/설정/서비스 설치·제거/방화벽 스크립트 |
| `docs/INSTALLER.md` | Inno Setup 설치 프로그램 설계·무인 설치·체크리스트 |
| `docs/RELEASE.md` | 버전 관리·GitHub 릴리스·자동 업데이트 운영 |
| `docs/WORKLOG.md` | 날짜별 작업 로그와 검증 결과 |
| `docs/POWERCONTROLLER-CSHARP-PORT.md` | PowerController 2.9.2 선별 포트·와이어 호환 참조 도구·제품 예약 전원 통합/운영 |
| `docs/PILOT.md` | Phase 0 실 PC 파일럿 런북 |
| `docs/DEPLOYMENT.md` | 50대 랩 연결·일괄 배포·운영 런북 |
| `docs/MSI.md` | MSI 패키징 설계·구현 상태·검증 매트릭스 |
| `docs/AI-WORK-INSTRUCTIONS.md` | AI 에이전트용 범용 작업 지시서·자아성찰 검증 게이트 |
| `docs/PURE-DLL.md` | 순수 창작 Guard DLL의 동작 원리·호출부 연결·기존 DLL 점검 결과 |
| `docs/NEXT-STAGE-FEATURES.md` | 무인 배포·실시간 모니터링·오프라인 복구 개선 설계 |

## 지원 범위

- Windows 11 Home / Pro / Enterprise / IoT / LTSC
- Windows 10 22H2 (ESU 포함)
- Windows Server 2016–2025 (Server Core는 헤드리스로만 동작, 오버레이 없음)
- 작업 그룹 환경 (도메인 불필요)
- 학생 계정이 로컬 관리자인 환경을 전제로 합니다.

## 요구 사항

### 빌드 PC

- .NET SDK 10.0.4xx ( `global.json` 참고)
- Windows 10/11 또는 Windows Server 2016+

### 학생 PC

- .NET 10 Desktop Runtime (프레임워크 종속 배포 시)
- 관리자 권한 (WUA 설치)
- 서비스는 `LocalSystem` 계정으로 실행

### 교사 PC

- .NET 10 ASP.NET Core Runtime + .NET 10 Desktop Runtime(WPF 런처) (프레임워크 종속 배포 시)
- Microsoft Edge 또는 Google Chrome (앱 모드 창)
- TCP 인바운드 허용 (학생 PC → 교사 PC, 기본 5080·프리셋 class-a~e 5080-5084)
- `UpdateAgentLabManager` 서비스는 `LocalSystem`, 자동 시작으로 등록됩니다.
- 학생 PC의 MAC 주소 사전 등록 (Wake-on-LAN 사용 시)

## 빌드 및 테스트

```powershell
dotnet build UpdateAgent.sln
dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj
```

현재 기준: 빌드 경고 0 / 오류 0, `dotnet test` 출력의 통과 수 확인(고정 숫자는 갱신 지연을 막기 위해 명시하지 않음).

> 독립 실험용 Tauri 2 스캐폴드(`desktop/tauri`)는 제거되었습니다. 내장 WebView2 런타임과
> Node/Rust 도구가 필요해 "WebView2 미사용, 시스템 Edge/Chrome `--app=` 창" 결정과 맞지
> 않았고, 릴리스에 추가 런타임·도구를 넣지 않기 위해서입니다. 관련 릴리스 자산: 없음.
> 로컬에 남아 있는 실험 폴더는 Git에서 무시되며 빌드·배포 경로가 아닙니다.
> 교사용 관리 콘솔은 시스템 Edge/Chrome의 `--app=` 단독 창으로 계속 실행됩니다.

MSI는 솔루션 빌드와 릴리스 워크플로에 포함되지 않습니다(일반 빌드에 WiX 복원을 강제하지 않기 위해).
설치 프로그램이 필요하면 `publish.ps1` 후 `build-inno.ps1`(권장)을 실행합니다. MSI가 필요한 경우에만 `build-msi.ps1`을 수동으로 실행하며, GitHub Release에는 첨부되지 않습니다.

에이전트만 빠르게 빌드하려면 저장소 루트의 `build.bat`을 더블클릭하거나 실행합니다.
`Directory.Build.props`의 버전을 읽어 설치 파일 이름에 버전을 붙이고, 버전별 폴더에 모은 뒤 탐색기를 엽니다.

```text
build\agent\<버전>\
  UpdateAgent.Agent-Setup-<버전>-x64.exe
  UpdateAgent.Agent-Setup-<버전>-x64.exe.sha256
  build-info.json
```

> .NET apphost(`UpdateAgent.Service.exe`, `UpdateAgent.Cli.exe` 등)의 파일 이름은 직접 바꾸지 않습니다.
> apphost는 내부 DLL 이름을 찾기 때문에 이름을 바꾸면 실행되지 않습니다. 버전은 설치 파일 이름으로 관리합니다.

## 파일럿 키트

실 PC 파일럿에 필요한 스크립트와 런북이 포함되어 있습니다. 상세 절차는 [`docs/PILOT.md`](docs/PILOT.md)를 참고하세요.
설치 프로그램 설계와 무인 설치 옵션은 [`docs/INSTALLER.md`](docs/INSTALLER.md),
여러 대의 학생 PC를 교사 PC에 연결하는 절차는 [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md),
버전/릴리스/자동 업데이트 운영은 [`docs/RELEASE.md`](docs/RELEASE.md),
작업 이력은 [`docs/WORKLOG.md`](docs/WORKLOG.md)에 있습니다.
MSI 패키징 설계와 제약은 [`docs/MSI.md`](docs/MSI.md)에 있습니다.
순수 창작 공통 DLL의 설계와 동작 원리는 [`docs/PURE-DLL.md`](docs/PURE-DLL.md)에 있습니다.
다음 단계 기능 개선 설계는 [`docs/NEXT-STAGE-FEATURES.md`](docs/NEXT-STAGE-FEATURES.md)에 있습니다.

| 스크립트 | 실행 위치 | 설명 |
|---|---|---|
| `build.bat` | 개발 PC | 에이전트만 게시 → Inno 설치 파일 빌드 → `build\agent\<버전>\`에 모아 탐색기 열기 |
| `scripts/publish.ps1` | 개발 PC | LabManager/Service/SessionHelper/Desktop/Tray/CLI + 와이어 호환 참조 도구 게시 (`-AgentOnly`로 학생 PC용만) |
| `scripts/build-inno.ps1` | 개발 PC | 게시물 스테이징 → Inno Setup 설치 파일 2개 빌드/검증/해시 (`-AgentOnly` 지원, **권장**) |
| `scripts/build-msi.ps1` | 개발 PC | 게시물 스테이징 → WiX MSI 빌드/ICE 검증/해시 (대안) |
| `scripts/configure-labmanager.ps1` | 교사 PC | 수신 URL 설정 |
| `scripts/allow-labmanager.ps1` | 교사 PC | TCP 프리셋 포트(기본 5080) 인바운드 방화벽 규칙 (Private/Domain) |
| `scripts/setup-labmanager-lab.ps1` | 교사 PC | 50대 랩용 방화벽·헤드리스 자동 시작 구성/검증 |
| `scripts/deploy-agents.ps1` | 개발 PC | 인벤토리 CSV로 학생 PC별 무인 설치 패키지 생성 |
| `scripts/agents.sample.csv` | 개발 PC | 학생 PC 인벤토리 CSV 양식 |
| `scripts/install-agent-msi.ps1` | 학생 PC | MSI 설치 + `agent.json` 설정 + 서비스 시작 (대안) |
| `scripts/uninstall-agent-msi.ps1` | 학생 PC | MSI 제거, 필요 시 데이터 삭제 |
| `scripts/install-service.ps1` | 학생 PC | 레거시 스크립트 설치 (서비스+오버레이) |
| `scripts/configure-agent.ps1` | 학생 PC | MSI `agent.json` 또는 레거시 `appsettings.json` 변경 |
| `scripts/uninstall-service.ps1` | 학생 PC | 레거시 서비스 제거, 필요 시 파일/데이터 삭제 |
| `scripts/github-push.ps1` | 개발 PC | 버전 올림 → 빌드/테스트 → 비밀값 검사 → 커밋/태그/push (**로컬 전용, Git 제외**) |

> `scripts/github-push.ps1`과 `scripts/github-push.bat`은 `.gitignore`에서 제외되어
> 저장소에 업로드되지 않습니다. 새로 복제한 환경에는 없으므로 로컬에 직접 준비하거나
> `publish.ps1` → `build-inno.ps1` → `git tag/push` 절차를 사용하세요.

```powershell
# 개발 PC — 에이전트만 빌드 (버전별 폴더 + 탐색기 열기)
build.bat

# 개발 PC — 전체 게시 + 설치 파일
.\scripts\publish.ps1
.\scripts\build-inno.ps1         # artifacts\inno\*-Setup-<버전>-x64.exe (권장)
.\scripts\build-msi.ps1          # artifacts\msi\UpdateAgent.Agent-<버전>-x64.msi (대안)

# 교사 PC (관리자 PowerShell)
.\scripts\configure-labmanager.ps1
.\scripts\allow-labmanager.ps1

# 학생 PC (관리자 PowerShell, Inno Setup 권장)
.\UpdateAgent.Agent-Setup-<버전>-x64.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART `
  /LabManagerUrl=http://<교사-PC-IP>:5080
# 서버 주소는 선택입니다. /LabManagerUrl을 생략하면 서버 없이(로컬 전용으로) 설치되고,
# 이후 트레이 아이콘의 "서버 주소 설정..."에서 주소를 넣을 수 있습니다.
# 주소가 비어 있으면 같은 교실 네트워크(5080-5084)에서 LabManager를 자동으로 찾습니다.

# 학생 PC (관리자 PowerShell, MSI 대안)
.\scripts\install-agent-msi.ps1 -MsiPath <MSI 경로> -LabManagerUrl "http://<교사-PC-IP>:5080" -ConfirmMaestro

# 학생 PC (레거시 스크립트)
.\scripts\install-service.ps1 -LabManagerUrl "http://<교사-PC-IP>:5080"
```

> `publish.ps1`은 기본적으로 self-contained(`win-x64`)로 게시합니다. .NET 런타임이 설치된 환경에서는 `-FrameworkDependent`로 크기를 줄일 수 있습니다.
> **게시를 다시 실행하면 `appsettings.json`이 기본값으로 돌아갑니다.** 게시 후 configure/install 스크립트를 다시 실행하세요.

게시 결과:

```text
publish\labmanager                 (서버 + 런처 + Tray + powercontroller* 참조 도구)
publish\labmanager\tray
publish\agent\service
publish\agent\sessionhelper
publish\agent\desktop
publish\agent\tray
publish\agent\powercontroller      (* 와이어 호환 참조 도구, 제품 설치 제외)
publish\cli
```

`* 표시 폴더는 와이어 호환 검증용 참조 도구입니다. Inno/MSI 설치 프로그램에서는 제외되며,
제품 경로는 기존 체크인 명령 기반 예약 전원만 사용합니다.

학생 PC에서는 `publish\agent\desktop\UpdateAgent.Agent.Desktop.exe`로 서비스 상태와 작업 진행 상황을
창으로 확인할 수 있습니다. 설치 시 시작 메뉴/바탕화면의 **`UpdateAgent 상태 확인`** 바로가기도 이 앱을 실행합니다.
상태 앱은 별도 인증 정보를 저장하지 않으며, 메인 화면의 **업데이트 설정** 버튼은 업데이트를 시작하지 않고
다음 시작에 사용할 설정을 미리 적용합니다(적용한 설정은 파일에 저장돼 다시 열어도 유지됩니다).
**업데이트 시작** 버튼은 저장된 설정 요약과 컴퓨터 복구 프로그램 확인만 표시하는 확인 창을 열고,
확인하면 30초 안내 카운트다운 뒤에 서비스에 작업이 요청됩니다. 프리셋(사용자 설정/표준/보안 중심/서버 안전/전체)과
세부 항목(업데이트 범위, 화면 표시 방식, 자동 재부팅, 최대 재부팅 횟수, 컴퓨터 복구 프로그램 사용 확인)은
**업데이트 설정** 창에서 미리 정해 둡니다. 화면 표시 방식은 **전체 화면 잠금**(마우스·키보드
차단, 화면의 **업데이트 중지** 버튼과 긴급 단축키만 예외)과 **오른쪽 위 알림판**(화면 잠금 없음) 중에서 고를 수 있습니다.
오버레이와 상태 앱의 **작업 중지** 버튼은 서버 명령으로 시작된 작업도 중지합니다. 프리셋은 체크 상태에 바로 반영됩니다.
업데이트 범위는 하나 이상 선택해야 하고, 컴퓨터 복구 프로그램 확인이 켜져 있으면 Maestro 수동 복구 모드 확인도 체크해야 시작할 수 있습니다.
모든 정책(항목 제한·자동 재부팅·화면 표시)은 서버가 내리는 명령에 따라 서비스에서 적용되며,
업데이트 설정 화면은 학생이 요청할 값만 저장합니다.
기능 업데이트는 예외적으로 학생이 이번 작업에서 명시적으로 선택하면 적용됩니다.
작업은 서비스에서 실행되므로 교사 대시보드의 체크인 상태에도 표시됩니다.
고급 사전 점검은 `publish\cli\UpdateAgent.Cli.exe`를 사용합니다.
서비스가 실행 중일 때는 `scan`, `preflight`, `status`, `maestro`만 사용하고,
일시중지/재개/취소 등 작업 제어는 LabManager 대시보드를 사용하세요.
로컬 CLI `run`은 대시보드에 보고되지 않으므로 학생용 앱이나 대시보드를 이용하세요.

## 실행

### 1. 교사 PC — LabManager (브라우저 앱 모드)

```powershell
# API 서버만 먼저 띄우고 싶을 때
dotnet run --project src/UpdateAgent.LabManager
# 기본 주소: http://0.0.0.0:5080, 대시보드: http://localhost:5080
```

> 관리자 인증은 기본 비활성입니다. `appsettings.json`의 `LabManager:AdminAuth:Token`이 비어 있으면 기존처럼 토큰 없이 동작하고, 값을 설정하면 `/api/admin/*` 관리자 API에만 토큰이 필요합니다(일반 에이전트 체크인 `/api/agent/*`는 제외).
> 랩 LAN에서만 접근하도록 방화벽/네트워크를 제한하세요.

- 데이터베이스: `%LOCALAPPDATA%\UpdateAgent\LabManager\labmanager.db`
- 로그: 같은 폴더의 `logs\`
- 관리자 인증이 꺼져 있으면 대시보드는 그대로 열립니다. 인증을 켜면 대시보드/모니터가 로그인 토큰을 요청하며, 토큰은 브라우저 세션 저장소(`sessionStorage`)에만 보관됩니다. 랩 LAN 밖에 노출하지 마세요.
- 앱 모드 창을 닫아도 서버는 계속 실행됩니다.

실제 배포용으로는 파일럿 키트를 사용합니다.

```powershell
.\scripts\publish.ps1
# publish\labmanager\appsettings.json 수신 URL 설정
.\scripts\configure-labmanager.ps1

Set-Location .\publish\labmanager
.\UpdateAgent.LabManager.Desktop.exe
# 서버가 없으면 런처가 UpdateAgent.LabManager.exe --headless를 자동 시작합니다.
# Edge를 우선 감지하고, 없으면 Chrome을 찾아 주소창/툴바 없는 --app= 창을 엽니다.
```

#### 실시간 작업 현황 모니터

- 대시보드 우측 상단의 **작업 현황 모니터** 버튼으로 전용 모니터 창(`/monitor.html`)을 별도로 열 수 있습니다.
  기존 대시보드는 그대로 유지되며, 두 창은 같은 브라우저 프로필을 공유합니다.
- 모니터는 SSE(`GET /api/admin/live`)로 체크인·작업 시작/제어·Maestro 확인 변경을 즉시 수신합니다.
  변경이 없어도 15초마다 최신 스냅샷을 다시 받아 오프라인 전환도 반영합니다. 대시보드의 5초 폴링은 그대로 동작합니다.
- 모니터 상단의 **연결 상태**와 **마지막 수신** 시간으로 스트림 상태를 확인하고, **재연결** 버튼으로 즉시 다시 연결할 수 있습니다.
- 목록의 **상세** 버튼은 대시보드의 해당 작업 상세(`/?job=<작업ID>`)를 엽니다.
- 전용 바로가기가 필요하면 `UpdateAgent.LabManager.Desktop.exe --monitor`로 모니터 창만 열 수 있습니다.
  서버는 기존과 같이 백그라운드에 남습니다.

### 2. 학생 PC — Service

개발용(콘솔에서 바로 실행, DRY RUN):

```powershell
$env:Agent__LabManagerUrl = "http://192.168.0.10:5080"
$env:Agent__DryRun = "true"
$env:Agent__OverlayEnabled = "false"
dotnet run --project src/UpdateAgent.Service
```

운영용 설치는 관리자 PowerShell에서 **Inno Setup 설치 파일**을 사용하는 것을 권장합니다.
설치 파일은 개별 파일(Unpacked Multi-File) 구조로 `C:\Program Files\UpdateAgent`에 배치하고,
서비스 등록을 설치 단계에서 조용히 처리합니다. 학생용 설치 파일은 수신 대기 구성 요소가 없으므로
새 인바운드 규칙을 만들지 않고, 이전 버전이 만든 `UpdateAgent` 그룹 규칙만 제거합니다.
교사 PC의 TCP 인바운드 규칙(기본/버전 이름)은 LabManager 설치 파일이 등록합니다.
같은 대역에 교실별 서버가 여러 대이면 포트 프리셋(class-a 5080 ~ class-e 5084)으로 구분합니다.
교사 PC에서는 `setup-labmanager-lab.ps1 -PortPreset class-b`처럼 설정하고, 학생 배포 시
`deploy-agents.ps1 -DiscoverLabManager -PortPreset class-b`로 해당 교실 포트만 찾습니다.

학생 PC 배포는 설치 파일과 **같은 폴더**에 `agent-install.ini`를 두는 방식을 권장합니다.
INI에는 LabManager URL만 기록합니다.
복사용 샘플은 [`scripts/agent-install.sample.ini`](scripts/agent-install.sample.ini)를 사용하세요.
주소는 교사 PC의 IP를 권장합니다. `scripts\deploy-agents.ps1`이 `-LabManagerUrl` 또는
`-DiscoverLabManager`로 이 파일을 자동 생성합니다.

```ini
[Agent]
LabManagerUrl=http://<교사-PC-IP>:5080
```

```powershell
# 학생 PC (관리자 PowerShell, 무인 설치)
.\UpdateAgent.Agent-Setup-<버전>-x64.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
```

명령줄 방식도 계속 지원합니다.

```powershell
.\UpdateAgent.Agent-Setup-<버전>-x64.exe `
  /VERYSILENT /SUPPRESSMSGBOXES /NORESTART `
  /LabManagerUrl=http://<교사-PC-IP>:5080
```

관리자 인증은 기본 비활성이므로 보통 설치 파일에 토큰을 전달할 필요가 없습니다. 인증을 켤 경우 `appsettings.json`의 `LabManager:AdminAuth:Token`(또는 배포 환경 변수)로 설정하고, 토큰은 URL/로그에 남기지 마세요.
새 URL을 지정하지 않으면 기존 URL을 유지합니다.
설치 파일의 전체 옵션과 체크리스트는 [`docs/INSTALLER.md`](docs/INSTALLER.md)를 참고하세요.

#### 서버 연결 상태 확인

- 학생용 상태 창은 10초마다 자동으로 새로고침되며, **서버 연결** 줄에 색상 점과 함께
  `연결됨` / `연결 대기 중` / `오프라인` / `로컬 모드` / `확인 불가`를 표시합니다.
- 끊긴 경우 마지막 연결 시각, 연속 실패 횟수, 마지막 오류를 함께 보여줍니다.
- 트레이 메뉴에도 `서버 연결` 항목과 도움말이 같은 상태를 표시합니다. LabManager 트레이는
  서버 자신이므로 이 항목을 표시하지 않습니다.
- 표시 값은 서비스의 체크인 결과를 로컬 제어 파이프로 읽은 것이며, 상태 창이 서버에 직접
  접속하지는 않습니다. 서비스가 중지됐으면 `확인 불가`/`서비스 중지`로 표시합니다.

MSI는 대안으로 유지됩니다. MSI는 서비스(`C:\Program Files\UpdateAgent\Service`)와 오버레이 헬퍼
(`...\SessionHelper`)를 설치하고, 래퍼가 `%ProgramData%\UpdateAgent\agent.json`에
`Agent:SessionHelperPath`를 포함한 설정을 기록합니다.

```powershell
.\scripts\install-agent-msi.ps1 `
  -MsiPath <MSI 경로> `
  -LabManagerUrl "http://<교사-PC-IP>:5080" `
  -ConfirmMaestro
```

레거시 스크립트 설치는 `install-service.ps1`을 사용하며,
`C:\ProgramData\UpdateAgent\app` 아래에 배치하고 `appsettings.json`을 수정합니다.
세 방식 모두 `scripts\configure-agent.ps1`로 URL/오버레이/DRY RUN을 변경할 수 있습니다.

### 3. 로컬 CLI

관리자 PowerShell에서 실행합니다.

```powershell
dotnet run --project src/UpdateAgent.Cli -- scan
dotnet run --project src/UpdateAgent.Cli -- preflight --confirm-maestro
dotnet run --project src/UpdateAgent.Cli -- run --confirm-maestro
dotnet run --project src/UpdateAgent.Cli -- status
dotnet run --project src/UpdateAgent.Cli -- maestro
```

게시된 CLI를 사용하면 .NET SDK 없이도 실행할 수 있습니다.

```powershell
.\publish\cli\UpdateAgent.Cli.exe preflight --confirm-maestro
.\publish\cli\UpdateAgent.Cli.exe scan
.\publish\cli\UpdateAgent.Cli.exe status
```

| 명령 | 설명 |
|---|---|
| `scan` | WUA 검색 결과를 정책 기준으로 선택/제외 표시 (`--json`, `--optional`, `--drivers`, `--feature-updates`) |
| `preflight` | 관리자 권한·디스크·전원·네트워크·WSUS·Maestro·BitLocker·WU 사용 여부 점검 |
| `run` | 업데이트 작업 시작 (`--dry-run`으로 실제 설치 없이 흐름 검증) |
| `resume` | 재부팅 후 남은 작업 재개 |
| `status` | 현재/최근 작업 상태 |
| `maestro` | Maestro 감지 및 수동 체크리스트 출력 |
| `pause` / `cancel` | 진행 중 작업 일시중지/취소 |

`run` 옵션: `--max-reboots N`, `--optional`, `--drivers`, `--feature-updates`, `--pause-on-user`,
`--no-user-pause`, `--no-overlay`, `--reboot-never`, `--shutdown`, `--dry-run`, `--confirm-maestro`

## 릴리스와 자동 업데이트

버전의 단일 소스는 `Directory.Build.props`의 `<Version>`입니다.
GitHub 저장소(`ahbiyout-all/WinAutoUpdate`)의 최신 릴리스를 조회해 새 버전이 있으면
LabManager 대시보드에 업데이트 팝업을 표시합니다. 설치 파일은 릴리스 자산에서만 받습니다.

```powershell
# 로컬 릴리스: 버전 올림 -> 빌드/테스트 -> 비밀값 검사 -> 커밋/태그/push
.\scripts\github-push.ps1 -Bump patch

# 태그(v*.*.*) push 시 GitHub Actions가 설치 파일을 빌드해 Release에 첨부
```

- 릴리스 자산은 Inno Setup 설치 파일 2개(`*Setup*.exe`)만 허용합니다. MSI는 릴리스 파이프라인에서 생성·첨부하지 않습니다.
- SHA-256은 릴리스 노트에 기록합니다.
- 상세 절차와 문제 해결: [`docs/RELEASE.md`](docs/RELEASE.md)

## 설정

우선순위: 환경 변수 > `%ProgramData%\UpdateAgent\agent.json` (MSI) > `appsettings.json` > 코드 기본값.
학생 서비스는 **명령줄 인수를 구성 소스로 사용하지 않습니다.**
CLI 옵션은 별도로 명령줄 인자를 해석합니다.

### LabManager (`LabManager` 섹션)

| 키 | 기본값 | 설명 |
|---|---|---|
| `DataDirectory` | `C:\ProgramData\UpdateAgent\LabManager` (설치 프로그램 기본) | 데이터/로그 루트. 비어 있으면 개발용 기본 경로 사용 |
| `DatabasePath` | (비어 있음) | SQLite 경로. 비어 있으면 `DataDirectory` 아래 `labmanager.db` |
| `ExpectedAgentVersion` | (비어 있음) | 기대 에이전트 버전. 무결성 판정 표시용 |
| `OnlineThresholdSeconds` | `90` | 온라인 판정 기준 |
| `WakePorts` | `[9, 7]` | WoL 매직 패킷 포트 |
| `WakeRepeatCount` | `3` | WoL 반복 횟수 |
| `Urls` | `http://0.0.0.0:5080` | 수신 주소. 교실별 포트 프리셋 class-a(5080)~class-e(5084) 또는 커스텀 1025-65535 |

### Service (`Agent` 섹션)

| 키 | 기본값 | 설명 |
|---|---|---|
| `LabManagerUrl` | `http://localhost:5080` | 교사 PC 주소 |
| `PollIntervalSeconds` | `30` | 체크인 주기 (최소 15초) |
| `CheckInEnabled` | `true` | `false`면 로컬 전용 |
| `OverlayEnabled` | `true` | 오버레이 사용 여부 |
| `OverlayCompletionHoldSeconds` | `20` | 완료 후 오버레이 유지 시간 |
| `SessionHelperPath` | (비어 있음) | SessionHelper 경로 |
| `ResumeOnStartup` | `true` | 시작 시 남은 작업 자동 재개 |
| `MaxPauseHours` | `0` | 일시중지 최대 시간. `0`이면 OS별 최대값(Win11/10 35일, LTSC/Server 30일), 초과 시 자동 재개 |
| `MaxCommandsPerCheckIn` | `20` | 체크인당 최대 명령 수 |
| `DryRun` | `false` | 실제 설치/재부팅 없이 흐름만 검증 |

환경 변수 예:

```powershell
$env:Agent__LabManagerUrl = "http://192.168.0.10:5080"
```

데이터 경로:

- 학생 PC: `%ProgramData%\UpdateAgent` (`agent.json`, `agent.db`, `resume-marker.json`, `logs\`)
- MSI 배포의 머신 설정은 `agent.json`에만 둡니다.
- `UPDATEAGENT_STATE_PATH`로 Maestro 마커 보조 경로를 지정할 수 있습니다.

## 보안

- 관리자 인증은 기본 비활성입니다. 토큰이 비어 있으면 기존처럼 `/api/*`가 무인증으로 동작하므로
  LabManager API와 대시보드는 랩 LAN에서만 사용하고 외부에 노출하지 마세요.
  방화벽/VLAN 분리가 유일한 경계입니다.
- 학생 PC가 로컬 관리자인 환경에서는 완전한 변조 방지가 불가능합니다.
- **Windows 자동 로그온(선택)**: 로컬 계정만 지원합니다. 암호는 학생 PC의 LSA 비밀(`DefaultPassword`)과 DPAPI(LocalMachine) 보호 파일, LabManager의 DPAPI 보호 `command_secrets`에만 저장되고 서버 명령 본문·감사 로그·텔레메트리에는 남지 않습니다. 다만 LabManager↔에이전트 기본 전송은 인증/TLS가 없는 HTTP이므로 신뢰된 교실 VLAN에서만 사용하고 가능하면 HTTPS를 적용하세요. 작업 종료 시 자동 해제됩니다. 이미 설정된 PC는 계정이 같으면 교사 대시보드의 **자동로그인 설정됨 암호요구 제외** 옵션으로 암호를 다시 요구하지 않고 현재 구성을 유지할 수 있습니다.
- 배포 전 코드 서명 인증서 적용을 권장합니다.

## Maestro Network 7 수동 워크플로

이 앱은 Maestro의 설정/서비스/Windows Update 기능을 변경하지 않습니다.

1. 작업 전: Maestro에서 **매 부팅 자동 복구 → 수동 복구/해제**로 전환합니다.
2. 대시보드의 작업 시작 창에서 **Maestro 복원 보호 해제 확인**을 체크하고 작업을 시작합니다.
3. 업데이트/재부팅이 끝나면 Maestro에서 **현재 상태 저장 → 자동 복구 재설정**을 수행합니다.
4. 대시보드의 작업 상세에서 **보호 해제 확인**, **상태 저장 + 보호 재활성화 확인**을 기록합니다.

앱은 체크리스트와 마커 파일(`resume-marker.json` + 보조 마커)로 재부팅 후 상태를 검증합니다.
Maestro UI/API 자동화는 2단계로 미뤄져 있습니다.

## Phase 0 PoC 체크리스트

배포 전에 아래 항목을 순서대로 확인합니다. 상세 절차와 롤백 방법은 [`docs/PILOT.md`](docs/PILOT.md)에 있습니다.

- [ ] `dotnet build UpdateAgent.sln` 경고 0/오류 0, `dotnet test` 전체 통과
- [ ] 런처 실행: Edge/Chrome 감지, `--app=` 단독 창, 로컬 서버 자동 시작, 대시보드 로드, 창 닫기 후 서버 유지 확인
- [ ] 대표 PC 1대에서 `Cli scan`: 보안/품질 업데이트가 선택되고 드라이버/정의 업데이트는 제외되는지 확인
- [ ] `Cli preflight --confirm-maestro`: 관리자 권한, 디스크, 전원, 네트워크, WSUS, Maestro, WU 사용 여부 점검 결과 확인
- [ ] `Cli run --dry-run`: 스캔 → 설치(모의) → 완료 전이가 정상인지 확인
- [ ] LabManager + Service(DRY RUN) 연동: 에이전트 온라인 등록, 작업 시작, 항목별 진행/감사 로그 확인
- [ ] 시작 명령이 거부되었을 때 서버 작업이 `pending`에 남지 않고 `failed`로 정리되는지 확인
- [ ] 실제 PC 1대 파일럿: Maestro 보호 중지 → 작업 → 재부팅/재개 → 마커 검증 → Maestro 복원
- [ ] 최대 재부팅 횟수(기본 5회)와 사용자 로그온 시 일시중지 동작 확인
- [ ] 오버레이: 전체화면 잠금(마우스·키보드 차단)과 오른쪽 위 알림판 표시, 진행률 정렬, 커서 숨김, 화면의 **업데이트 중지** 버튼(두 번 눌러 확인)으로 서버 명령 작업 중지, 긴급 중단(Ctrl+Shift+U 두 번), 원격 해제, 시작 전 30초 안내 확인
- [ ] Wake-on-LAN: 교사 PC에서 매직 패킷 전송 후 학생 PC 부팅 확인
- [ ] 자동 종료(`--shutdown`/정책) 동작 확인
- [ ] 학생 PC 2~3대에 서비스 배포, 재부팅 후 자동 시작 및 체크인 확인
- [ ] MSI 설치 → 업그레이드 → 제거 반복, `agent.json` 유지 및 데이터 보존 확인
- [ ] MSI 설치 로그에 비밀값이 없는지 확인
- [ ] **에이전트 등록 관리** 창에서 등록된 PC 목록·검색을 확인하고, 테스트 PC를 등록 해제한 뒤 감사 로그에 `agent-delete`가 남고 서비스가 실행 중이면 다음 체크인에 다시 등록되는지 확인
- [ ] **작업 현황 모니터** 버튼으로 별도 창이 열리고 연결 상태가 '실시간 연결'로 표시되는지 확인
- [ ] 모니터에서 대시보드와 동시에 작업 진행/체크인 변경이 즉시 반영되는지 확인 (`--monitor` 바로가기 포함)
- [ ] 방화벽 프리셋 포트(기본 5080) 인바운드, 교사 PC 절전/종료 시 동작 정의
- [ ] 결과 기록 및 롤백 절차(서비스 중지/제거, Maestro 자동 복구 재설정) 문서화

## API 요약

인증: 기본 비활성(선택적). `LabManager:AdminAuth:Token` 설정 시 `/api/admin/*`만 `X-Admin-Token`/`Authorization: Bearer` 필요, `/api/agent/*`·`/api/health`는 공개 — 랩 LAN에서만 사용

| 메서드 | 경로 | 설명 |
|---|---|---|
| GET | `/api/health` | 상태 확인 (인증 없음) |
| POST | `/api/agents/checkin` | 에이전트 체크인/텔레메트리/명령 수신 |
| GET | `/api/admin/overview` | 요약 통계 |
| GET | `/api/admin/agents` | 에이전트 목록 |
| DELETE | `/api/admin/agents/{id}` | 등록 해제(재이미징/폐기 PC 정리, 작업 이력 유지, 감사 로그 `agent-delete` / 대시보드 **에이전트 등록 관리** 창) |
| GET | `/api/admin/agents/{id}` | 에이전트 상세 |
| GET/POST | `/api/admin/agents/{id}/commands` | 명령 이력 조회(`status`=all/active/상태 이름, `from`·`to`·`limit`, `format=csv`)/발행 |
| POST | `/api/admin/agents/{id}/commands/{commandId}/cancel` | 아직 전달 전인 대기 명령 취소 (전달/완료된 명령은 409) |
| GET | `/api/admin/agents/{id}/diagnosis` | 작업 정체 원인 진단 (읽기 전용 판정 목록) |
| POST | `/api/admin/agents/{id}/restart-service` | 에이전트 서비스 재시작 (5초 후 자동) |
| POST | `/api/agents/diagnostics` | 에이전트 진단 ZIP 업로드 (에이전트 전용) |
| GET | `/api/admin/agents/{id}/diagnostics` | 보관된 진단 파일 목록 |
| GET | `/api/admin/agents/{id}/diagnostics/{fileName}` | 진단 파일 다운로드 |
| GET | `/api/admin/agents/{id}/diagnostics/{fileName}/preview` | 진단 ZIP 요약·로그 미리보기 (서버에서 읽기 전용, 항목당 최대 128KB) |
| GET/PUT/DELETE | `/api/admin/agents/{id}/policy` | PC별 정책 조회/저장/초기화 |
| GET | `/api/admin/agents/policies` | 개별 정책을 저장한 PC 목록 |
| POST | `/api/admin/agents/{id}/wake` | Wake-on-LAN |
| POST | `/api/admin/agents/{id}/reboot` | 재부팅 |
| POST | `/api/admin/agents/{id}/shutdown` | 종료 |
| POST | `/api/admin/agents/{id}/unlock` | 오버레이 해제 |
| POST | `/api/admin/agents/{id}/windows-update/pause` | Windows 자체 업데이트를 OS별 숨은 최대 일수까지 일시중지(`days`=0) |
| POST | `/api/admin/agents/{id}/windows-update/resume` | Windows 자체 업데이트 일시중지 해제 |
| GET | `/api/admin/jobs` | 작업 목록 |
| GET | `/api/admin/jobs/{jobId}` | 작업 상세 (항목/사전점검 포함) |
| POST | `/api/admin/jobs/start` | 작업 시작 |
| POST | `/api/admin/jobs/{jobId}/pause` | 일시중지 |
| POST | `/api/admin/jobs/{jobId}/resume` | 재개 |
| POST | `/api/admin/jobs/{jobId}/cancel` | 취소 |
| POST | `/api/admin/jobs/{jobId}/force-stop` | 강제 중단 |
| GET | `/api/admin/jobs/{jobId}/maestro` | Maestro 체크리스트 |
| POST | `/api/admin/jobs/{jobId}/maestro/protection-suspended` | 보호 중지 확인 |
| POST | `/api/admin/jobs/{jobId}/maestro/restored` | 상태 저장/보호 복원 확인 |
| GET/PUT | `/api/admin/policy` | 서버 기본 업데이트 정책 조회/변경 |
| GET | `/api/admin/audit` | 감사 로그(`actor`·`action`·`target` 부분 일치, `from`·`to` UTC 기간, `limit`, `format=csv`) |
| GET | `/api/admin/update` | GitHub Releases 최신 버전 확인 (`force=true`로 캐시 무시, `product=agent|labmanager`) |
| POST | `/api/admin/agents/update` | 선택한 에이전트에 원격 업데이트 명령 발급(`agentIds`) |
| GET | `/api/admin/live` | 모니터용 SSE 스트림 (`text/event-stream`, 변경 시 즉시 + 15초 하트비트) |
| POST | `/api/admin/agents/{agentId}/integrity/baseline` | 에이전트 구성 지문 기준선 저장/재설정 |
| GET | `/api/admin/agents/{agentId}/installed-updates` | 마지막으로 확인한 설치 업데이트 목록(제거 가능 여부 포함) |
| POST | `/api/admin/agents/{agentId}/installed-updates/scan` | 에이전트에 설치 목록 확인 요청 |
| POST | `/api/admin/agents/{agentId}/installed-updates/remove` | 선택한 설치 업데이트 제거 요청(`items`) |
| POST | `/api/admin/agents/{agentId}/power-schedule` | 예약 전원 규칙 배포(`rules`, `overwrite`) |
| POST | `/api/admin/agents/{agentId}/power-schedule/clear` | 예약 전원 규칙 초기화 |
| GET | `/api/admin/power/profiles` | 교실 프리셋 목록 |
| POST | `/api/admin/power/profiles/apply` | 교실 프리셋 적용(`profile`, `agentIds`, `overwrite`) |
| POST | `/api/admin/power/wake-roster` | 명단 CSV 기반 WOL(`csv`) |
| GET | `/api/admin/reports/jobs` | 작업 보고서 조회(기간·제한 파라미터) |

## 현재 제한 사항 / 2단계

- 기능 업데이트(OS 업그레이드)는 WU가 배포한 항목만 설치합니다. ISO 기반 업그레이드와 `TargetReleaseVersion` 정책 우회는 지원하지 않습니다.
- Maestro 연동은 수동 체크리스트 + 마커 검증만 지원합니다. 벤더 API/UI 자동화는 2단계입니다.
- MSI 설치 프로그램은 제공되지만, 상승된 VM/실 PC에서 설치·업그레이드·제거 검증이 아직 필요합니다. 에이전트 원격 업데이트는 Inno Setup 설치 파일을 사용합니다.
- 다중 랩 통합 대시보드와 외부 원격 접속은 범위 밖입니다.
- 드라이버 업데이트는 기본 제외입니다.
- 설치 업데이트 제거는 "제거 가능"으로 판정한 항목만 허용합니다. WUA가 허용한 항목은 WUA로, 최신 누적 업데이트처럼 WUA가 막아도 CBS 패키지가 설치 완료인 항목은 DISM으로 제거합니다. 드라이버·기능 업데이트(OS 업그레이드)·서비스 스택은 제거하지 않으며, 제거한 업데이트는 다시 설치해야 복구됩니다.

## 라이선스

내부 사용 목적. 별도 라이선스 정책을 정하세요.