# WinAutoUpdate PowerController — 선별 포트 및 와이어 호환 참조 도구

## 목적과 범위

`<원본 소스 폴더>\powercontroller-python`(Python/Tkinter, `APP_VERSION=2.9.2`)을 **수정하지 않고**
이식 소스로만 사용해 C#로 재작성했습니다. 저장소/네임스페이스/와이어 식별자는 `WinAutoUpdate`를 쓰지만,
**제품명·서비스명·데이터 경로는 기존 `UpdateAgent` 체계를 그대로 유지**합니다.

> **읽기 먼저**: 독립 `PowerController.Agent`/`Commander`는 와이어 호환 검증용 참조 도구입니다.
> 제품 PC에는 설치하지 않고, 포트 9988/9985/9986도 열지 않습니다.
> 제품에 통합된 기능은 아래 "제품 통합" 섹션의 `shutdown`/`reboot` 예약 전원뿐입니다.
> Tkinter UI, 자체 서명 채널, 세션 UI 동작, 실 PC 50대 E2E, 네이티브 DLL 로드는
> 이식/검증 범위에서 제외되었습니다.

| 계층 | 프로젝트 | 역할 |
|---|---|---|
| 핵심 | `src/WinAutoUpdate.PowerController.Core` | JSON/서명·암호, 스케줄 판정, `request_id` 원장, 회신 상관, 명단/프리셋, 저장소, WOL |
| 에이전트 | `src/WinAutoUpdate.PowerController.Agent` | 참조 구현: 학생 PC 서비스 역할(제품 PC에는 설치하지 않음). TCP 9988 수신, UDP 9985 우회 수신, UDP 9986 비콘/허브, 스케줄 실행, 전원 동작 |
| 지휘 | `src/WinAutoUpdate.PowerController.Commander` | 교사 PC CLI. 대상 병렬 전송, 실패 원장·재시도, WOL, 명단/프리셋 배포 |
| 테스트 | `tests/UpdateAgent.Tests/PowerController` | C# 포토콜·원장·스케줄·저장 롤백·TCP ACK 검증 |

Python Tkinter 화면(위젯 투명도, 폰트, 정각 채임 등)은 1:1로 옮기지 않았습니다.
상태 표시는 기존 UpdateAgent 데스크톱/트레이 체계가 담당합니다. 위 표의 에이전트/지휘 계층은
**참조 구현**이며, 제품 실행 경로가 아닙니다.

## WinAutoUpdate 제품 통합 (2026-11-30)

정적 감사에서 확인한 충돌을 반영해, 아래 기능만 **기존 WinAutoUpdate 경로에 통합**했습니다.
독립 에이전트/Commander는 와이어 호환 검증용 레퍼런스로 남기고 제품 설치 경로에서는 사용하지 않습니다.

| 선별 | 통합 위치 | 방식 |
|---|---|---|
| 예약 전원 규칙·교실 프리셋 | `UpdateAgent.Service` + `LabManager` | 기존 체크인 명령 `applyPowerSchedule`/`clearPowerSchedule`로 배포. 결과·ack·idempotency·만료는 기존 `CommandExecutor`/`LabStore` 재사용 |
| 스케줄 판정 | `WinAutoUpdate.PowerController.Core.ScheduleEngine` | `daily/weekly/once` 요일·시각 판정 재사용. `interval`은 원본대로 `Time`을 무시하고 생성 시각 기준 분 단위로 판정 |
| 명단 기반 WOL | `LabManager` | `LabRosterParser`로 행별 MAC/IP를 읽어 기존 `WakeOnLanService`에 전달. 기존의 단일 `--mac` 재사용 문제를 해소 |
| 안전 게이트 | `UpdateAgent.Service` | `UpdateJobRunner.IsRunning`, `IRebootManager.ProbeRebootPending()`, 로그온 사용자를 확인하고 **유예 시간 만료 직전에 다시 확인** |
| 재부팅/종료 실행 | 기존 `IRebootManager` | 지연 최소 10초, 사유 기록, 취소 규칙을 업데이트 재부팅과 동일하게 적용 |
| 감사 | 기존 감사 로그 | 모든 신규 API는 `/api/admin` 아래이며 기존 감사 로그를 재사용합니다. 앱 토큰 인증은 없습니다(v0.1.54~) |

