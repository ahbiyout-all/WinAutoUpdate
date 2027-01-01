# 50대 랩 배포 런북 (학생 PC ≈50대 + 교사 PC 1대)

> **v0.1.54부터 앱의 토큰 인증이 제거되었습니다.** 아래 문서에 남아 있는 토큰 관련 절차/설명은
> 과거 버전(v0.1.53 이하)의 기록이며 현재 버전에는 적용되지 않습니다. 현재 버전은 관리자/에이전트
> 토큰 설정 없이 동작하므로, 랩 LAN에서만 접근하도록 방화벽과 네트워크를 제한하세요.

이 문서는 설계한 **허브-스포크 연결 방식**을 실제로 배포하는 절차입니다.
학생 PC는 교사 PC를 향해서만 폴링하고, 교사 PC만 프리셋 포트(기본 TCP 5080) 인바운드를 엽니다.
학생 PC에는 인바운드 방화벽 규칙이 필요하지 않습니다.

- 개발자: AhBiYout / GitHub: <https://github.com/ahbiyout-all> / 블로그: <https://ahbiyoutvibe.blogspot.com/>
- 1대 파일럿은 [`PILOT.md`](PILOT.md), 설치 프로그램 옵션은 [`INSTALLER.md`](INSTALLER.md),
  공통 Guard DLL 규칙은 [`PURE-DLL.md`](PURE-DLL.md) 참고

## 0-A. 50대 부하 리허설 런북 (`scripts/load-rehearsal.ps1`)

`scripts/load-rehearsal.ps1`은 **실제 LabManager 인스턴스**에 대해 실제
`POST /api/agents/checkin` 요청(camelCase DTO)을 보내
체크인 경로의 동시성·지연·실패 복구를 측정합니다. 기본 50개 가상 에이전트 ID는
스크립트가 생성합니다. **합성 리허설이며 실 PC 50대 증명이 아닙니다.**
학생 PC 설치, WUA 스캔/설치, 재부팅/재개, 오버레이, Maestro 마커는 이 스크립트가
확인하지 않으므로 [파일럿 체크리스트](PILOT.md)와 7장 검증을 별도로 수행해야 합니다.
기능 업데이트 정책은 시작하지 않습니다.

### 실행 명령

```powershell
# 기본: 50대, 30초, 5초 간격, 동시성 10
.\scripts\load-rehearsal.ps1 `
  -LabManagerUrl "http://127.0.0.1:5080" `
  -OutputPath ".\deploy\load-rehearsal\load-rehearsal-report.json"

# 관리자 API까지 확인: 소수의 합성 작업 시작/취소 + SSE 재연결 확인
.\scripts\load-rehearsal.ps1 `
  -LabManagerUrl "http://<교사-PC-IP>:5080" `
  -AgentCount 50 -DurationSeconds 60 -IntervalSeconds 5 -MaxConcurrency 10

# 네트워크 사전 점검만 생략
.\scripts\load-rehearsal.ps1 -SkipPreflight
```

`-SkipPreflight`는 `GET /api/health`만 건너뜁니다. 서버가 꺼져 있으면 즉시 중단됩니다.
Ctrl+C로 취소할 수 있고, 취소 신호를 정상 취소로 변환해 보고서를 기록합니다.
하드 타임아웃은 `DurationSeconds + RequestTimeoutSeconds + 30`초이며,
요청별 제한은 `RequestTimeoutSeconds`(기본 10초)입니다.

가상 에이전트 ID는 실행마다 바뀌지 않는 `rehearsal-pc-000`~`049`를 사용합니다.
서버는 등록 가능한 PC를 200대로 제한하므로, 실행마다 새 ID를 만들면 반복
리허설에서 429가 발생합니다. 같은 서버에 대해 **한 번에 하나의 리허설만 실행**하고,
병렬 리허설이 필요하면 서버 인스턴스를 분리하세요.

### 보고서 해석

`OutputPath`에 UTF-8(BOM 없음) JSON을 기록합니다. 주요 필드:

| 필드 | 의미 |
|---|---|
| `generatedAtUtc`, `version` | UTC 생성 시각, 제품 버전(`Directory.Build.props`)과 스크립트 버전 |
| `parameters` | URL/대수/기간/간격/동시성. **비밀값 없음** (관리자 인증 토큰/HTTPS 인증서 암호는 `appsettings.json` 또는 환경 변수로 별도 설정) |
| `preflight` | `/api/health` 검증 결과(status=ok, product=UpdateAgent, version 비어 있지 않음, port 일치) 또는 `skipped` |
| `counts` | `completedRequests`, `success`, `httpFailure`, `transportFailure`, `serverError5xx`, `unauthorized`, `throttled`, 비율 |
| `statusDistribution` | HTTP 상태 코드별 건수(전송 실패는 `transport`) |
| `latencyMs` | `minMs`/`avgMs`/`p95Ms`/`maxMs`, `sampleCount`(완료된 모든 시도) |
| `recovery` | 연속 실패 후 성공으로 회복된 가상 PC 수, 최대 연속 실패, 미회복 ID |
| `failures` | 최대 50건의 정제된 실패 메시지. 토큰/원시 헤더 없음. 50건을 넘어 생략된 건수만 `truncatedFailureCount`에 명시 |
| `liveStream` | SSE 2회 연결/재연결 확인을 항상 시도한 결과 |
| `jobChecks` | 소수 작업 시작 후 취소 결과를 항상 시도한 결과 |
| `artifacts` | 리허설이 만든 입력 JSON의 SHA-256. 보고서 자체 해시는 기록 직후 콘솔에 출력(자기 참조 방지) |
| `cancellation` | 하드 타임아웃 도달 여부, 사용자 취소 여부, 취소 시점의 미완료 요청 수 |

`liveStream`/`jobChecks`가 `skipped`이거나 확인이 실패하면 원인을 확인해야 합니다.
`reconnectVerified=false`거나 `cancelledJobs`가 `startedJobs`보다 적으면 실패로 봅니다.

### 합격 기준(종료 코드)

| 조건 | 결과 |
|---|---|
| 사전 점검 실패, 취소·치명 오류 | 종료 코드 1 |
| HTTP 5xx 1건 이상 | 종료 코드 2 (0건 요구) |
| 전송 실패율 > 5% | 종료 코드 3 |
| 성공률 < 95%, 또는 401/403/429 1건 이상 | 종료 코드 4 |
| 위 조건 미해당 | 종료 코드 0 |

`liveStream`/`jobChecks`의 경고는 현재 종료 코드에 반영되지 않는 **참고 항목**입니다.
합격 기준을 통과해도 실 PC 파일럿의 대체 증적으로 쓰지 마세요.

## 0. 토폴로지

```text
학생 PC 01..50  ──(아웃바운드 GET/POST, 30초 간격)──>  교사 PC :<프리셋 포트>
     │                                                   │
     └─ UpdateAgentService (LocalSystem)                  ├─ UpdateAgentLabManager (LocalSystem, 자동 시작)
        ├─ SessionHelper → 소프트 입력 잠금 오버레이       ├─ 대시보드 + 전용 모니터
     └─ UpdateAgent.Tray (사용자 세션)             │
                                                          └─ %PROGRAMDATA%\UpdateAgent\LabManager (DB/로그)

학생 → 학생 통신 없음. 학생 PC 인바운드 규칙 없음.
방화벽: 교사 PC Domain/Private 프로필에서만 프리셋 포트(기본 5080) 허용.
```

> 교사용 콘솔은 시스템 Edge/Chrome의 `--app=` 단독 창만 사용합니다. 과거 독립 실험용
> Tauri 스캐폴드는 제거되었고, 내장 WebView2 런타임이나 Node/Rust 도구는 릴리스에
> 포함되지 않습니다(추가 릴리스 자산: 없음). 로컬에 남은 실험 폴더는 Git에서 무시되며
> 배포 경로가 아닙니다.

| 항목 | 값 |
|---|---|
| 이름 | DNS 별칭은 기본값이 아니며, 명시적으로 지정한 경우에만 사용 |
| 주소 | `http://<교사-PC-IP>:5080` (기본 배포). 다른 주소는 `-LabManagerUrl`로 명시 |
| 교사 PC IP | 고정 IP 또는 DHCP 예약 (예: `192.168.0.10`) |
| 포트 | TCP 5080 (프리셋 class-a). 교실별 프리셋은 아래 참고 |
| 폴링 주기 | 30초 (최소 15초), 온라인 판정 90초 |
| 인증 | 관리자 인증은 기본 비활성(선택적 `AdminAuth.Token`). 켜면 `/api/admin/*`만 토큰 필요. LabManager는 랩 LAN에서만 노출 |

> 기본 배포는 IP 방식입니다. `-LabManagerUrl http://<교사-PC-IP>:5080`으로 명시하거나
> `-DiscoverLabManager`로 같은 서브넷에서 헬스체크에 응답하는 교사 PC를 찾으면
> `agent-install.ini`에 `http://<검색된-IP>:<포트>`가 자동으로 기록됩니다.
> 검색 대상이 0대거나 2대 이상이면 수동 지정을 요구하고 패키지를 만들지 않습니다.
> DNS 별칭을 쓰려면 `-LabManagerUrl http://<확인된-이름>:5080`을 명시해야 합니다.
> `-LabManagerUrl`이나 `-DiscoverLabManager`가 없으면 패키지를 만들지 않습니다(fail-closed).
> 명시한 URL은 항상 자동 검색보다 우선합니다. 학생 PC의 시스템 프록시 설정과 무관하게
> 교사 PC IP:포트로 직접 연결하도록 배포 헬스체크와 서비스 체크인은 프록시를 우회합니다.

### 같은 대역에 서버가 여러 대일 때 (포트 프리셋)

교사 PC가 여러 대 같은 IP 대역에 있으면, 교실마다 아래 프리셋 포트를 하나씩 배정해 구분합니다.
IP가 바뀌거나 PC를 교체해도 포트가 교실을 구분합니다.

| 프리셋 | 포트 | 비고 |
|---|---|---|
| `class-a` | 5080 | 기본값(기존 배포와 동일) |
| `class-b` | 5081 | 두 번째 교실 |
| `class-c` | 5082 | 세 번째 교실 |
| `class-d` | 5083 | 네 번째 교실 |
| `class-e` | 5084 | 다섯 번째 교실 |

- 교사 PC: `setup-labmanager-lab.ps1 -PortPreset class-b`를 실행하면 수신 URL 포트와 방화벽 규칙이 함께 바뀝니다.
  실행 중인 서비스는 새 설정을 적용하기 위해 재시작되고, 최종 헬스 확인에 실패하면 중단합니다.
  Inno 설치 파일도 복원된 설정의 첫 `Urls` 항목 포트를 따라 방화벽을 등록하므로, 업그레이드 후에도 프리셋이 유지됩니다.
  프리셋이 아닌 포트(1025-65535)도 `-Port`/`-ListenUrl`로 직접 지정할 수 있습니다.
