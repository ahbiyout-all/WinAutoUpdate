# WinAutoUpdate PowerController — C# 완전 재작성 이식

## 목적과 범위

`C:\Users\user\Downloads\powercontroller-python`(Python/Tkinter, `APP_VERSION=2.9.2`)을 **수정하지 않고**
이식 소스로만 사용해, 현재 WinAutoUpdate 저장소에 C#로 다시 구현했습니다.
제품명·서비스명·파일명·설정 경로는 `WinAutoUpdate`로 통일했고, 기존 와이어 프로토콜은
호환을 위해 그대로 유지했습니다.

| 계층 | 프로젝트 | 역할 |
|---|---|---|
| 핵심 | `src/WinAutoUpdate.PowerController.Core` | JSON/서명·암호, 스케줄 판정, `request_id` 원장, 회신 상관, 명단/프리셋, 저장소, WOL |
| 에이전트 | `src/WinAutoUpdate.PowerController.Agent` | 학생 PC Windows 서비스. TCP 9988 수신, UDP 9985 우회 수신, UDP 9986 비콘/허브, 스케줄 실행, 전원 동작 |
| 지휘 | `src/WinAutoUpdate.PowerController.Commander` | 교사 PC CLI. 대상 병렬 전송, 실패 원장·재시도, WOL, 명단/프리셋 배포 |
| 테스트 | `tests/UpdateAgent.Tests/PowerController` | C# 포토콜·원장·스케줄·저장 롤백·TCP ACK 검증 |

Python Tkinter 화면(위젯 투명도, 폰트, 정각 채임 등)은 1:1로 옮기지 않았습니다.
해당 상태 표시는 기존 WinAutoUpdate 데스크톱/트레이 체계가 담당하고, 이번 이식은
**수신 에이전트·네트워크 프로토콜·원격 지휘·스케줄 엔진 전체**를 C#로 재작성한 범위입니다.

## WinAutoUpdate 제품 통합 (2026-11-30)

정적 감사에서 확인한 충돌을 반영해, 아래 기능만 **기존 WinAutoUpdate 경로에 통합**했습니다.
독립 에이전트/Commander는 와이어 호환 검증용 레퍼런스로 남기고 제품 설치 경로에서는 사용하지 않습니다.

| 선별 | 통합 위치 | 방식 |
|---|---|---|
| 예약 전원 규칙·교실 프리셋 | `UpdateAgent.Service` + `LabManager` | 기존 체크인 명령 `applyPowerSchedule`/`clearPowerSchedule`로 배포. 결과·ack·idempotency·만료는 기존 `CommandExecutor`/`LabStore` 재사용 |
| 스케줄 판정 | `WinAutoUpdate.PowerController.Core.ScheduleEngine` | `daily/weekly/once/interval`, 요일·시각 판정을 그대로 재사용 |
| 명단 기반 WOL | `LabManager` | `LabRosterParser`로 행별 MAC/IP를 읽어 기존 `WakeOnLanService`에 전달. 기존의 단일 `--mac` 재사용 문제를 해소 |
| 안전 게이트 | `UpdateAgent.Service` | `UpdateJobRunner.IsRunning`, `IRebootManager.ProbeRebootPending()`가 참이면 실행 차단 |
| 재부팅/종료 실행 | 기존 `IRebootManager` | 지연 최소 10초, 사유 기록, 취소 규칙을 업데이트 재부팅과 동일하게 적용 |
| 토큰/감사 | 기존 미들웨어 | 모든 신규 API는 `/api/admin` 아래이며 관리자 토큰·고정 시간 비교·감사 로그를 재사용 |

**제외한 기능**: `lock`, `logout`, `screenOff`, `alarm`, `pre_command`, 임의 토큰 설정,
공개 HMAC 키 기반 자체 서명 채널, UDP 9986 비콘. 세션 0 서비스에서 사용자 세션을
제어할 수 없거나 기존 보안 모델과 충돌하기 때문입니다. `idle_only`는
"대화형 사용자가 로그온하지 않음"으로 보수적으로 해석합니다(세션 0에서는 정확한
사용자 유휴 시간을 얻을 수 없음).

### 관리자 API

```text
POST /api/admin/agents/{agentId}/power-schedule        { rules: [...], overwrite: true }
POST /api/admin/agents/{agentId}/power-schedule/clear
GET  /api/admin/power/profiles
POST /api/admin/power/profiles/apply                   { profile, agentIds?: [], overwrite?: true }
POST /api/admin/power/wake-roster                      { csv: "seat_no,ip,mac,hostname,..." }
```