**통합 서비스 경로에서 제외한 기능**: `lock`, `logout`, `screenOff`, `alarm`, `pre_command`, 임의 토큰 설정,
공개 HMAC 키 기반 자체 서명 채널, UDP 9986 비콘. 세션 0 서비스에서 사용자 세션을
제어할 수 없거나 기존 보안 모델과 충돌하기 때문입니다. 아래 와이어 호환용 레퍼런스
에이전트/Commander는 원본 2.9.2의 전체 명령·프리셋을 검증 목적으로 유지하므로 제품 경로에
설치하거나 운영에 사용하지 않습니다(`README.md`의 격리 실험실 경고 참조).
`idle_only`는
"대화형 사용자가 로그온하지 않음"으로 보수적으로 해석합니다(세션 0에서는 정확한
사용자 유휴 시간을 얻을 수 없음).

자아성찰 감사(2026-11-30)에서 확인해 수정한 항목:

- `interval` 규칙이 `Time` 게이트와 밀리초 모듈로 연산 때문에 15초 워커에서 사실상 발화하지 않던 문제를
  분 단위 슬롯 판정으로 변경했습니다. 발화 슬롯은 규칙과 함께 디스크에 저장해 재시작 후 중복을 막습니다.
- 손상된 `power-schedule.json`이 서비스 전체 기동 실패를 유발하지 않도록 `.bad`로 격리하고 유효한 규칙만 복원합니다.
- ID를 생략한 규칙은 내용 기반 결정적 ID를 부여하고, 같은 ID 재전송은 upsert로 처리해 중복 전원 동작을 막습니다.
- 저장 실패 시 메모리 변경을 롤백하며, 저장 실패 시에만 같은 슬롯 재시도를 허용합니다.

2차 심층 감사(2026-11-30)에서 추가로 확인해 수정한 항목:

- `overwrite=true` 재적용이 실행 이력을 지워 `once` 규칙이 부활하던 문제를 수정했습니다.
  append/overwrite 모두 ID별로 `FiredSlot`/`LastExecuted`/`IsActive`를 승계하고, 내용이 같은 재전송은 변경 0건으로 응답합니다.
- 일시적 파일 잠금/권한 오류를 손상 JSON으로 오인해 기존 격리본을 덮어쓰던 문제를 수정했습니다.
  `JsonException`만 격리하고 격리 파일에는 고유 접미사를 붙입니다.
- 종료 예약 후 상태 저장을 하던 순서를 바꿔 **디스크 슬롯 확정 후 전원 동작**을 예약합니다.
  상태 저장이 실패하면 종료를 예약하지 않습니다. 3차 감사에서 예약 자체가 실패한 경우는
  슬롯을 되돌려 다음 틱에 재시도하도록 세분화했습니다(예약 성공 후 취소만 슬롯 유지).
- 결과 ACK는 실제 변경 건수만 반영합니다(무변경은 "변경 사항 없음" 성공 응답).
- Python 원본 호환 `time=""` interval 규칙을 허용하고, 생성 시각은 `DateTimeOffset` 기준 절대 시간으로
  계산해 DST 전환에서 슬롯이 중복되거나 누락되지 않습니다. 생성 시각이 바뀌면 이전 슬롯을 폐기합니다.
- `grace_period_sec`가 대기 시간과 최종 예약에 이중으로 더해지던 문제를 수정했습니다.
  대기는 `grace-10초`, 최종 예약은 최소 10초로 총 경고 시간이 `grace`가 됩니다.
- 유예 중 규칙이 바뀌면 지문 불일치로 실행을 건너뜁니다(예약 시점 조건으로 종료하지 않음).

3차 심층 감사(2026-11-30)에서 추가로 확인해 수정한 항목:

- 잘못된 JSON payload가 기본 정책·기본 지연으로 fail-open 되던 문제를 막고, 파싱 실패는 명령 실패로 응답합니다.
- 처리 완료 명령 ID를 배치가 끝나기 전·취소 시에도 저장해 재시작 후 이미 실행한 명령이 재실행되지 않습니다.
- 변경 건수가 0이어도 디스크에 다시 써서 이전 저장 실패나 파일 삭제가 영속화되지 않습니다.
- `ReleaseSlot`으로 실행 실패·취소 시 슬롯을 되돌리고, 만료 시점에 규칙을 다시 읽어 `Clear`/교체를 반영합니다.
- `RebootDelay.Normalize`로 지연을 `shutdown.exe /t` 범위(10~315360000초)로 제한하고 ACK도 정규화 값을 사용합니다.
- 일반 작업 취소는 `shutdown.exe /a`를 호출하지 않습니다(강제 중단에서만 호출).
- 명단 WOL API는 1,000,000자·200대 상한을 적용합니다.
- Core `ScheduleEngine`의 interval을 Python의 `diff_seconds//60` 규칙으로 맞추고,
  `created_at`이 없는 재전송은 기존 생성 시각을 승계해 위상 초기화를 막습니다.