- 교사 런처 바로가기: 대상에 `--preset=class-b`를 붙이면 이번 실행의 서버 포트가 그 프리셋으로 바뀝니다.
  서버가 실제로 그 포트에서 정상 응답한 뒤에만 런처 설정 파일에 저장됩니다.
  모니터 전용 바로가기는 `--monitor --preset=class-b`처럼 함께 쓸 수 있습니다.
- 학생 배포: `-DiscoverLabManager`는 프리셋 포트(5080-5084)를 모두 스캔합니다.
  후보가 둘 이상이면 IP:포트 목록을 보여 주고 중단하므로, `-PortPreset class-b`로 해당 교실 포트만 스캔하세요.
  `-LabManagerUrl http://<IP>`처럼 포트를 생략하면 프리셋 포트가 적용되고, 명시한 포트와 프리셋이 다르면 중단합니다.
- 대시보드 버전 배지에 현재 서버의 프리셋 이름이 표시되고, 학생용 상태 앱에는 연결 프리셋 이름이,
  트레이에는 연결됨일 때 프리셋 라벨이 표시됩니다.
- 한 대의 교사 PC에 서버를 여러 개 띄우는 것은 지원하지 않습니다(서비스/데이터가 한 인스턴스 기준입니다).
  프리셋은 교사 PC 여러 대를 구분하는 용도입니다.

## 1. 사전 확인

- [ ] 교사 PC에 UpdateAgent LabManager 설치 완료 (또는 `publish\labmanager` 준비)
- [ ] 학생 PC 50대가 같은 LAN에 있고 교사 PC IP의 프리셋 포트(기본 5080)로 접근 가능
- [ ] 교사 PC 네트워크 프로필이 **Domain 또는 Private** (Public이면 방화벽 규칙이 적용되지 않음)
- [ ] 학생 PC는 로컬 관리자 권한으로 설치 가능
- [ ] 학생 로그인 계정에 암호가 있어도 됩니다. **암호는 수집하지 않습니다.** 서비스는 LocalSystem으로
      실행되며 `WTSQueryUserToken`으로 사용자 세션 토큰을 얻습니다. 재부팅 후 재개는 로그온 전에
      이루어지고, 오버레이는 로그온 뒤 표시됩니다(8-A 참고).
- [ ] 복구 수단(스냅샷/이미지) 확보

## 2. LabManager 주소 준비 (개발 PC 또는 교사 PC)

앱 토큰 인증은 없습니다(v0.1.54~). 준비할 토큰은 없으며, 교사 PC의 고정 IP 또는
DHCP 예약 주소만 확인하면 됩니다. 학생 PC 패키지에는 이 주소만 기록합니다.

## 3. 교사 PC 구성 (한 번)

교사 PC에서 **관리자 PowerShell**으로 실행합니다.

```powershell
Set-Location "<복사한 저장소 폴더>"

.\scripts\setup-labmanager-lab.ps1 -Port 5080
```

스크립트가 하는 일:

1. 설치된 `C:\Program Files\UpdateAgent\LabManager\appsettings.json`
   (없으면 `publish\labmanager\appsettings.json`)에 `Urls=http://0.0.0.0:5080` 기록
2. `UpdateAgent LabManager` / `UpdateAgent LabManager <버전>` 방화벽 규칙(Domain/Private, 설정 포트) 정리
3. `UpdateAgentLabManager` Windows 서비스를 자동 시작으로 등록
   (구버전이 만든 `UpdateAgent LabManager (headless)` 예약 작업은 제거)
4. 서버가 없으면 지금 즉시 서비스를 시작하고 `GET /api/health` 확인

서비스는 LocalSystem으로 동작하므로 **특정 교사 계정의 로그온이 필요하지 않습니다**.
미리 확인만 하려면 `-DryRun`을 붙이세요. 이미 수동으로 설정했다면
`-SkipConfigure`, `-SkipFirewall`, `-SkipAutoStart`, `-SkipStart`로 원하는 단계만 건너뛸 수 있습니다.
`-ConfigPath`로 다른 `appsettings.json`을 지정할 수도 있습니다.

정상이면 아래가 표시됩니다.

```text
Health check OK: http://127.0.0.1:5080/api/health
Teacher PC setup complete.
```

브라우저에서 `http://<교사-PC-IP>:5080`을 열면 대시보드가 바로 표시됩니다.
대시보드의 **작업 현황 모니터** 버튼으로 별도 창(`/monitor.html`)을 띄워 두면
작업 제어와 실시간 관찰을 동시에 할 수 있습니다. 창을 닫아도 서버는 계속 실행됩니다.

학생 PC 목록 위의 **대상** 선택에서 `선택한 PC`, `현재 필터 PC`, `전체 PC`를 고른 뒤
일괄 명령을 실행할 수 있습니다. 재부팅·종료·자동 로그온 해제처럼 영향이 큰 명령은
대상 대수와 온라인 대수를 확인한 뒤 실행됩니다. 오프라인 PC에는 명령이 대기하며,
재부팅·종료·잠금 해제처럼 즉시성이 중요한 명령은 유효 시간(10분) 안에 체크인할 때만 실행됩니다.

## 4. 학생 PC 목록 (인벤토리)

개발 PC에서 `scripts\agents.sample.csv`를 복사해 실제 자산 목록으로 수정합니다.
`ComputerName`은 필수, `MAC`/`IP`는 선택입니다(WoL/점검용으로 기록).

```csv
ComputerName,MAC,IP
STUDENT-01,AA:BB:CC:DD:EE:01,192.168.0.101
STUDENT-02,AA:BB:CC:DD:EE:02,192.168.0.102
```

50대를 한 번에 넣어도 되고, 반별로 나눠 여러 CSV로 운용해도 됩니다.

## 5. 학생 PC 배포 패키지 생성 (개발 PC)

설치 파일을 먼저 만듭니다(이미 릴리스 자산을 내려받았다면 생략).

```powershell
.\scripts\publish.ps1 -AgentOnly
.\scripts\build-inno.ps1 -AgentOnly
```

기본 패키지는 self-contained(`win-x64`)입니다. 모든 학생 PC에 Microsoft .NET Desktop
Runtime(win-x64)이 설치되어 있다는 전제에서만 경량 패키지를 쓸 수 있습니다. 이때는
위 두 명령과 `deploy-agents.ps1`에 `-FrameworkDependent`를 함께 전달하고,
`build-info.json`의 `selfContained:false`를 확인하세요. 런타임 모드를 알 수 없으면
`확인 불가`이고, 모드가 다르면 생성/배포가 중단됩니다. 방화벽 규칙은 바뀌지
않습니다(자세한 절차는 [`INSTALLER.md`](INSTALLER.md), [`PILOT.md`](PILOT.md)).

패키지를 생성합니다.

```powershell
# IP 방식: 교사 PC 주소를 명시해 기본 agent-install.ini에 기록
.\scripts\deploy-agents.ps1 `
  -InventoryCsv ".\inventory.csv" `
  -LabManagerUrl "http://192.168.0.10:5080"

# IP 자동 검색: 같은 서브넷의 프리셋 포트(5080-5084) 헬스체크로 교사 PC를 찾아 INI에 기록
.\scripts\deploy-agents.ps1 `
  -InventoryCsv ".\inventory.csv" `
  -DiscoverLabManager
```

패키지 INI에는 LabManager URL만 들어갑니다. 업데이트에서는 기존 `agent.json` 설정을 유지하며,
URL을 지정하지 않으면 기존 URL을 유지합니다.

### 에이전트 트레이에서 같은 교실 서버 자동 찾기 (v0.1.97)

서버 주소 없이 설치한 학생 PC는 트레이 아이콘의 **서버 주소 설정...**에서 주소를 직접 넣을 수 있습니다.
이때 입력란이 비어 있으면 창을 여는 즉시 같은 서브넷의 프리셋 포트(5080-5084)를 검색합니다.
`/api/health`가 `status=ok`, `product=UpdateAgent`, 비어 있지 않은 `version`, 응답 포트 일치를 모두 만족하는
서버만 후보로 인정합니다.

- 후보가 1대면 주소를 자동으로 채웁니다. **저장**을 눌러야 실제 연결이 바뀝니다.
- 후보가 2대 이상이면 목록에서 사용할 서버를 선택합니다.
- 검색은 최대 1022개 주소(여러 어댑터 합계)까지만 확인하고, 더 큰 서브넷은 건너뛴 뒤 직접 입력을 안내합니다.
- 자동 검색은 배포 스크립트의 `-DiscoverLabManager`와 같은 포트/헬스 규칙을 사용합니다.

기본적으로 패키지를 만들기 **전에** 사전 점검을 합니다. LabManager
`http://주소:<포트>/api/health`에 5초 제한으로 요청해 상태 코드뿐 아니라
`status=ok`, `product=UpdateAgent`, 비어 있지 않은 `version`, 응답 포트 일치를 요구합니다.
실패하면 패키지와 리포트를 만들지 않고 중단합니다. 네트워크 점검만 생략하려면
`-SkipPreflight`를 사용하세요.