- 규칙 필드는 와이어 호환을 위해 `time`, `days`, `mode`, `grace_period_sec`, `idle_only` 등
  snake_case를 유지합니다. 허용 동작은 `shutdown`/`reboot` 두 가지뿐이며, 그 외는 400으로 거부합니다.
- 프리셋 적용 시 세션 UI가 필요한 규칙(`alarm`, `lock`)은 자동으로 제외하고 건수를 응답합니다.
- 새 포트/방화벽 규칙은 없습니다. 학생 PC는 기존 체크인만 사용합니다.

### 관련 파일

- `src/UpdateAgent.Shared/Models/PowerScheduleModels.cs` — DTO + 허용 동작 검증
- `src/UpdateAgent.Service/Scheduling/PowerScheduleStore.cs` — 원자적 저장 + 실패 롤백
- `src/UpdateAgent.Service/Scheduling/PowerScheduleWorker.cs` — 15초 주기 실행 + 안전 게이트
- `src/UpdateAgent.Service/Commands/CommandExecutor.cs` — 신규 두 명령 처리
- `src/UpdateAgent.LabManager/Program.cs` — 위 API 5개
- `%ProgramData%\UpdateAgent\power-schedule.json` — 에이전트 규칙 저장 위치

## 와이어 호환 규칙

- 포트: TCP `9988`(명령/ACK), UDP `9985`(우회 수신·회신), UDP `9986`(비콘/ACK 허브).
- 최대 ACK `65536` bytes, `HUB_FALLBACK_WAIT=0.35s`, `BEACON_TTL_SEC=90`, `REQUEST_LEDGER_TTL_SEC=600`.
- TCP 연결/전송이 성공했는데 ACK가 비었거나 파싱 실패면 **UDP 재전송 없이**
  `success=true, ack_confirmed=false`를 반환합니다.
- TCP 연결/전송 자체가 실패한 경우에만 UDP 9985 우회 채널을 사용합니다.
- 모든 요청에 `target_ip`와 `request_id`를 강제 주입한 뒤 HMAC 재서명합니다.
- 회신은 `request_id`·`target_ip` 누락/불일치와 `reply_to` 불일치를 모두 거부합니다.
- 변경형 action의 idempotency 키는 `(action, target_ip, auth_token, master_key, client_ip)`에 바인딩됩니다.
  ID가 없으면 `req-` + `SHA256(client_ip|canonical_json)[:24]`를 발급합니다.
- `register_schedule`/`clear_schedules`는 디스크 저장 성공 후 ACK를 보내고, 저장 실패 시
  메모리 상태를 롤백한 뒤 `success:false`를 회신합니다.
- `immediate_power`는 ACK를 먼저 보낸 뒤 약 1.2초 지연해 실행합니다.
- HMAC 기본 키는 호환을 위해 `PowerController_v2.9.1_Enterprise_SecKey_2026`을 유지합니다.
  제품 브랜드만 `WinAutoUpdate`입니다.

Canonical JSON은 Python `json.dumps(sort_keys=True, ensure_ascii=False)`와 동일하게
구분자 `, ` / `: `를 사용하며, C# 구현은 Python 계산값과 같은 HMAC 테스트 벡터를 통과합니다.

## 설정과 데이터

| 항목 | 경로 |
|---|---|
| 서비스 설정 | `%ProgramData%\WinAutoUpdate\powercontroller.json` (`WinAutoUpdatePowerController` 섹션) |
| 예약 규칙 | `%ProgramData%\WinAutoUpdate\PowerController\winautoupdate.power.rules.json` |
| 에이전트 설정 | `%ProgramData%\WinAutoUpdate\PowerController\winautoupdate.power.settings.json` |
| 실패 원장(CLI) | `%ProgramData%\WinAutoUpdate\PowerCommander\failure-journal.json` |
| 로그 | `%ProgramData%\WinAutoUpdate\logs\powercontroller-*.log` |
| 마스터 키 | `WINAUTOUPDATE_POWER_MASTER_KEY` 환경 변수 → `POWER_TIMER_MASTER_KEY` → `power_master_key.txt` → 기본값 |

## 빌드·검증·게시

```powershell
dotnet build UpdateAgent.sln -c Release --nologo
dotnet test tests\UpdateAgent.Tests\UpdateAgent.Tests.csproj -c Release --no-build --nologo
powershell -File scripts\publish.ps1
```

게시 산출물:

- `publish\agent\powercontroller\WinAutoUpdate.PowerController.Agent.exe`
- `publish\labmanager\powercontroller\WinAutoUpdate.PowerController.Commander.exe`

Inno/MSI 설치 스크립트에는 아직 포함하지 않았습니다. 위 두 폴더를 대상 PC에 복사한 뒤
아래 서비스 등록 절차를 사용합니다.

## 학생 PC 서비스 등록(관리자 PowerShell)

```powershell
$dir = 'C:\Program Files\WinAutoUpdate\PowerController'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
Copy-Item .\publish\agent\powercontroller\* $dir -Recurse -Force

sc.exe create WinAutoUpdatePowerController binPath= "$dir\WinAutoUpdate.PowerController.Agent.exe" start= auto
sc.exe description WinAutoUpdatePowerController "WinAutoUpdate Power Controller receiver"
sc.exe start WinAutoUpdatePowerController

New-NetFirewallRule -DisplayName 'WinAutoUpdate PowerController TCP 9988' -Direction Inbound -Protocol TCP -LocalPort 9988 -Action Allow -Profile Domain,Private
New-NetFirewallRule -DisplayName 'WinAutoUpdate PowerController UDP 9985' -Direction Inbound -Protocol UDP -LocalPort 9985 -Action Allow -Profile Domain,Private
New-NetFirewallRule -DisplayName 'WinAutoUpdate PowerController UDP 9986' -Direction Inbound -Protocol UDP -LocalPort 9986 -Action Allow -Profile Domain,Private
```

교사 PC에서는 Commander가 UDP 9986 허브를 바인딩하므로 inbound UDP 9986 규칙이 필요합니다.
이미 같은 PC에서 에이전트 서비스가 9986을 점유 중이면 Commander는 허브 없이 직접 채널로만 동작합니다.

## Commander 사용 예

```powershell
$cmd = '.\publish\labmanager\powercontroller\WinAutoUpdate.PowerController.Commander.exe'

& $cmd status --ip 192.168.0.10 --token lab-token
& $cmd power --mode reboot --file lab.csv --token lab-token --force
& $cmd schedule --ip 192.168.0.10 --rules .\rules.json --overwrite --token lab-token
& $cmd profile --profile profile_standard_day --ip 192.168.0.10 --overwrite --token lab-token
& $cmd set-token --ip 192.168.0.10 --new-token new-token --master-key '<master-key>'
& $cmd query-token --ip 192.168.0.10 --master-key '<master-key>'
& $cmd wol --mac AA:BB:CC:DD:EE:FF --file lab.csv --stagger 250
& $cmd failures
& $cmd retry --parallel 8
```

`--ip`는 반복 가능하고 `--file <roster.csv>`는 `seat_no,ip,hostname,mac,group,row,col,memo` 열 별칭을
지원합니다. `set-token` 대신 `token`, `reset-token` 명령도 사용할 수 있습니다.

## 전원 동작과 네이티브 DLL

`PowerExecNative.dll`이 있으면 P/Invoke로 종료·재부팅·절전·최대절전·로그오프를 실행하고,
없으면 `shutdown.exe`/`rundll32.exe`/`user32.dll` 기반 managed fallback을 사용합니다.
`NetBeaconEngine.dll`, `ScheduleCrypto.dll`은 바이너리를 보유하지 않아 C# 포트는
managed HMAC·비콘 구현을 기본 경로로 사용합니다. 서명 해석은 파이썬 폴백과 바이트 단위로 일치합니다.

## 검증 결과

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test ... -c Release`: **621개 통과**, 실패 0, 건너뜀 0(통합 테스트 9개 포함).
- 추가 테스트: Python HMAC 정합, 봉투 암호 변조 거부, TCP ACK 확인/미확인, 동시 중복 실행 1회,
  문맥 바인딩 원장, 회신 상관 거부, 요일/interval 스케줄, 저장 실패 롤백, WOL 102바이트,
  CSV 명단 파싱, 허용 동작 선별, 업데이트/재부팅 대기 중 실행 차단, 프리셋 필터링.
- `git diff --check`: 공백 오류 0.

## 남은 검증 과제

- 50대 동시 배포·재부팅·방화벽 우회 E2E는 이 환경에서 수행할 수 없습니다.
- 실제 `NetBeaconEngine.dll`/`ScheduleCrypto.dll` 바이너리 로드 검증은 미보유로 생략했습니다.
- Inno/MSI 인스톨러에 PowerController 폴더를 포함하는 작업은 별도 릴리스에서 다룹니다.