- canonical JSON의 float 표기·비BMP 키 정렬, 미확인 ACK 원장 캐시, 비콘 서명의 원문 검증을
  Python 2.9.2와 일치시켰습니다.

4차 심층 감사(2026-12-03)에서 추가로 확인해 수정한 항목:

- 예약 전원을 **영속 desired-state 명령**으로 바꿨습니다. 기존 12시간 TTL 때문에 오프라인 PC가
  규칙을 받지 못하던 문제를 막고, 새 Apply/Clear 발급 시 이전 미전달 명령을 `Rejected`로 대체해
  오래된 규칙이 나중에 적용되는 순서 역전을 방지합니다. 7일 정리는 유효한 미전달 전원 명령만 보존합니다.
- `reboot`/`shutdown`/`unlockInput`은 발급 후 10분, `StartJob`은 12시간으로 명령 타입별 TTL을
  분리했습니다. 늦게 연결된 PC가 한참 뒤 재부팅되는 것을 막습니다.
- `AgentInfo.SupportedCommandTypes`/`CommandCapabilities`로 구버전 에이전트에 신규 명령을 보내지
  않습니다. 발급 API는 409/건너뜀, 체크인은 남아 있던 미지원 명령을 거부합니다.
- 에이전트가 체크인 응답의 `serverTime`으로 오프셋을 계산해 로컬 시계가 틀어져도 서버 TTL 기준으로
  명령 만료를 판정합니다.
- `Pending` 작업 취소를 서버에서 즉시 `Cancelled`로 반영하고, 미전달/미확정 `StartJob`을 거부하며,
  이미 전달된 명령에는 `CancelJob`을 함께 보냅니다.
- 체크인/명령 결과/작업 상세의 null·과도한 문자열을 거부·절단하고, 작업 항목 수와 Kestrel 본문을
  제한해 대시보드 렌더링과 DB 팽창을 막습니다.
- 에이전트 삭제 시 미전달 명령과 미발송 롤아웃을 함께 정리하고, `GetAgentAsync`를 단건 조회로 바꿨습니다.
- 평문 HTTP·무인증 LAN 사칭·`MachineGuid` 복제·90초 stale vs 300초 백오프의 잔여 위험을
  `DEPLOYMENT.md` 9-A에 문서화했습니다.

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

- `src/UpdateAgent.Shared/Models/PowerScheduleModels.cs` — DTO + 허용 동작/텍스트 상한 검증
- `src/UpdateAgent.Shared/Compatibility/CommandCapabilities.cs` — 신규 명령 지원 여부 판정
- `src/UpdateAgent.LabManager/Services/CommandPolicy.cs` — 명령 타입별 TTL/영속 정책
- `src/UpdateAgent.LabManager/Services/JobDetailGuard.cs` — 작업 상세 null/길이/개수 정규화
- `src/UpdateAgent.Service/Scheduling/PowerScheduleStore.cs` — 원자적 저장 + 실패 롤백
- `src/UpdateAgent.Service/Scheduling/PowerScheduleWorker.cs` — 15초 주기 실행 + 안전 게이트
- `src/UpdateAgent.Service/Commands/CommandExecutor.cs` — 신규 두 명령 처리 + 서버 시각 만료 판정
- `src/UpdateAgent.LabManager/Program.cs` — 위 API 5개 + capability 게이팅
- `src/UpdateAgent.LabManager/Storage/LabStore.cs` — 영속 명령/대체/정리, 단건 에이전트 조회
- `%ProgramData%\UpdateAgent\power-schedule.json` — 에이전트 규칙 저장 위치

## 와이어 호환 규칙

- 포트: TCP `9988`(명령/ACK), UDP `9985`(우회 수신·회신), UDP `9986`(비콘/ACK 허브).
- 최대 ACK `65536` bytes, `HUB_FALLBACK_WAIT=0.35s`, `BEACON_TTL_SEC=90`, `REQUEST_LEDGER_TTL_SEC=600`.
- TCP 연결/전송이 성공했는데 ACK가 비었거나 파싱 실패면 **UDP 재전송 없이**
  `success=true, ack_confirmed=false`를 반환하며, 명시적 `request_id`가 있으면 미확인 결과도
  원장에 저장해 같은 ID 재호출 시 `(cached)` 응답을 반환합니다.