결과 (`deploy\agents\` — Git에서 제외됨):

```text
deploy\agents\
  README.txt
  manifest.csv
  deployment-report.json
  STUDENT-01\
    UpdateAgent.Agent-Setup-<버전>-x64.exe
    agent-install.ini
    install-agent.cmd
  STUDENT-02\ ...
```

`agent-install.ini`는 설치 exe와 같은 폴더에 두며, 설치 프로그램이 자동으로 읽습니다.

```ini
[Agent]
LabManagerUrl=http://192.168.0.10:5080
```

상대 경로는 설치 exe가 있는 폴더 기준입니다.
INI는 BOM 없이 저장하세요. 값 뒤의 `; 주석`은 설치 프로그램이 무시하므로 사용해도 됩니다.
새 설치에서 URL이 누락되면 설치가 중단됩니다. 업데이트에서는 기존 `agent.json` 설정을 유지하며,
새 URL을 지정하지 않으면 기존 URL을 유지합니다.

`install-agent.cmd`는 관리자 권한을 확인한 뒤 같은 폴더의 `agent-install.ini`에서 주소를 자동으로 읽어
`/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`로 조용히 설치합니다(명령줄 인자 없음).
설치 실패 시 오류 원인은 `%TEMP%\Setup Log <날짜>.txt`에서 확인하세요.

`deployment-report.json`에는 생성 시각(UTC), 설치 파일 이름·버전·SHA-256, LabManager 주소, 주소 출처
(`DiscoveryMode`: `explicit`/`discovered`), 사전 점검 결과, PC 수와 각 패키지의 설치 파일/INI
SHA-256이 들어갑니다. **비밀값은 기록하지 않습니다.**
패키지를 복사한 뒤에는 다음 명령으로 파일이 변조되지 않았는지 검증할 수 있습니다. 이 모드는 파일을 쓰지 않습니다.

```powershell
.\scripts\deploy-agents.ps1 -Verify -OutputDir ".\deploy\agents"
```

보고서가 없거나 파일이 없거나 해시가 다르면 오류 코드로 종료합니다. INI의 `LabManagerUrl`이 보고서의
주소와 다르거나 `DiscoveryMode` 값이 `explicit`/`discovered`가 아니어도 중단합니다. 검증은 저장된
보고서만 읽는 것이 아니라 보고서의 주소로 `/api/health`를 다시 호출해 `status=ok`,
`product=UpdateAgent`, 비어 있지 않은 `version`을 확인합니다. 이 요청도 시스템 프록시를 우회합니다.

### 자동 검색 문제 해결 (v0.1.48)

- `LabManager discovery found no matching host`: 교사 PC 방화벽의 해당 프리셋 포트 인바운드(Domain/Private)를
  확인하고, 배포 실행 PC와 학생 PC가 같은 브로드캐스트 도메인에 있는지 확인하세요. 라우터/ VLAN으로
  분리됐다면 `-LabManagerUrl http://<교사-PC-IP>:<포트>`를 명시하세요.
- `LabManager discovery found N candidates`: 교사 PC가 2대 이상(IP/포트) 응답하면 자동 선택하지 않습니다.
  `-LabManagerUrl`로 대상 IP를 지정하거나 `-PortPreset`으로 교실 포트만 스캔하세요.
- `Subnet ... is too large to scan`: /15 이하의 광범위 서브넷은 검색하지 않습니다. 명시적 IP를 사용하세요.
- `must not contain userinfo`: URL에 `user:password@`를 넣을 수 없습니다. 자격증명은 INI에 기록되지 않습니다.
- `did not return a valid UpdateAgent response`: 교사 PC의 LabManager 서비스가 실행 중인지,
  방화벽 TCP 5080(Domain/Private)이 열려 있는지 확인하세요. 2xx만 응답하는 다른 서버는 배포 대상이 아닙니다.
- 학생 PC에 시스템 프록시가 설정돼 있어도 서비스 체크인과 헬스체크는 LAN 주소를 직접 호출합니다.
  프록시 서버가 `/api/health`를 가로채면 위 오류가 날 수 있으므로 프록시 예외 목록을 확인하세요.
- 고정 내장 토큰은 없습니다. LabManager 주소가 패키지 INI/명령줄과 일치하는지 확인하세요.

같은 폴더로 업그레이드하려면 `install-agent.cmd`를 다시 실행하세요.
기존 설치가 감지되면 `agent.json`을 유지합니다. 또는 `deploy-agents.ps1`로 패키지를 다시 생성하세요.

IP는 `-LabManagerUrl "http://192.168.0.10:5080"`으로 지정하거나 `-DiscoverLabManager`로 자동 검색하세요.
교사 PC가 여러 개/0개 검색되면 `-LabManagerUrl`을 명시해야 합니다. 네트워크가 서브넷 간 라우팅으로
분리돼 있으면 자동 검색할 대상이 없으므로 명시적 IP가 필요합니다.
다른 설치 파일을 쓰면 `-InstallerPath`로 경로를 넘깁니다.

## 6. 실제 설치 실행

생성만으로는 아무 PC도 변경되지 않습니다. 환경에 맞는 방법을 선택하세요.

### 6-A. USB / 수동 (가장 안전)

해당 PC 폴더 전체를 USB에 담아 이동한 뒤, 학생 PC에서 **관리자 명령 프롬프트**로
`install-agent.cmd`를 실행합니다. 50대면 반 단위로 나눠 진행하세요.

### 6-B. 한 대만 로컬에서 확인 (파일럿 재검증)

개발 PC 또는 테스트 PC에서:

```powershell
.\scripts\deploy-agents.ps1 `
  -InventoryCsv ".\inventory.csv" `
  -ComputerName STUDENT-01 -ExecuteLocal
```

`-ExecuteLocal`은 대상이 한 대일 때만 동작하며 관리자 권한이 필요합니다.

### 6-C. PsExec / WinRM (WORKGROUP)

도메인이 없으므로 각 PC의 로컬 관리자 자격 증명이 필요합니다. 자격 증명은 명령줄에
쓰지 말고 프롬프트로 입력하세요. 패키지 폴더를 각 PC의 같은 경로(예: `C:\UADeploy`)에
복사한 뒤 실행합니다.

```powershell
# PsExec: -u만 주고 암호는 프롬프트에서 입력
psexec \\STUDENT-01 -u STUDENT-01\Admin -h cmd /c "C:\UADeploy\install-agent.cmd"

# WinRM: CredSSP가 필요하면 Enable-PSRemoting 및 대상 설정을 먼저 확인
Invoke-Command -ComputerName STUDENT-01 -Credential (Get-Credential) `
  -ScriptBlock { & "C:\UADeploy\install-agent.cmd" }
```

원격 실행 방식은 환경에 따라 달라지므로 스크립트는 특정 방식에 묶이지 않고
패키지만 생성합니다. 일괄 실행 전 2~3대로 먼저 검증하세요.

## 7. 검증

1. 교사 PC 대시보드에서 에이전트 수가 설치 대수만큼 증가하는지 확인
2. 각 PC가 **90초 이내** 온라인으로 표시되는지 확인 (폴링 30초)
3. 전용 모니터 창에서 체크인/작업 이벤트가 즉시 반영되는지 확인
4. 오프라인 PC 점검:

```powershell
# 교사 PC
Get-NetFirewallRule -Group "UpdateAgent LabManager" |
  Select-Object DisplayName, Profile, Enabled
Get-Service UpdateAgentLabManager | Select-Object Name, Status, StartType
Get-ScheduledTask -TaskName 'UpdateAgent LabManager (headless)' -ErrorAction SilentlyContinue
Get-ChildItem "$env:ProgramData\UpdateAgent\LabManager" | Select-Object Name, Length
Invoke-WebRequest "http://127.0.0.1:5080/api/health" -UseBasicParsing

# 학생 PC
Get-Service UpdateAgentService | Select-Object Name, Status, StartType
Get-Process UpdateAgent.Tray -ErrorAction SilentlyContinue | Select-Object Id, SessionId
Get-Content "C:\ProgramData\UpdateAgent\agent.json"
Test-NetConnection -ComputerName <교사-PC-IP> -Port 5080
```

교사 PC 서비스는 `Running/Automatic`, 구 예약 작업은 출력 없음, 공유 데이터 폴더에 `labmanager.db`와
`logs`가 있어야 합니다. 학생 PC 트레이는 로그온 세션에서 한 개만 실행됩니다.
`Test-NetConnection`이 실패하면 `agent-install.ini`의 교사 PC IP(또는 사용한 DNS 별칭),
교사 PC 방화벽 프로필, 스위치/VLAN을 확인하세요.
TCP는 성공하는데 대시보드에 안 보이면 서비스 로그와 체크인 상태를 확인하세요.

## 8. 운영

- **업데이트 배포**: 대시보드에서 작업 생성 → 학생 PC의 기존 서비스가 작업을 수신하고
  진행 오버레이를 표시합니다. 표시 방식은 **전체 화면 잠금**(화면 전체, 진행 표시, 커서 숨김, 마우스·키보드 차단)과
  **오른쪽 위 알림판**(화면 잠금 없음) 중에서 서버 정책/학생 선택으로 정해집니다. 수동 업데이트는 실제
  작업 요청 전에 30초 안내 카운트다운을 먼저 보여줍니다. 오른쪽 위 알림판은 버튼 클릭을 위해 패널 영역만
  입력을 받고 나머지 데스크톱은 그대로 사용할 수 있습니다.
- **개별 중단**: 작업 목록의 **취소**(협력적) 또는 **강제 중단** 버튼으로 특정 PC만 중지할 수 있습니다.
  오버레이에서는 화면의 **업데이트 중지** 버튼을 두 번 누르거나, **Ctrl+Shift+U를 2초 안에 두 번** 눌러
  중단할 수 있습니다(아래 8-B 참고). 서버 명령으로 시작한 작업도 같은 방법으로 중지됩니다.
  전체 화면 잠금에서도 **업데이트 중지 버튼 위의 마우스 입력만 예외로 허용**합니다.
- **잠금 화면**: 오버레이는 로그온 데스크톱에만 표시됩니다. 잠금/secure desktop 위에는
  나타나지 않지만 작업은 계속 진행되고, 잠금 해제 후 다시 표시됩니다.
- **시작 전 재부팅**: 업데이트 작업을 시작하면 재부팅 대기 여부와 무관하게 검색/설치 전에
  항상 먼저 재부팅합니다(교사 요청). 이미 받아 둔 업데이트도 이 재부팅으로 적용되고,
  부팅 후 서비스가 로그온 없이 검색/설치를 이어서 진행합니다. 기본 **30초**(10~600초) 안내 후 재부팅하며,
  안내 시간은 대시보드 **업데이트 시작** 창과 **PC별 업데이트 옵션**의
  **시작 전 재부팅 안내(초)** 에서 설정합니다. 안내 중에는 오버레이와 Windows 종료 알림이 표시되고,
  취소/일시중지가 들어오면 예약된 재부팅을 취소합니다(`shutdown /a`).
  **자동 재부팅 안 함(수동)** 정책, `DRY RUN`, 최대 재부팅 횟수가 0이거나 이미 소진된 경우에는
  사전 재부팅을 하지 않으며, 수동 정책은 재부팅 후 다시 시작하라는 안내를 표시합니다.
- **완료 후 재확인**: 학생용 **업데이트 설정 → 동작**의 **업데이트 완료 후 자동 재부팅하고 다시 업데이트 확인**을
  켜면, 설치가 끝나고 남은 항목·재부팅 요구가 없을 때 설정한 횟수(0~10회)만큼 자동 재부팅 후 Windows Update를
  다시 검색합니다. 재확인 검색에서 새 업데이트가 없으면 반복을 멈추고 완료합니다. 이번 작업에서 설치한 항목이
  없거나, 서버 정책이 자동 재부팅을 금지/최대 재부팅 0회이면 재확인 재부팅을 하지 않습니다. 재확인은 같은 작업을
  재개하는 경로를 쓰므로 재부팅 후에도 사용자가 설정한 범위·재부팅·오버레이 옵션이 그대로 유지됩니다.
- **재부팅/절전**: 서비스는 자동 시작되고 `ResumeOnStartup=true`라 **로그온 여부와 무관하게 부팅 직후** 작업을 재개합니다. 오버레이는 사용자가 로그온한 뒤 표시됩니다(아래 8-A 참고).
- **WoL**: 같은 서브넷에서 동작합니다. VLAN을 넘으려면 라우터에서 UDP 9/7 전달/릴레이가 필요합니다.
- **버전 업그레이드**: `deploy-agents.ps1`로 새 패키지를 생성해 설치하세요. 기존 패키지라면 `install-agent.cmd`를 다시 실행합니다. 기존 설치가 감지되면
  `agent.json`의 나머지 설정을 유지한 채 주소/헬퍼 경로만 갱신합니다.

### 8-A. 재부팅 후 무인 재개와 Windows 자동 로그온

UpdateAgent 서비스는 `LocalSystem`으로 부팅 직후 시작되어 **로그온하지 않아도** 업데이트 작업을 재개합니다.
다만 오버레이는 로그온한 사용자 세션에만 표시되므로, 재부팅 후 로그온 화면에 머무는 동안에는
진행 상황을 화면에서 볼 수 없습니다. 무인 재개가 필요한 랩에서는 **Windows 자동 로그온을
선택적으로 설정**해 재부팅 후 작업이 보이는 세션에서 이어지게 할 수 있습니다.

```text
재부팅 예약(기본 60초) → 자동 재부팅
  → UpdateAgentService(LocalSystem, 자동 시작)가 부팅 직후 작업 재개   ← 로그온 불필요
  → (자동 로그온 설정 시) Winlogon이 로컬 계정으로 로그온
  → SessionHelper가 5초 이내에 오버레이 표시
  → 작업 완료/실패/취소 시 서비스가 자동 로그온 해제
```

| 항목 | 동작 |
|---|---|
| 지원 계정 | **로컬 Windows 계정만** 지원합니다. 도메인/UPN(`user@domain`)은 지원하지 않으며, 도메인 값은 이 PC 이름과 같아야 합니다. |
| 설정 경로 | 학생 PC **UpdateAgent 상태 → Windows 자동 로그온**, 또는 교사 대시보드 PC 행 **자동 로그온** |
| 학생 PC 저장 | Winlogon `AutoAdminLogon=1`, `DefaultUserName`, `DefaultDomainName`을 쓰고, 암호는 평문 `DefaultPassword` 레지스트리 값이 아니라 **LSA 비밀 `DefaultPassword`**와 **DPAPI(LocalMachine)** 보호 `%ProgramData%\UpdateAgent\autologon.dat`(SYSTEM/Administrators 전용 ACL)에 저장합니다. |
| 서버 저장 | 암호를 `commands.payload_json`·감사 로그·명령 목록에 남기지 않고 `command_secrets` 테이블에 **DPAPI(LocalMachine)** 로 보호합니다. 체크인 응답으로 배달할 때만 복호화하며 결과 확인·만료·거부·에이전트 삭제 시 삭제합니다. |
| 자동 해제 | 작업이 **완료/실패/취소 등 종료 상태**가 되면 서비스가 Winlogon 값·LSA 비밀·보호 파일을 모두 삭제합니다. `PendingReboot`/`Rebooting` 중에는 무인 재개를 위해 유지합니다. |
| 수동 해제 | 대시보드 **자동 로그온 해제** 또는 학생 PC 상태 창 **자동 로그온 해제**로 언제든 삭제할 수 있습니다. |
| 암호 재입력 | 저장된 암호는 화면/API/텔레메트리에 다시 표시하지 않습니다. 계정을 바꾸거나 Windows 암호를 변경했으면 다시 설정하세요. |
| 암호 요구 제외 | 교사 대시보드 자동 로그온 창의 **자동로그인 설정됨 암호요구 제외**(기본 켜짐)를 켜면, 마지막 체크인 기준으로 이미 설정된 PC에서 계정이 같을 때 암호를 비워 두고 **설정 전송**을 눌러 현재 구성을 유지할 수 있습니다. 서버는 새 명령을 보내지 않고 감사 로그에 계정만 기록합니다. 계정이 다르거나 아직 설정되지 않은 PC는 암호가 필요합니다. 학생 PC 상태 창도 같은 규칙을 적용합니다. |

**운영 주의**

- 암호가 틀리거나 만료되면 다음 부팅에서 로그온이 실패하고 로그온 화면에 머뭅니다.
  서비스는 계속 실행되지만 오버레이는 표시되지 않습니다.
- 자동 로그온된 계정은 콘솔 앞의 누구나 사용할 수 있습니다. 학생 접근을 통제하는 랩에서만
  사용하고 공용 계정 정책·물리적 보안을 함께 검토하세요.
- 그룹 정책/보안 정책이 자동 로그온을 막거나 LSA `DefaultPassword`를 무시하면 동작하지 않을 수 있습니다.
  BitLocker/TPM·Windows Hello 정책·패스트 스타트업 등 환경에 따라 동작이 다를 수 있으므로
  파일럿에서 **실제 재부팅**으로 확인하세요.
- LabManager↔에이전트 기본 전송은 **TLS/인증이 없는 HTTP**입니다. 대시보드에서 입력한 암호는
  설정 명령을 배달할 때 체크인 응답으로 **한 번** 전송되므로 신뢰된 교실 VLAN에서만 사용하고,
  가능하면 HTTPS 역방향 프록시/Kestrel 인증서를 적용하세요. 인터넷에 노출된 LabManager에는
  암호를 입력하지 마세요.
- 자동 로그온 설정 명령은 **10분** 안에 배달되어야 합니다. 그 전에 새 설정/해제 명령을 보내면
  이전 자동 로그온 명령은 대체됩니다.

**배포 전 체크리스트**

- [ ] 작업 시작 창의 **사용자 로그온 시 일시중지**가 **해제**되어 있는지 확인하세요.
      프리셋/기본 정책은 해제 상태입니다. 체크하면 학생이 로그온하는 순간 작업이 멈추고
      교사가 50대를 일일이 **재개**해야 합니다.
      특별히 필요한 PC에서만 개별 옵션으로 켜고, 자세한 내용은 [`PILOT.md`](PILOT.md)의 해당 항목을 참고하세요.
- [ ] 자동 로그온을 쓰는 PC는 올바른 **로컬 계정/암호**인지 확인하고, 파일럿에서 실제 재부팅으로
      로그온·오버레이 표시·작업 재개를 확인하세요.
- [ ] 작업이 끝난 뒤 대시보드/상태 창에서 **자동 로그온이 해제**되었는지 확인하세요.
- [ ] 대시보드/모니터에서 **사용자 로그온** 칩과 작업 상태를 확인하세요.
      칩이 없는데 작업이 진행 중이면 로그온 화면에서 서비스만 실행 중인 상태입니다.
- [ ] `C:\ProgramData\UpdateAgent\agent.json`에서 `ResumeOnStartup=true`,
      `OverlayEnabled=true`인지 확인하세요.

**의도적으로 구현하지 않는 항목**

- 도메인 계정/UPN 자동 로그온, `runas` / `schtasks /RP`로 암호 전달.
- 평문 `DefaultPassword` 레지스트리 값 저장. 기존에 남아 있으면 상태에 경고를 표시하고
  새 설정/해제 시 삭제합니다.
- 로그온(secure desktop) 위에 오버레이를 강제로 띄우는 방식.

### 8-B. 개별 수동 업데이트 강제 중단

학생이 시작한 수동 업데이트도 대시보드 작업 목록에 표시됩니다. 학생용 앱 메인 화면의
**업데이트 설정** 버튼에서 업데이트 범위·재부팅·오버레이와 컴퓨터 복구 프로그램 사용 확인 여부를 미리 정해 둘 수 있고,
**업데이트 시작** 버튼은 저장된 설정으로 바로 시작합니다. 모든 정책(항목 제한·재부팅·오버레이)은
서버가 내리는 명령에 따라 서비스에서 적용되며, 업데이트 설정 화면은 학생의 요청값만 저장합니다.
기능 업데이트는 학생이 이번 작업에서 명시적으로 선택하면 적용됩니다.
해당 작업 행에서 중단할 수 있습니다.

| 경로 | 동작 | 감사 로그 |
|---|---|---|
| 대시보드 **취소** | 기존 협력적 취소. 예약 재부팅을 취소하고 다음 체크포인트에서 중단 | `cancel` |
| 대시보드 **강제 중단** | 확인 창 경고 후 예약 재부팅·남은 업데이트·오버레이 잠금을 즉시 해제 | `force-stop` |
| 오버레이 **업데이트 중지 ×2** | 5초 안에 버튼을 두 번 누르면 로컬 제어 파이프로 중단 요청(force) 전송. 서버 명령 작업도 포함 | 학생 요청(체크인에 `취소됨`으로 반영) |
| 오버레이 **Ctrl+Shift+U ×2** | 2초 안에 두 번 입력하면 로컬 제어 파이프로 중단 요청(force) 전송 | 학생 요청(체크인에 `취소됨`으로 반영) |

**강제 중단 시 실제로 일어나는 일**

1. 예약된 재부팅(`shutdown /a`)이 취소됩니다.
2. 입력 잠금이 즉시 해제되고, 오버레이에 **`긴급 중단으로 업데이트가 중지되었습니다.`**
   안내가 약 4초 표시된 뒤 사라집니다.
3. 작업 상태는 `취소됨`, 단계는 `강제 중단됨`으로 저장되고 다음 체크인에 대시보드/모니터에 반영됩니다.
4. **이미 설치를 시작한 Windows Update 항목은 안전한 지점까지 완료될 수 있습니다.**
   설치 도중 프로세스를 강제 종료하면 시스템이 손상될 수 있어 중단하지 않습니다.
   남은 항목은 설치되지 않습니다.

**학생 PC 운영 주의**

- 전체 화면 오버레이에는 **업데이트 중지** 버튼과 `Ctrl+Shift+U를 2초 안에 두 번` 힌트가 표시됩니다.
  버튼은 오조작을 막기 위해 한 번 더 눌러 확인하며, 5초가 지나면 확인 상태가 풀립니다.
- 서비스가 중단 요청을 받으면 오버레이를 숨기므로, 학생은 평소 화면으로 돌아갑니다.
- 강제 중단은 **해당 작업만** 중지합니다. 다른 PC의 작업에는 영향이 없습니다.
- 설치가 진행 중이어서 상태가 `설치 중`으로 잠시 유지될 수 있습니다. 설치가 끝나면 `취소됨`으로 바뀝니다.

**확인 방법**

```powershell
# 교사 PC: 강제 중단 감사 기록
Invoke-WebRequest "http://127.0.0.1:5080/api/admin/audit" `
  -UseBasicParsing | Select-Object -ExpandProperty Content
```

### 8-C. Windows 종류 구분과 업데이트 옵션 선택

학생 PC 목록에서 Windows 종류를 구분해 필터링하고, OS에 맞는 업데이트 옵션을 선택할 수 있습니다.

| OS 그룹 | 판단 근거 | 대시보드 표시 |
|---|---|---|
| Windows 11 | 빌드 22000 이상 / ProductName | 파란 칩 |
| Windows 10 (ESU) | 빌드 10240~21999 | 주황 칩 + ESU 안내 |
| LTSC / IoT LTSC | EditionID `EnterpriseS`/`IoTEnterpriseS` 등 | 보라 칩 |
| Windows Server | InstallationType/ProductName | 초록 칩 + 빌드 기준 릴리스(2016/2019/2022/2025) |
| Server Core | InstallationType `Server Core` | 회색 칩 + 헤드리스 안내 |
| 미확인 OS (`unknown`) | 위 조건에 모두 해당하지 않음 | 회색 칩 + 정보 수집 안내 |

**목록/필터 사용**

- `학생 PC` 패널 상단의 OS 칩을 누르면 해당 종류만 남습니다. `전체`로 돌아갈 수 있습니다.
- 운영체제 열에 OS 그룹 칩과 상세 이름/빌드를 함께 표시합니다.
- PC별로 저장된 옵션이 있으면 **개별 옵션** 칩이 표시됩니다.
- 행의 **옵션** 버튼으로 해당 PC의 정책을 조회·저장·초기화할 수 있습니다.
- 체크박스 선택 방식은 그대로이며, 필터는 보이는 목록만 좁힙니다. `전체 선택`도 현재 필터에 적용됩니다.

**업데이트 시작 창의 OS별 프리셋**

| 프리셋 | 포함 항목 | 비고 |
|---|---|---|
| 표준 | 보안·중요·권장 | 드라이버 제외, 일반 기본값 |
| 보안 중심 | 보안·중요 | 재부팅 상한 3회 |
| 서버 안전 | 보안·중요·권장·Defender 정의 | 자동 재부팅 없음, 오버레이 없음 |
| 전체 | 선택·드라이버·정의까지 포함 | 기능 업데이트는 기본 꺼짐(체크 시 포함) |

- 선택한 PC의 OS 분포가 칩으로 표시되고, 프리셋을 고르면 체크박스가 일괄 설정됩니다.
- 체크박스를 직접 바꾸면 `사용자 설정`으로 표시됩니다.
- 모든 프리셋은 **사용자 로그온 시 일시중지**를 꺼두므로, 50대 랩에서 로그온 후 교사가 일일이
  **재개**할 필요가 없습니다. 드물게 필요한 경우에만 체크하세요.
- **선택한 PC에 이 옵션을 기본값으로 저장**을 체크하면 해당 PC들의 개별 정책으로 저장됩니다.
- **선택한 PC에 저장된 개별 옵션 사용**을 체크하면 위 폼 대신 서버에 저장된 정책을 적용합니다.
  저장된 값이 없는 PC는 서버 기본 정책이 적용되며, 이 옵션을 켜면 옵션 저장 체크박스는 비활성화됩니다.
  선택한 PC 중 개별 옵션 보유 대수는 체크박스 아래 안내에 표시됩니다.
- 기능 업데이트(OS 업그레이드)는 모든 프리셋에서 기본 꺼짐입니다. 필요하면 체크박스로 명시적으로 켭니다.

**PC별 옵션 저장/초기화 API**

| 메서드 | 경로 | 동작 |
|---|---|---|
| GET | `/api/admin/agents/policies` | 개별 옵션이 저장된 PC 목록 |
| GET | `/api/admin/agents/{id}/policy` | 해당 PC의 유효 정책과 출처(기본/PC별) |
| PUT | `/api/admin/agents/{id}/policy` | OS에 맞게 정리한 뒤 개별 정책 저장 |
| DELETE | `/api/admin/agents/{id}/policy` | 개별 정책 삭제 → 서버 기본 정책 사용 |

저장/초기화는 감사 로그 `agent-policy` / `agent-policy-reset`에 기록됩니다.
개별 정책은 LabManager DB의 `settings` 테이블에 `agent-policy:{agentId}` 키로 저장되며,
기존 설치를 업그레이드해도 그대로 유지됩니다.

**OS 안전 규칙(자동 적용)**

- 기능 업데이트는 모든 OS에서 선택할 수 있습니다. 실제 제공 여부는 Windows Update/정책/라이선스에 따릅니다.
- Server Core: GUI가 없으므로 전체화면 오버레이를 자동으로 비활성화합니다.
- 규칙은 ① 대시보드 프리셋, ② 작업 배정 시 서버, ③ 에이전트 실행 직전(작업/검색/정책 적용)에 각각 적용됩니다.
- 서버가 옵션을 조정하면 작업 배정 응답의 `warnings`에 사유가 담겨 대시보드에 표시됩니다.
- 체크인 응답의 `Policy`도 해당 PC의 유효 정책(개별 > 기본)으로 전달됩니다.

> Windows 10 22H2는 ESU 라이선스가 필요합니다. 기능 업데이트를 켜더라도 WU가 배포한 항목만 설치됩니다.
> Windows Server의 릴리스 표기는 `DisplayVersion`(예: `21H2`) 대신 빌드 번호를 사용합니다.

### 8-D. 단계적 롤아웃과 유지보수 창 (선택)

기본 동작은 그대로입니다. 아래 값을 설정하지 않으면 선택한 모든 PC에 대해 작업과
`StartJob` 명령을 즉시 만들고, 시간 제한도 두지 않습니다. 값은 **작업 시작 요청의
정책**(`Policy`) 또는 서버 기본 정책(`PUT /api/admin/policy`)에 넣어 적용합니다.
PC별 정책에 같은 필드가 있어도 일괄 시작의 롤아웃 설정으로 읽지 않습니다.

| 필드 | 기본값 | 의미 |
|---|---|---|
| `RolloutBatchSize` | `0` | `0`은 전부 즉시 시작. `N>0`이면 요청 순서대로 N대씩 묶어 시작 |
| `RolloutIntervalSeconds` | `0` | 배치 사이 대기 시간(초). `0`이면 예약 배치를 바로 전송 |
| `MaintenanceWindowStart` | `null` | 유지보수 시작 시각(교사 PC 로컬 `HH:mm`) |
| `MaintenanceWindowEnd` | `null` | 유지보수 종료 시각(교사 PC 로컬 `HH:mm`) |
| `MaxPauseHours` | `0` | 일시중지 최대 시간. `0`이면 OS별 최대값(Win11/10 35일, LTSC/Server 30일), 양수는 그 이하로 제한. 초과 시 자동 재개 |

유지보수 시작/종료는 **반드시 함께** 설정하고, 종료 시각은 포함하지 않습니다
(예: `22:00~06:00`이면 22:00부터 다음 날 05:59까지). 자정을 넘기는 창도 지원합니다.
형식이 다르거나 한쪽만 있거나 시작과 종료가 같으면 요청을 거부합니다. 현재 로컬
시각이 창 밖이면 작업·명령·감사 생성 전에 `errors`에 한국어 사유를 담아 400으로
거부합니다. 잘못된 배치 크기/간격(음수)도 같은 방식으로 거부하며, 일부 작업만
생성되지 않습니다.

서버 기본 정책에 적용할 때의 예시입니다.

```powershell
$policy = @{
  includeSecurity = $true
  includeCritical = $true
  includeImportant = $true
  rolloutBatchSize = 10
  rolloutIntervalSeconds = 300
  maintenanceWindowStart = "22:00"
  maintenanceWindowEnd = "06:00"
} | ConvertTo-Json -Depth 5

Invoke-RestMethod -Method Put `
  -Uri "http://127.0.0.1:5080/api/admin/policy" `
  -ContentType "application/json" -Body $policy
```

**배치 동작**

- 대시보드에 표시할 모든 대상 작업을 먼저 `Pending`으로 만듭니다. 따라서 아직
  시작되지 않은 PC도 작업 목록에서 바로 확인할 수 있습니다.
- 배치 1의 `StartJob`만 요청 중에 명령 큐에 넣습니다. 나머지 배치는 작업 ID, 순번,
  예약 시각, 명령 본문을 LabManager DB의 `job_rollout` 테이블에 저장합니다.
- 예약 시각은 `작업 시작 시각 + (배치 순번 - 1) × RolloutIntervalSeconds`입니다.
  LabManager의 백그라운드 서비스가 약 1초 간격으로 도래한 배치를 읽어 명령을
  발급하고, 모니터에 변경을 알립니다.
- 응답의 `warnings`에는 `2/3개 배치가 서버에 대기 중입니다.`와 같은 안내가 담기고,
  `totalBatches`/`dispatchedBatches`/`pendingBatches` 필드로 배치 진행 상황을
  확인할 수 있습니다. 토큰 값은 포함되지 않습니다.

**재시작과 중복 방지**

명령 삽입과 예약의 `dispatched_at` 기록은 같은 SQLite 트랜잭션에서 처리합니다.
서버 재시작, 틱 중복, 같은 시각의 재요청이 있어도 이미 발급된 배치는 다시
전송되지 않습니다. 서버가 꺼져 있어 예약 시각을 놓친 배치는 다음 시작 시 첫 틱에
발급됩니다(지연 시작). 이미 발급된 `StartJob` 명령이 에이전트에 아직 전달되지
않았다면 명령 유효 시간(12시간) 안에 체크인 시 전달됩니다. 12시간을 넘긴
`StartJob`은 전달되지 않으므로, 장기 오프라인 PC는 작업을 다시 시작해야 합니다.

**남은 배치 중단**

아직 시작되지 않은 배치도 작업이 미리 만들어져 있으므로, 해당 작업 행의
**취소** 또는 **강제 중단**을 누르면 됩니다. 서버는 아직 발송되지 않은 예약에
`cancelled_at`을 기록해 이후 `StartJob`이 나가지 않게 하고, 감사 로그에
`남은 예약 배치 중단`을 남깁니다. 이미 발급된 배치는 되돌릴 수 없으므로 해당
작업의 취소/강제 중단 명령으로 에이전트에서 중지하세요. 취소된 작업은 다음 틱에서
건너뛰며, 취소 전에 이미 시작된 다른 PC의 작업에는 영향이 없습니다.

**유지보수 창 종료 시 자동 일시정지**

유지보수 창이 설정된 작업이 창 밖에서 계속 진행되지 않도록 서버 백그라운드
서비스가 **5초** 간격으로 확인합니다. 창 종료 시각이 지나면 아직 진행 중인 작업에
`PauseJob` 명령을 발급하며 본문은 `{"reason":"maintenanceWindow"}`입니다. 발급자는
`system`이고 명령 유효 시간은 기존 `PauseJob`과 같은 12시간입니다. 이미 종료·실패·
취소·일시정지된 작업, 창이 없는 작업, 아직 발송되지 않은 예약 배치는 건드리지
않습니다.

- 발급 여부는 작업 행의 `maintenance_paused_at`에 원자적으로 기록하므로 중복 틱이나
  서버 재시작이 있어도 같은 작업에 두 번 발급하지 않습니다.
- 자동 일시정지는 **자동 재개하지 않습니다**. 에이전트는 `PauseUntil`을 비워 두고
  교사가 재개할 때까지 기다리며, 최대 일시정지 시간에 의한 자동 재개 대상도 아닙니다.
  교사가 대시보드나 API로 재개하면 남은 작업을 이어서 진행합니다. 한 번 자동
  일시정지된 작업은 다시 창 밖으로 나가도 반복 발급하지 않습니다.
- 일시정지 전후 재부팅 예약도 취소·차단되며, 사유는 `유지보수 시간 종료`로
  표시됩니다. 서비스가 종료돼도 유지보수 창 종료 일시정지 사유는 그대로 보존됩니다.
- 감사 로그에는 `job-maintenance-pause`, 작업 타임라인에는
  `maintenance-window-pause`가 기록됩니다. 구버전 에이전트는 새 본문을 해석하지
  않고 기존처럼 수동 일시정지로 처리합니다.

**야간 예약 시작**

교사가 낮에 요청하더라도 유지보수 창 안의 야간 시각에 작업을 자동 시작하도록
예약할 수 있습니다. `/api/admin/jobs/start` 본문에 `scheduledStartAt`(오프셋 포함
ISO 8601, 예: `2026-11-27T23:00:00+09:00`)을 넣거나 대시보드 작업 시작 창의
**예약 시작 시각**을 채웁니다. 비우면 기존처럼 즉시 시작합니다.

- 예약 시작 시각은 현재보다 미래여야 합니다. 현재와 같거나 과거이면 작업·명령·감사
  생성 전에 400으로 거부합니다.
- 정책에 유지보수 창이 있으면 예약 시작 시각의 로컬 `HH:mm`이 그 창 안이어야
  합니다. 현재 시각은 창 밖이어도 예약 시작이면 허용하므로 낮에 야간 작업을 미리
  등록할 수 있습니다. 창이 없으면 미래 시각이면 언제든 예약할 수 있습니다.
- 예약 시작이면 첫 배치부터 즉시 발급하지 않고 모든 배치를 `job_rollout`에
  저장합니다. 배치 간격은 예약 시각부터 계산합니다(예: 23:00 예약 + 30초 간격이면
  2배치는 23:00:30). 예약 시각이 되면 1초 간격 디스패처가 `StartJob`을 `system`
  발급하며, 발급 시점에도 유지보수 창을 확인합니다. 창 밖이면 다음 창이 열릴 때
  발급합니다.
- 작업은 `Pending`·`예약 시작 대기` 상태로 표시되고, 응답의 `scheduledStartAt`·
  `pendingBatches`·`totalBatches`와 타임라인 `start-scheduled`로 확인합니다.
- 서버 재시작·중복 틱에도 `dispatched_at`으로 한 번만 발급됩니다. 시작 전
  **취소**하면 `cancelled_at`이 기록되어 발급되지 않습니다.
- 구버전 API 클라이언트는 `scheduledStartAt`을 보내지 않으면 기존과 동일하게 즉시
  시작합니다.

> 기능 업데이트는 기본 꺼짐이며 명시적으로 켤 때만 설치하고, Server Core의 전체화면 오버레이는 계속
> 비활성입니다. 앱 토큰 인증은 없으며 예약 명령 본문과 감사 로그에 토큰을
> 기록하지 않습니다.

### 8-E. 작업 타임라인·관측 (교사용)

작업 시작 요청에 `correlationId`를 넣지 않으면 LabManager가 서버에서 상관관계 ID를
발급합니다. 같은 값이 작업, 감사 로그, `StartJob`/취소 명령 payload의 `correlationId`,
작업 상세 화면에 함께 기록되므로 한 작업의 흐름을 추적할 수 있습니다. 요청 값은
`[A-Za-z0-9-_]` 형식만 허용되고, 형식이 잘못되면 서버가 새로 발급합니다.

교사 대시보드의 작업 상세에는 `작업 타임라인`과 `상관관계 ID`가 표시됩니다.
타임라인은 작업 생성, 첫 명령 발급, 예약 배치 발급, 교사의 일시중지·재개·취소,
에이전트가 보고한 상태 변화, 시작 명령 거부 실패를 UTC 시각과 함께 기록합니다.
같은 전이는 `job_transitions`의 중복 키로 한 번만 저장됩니다. 기록이 없으면
화면에 `없음`이라고 표시하며, 빈 상태를 실제 상태로 오인하지 않습니다.

기간 리포트는 `/api/admin/reports/jobs`에서 조회합니다.

```powershell
Invoke-RestMethod `
  -Uri "http://127.0.0.1:5080/api/admin/reports/jobs?from=2026-11-27T00:00:00Z&to=2026-11-28T00:00:00Z&limit=100"
# CSV는 동일 경로에 &format=csv를 붙입니다.
```

`from`/`to`는 UTC ISO-8601이고 날짜만 주면 `to`는 그 날의 마지막 순간으로
처리됩니다. `limit`은 1~500으로 제한되며 기본값은 100입니다. 응답의
`totalCount`는 기간 내 전체 작업 수이고 `returnedCount`는 실제 반환 건수입니다.
목록이 잘리면 `truncated=true`와 `omittedCount`(생략된 건수)가 함께 내려와
일부 목록을 전체로 오인하지 않게 합니다. 없는 값은 빈 문자열이 아니라
`없음`/`확인 불가`로 표시하고, 에이전트 보고값이 있으면 추정값보다 우선합니다.

관측 로그는 `%PROGRAMDATA%\UpdateAgent\LabManager\logs\observability.jsonl`에
JSONL 한 줄 이벤트(UTC 시각, 수준, 이벤트명, 작업/에이전트 ID, 상관관계 ID)로
기록됩니다. 현재 파일은 256 KiB를 넘으면 회전되어 `observability.1.jsonl`부터
최대 5개까지 보관되고 기존 콘솔/일반 파일 로깅은 그대로 유지됩니다. 디렉터리에
쓰지 못하면 한 번만 경고하고 서버는 계속 동작합니다.

> 요청 본문과 원시 헤더는 관측 로그·리포트·화면·감사에 남기지 않습니다.
> 리포트 호출도 `/api/admin` 경로를 사용하며, 응답에 자격증명 정보를 포함하지 않습니다.

### 8-F. 에이전트 변조·이탈 탐지 (교사용)

서비스는 체크인마다 허용 목록에 있는 비밀성이 없는 설정(주소, 에이전트 ID, 오버레이
옵션 등)과 실행 중 유효 설정으로 구성 지문을 계산해 보냅니다. LabManager는 지문을
읽을 수 있는 첫 체크인의 값을 기준선으로 저장하고, 이후 값이 달라지면 `설정 변경`을
표시합니다. 지문을 못 읽은 체크인은 기준선을 만들지 않습니다.
지문을 읽거나 만들지 못하면 `무결성 확인 불가`로 표시하며 정상으로 단정하지 않습니다.
기대 버전은 `LabManager:ExpectedAgentVersion`으로 선택적으로 설정합니다. 설정하지
않거나 에이전트 보고값이 없으면 `버전 확인 불가`이고, 값이 다르면 `버전 불일치`입니다.
90초를 넘게 체크인이 없으면 이 화면의 다른 상태와 무관하게 `이탈 · 체크인 없음`으로
표시합니다. 모니터와 대시보드의 PC 목록에서 네 가지 표시를 확인할 수 있습니다.

**탐지할 수 있는 것**: 허용 목록 설정의 변경, 기대 버전과 다른 에이전트 버전,
체크인 공백(서비스 정지·PC 종료·네트워크 차단·설치 제거 등으로 발생), 그리고
지문 자체를 확인할 수 없는 상태입니다.

**탐지할 수 없는 것**: 학생은 로컬 관리자이므로 서비스를 멈추거나 제거하고,
설정·에이전트 파일·체크인 보고 자체를 바꿀 수 있습니다. 이 기능은 이를 막지
않고, 다음 체크인이 도착하거나 체크인이 끊긴 뒤에만 알려줍니다. 첫 체크인 이전의
변조는 기준선 오염을 막을 수 없으므로 기준선 시각과 감사 로그를 함께 확인하세요.
토큰 값은 지문·기준선·감사·응답에 포함되지 않습니다. 토큰처럼 보이는 값을 만나면
원문을 남기지 않고 `확인 불가`로 처리합니다.

변경을 교사가 확인했다면 기준선을 재설정합니다. 현재 지문이 새
기준선이 되고 `설정 변경` 플래그가 해제됩니다. 현재 지문이 확인 불가이면 기준선을
지우고 다시 확인 불가로 남습니다.

```powershell
Invoke-RestMethod `
  -Uri "http://127.0.0.1:5080/api/admin/agents/<PC ID>/integrity/baseline" `
  -Method Post
```

### 8-G. (구) 관리자 토큰 회전 — 현재 없음

> v0.1.54부터 토큰 인증이 제거되어 아래 회전 절차는 과거 기록이며 현재 버전에는 적용되지 않습니다.
> 아래 JSON/명령은 실행하지 마세요.

자동 회전은 **기본값이 사용 안 함**입니다. 오래된 설치가 업그레이드만으로 90일이 지났다고
토큰을 바꾸면 교사 대시보드에 저장된 토큰이 갑자기 무효해지므로, 반드시 교사가 명시적으로
켜야 합니다. `C:\Program Files\UpdateAgent\LabManager\appsettings.json`의 `LabManager` 섹션에
아래 값을 추가한 뒤 LabManager를 다시 시작하세요. **토큰 값은 여기에 쓰지 않습니다.**

```json
{
  "LabManager": {
    "TokenRotation": {
      "Enabled": true,
      "CheckIntervalMinutes": 60
    }
  }
}
```

- `Enabled`: `true`일 때만 백그라운드 서비스가 조건을 확인합니다. 기본값 `false`.
- `CheckIntervalMinutes`: 확인 주기(분). 기본값 60, 최소 5, 최대 1440으로 제한됩니다.
  서비스가 시작된 직후에는 확인하지 않고 첫 주기가 지난 뒤에만 확인합니다.
- 회전 조건: 자동 회전이 켜져 있고, 마지막 변경 시각을 알 수 있으며, **90일을 넘었고**,
  런타임 override 파일에 유효하고 기본값이 아닌 토큰이 있을 때만 한 번 회전합니다.
  조건이 하나라도 없으면 `확인 불가`/`없음`으로 두고 추정하지 않습니다.
- 90일 기준은 마지막 변경 시각부터입니다. 시작 시각이나 설치 시각으로 추정하지 않습니다.

교사가 대시보드의 **지금 회전** 버튼(또는 관리자 토큰이 필요한
`POST /api/admin/token/rotate`)을 누르면 자동 설정과 무관하게 즉시 회전합니다.
새 토큰은 교사 PC의 `%PROGRAMDATA%\UpdateAgent\LabManager\runtime-admin-token.json`
**첫 줄**에 원자적 이동과 ACL 제한을 유지하며 기록됩니다. 서버 응답에는 새 토큰이
없으므로, 교사는 이 설정 파일에서 새 토큰을 안전하게 확인한 뒤 대시보드에 **다시 입력**해야
합니다. 이전 토큰은 브라우저 저장소에서 지워지며 그대로 계속 사용되지 않습니다.
수동으로 정한 토큰을 GitHub 시크릿/보관소에 다시 등록할 때도 값 자체를 로그나 이슈에
붙여넣지 마세요.

감사 기록은 두 곳에 남습니다. `%PROGRAMDATA%\UpdateAgent\LabManager\runtime-admin-token.audit.log`에는
`token-rotated` 이벤트와 SHA-256 지문 앞 12자리만 기록되고, LabManager DB의 감사에는
토큰 값 없이 `token-rotate`가 기록됩니다. 실패하면 이전 토큰을 같은 원자적 경로로 되돌리고
`rolled-back`을 남기며, 복구까지 실패하면 인증을 중단합니다(fail-closed).

```powershell
$adminToken = (Get-Content "<관리자 토큰 파일>" -TotalCount 1).Trim()
Invoke-RestMethod `
  -Uri "http://127.0.0.1:5080/api/admin/token/rotate" `
  -Method Post -Headers @{ "X-Admin-Token" = $adminToken }
```

> 토큰 원문은 로그·리포트·명령줄·저장소·화면·감사에 남기지 않습니다. 로그에는 길이만
> 기록하고, API/대시보드 상태에는 회전 사용 여부·마지막 변경 시각·회전 필요 여부만
> 포함합니다. 값이 없으면 `없음`/`확인 불가`로 표시합니다.

### 8-H. 필터 URL 공유 / 다중 모니터 동기화

대시보드에서 OS 필터 칩을 누르면 주소에 `?os=server`처럼 **허용된 OS 식별자만** 남습니다.
전체 필터(`all`)는 파라미터를 만들지 않으므로 쿼리 없는 기존 주소와 동하게 유지됩니다.
작업 상세 딥 링크 `?job=<작업 ID>`는 그대로 유지되며 필터를 바꿔도 사라지지 않습니다.
뒤로/앞으로 가기는 필터 상태를 URL에서 다시 읽어 복원합니다(필터만 바꿀 때는 히스토리에 새 항목을 남기지 않습니다).

모니터(`/monitor.html`)는 검색어를 `?q=`, 상태 필터를 `?state=`에 담습니다.
상태 값은 `all`·`busy`·`attention`·`offline`만 허용하고, 검색어는 64자 이하의 문자만
허용합니다. `필터 링크 복사` 버튼은 현재 필터가 담긴 주소만 클립보드에 복사합니다.
클립보드 API가 없거나 복사가 거부되면 성공한 것처럼 표시하지 않고 `확인 불가`와
주소창 수동 복사 안내를 보여 줍니다.

여러 모니터 창/탭은 같은 브라우저 프로필에서 `BroadcastChannel`로 필터를 공유합니다.
창을 열거나 검색어/상태를 바꾸면 다른 창의 표와 URL이 함께 갱신됩니다.
채널을 쓸 수 없는 브라우저에서는 `storage` 이벤트로 동일하게 동기화하며,
다른 창이 없으면 아무 메시지도 보내지 않습니다. 같은 탭이 보낸 메시지는 보낸 탭 식별자
(source id)로 무시하고, 원격에서 받은 필터는 다시 브로드캐스트하지 않으므로 메아리 루프가
생기지 않습니다.

> **자격증명 정보는 절대 URL·쿼리·클립보드·브로드캐스트·필터 저장 값에 넣지 않습니다.**
> 관리자 인증은 기본 비활성이라 별도 로그인/토큰 입력이 없습니다. `LabManager:AdminAuth:Token`을 설정하면 대시보드/모니터 접속 시 관리자 토큰 입력이 필요하며, 토큰은 `X-Admin-Token`/Bearer 헤더로만 전송됩니다(쿼리 문자열/쿠키 사용 안 함). 링크를 받은 사람은
> 같은 대시보드를 바로 볼 수 있으므로, 공유 링크는 랩 LAN 안에서만 취급하세요.

공유 링크에 알 수 없는 필터 값이 있으면 `확인 불가` 안내를 보여 주고 해당 값은 무시하며
`없음`/`전체`로 표시합니다. 정상 데이터라고 추측하지 않습니다. 복구 방법은 다음과 같습니다.

1. 주소창에서 알 수 없는 `os=`, `q=`, `state=` 값을 지우거나 올바른 값으로 바꿉니다.
2. 대시보드는 OS 칩의 `전체`, 모니터는 상태 선택의 `전체`와 검색어 지우기를 누릅니다.
3. 그래도 필터가 이상하면 새로고침 후 필터 링크를 다시 복사해 공유합니다.

### 8-I. 예약 전원 운영

예약 전원은 **기존 체크인 명령 채널**로 배포합니다. 새 포트/서비스/방화벽 규칙은 없습니다.
관리자 인증이 꺼져 있으면 모든 API가 무인증이며 감사 로그를 사용합니다. 인증을 켜면 `/api/admin/*`만 토큰이 필요하고 `/api/agent/*` 체크인은 기존처럼 동작합니다. 랩 LAN 밖으로 노출하지 마세요.

```text
POST /api/admin/agents/{agentId}/power-schedule        { rules: [...], overwrite: true }
POST /api/admin/agents/{agentId}/power-schedule/clear
GET  /api/admin/power/profiles
POST /api/admin/power/profiles/apply                   { profile, agentIds?: [], overwrite?: true }
POST /api/admin/power/wake-roster                      { csv: "seat_no,ip,mac,hostname,..." }
```

- 허용 동작은 `shutdown`/`reboot`뿐입니다. `lock`, `logout`, `screenOff`, `alarm`, `pre_command`는
  세션 0 서비스에서 안전하지 않아 거부됩니다. 프리셋 적용 시 해당 규칙은 자동으로 제외됩니다.
- 예약 전원 명령(`applyPowerSchedule`/`clearPowerSchedule`)은 12시간 후 사라지지 않는
  **영속 명령**입니다. 오프라인 PC도 다음 체크인에서 최신 규칙을 받습니다.
- 같은 PC에 새 예약/해제를 발급하면 아직 전달되지 않았거나 결과가 확정되지 않은 이전
  예약 전원 명령을 서버가 `Rejected`로 대체합니다. 마지막으로 발급한 규칙이 최종 상태가 됩니다.
- `reboot`/`shutdown`/`unlockInput` 같은 즉시성 명령은 발급 후 **10분** 안에 전달된 경우에만
  실행됩니다. 오래 오프라인이던 PC가 늦게 재부팅되는 것을 막습니다. `StartJob`은 12시간입니다.
- `overwrite`를 생략하면 `true`(기존 규칙 교체)입니다. 기존 규칙에 병합하려면
  `overwrite:false`를 명시합니다. 교실 프리셋도 같은 기본값을 사용합니다.
- 에이전트가 체크인에서 `supportedCommandTypes`에 예약 전원을 보고하지 않으면 API는
  `409`로 거부하고, 이미 남아 있던 미전달 명령은 체크인 시 `Rejected` 처리합니다.
  예약 전원을 쓰기 전에 학생 PC 에이전트를 먼저 업데이트하세요.
- 명령 정리(7일)는 아직 유효한 미전달 예약 전원 명령을 보존하고, 이미 만료된 예약 명령만
  삭제합니다. 에이전트를 삭제하면 해당 PC의 미전달 명령과 미발송 롤아웃도 함께 정리됩니다.
- 현재 대시보드에는 예약 전원/WOL 명단 전용 UI가 없습니다. 아래 API 또는 PowerShell로
  운영하세요.
- `interval` 규칙은 생성 시각 기준 분 단위로 발화하며 규칙의 `time` 값을 사용하지 않습니다.
- 업데이트 실행 중·재부팅 대기 중·`idle_only` 규칙에서 대화형 사용자가 로그온한 경우에는
  유예 시간 만료 직전에도 게이트를 다시 확인해 실행을 건너뜁니다.
- 중복 방지 슬롯은 `%ProgramData%\UpdateAgent\power-schedule.json`에 저장되어 서비스 재시작 후에도 유지됩니다.
- 명단 WOL은 CSV의 행별 IP/MAC을 기존 `WakeOnLanService`로 전송합니다. VLAN 간 전달은
  기존 WoL 런북(라우터 릴레이)을 따릅니다.

### 8-J. 에이전트 등록 관리 창 (교사용)

대시보드 상단의 **에이전트 등록 관리** 버튼은 등록된 PC를 한 화면에서 확인하고
재이미징·폐기된 PC를 등록 해제하는 창을 엽니다.

- 창에는 등록된 PC 수(온라인/오프라인)와 PC 이름·에이전트 ID·IP·OS·에이전트 버전·
  온라인 상태·마지막 체크인·이탈 표시가 나옵니다. PC 이름/에이전트 ID/IP로 검색할 수
  있으며, 목록은 대시보드 새로고침(5초) 때 자동으로 갱신됩니다.
- **등록 해제**는 확인 창을 거친 뒤 기존 `DELETE /api/admin/agents/{agentId}` API를
  호출합니다. 해제 시 해당 PC의 개별 업데이트 옵션, 무결성 기준선, 설치 업데이트 목록,
  아직 전달되지 않은 명령, 예약된 단계적 롤아웃이 함께 정리됩니다. 완료된 작업 이력과
  감사 로그는 보존됩니다.
- 등록 해제는 학생 PC에 설치된 에이전트 서비스를 제거하지 않습니다. 서비스가 계속
  실행 중이면 다음 체크인에 같은 ID로 다시 등록되므로, 실제 정리가 필요하면 학생 PC의
  서비스를 먼저 중지·제거하거나 재이미징하세요.
- 등록 해제는 감사 로그에 `agent-delete`(행위자 `teacher`, 대상 `<PC 이름>/<에이전트 ID>`)로
  기록됩니다.

## 9. 보안 주의

- 관리자 인증은 기본 비활성입니다. 필요하면 `LabManager:AdminAuth:Token`으로 `/api/admin/*`를 보호하고, `LabManager:Https`로 HTTPS를 활성화하세요(기본 HTTP). 배포 폴더와 USB를 보호하고 LabManager 프리셋 포트(기본 5080)는 랩 LAN에서만 노출하세요.
- 설치 exe와 같은 폴더의 `agent-install.ini`에는 LabManager URL만 둡니다.
- 학생이 로컬 관리자이므로 `agent.json`과 서비스 설정을 직접 볼 수 있습니다.
  ACL은 관리자/SYSTEM으로 제한되어 있지만, 관리자 권한 자체는 막을 수 없습니다.
- **Windows 자동 로그온(선택)** 암호는 학생 PC의 LSA 비밀(`DefaultPassword`)과 DPAPI(LocalMachine)
  보호 파일, LabManager의 DPAPI 보호 `command_secrets`에만 저장됩니다. 서버 명령 본문·감사
  로그·텔레메트리에는 평문이 남지 않지만, 기본 HTTP 구간에서는 전송 중 노출될 수 있으므로
  아래 9-A의 전송 구간 완화를 적용하세요. 자동 로그온은 작업 종료 시 자동 해제됩니다.

### 9-A. 서버↔에이전트 경계의 잔여 위험

아래 항목은 현재 구조에서 완전히 제거되지 않은 위험입니다. 운영 전에 완화 조치를 적용하세요.

| 위험 | 현재 동작 | 운영 완화 |
|---|---|---|
| 평문 HTTP | 기본 배포는 `http://<교사-PC>:<프리셋 포트>`이며 명령·작업 상태가 LAN에 노출됩니다. 서버는 시작 시 경고를 기록합니다. | 신뢰된 교실 VLAN에서만 프리셋 포트를 허용하고, 가능하면 HTTPS 역방향 프록시 또는 Kestrel 인증서를 사용합니다. 인터넷에 직접 노출하지 않습니다. |
| 자동 로그온 암호 전달 | 설정 명령은 10분 TTL로 발급되고 서버 DB에는 DPAPI로 보호되지만, 에이전트 체크인 응답은 기본 HTTP로 전달되어 LAN에서 스니핑될 수 있습니다. | 신뢰된 VLAN/HTTPS에서만 자동 로그온을 설정하고, 업무용 계정과 다른 암호를 사용합니다. 작업 종료 시 자동 해제되는지 확인합니다. |
| 무인증/선택 인증 | 기본값은 무인증입니다. `AdminAuth.Token`을 설정하면 `/api/admin/*`는 토큰이 필요하지만, `/api/agent/*` 체크인은 여전히 무인증이며 LAN 내부에서는 다른 `agentId`를 사칭할 수 있습니다. 명령 결과 소유자·ID 형식·상한 검증으로 피해를 줄이지만 사칭 자체는 막지 못합니다. | 프리셋 포트를 신뢰된 교실 VLAN으로 제한하고, 필요 시 `AdminAuth.Token`+HTTPS를 켭니다. 학생 PC를 신뢰할 수 없으면 per-agent 인증서/토큰 도입 전까지 원격 명령을 최소화합니다. |
| `MachineGuid` 복제 | `agentId`는 `MachineGuid`에서 파생됩니다. sysprep 없이 이미지를 복제하면 여러 PC가 같은 ID로 체크인합니다. 서버는 컴퓨터 이름 변경을 감사 로그에 남깁니다. | 이미지 배포 전 `sysprep /generalize`를 실행하거나 복제 후 `MachineGuid`를 새로 생성합니다. 동일 ID가 보이면 감사 로그의 `agent-name-changed`를 확인합니다. |
| 온라인 판정 90초 vs 재시도 300초 | 서버/대시보드는 90초 동안 체크인이 없으면 오프라인으로 표시하지만, 에이전트 재시도 백오프는 최대 300초입니다. 일시적 네트워크 오류에도 오프라인으로 보일 수 있습니다. | 90초는 “최신” 표시 기준이며 PC 고장으로 단정하지 않습니다. 장시간 오프라인이면 네트워크/서비스 로그를 확인합니다. |
| 명령 TTL | 즉시 전원 명령 10분, `StartJob` 12시간, 예약 전원은 영속입니다. 장기 오프라인 PC는 즉시성 명령을 놓칠 수 있습니다. | 예약 전원은 desired-state로 다시 발급되고, 즉시 재부팅/종료가 필요하면 PC가 온라인일 때 실행합니다. |
| 요청 본문 4MB | 체크인/관리자 요청 본문은 4MB로 제한됩니다. 초과 요청은 Kestrel이 거부합니다. | 대량 명단은 분할하고, 비정상적으로 큰 체크인은 에이전트 로그를 확인합니다. |
| 구버전 에이전트 | 새 명령 타입을 모르는 에이전트에는 해당 명령을 발급하지 않고, 남아 있던 명령도 거부합니다. | 서버 업그레이드 후 학생 PC 에이전트를 순차 업데이트합니다. API의 `409`/`unsupported` 응답을 확인합니다. |

실 PC 50대 동시 배포·재부팅·방화벽 E2E는 이 환경에서 검증하지 않았습니다. 파일럿에서
위 항목과 복구 절차를 실제로 확인하세요.

## 10. 변경 이력

- 2026-11-21: 교사 PC 구성/검증(`setup-labmanager-lab.ps1`), 인벤토리 기반 패키지 생성
  (`deploy-agents.ps1`), 샘플 CSV, 이 런북 추가. 제품 코드 변경 없음(버전 유지 `0.1.13`).
- 2026-11-21: Windows 종류 구분/필터, OS별 프리셋, PC별 옵션 저장, OS 안전 규칙 추가(`v0.1.15`).
- 2026-11-21: 혼합 OS 선택 시 오버레이 옵션이 불필요하게 꺼지던 대시보드 문제 수정(`v0.1.16`).
- 2026-11-21: 5회 자아성찰 결과 반영 — 저장된 PC별 옵션 재사용, 프리셋 로그온 일시중지 기본 해제,
  OS 안내 문구/정책 해석 정확도 개선(`v0.1.17`).
- 2026-11-22: 설치 exe와 같은 폴더의 `agent-install.ini` 자동 읽기와 PC별 패키지 생성 추가(`v0.1.23`).
- 2026-11-22: 자아성찰 심층 감사 반영 — 설치 전 검증, 그룹 방화벽 규칙 실제 등록, 토큰 ACL/삭제 확인,
  업그레이드 시 기존 설정 보존, `/Upgrade` 래퍼 옵션(`v0.1.26`).
- 2026-11-22: 자아성찰 6~10회 결함 수정 — LabManager 첫 설치 fail-closed, 기능 업데이트 2차 승인 강제,
  명령 결과 소유자 검증, 서버 정책 영속화/페일클루즈, 체크인 직렬화, 수동 일시정지 유지(`v0.1.27`).
- 2026-11-23: 자아성찰 20회 결함 수정 — 학생 인바운드 방화벽 제거, 실행 정책 일원화,
  명령 결과 수락 검증, check-in ID 상한, 릴리스 노트 자동화(`v0.1.31`).
- 2026-11-24: 업데이트 설치 시 기존 토큰 재사용/교체 선택 화면 추가(`v0.1.32`).
- 2026-11-24: 교체 선택 시 릴리스 내장 토큰 사용, 외부 토큰 파일은 선택 사항으로 변경(`v0.1.33`).
- 2026-11-24: 자아성찰 25회 결함 수정 — 재사용/교체 토큰 규칙 정리, 체크인 결과·감사 제한·UTC 일관성,
  시크릿 검증과 설치 안전성 보강, 문서 정합성 개선(`v0.1.34`).
- 2026-11-24: 순수 창작 공통 Guard DLL 도입 — 토큰·URL·UTC 규칙 일원화, 런타임 관리자 토큰 충돌 차단,
  브라우저 앱 모드 주소 검증(`v0.1.35`).
- 2026-11-24: 순수 DLL 5회 반복 감사 — Guard 규칙 보강과 공유 적용, Core UTC/정책/ID 일원화,
  LabManager 체크인 검증·ack·캐시 정리, UI 실패 처리·주소/창 크기 검증, 문서·패키징 보강(`v0.1.36`).
- 2026-11-24: LabManager 토큰 교체 경로 대소문자 무관 키 검색과 단계별 진단 로그 보강(`v0.1.37`).
- 2026-11-27: 개선 1 — `scripts/load-rehearsal.ps1` 추가, 50대 합성 체크인 부하 리허설 런북과
  합격 기준 정리(제품 버전 변경 없음, 실 PC 증적과 구분).
- 2026-11-27: 개선 3 — 옵트인 단계적 롤아웃/유지보수 창, 배치 예약 영속화와 중복 방지,
  남은 배치 취소 전파·회귀 테스트 추가(제품 버전 변경 없음).
- 2026-11-28: 개선 5 — 구성 지문 기준선·버전 불일치·이탈 탐지와 교사 기준선 재설정,
  비밀값 비포함 규칙 및 회귀 테스트 추가(제품 버전 변경 없음).
- 2026-11-30: 예약 전원 운영(8-I) 추가, 구 로그온 예약 작업 안내를 `UpdateAgentLabManager` 서비스로
  정정, 제품 경로/참조 도구 표현 분리(제품 버전 `0.1.53`, 태그·Release 미생성).
- 2026-12-03: 4차 심층 감사 — 명령 타입별 TTL, 예약 전원 영속화/대체, 구버전 capability
  게이팅, 서버 시각 기준 만료, 시작 전 작업 즉시 취소, 입력 상한, 서버↔에이전트 잔여 위험(9-A)
  문서화(제품 버전 `0.1.53` 유지, 태그·Release 미생성).
- 2026-12-10: WUA 검색 안정화(`ClientApplicationID`, 일시 오류 선별 재시도, HRESULT 한국어 안내)와
  Windows 자동 로그온(로컬 계정, LSA 비밀+DPAPI, 서버 DPAPI `command_secrets`, 작업 종료 시 자동 해제)
  추가. 자동 로그온 전송 구간 위험을 8-A/9-A에 문서화(`v0.1.86`).
- 2026-12-10: `WU_E_NO_CONNECTION` 일시 오류 분류, `WU_E_NO_INTERACTIVE_USER` 문구 정정,
  손상된 자동 로그온 자격 증명을 "구성됨"으로 보고하지 않도록 상태 판정 보정(`v0.1.87`).