- TCP 연결/전송 자체가 실패한 경우에만 UDP 9985 우회 채널을 사용합니다.
- 모든 요청에 `target_ip`와 `request_id`를 강제 주입한 뒤 HMAC 재서명합니다.
- 회신은 `request_id`·`target_ip` 누락/불일치와 `reply_to` 불일치를 모두 거부합니다.
- 변경형 action의 idempotency 키는 `(action, target_ip, auth_token, master_key, client_ip)`에 바인딩됩니다.
  ID가 없으면 `req-` + `SHA256(client_ip|canonical_json)[:24]`를 발급합니다.
- `register_schedule`/`clear_schedules`는 디스크 저장 성공 후 ACK를 보내고, 저장 실패 시
  메모리 상태를 롤백한 뒤 `success:false`를 회신합니다.
- `immediate_power`는 ACK를 먼저 보낸 뒤 약 1.2초 지연해 실행합니다.
- HMAC 기본 키는 원본 `_DEFAULT_CRYPTO_KEY`와 동일한 호환 상수를 사용합니다(문서에는 평문을 적지 않습니다).
  제품 브랜드만 `WinAutoUpdate`입니다.

Canonical JSON은 Python `json.dumps(sort_keys=True, ensure_ascii=False)`와 동일하게
구분자 `, ` / `: `를 사용합니다. 3차 감사에서 float 표기(`1.0`, `1e-07`, `1e+20`, `-0.0`)와
비BMP 키의 코드 포인트 정렬까지 Python 계산값과 일치시키고 5개 HMAC 벡터를 테스트합니다.

## 설정과 데이터

### 제품 경로 (UpdateAgent) — 운영 대상

| 항목 | 경로 |
|---|---|
| 예약 규칙 | `%ProgramData%\UpdateAgent\power-schedule.json` (손상 시 `.bad`로 격리) |
| 인증 | 관리자 인증은 기본 비활성(선택적 `AdminAuth.Token`, `/api/admin/*`만 보호). LabManager URL은 `%ProgramData%\UpdateAgent\agent.json`, LabManager `appsettings.json`에 기록 |
| 로그 | `%ProgramData%\UpdateAgent\logs` |
| 통신 | 교사 PC 프리셋 포트(기본 5080) + 학생 PC 기존 체크인 명령. **새 포트/마스터 키 없음** |

### 참조 도구 전용 — 제품 설치에서는 사용하지 않음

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

이 폴더들은 **참조 도구 전용**입니다. `build-inno.ps1`이 스테이징에서 제외하고,
LabManager Inno 스크립트도 `powercontroller`를 설치하지 않습니다. 제품 PC에는
`UpdateAgentService`와 기존 체크인 명령만 사용하세요.

## 참조 도구 실험실 전용 — 학생 PC 서비스 등록(관리자 PowerShell)

> **경고**: 아래 절차는 와이어 호환 검증을 위한 격리 실험실에서만 사용합니다.
> 제품 PC에 서비스를 등록하거나 포트 9988/9985/9986을 열지 마세요.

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

아래 `--token`·`set-token`은 참조 도구(원본 프로토콜) 전용 인수이며, WinAutoUpdate 제품 경로에는 앱 토큰이 없습니다.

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
- `dotnet test ... -c Release`: **665개 통과**, 실패 0, 건너뜀 0(예약 전원 통합 테스트와
  2~4차 감사 회귀 테스트 포함). 수치는 2026-12-03 4차 심층 감사 수정 시점 기준이며,
  최종 값은 CI 실행 출력을 기준으로 합니다.
- 추가 테스트: Python HMAC 정합, 봉투 암호 변조 거부, TCP ACK 확인/미확인, 동시 중복 실행 1회,
  문맥 바인딩 원장, 회신 상관 거부, 요일/interval 스케줄, 저장 실패 롤백, WOL 102바이트,
  CSV 명단 파싱, 허용 동작 선별, 업데이트/재부팅 대기 중 실행 차단, 프리셋 필터링,
  15초 틱 interval 발화, 결정적 ID/중복 거부, 손상 JSON 격리, 발화 슬롯 영속화.
- `git diff --check`: 공백 오류 0.

## 남은 검증 과제

- 50대 동시 배포·재부팅·방화벽 우회 E2E는 이 환경에서 수행할 수 없습니다.
- 실제 `NetBeaconEngine.dll`/`ScheduleCrypto.dll` 바이너리 로드 검증은 미보유로 생략했습니다.
- 제품 Inno/MSI 인스톨러에는 참조 도구를 포함하지 않습니다(스테이징에서 제외 검증).
- 신규 예약 전원 API의 실 PC 50대 적용/해제·WOL 명단 E2E는 별도 파일럿에서 확인해야 합니다.
