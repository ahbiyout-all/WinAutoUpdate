# 작업 로그

이 문서는 UpdateAgent 프로젝트의 주요 작업 이력을 날짜별로 기록합니다.
빌드/테스트 결과와 산출물 해시는 작업 시점 기준이며, 이후 빌드에서 달라질 수 있습니다.

---

## 2026-12-23 v0.1.135 — 감사 로그·명령 이력 필터와 CSV 내보내기

### 추가 기능

- **감사 로그 필터 API**: `GET /api/admin/audit`에 `actor`·`action`·`target`(부분 일치, ASCII 대소문자 무시), `from`·`to`(UTC 기간), `limit`, `format=csv` 쿼리를 추가했습니다. 잘못된 기간은 400으로 거절합니다. 기존 `limit`만 보내는 호출은 그대로 동작합니다.
- **명령 이력 필터 API**: `GET /api/admin/agents/{agentId}/commands`에 `status`=`all`(또는 생략)·`active`(Pending+Delivered)·상태 이름(`pending`/`delivered`/`succeeded`/`failed`/`expired`/`rejected`, 대소문자 무시), `from`·`to`, `limit`, `format=csv` 쿼리를 추가했습니다. 숫자·쉼표 목록·모르는 상태는 400으로 거절합니다.
- **CSV 내보내기** (`HistoryReportBuilder`, `CsvExport`): 작업 보고서 CSV와 같은 이스케이프(쉼표·따옴표·줄바꿈 인용, `=`·`+`·`-`·`@` 선행 값은 `'` 접두로 수식 주입 방지)를 공용 `CsvExport`로 분리했습니다. 빈 결과도 조건과 0건을 남기고, `totalCount`/`truncated`/`omittedCount`로 제한에 걸린 목록을 전체로 오인하지 않게 했습니다. 명령 CSV는 `payloadJson` 열을 만들지 않고 결과 메시지는 `ObservabilityEvent.MaskSecrets`로 비밀값을 마스킹합니다. 감사 CSV에도 같은 마스킹을 적용합니다.
- **저장소 조회 확장**: `LabStore.GetAuditAsync(AuditQuery)`·`CountAuditAsync`와 `GetCommandsAsync(CommandQuery)`·`CountCommandsAsync`를 추가했습니다. 필터는 모두 매개변수화된 SQL에서 적용하며 기존 정수/문자열 인자 메서드는 그대로 위임합니다.
- **대시보드**: 감사 로그 패널에 행위자·동작·대상·기간 필터와 초기화·**CSV 내보내기** 버튼을 추가했고(입력 300ms 디바운스), **명령 이력** 창에 상태 선택(기본 `active`)·CSV 버튼을 추가했습니다. 전달된 명령은 읽기 전용으로 표시하며 취소 버튼은 `Pending`에만 보입니다. 다운로드 파일명의 에이전트 ID는 기존 `IsSafeAgentIdSegment` 규칙으로 정리합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 1006개 통과(신규 `HistoryFilterCsvTests` 8개 포함).
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 구문 오류 없음.
- 스모크: 임시 데이터 폴더로 서버 실행 → 체크인·명령 발급 → 감사 필터(`action=COMMAND&actor=teacher` 1건, 없는 동작 0건 `[]`, 잘못된 기간 400), 감사 CSV 헤더·UTF-8, 명령 상태 필터(`active` 1건, `succeeded` 0건 `[]`, 모르는 상태 400), 명령 CSV 헤더·UTF-8 확인.

---

## 2026-12-21 v0.1.134 — 진단 ZIP 미리보기

### 추가 기능

- **진단 미리보기 API**: `GET /api/admin/agents/{agentId}/diagnostics/{fileName}/preview`. 서버에 보관된 진단 ZIP을 압축 해제하지 않고 메모리에서 읽어 `summary.txt`·최근 로그의 내용을 JSON으로 돌려줍니다. ZIP 다운로드 없이 대시보드에서 바로 확인할 수 있습니다.
- **안전 상한** (`DiagnosticsPreview`): 항목 20개, 항목당 128KB(로그는 끝부분/요약은 앞부분), 전체 표시 512KB, 항목당 원본 8MB, ZIP당 압축 해제 32MB. 비텍스트 항목은 목록만 표시하고, 손상 ZIP은 422로 안내합니다. 텍스트가 아닌 항목(.txt/.log/.json 외)은 미리보기를 생략합니다.
- **대시보드**: PC 행 **진단 파일** 버튼이 바로 다운로드하던 동작을 `diagnostics-modal`로 바꿔, 보관된 진단 파일 목록(최신순, 최대 10개)과 선택 파일의 미리보기를 보여 줍니다. **미리보기**·**다운로드**·**새로고침** 버튼 제공, 최신 파일은 자동 미리보기.
- 경로 검증(`IsDiagnosticFileName`, `IsSafeAgentIdSegment`)은 기존 다운로드와 동일하게 적용합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 998개 통과(신규 `DiagnosticsPreviewTests` 8개 포함).
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 구문 오류 없음.
- 스모크: 임시 데이터 폴더로 서버 실행 → 체크인 → 진단 ZIP 업로드 → 목록·미리보기 응답(항목 2개·텍스트 길이 확인) → 잘못된 파일명 400·없는 파일 404 확인.

---

## 2026-12-21 v0.1.133 — 작업 정체 원인 진단 패널

### 추가 기능

- **정체 원인 진단 API**: `GET /api/admin/agents/{agentId}/diagnosis`. 체크인(연결·서비스 생존·디스크·WU 사용 여부·재부팅 대기), 최근 작업(일시중지 사유·상태 갱신 정체·재부팅 예약/횟수·실행 시간·마지막 오류·Maestro 확인), 대기/전달 명령을 서버에서 한 번에 판정해 `critical`/`warning`/`info` 항목으로 돌려줍니다. 읽기 전용이며 어떤 상태도 바꾸지 않습니다.
- **판정 규칙** (`StallDiagnosis`): 에이전트 오프라인(작업 중이면 심각), 서비스 중지 신호, 디스크 여유 부족, Windows Update 일시중지, 명령 미전달(5분↑)·결과 없음(30분↑), 작업 일시중지 사유, 최대 재부팅 횟수 도달, 재부팅 미예약, 상태 갱신 정체(20분↑ 주의/60분↑ 심각), 최대 실행 시간 초과, WUA 사용 중, 재부팅 대기, 마지막 오류, Maestro 확인 필요, DRY RUN.
- **대시보드**: PC 행 **원인** 버튼과 작업 상세의 **정체 원인** 버튼이 `diagnosis-modal`을 엽니다(요약 + 항목별 근거·다음 행동·새로고침).
- `LabStore.GetLatestJobForAgentAsync` 추가(PC별 최신 작업 1건).

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 990개 통과(신규 `StallDiagnosisTests` 12개 포함).
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 구문 오류 없음.
- 스모크: 임시 데이터 폴더로 서버 실행 → 체크인 등록 → `diagnosis` 응답 `no-job:info` 확인.

---

## 2026-12-21 v0.1.132 — 진단 업로드 에이전트 ID 경로 검증

- 진단 업로드(`POST /api/agents/diagnostics`)에도 `IsSafeAgentIdSegment` 검증을 적용해 등록 조회에만 의존하지 않는 심층 방어를 추가했습니다.
- 검증: 빌드 경고 0/오류 0, 테스트 978개 통과.

---

## 2026-12-20 v0.1.131 — 대기 명령 창에 전달된 명령 표시

- 대기 명령 창이 `전달됨`(에이전트가 실행 중일 수 있음) 명령도 상태와 함께 표시하되, 취소 버튼은 `대기` 명령에만 제공합니다.
- 검증: `node --check` 통과, 빌드 경고 0/오류 0, 테스트 978개 통과.

---

## 2026-12-20 v0.1.130 — 진단 파일 경로 검증

- 관리자 진단 목록/다운로드 API에서 에이전트 ID를 경로 조각으로 쓰기 전에 문자 집합을 검증(`IsSafeAgentIdSegment`)해 경로 이탈을 차단했습니다.
- 검증: 빌드 경고 0/오류 0, 테스트 978개 통과.

---

## 2026-12-20 v0.1.129 — 진단 파일 보존 정책

- 진단 ZIP 업로드 후 PC별 최신 10개만 유지하고 오래된 파일은 삭제합니다(사용 중이면 다음 업로드에서 재시도). 디스크 무한 증가를 막습니다.
- 검증: 빌드 경고 0/오류 0, 테스트 978개 통과.

---

## 2026-12-20 v0.1.128 — 대기 명령 취소 안전성 수정

### 수정 내용 (자아성찰)

- **전달된 명령 취소가 실제 동작과 어긋나던 문제**: `Delivered` 명령은 에이전트가 이미 실행 중일 수 있어, 서버에서 취소(실패 확정)해도 에이전트는 계속 실행하고 이후 결과는 중복으로 거부됐습니다. `LabStore.CancelPendingCommandAsync`가 `Pending`만 취소하도록 좁히고, 대시보드 목록·안내 문구도 대기 명령만 취소 가능하게 맞췄습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 978개 통과.
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 구문 오류 없음.

---

## 2026-12-20 v0.1.127 — 대기 명령 관리 (조회·취소)

### 추가 기능 (교사 요청)

- **대기 명령 조회·취소**: PC 행 **대기 명령** 버튼이 해당 PC의 명령 목록을 창으로 보여 주고, 아직 처리되지 않은(`pending`/`delivered`) 명령만 **취소**할 수 있습니다.
  - `LabStore.CancelPendingCommandAsync`: 대기/전달 상태만 실패로 확정(이미 완료·만료된 명령은 변경하지 않음). 에이전트 결과와 충돌하지 않습니다.
  - API: `POST /api/admin/agents/{agentId}/commands/{commandId}/cancel` (취소 불가면 409). 취소는 `command-cancel` 감사 로그로 남습니다.
  - 대시보드: `commands-modal`(목록·상태·취소·새로고침).

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 978개 통과.
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 구문 오류 없음.

---

## 2026-12-20 v0.1.126 — 서버→에이전트 제어 고도화 (서비스 재시작·진단 수집·결과 요약)

### 추가 기능 (교사 요청)

1. **원격 서비스 재시작** (`RestartAgentService`, 명령 21, capability 게이트)
   - 에이전트 서비스는 실행 중인 자기 프로세스를 멈출 수 없으므로, 분리된 cmd 프로세스가 5초 후 `sc stop` → 대기 → `sc start`(일시 실패 대비 2회 시도)를 수행합니다.
   - 대시보드: PC 행 **서비스 재시작**, 일괄 **서비스 재시작** 버튼. API: `POST /api/admin/agents/{agentId}/restart-service`.
   - 서비스 이름은 허용 문자만 남겨 명령줄 주입을 막습니다(`AgentServiceRestart.NormalizeServiceName`).
2. **원격 진단 수집** (`CollectDiagnostics`, 명령 22, capability 게이트)
   - 에이전트가 요약(버전·OS·서비스 상태·LabManager 주소·체크인/DRY RUN/자동 승인 옵션·Windows 업데이트 일시중지·자동 로그온 구성 여부·현재 작업·대기 셀프 업데이트·대기 명령 결과 수)과 최근 로그(오늘 서비스 로그 + 최신 에이전트 업데이트 로그, 파일당 끝 2MB·최대 3개)를 ZIP으로 만들어 `POST /api/agents/diagnostics`로 업로드합니다. 암호 등 비밀값은 넣지 않습니다.
   - LabManager는 `{DataDirectory}\diagnostics\{agentId}\`에 저장합니다(32MB 상한, 전역 4MB Kestrel 상한은 이 요청에 한해 완화, 파일 이름은 서버가 생성). 업로드는 감사 로그에 남습니다.
   - 대시보드: PC 행 **진단**(수집 요청)·**진단 파일**(최신 ZIP 내려받기), 일괄 **진단 수집**.
   - API: `GET /api/admin/agents/{agentId}/diagnostics`(목록), `GET /api/admin/agents/{agentId}/diagnostics/{fileName}`(다운로드, 서버가 만든 이름 형식만 허용).
3. **일괄 명령 결과 요약 개선**: 실패 사유를 PC 수와 함께 묶어(예: `3대: 오프라인`) 최대 2개 사유를 표시합니다.

### 회귀 테스트 12개 추가 (`AgentControlTests`)

- 새 명령 2종의 capability 게이트, 재시작 명령줄(지연·중지 1회·시작 2회), 서비스 이름 정리, 지연 상한.
- 진단 ZIP 내용(요약·로그), 로그 선택(최신 서비스 + 최신 업데이트 로그, 최대 3개), 없는 폴더 처리, 로그 끝부분만 읽기.
- 대시보드·서버 엔드포인트 연결 확인.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 978개 통과.
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 구문 오류 없음.

---

## 2026-12-19 v0.1.125 — 업데이트 시작 시 항상 사전 재부팅

### 변경 내용 (교사 요청)

- 업데이트 작업을 시작하면 **재부팅 대기 여부와 무관하게** 검색/설치 전에 항상 먼저 재부팅합니다(`UpdateJobRunner.RebootBeforeScanAsync`).
- 기존 "재부팅 필요 시에만" 조건과 그 판단용 WUA 상태 호출을 제거했습니다. 이미 받아 둔 업데이트가 있으면 이 재부팅으로 적용되고, 부팅 후 서비스가 로그온 없이 검사를 이어갑니다.
- 유지되는 제외 조건: `DRY RUN`, **자동 재부팅 안 함(수동)** 정책, 최대 재부팅 횟수가 0이거나 이미 소진된 경우. 안내 시간은 기존 **시작 전 재부팅 안내(초)** 설정(기본 30초, 10~600초)을 사용합니다.
- 사전 재부팅은 작업당 한 번만 수행합니다(재개된 작업은 재부팅 횟수로 판단해 반복하지 않음).

### 테스트

- `PreStartRebootTests`: 재부팅 대기가 없어도 재부팅 후 검사를 이어가는 동작으로 갱신하고, 재부팅 후 재개 경로를 검증.
- 안전 회계·재확인 등 다른 시나리오 테스트는 새 내부 테스트 시임(`UpdateJobRunnerOptions.SkipPreStartReboot`)으로 사전 재부팅을 건너뜁니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 966개 통과.

---

## 2026-12-19 v0.1.124 — 자아성찰·심층 감사 (확인 응답 경합, 미연결 API 정리)

### 감사 범위

명령 결과 저장·전송 경로(`CommandExecutor`), 체크인 클라이언트(`LabManagerClient`), 서버의 결과 수락/거부 처리(`AgentCheckInHandler`·`LabStore`), 체크인 상세 스로틀(`CheckInDetailThrottle`), 셀프 업데이트 확인 서비스(`SelfUpdateConfirmationService`).

### 발견·수정 2건

1. **제한 시간과 사용자 응답의 경합**: `RequestAsync`가 시간 초과로 끝나는 순간 사용자 응답(`TryAnswer`)이 이미 승인/연기로 완료돼 있어도 `TimedOut`으로 보고했습니다. 트레이는 "승인"을 표시했지만 명령은 보류로 실패하는, 신고 증상과 같은 계열의 문제입니다. 시간 초과 시 완료된 응답을 우선 읽도록 수정했습니다.
2. **미연결 API 정리**: `SelfUpdatePromptTracker.WasPrompted`는 테스트에서만 사용되어 제거했습니다. 회귀 테스트는 실제 동작인 `TryBeginPrompt` 반환값으로 검증합니다.

### 자아성찰 후 유지 판단

- 서버 결과 처리: 제출된 모든 결과에 수락/거부 outcome을 돌려주고, 에이전트는 그 ID를 모두 큐에서 제거합니다(재전송 고착 없음). 결함 없음.
- `CheckInDetailThrottle`: 상세를 실제로 실어 보낸 요청만 확인 처리합니다. 결함 없음.
- `LabManagerClient`: 실패 카운터 상한·서버 시각 오프셋 보정·URL 자격 증명 마스킹이 유지됩니다.
- 셀프 업데이트 워치 루프: 일시 오류는 다음 주기에 재시도합니다.
- `AgentUpdateInstaller.IsInstallerRunning`의 프로세스 이름 검사: 실제 불일치 증거가 없어 유지합니다(설치 로그가 확보되면 재검토).

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 966개 통과.

---

## 2026-12-19 v0.1.123 — 자아성찰·심층 감사 (셀프 업데이트 결과 보고 오류 등)

### 감사 범위

최근 변경분(셀프 업데이트 확인·결과 확정, WUA 컬렉션 우회)과 그 실행 경로를 다시 검토했습니다.

### 발견·수정한 실제 결함 3건

1. **셀프 업데이트 설치 시작 직후 성공 결과가 서버에 남던 문제 (v0.1.100 설계 무효 확인)**
   - `CommandExecutor`는 `AsyncLocal`로 "이 명령은 결과를 직접 처리했다"를 배치에 전달했습니다.
   - 그러나 .NET에서 `AsyncLocal` 값은 호출자로 되돌아오지 않습니다(별도 실험으로 확인: 동기·비동기 피호출 모두 `False`).
   - 서버는 첫 결과만 수락하므로(`LabStore.CompleteCommandResultsAsync`가 `Pending`/`Delivered` 상태만 갱신), 설치 프로그램이 나중에 실패해도 서버에는 영구히 "성공"으로 남았습니다.
   - 수정: `CommandExecutionContext` 객체를 명령 실행에 명시적으로 전달해 결과 처리 여부를 돌려받습니다.
2. **COM 열거 우회의 예외 범위 부족**: KB5039302 대응 열거 폴백이 `COMException`만 잡아, 바인더 등 다른 예외가 나면 전체 검색/목록이 실패했습니다. 최선 노력 경로답게 어떤 예외든 부분 결과로 마감하도록 보강했습니다(검색·설치 목록 양쪽).
3. **`SelfUpdatePromptTracker` 순서 목록 중복**(직전 릴리스에서 추가한 클래스의 자체 결함): 응답 전달 실패로 기억을 해제한 뒤 같은 요청을 다시 등록하면 이전 항목이 순서 목록에 남아, 상한 정리 시 최신 기억이 조기에 삭제될 수 있었습니다. 해제 시 목록에서도 제거합니다.

### 자아성찰 후 유지 판단

- 서버 기본값(`RequireUserConfirmation ?? true`)과 대시보드의 `requireUserConfirmation: true`는 의도된 안전 기본값으로 유지합니다(에이전트의 `AutoApproveAppUpdate` 기본 승인이 최신 에이전트에서 완화).
- 콘솔 열거(`foreach (dynamic ...)`)는 COM `_NewEnum`을 DLR이 지원하는 범위에서만 동작하며, 실패해도 위 폴백 규칙으로 전체 실패가 되지 않습니다.

### 회귀 테스트 7개 추가

- `WindowsUpdateApiTests`: Count 접근 오류 시 열거 폴백, 열거도 실패할 때 전체 검색 불실패, 정상 컬렉션 읽기·중복 제거, 설치 목록의 같은 폴백 2건.
- `SelfUpdatePromptTrackerTests`: 해제 후 재등록이 조기 망각되지 않음.
- `SelfUpdateConfirmationTests`: 배치 결과 억제가 `AsyncLocal`에 의존하지 않음(명시 컨텍스트).

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 966개 통과.

---

## 2026-12-19 v0.1.122 — 셀프 업데이트 확인 응답 유실 수정

### 증상과 근거

"LabManager에서 AGENT에 업데이트를 보내면 AGENT에서 수락 후 진행이 안 됨" 신고를 실제 PC 로그로 확인했습니다.

- `%ProgramData%\UpdateAgent\LabManager\labmanager.db`의 명령 기록: 2026-12-16과 12-18의 원격 에이전트 업데이트 명령이 `사용자 확인 응답이 없어 에이전트 업데이트를 보류했습니다`로 5분 후 만료됐습니다(12-18 15:32→15:37, 대상 0.1.118).
- `service-20261218.log`: 원격 명령 수신 1줄 외에 확인 결과(연기/보류) 기록이 전혀 없었습니다.
- `%ProgramData%\UpdateAgent\updates`: 새 설치 파일이 없어(12-06의 0.1.69만 존재) 확인 단계에서 흐름이 멈춘 것이 확정됐습니다.
- 설치된 에이전트가 0.1.108이라 `AutoApproveAppUpdate`(0.1.119+, 기본 승인)가 적용되기 전이었고, 확인 창이 응답 없이 만료되면 업데이트가 영구히 막히는 상태였습니다.

### 수정 내용

- **트레이 확인 응답 재시도**: `SelfUpdatePromptTracker`(Core 순수 클래스)를 추가해 한 요청은 한 번만 묻되, 응답을 서비스에 전달하지 못하면 기억을 해제해 다음 주기(10초)에 다시 묻습니다. 전달 실패·만료 시 풍선 안내를 표시하고, 성공 시 승인/연기 결과를 표시합니다(`TrayApplication`).
- **에이전트 로그 보강**: 셀프 업데이트 확인이 연기/응답 없음으로 끝날 때도 `CommandExecutor`가 로그를 남깁니다(이전에는 서버 DB에만 결과가 남아 현장 진단이 어려웠음).

### 회귀 테스트 4개 추가

- `SelfUpdatePromptTrackerTests`: 같은 요청 1회만 표시, 전달 실패 시 재표시, 빈 ID 무시, 상한 초과 시 가장 오래된 기억 제거.
- `SelfUpdateConfirmationTests`: 연기/응답 없음 결과가 에이전트 로그에도 남는지 확인.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 959개 통과.

---

## 2026-12-18 v0.1.121 — WUA 컬렉션 접근 버그 내성 강화

### 감사 범위와 수정 내용

인터넷 자료(KB5039302의 `TYPE_E_ELEMENTNOTFOUND` WUA 버그, Microsoft Learn, Endpoint Weekly의 WUA 이력 조회 분석)를 다시 대조해 한 항목을 추가 적용했습니다.

- **컬렉션 접근 실패가 전체 검색을 실패시키던 문제**: KB5039302 계열 버그로 `IUpdateCollection`의 속성/항목 접근이 `0x8002802B`(TYPE_E_ELEMENTNOTFOUND)로 실패할 수 있습니다. 기존 코드는 `Updates.Count`/`Updates.Item(i)` 예외가 그대로 올라가 스캔 전체가 실패했습니다.
  - `WuaClient.IsElementNotFoundError`로 해당 HRESULT를 구분하고, 검색·설치 목록에서 컬렉션 접근이 깨지면 열거(foreach)로 우회합니다.
  - 항목 하나를 읽지 못해도 나머지 업데이트를 계속 읽습니다.
- **이미 적용되어 있던 참고 사항**: `installer.ForceQuiet = true`(무인 설치), `IUpdate` 속성 읽기의 `TryGet` 보호, `QueryHistory` 페이지 단위 조회와 부분 결과 허용, `RebootRequired` 확인.

### 회귀 테스트 1개 추가

- `WindowsUpdateApiTests.IsElementNotFoundError_RecognizesKnownApiBug`: 0x8002802B만 알려진 버그로 인식.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 955개 통과.

---

## 2026-12-18 v0.1.120 — Windows Update API 참고 사항 적용

### 감사 범위와 수정 내용

인터넷의 최신 Windows Update API 자료(TridentStack의 WUA 적용성 분석, Microsoft Learn WUA 문서, Automox UUS 이슈, Windows Latest 핫패치 기사)를 코드와 대조해 실제로 빠진 두 항목을 적용했습니다.

- **검색 결과 없음(WU_E_NO_UPDATE)을 실패로 처리하던 문제**: `IUpdateSearcher.Search`가 적용 가능한 업데이트가 없을 때 환경에 따라 COM 오류 `0x80240024`로 응답할 수 있습니다. 기존 코드는 이를 검색 실패로 보고했지만, 이제 빈 결과로 취급합니다(`WuaClient.IsNoUpdateError`).
- **Windows Update 서비스(wuauserv) 상태 미확인**: 기존 상태 점검은 TrustedInstaller(설치 스택)만 확인했습니다. 이제 `wuauserv` 실행 여부도 `WuaSystemStatus.WindowsUpdateServiceRunning`으로 싣고, 사전 점검에서 실행 중이 아니면 차단이 아닌 경고로 안내합니다(필요 시 자동 시작되므로 차단은 부적절).
- **이미 적용되어 있던 참고 사항**: `searcher.Online = true`(실패 시 명시적 오류), `IUpdateInstallationResult.RebootRequired`와 항목별 결과 코드 확인(핫패치처럼 재부팅이 필요 없는 업데이트 포함), 상세 HRESULT 안내.

### 회귀 테스트 3개 추가

- `WindowsUpdateApiTests.IsNoUpdateError_RecognizesWuNoUpdate`: 0x80240024만 빈 결과로 인식.
- `PreflightCheckOrderTests.StoppedWindowsUpdateService_WarnsWithoutBlocking`: wuauserv 중지 시 경고.
- `PreflightCheckOrderTests.UnknownWindowsUpdateServiceState_DoesNotWarn`: 미확인(null)은 경고하지 않음.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 952개 통과.

---

## 2026-12-18 v0.1.119 — 앱 자동 업데이트 승인 옵션 추가 (기본 승인)

### 감사 범위와 수정 내용

- **앱 자동 업데이트 승인 옵션**: 에이전트가 서버의 셀프 업데이트 명령을 받을 때 사용자 확인을 생략할지 선택할 수 있게 했습니다. 기본값은 승인(체크)입니다.
  - `AgentOptions.AutoApproveAppUpdate`(기본 `true`): `agent.json`의 `Agent` 섹션에 저장됩니다.
  - `AgentServerConfigStore.TrySetAutoApproveAppUpdate`: 기존 설정(서버 주소 등)을 유지한 채 원자적으로 저장합니다.
  - `CommandExecutor.ShouldAskUserForAppUpdate(requireUserConfirmation, autoApprove)`: 서버가 확인을 요구해도 자동 승인이 켜져 있으면 묻지 않습니다.
  - 트레이 메뉴 "앱 자동 업데이트 승인"(체크박스, 기본 체크): 클릭 시 서비스에 저장하고 결과를 풍선 메시지로 표시합니다. 저장 실패 시 체크 상태를 되돌립니다.
  - `LocalControlActions.SetAutoApproveAppUpdate`와 `GetStatus` 응답의 현재 값으로 상태를 동기화합니다.

### 회귀 테스트 추가·갱신

- `AgentUpdateApprovalTests.AgentOptions_DefaultAutoApproveIsTrue`: 기본값 승인 확인.
- `AgentUpdateApprovalTests.ShouldAskUserForAppUpdate_Matrix`: 서버 요구 여부 × 자동 승인 4조합.
- `AgentUpdateApprovalTests.ConfigStore_SetsAutoApproveAndPreservesServerUrl`: 옵션 변경 시 서버 주소·체크인 설정 보존.
- `AgentUpdateApprovalTests.Tray_ExposesAutoApproveMenuItemDefaultChecked`: 트레이 메뉴·기본 체크 확인.
- 기존 확인 흐름 테스트 2개는 자동 승인을 명시적으로 끄도록 갱신했습니다(의도된 기본 동작 변경).

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 947개 통과.

---

## 2026-12-18 v0.1.118 — 테스트 시나리오 2차 확장 (단위 테스트 8개 추가)

### 감사 범위와 수정 내용

- 코드 변경 없이 테스트만 확장했습니다. 1차 실행(932개) 후 다음 8개 시나리오를 추가했습니다.
  - **잠긴 서비스 로그**: 서비스가 쓰는 중인 로그는 삭제되지 않아도 요청은 성공하고, 삭제 가능한 로그만 지워집니다(`서비스 로그 1건`).
  - **자동 탐색 예외**: 탐색 중 예외가 발생해도 서비스 시작을 막지 않고 false로 흡수되며 설정 파일을 만들지 않습니다.
  - **셀프 업데이트 유예 경계값**: 60초 직전은 대기, 정확히 60초에 설치 프로그램 종료·버전 미변경이면 실패로 확정합니다.
  - **GitHub Retry-After 날짜 형식**: 초 단위가 아닌 HTTP 날짜 형식도 재시도 시각으로 안내합니다.
  - **다운로드 URL 거부**: userinfo, 쿼리, 프래그먼트, `%2F` 인코딩 슬래시가 포함된 주소를 거부합니다.

### 검증

- 1차: `dotnet test` 932개 통과.
- 확장 후 2차: `dotnet build UpdateAgent.sln -c Release` 경고 0·오류 0, `dotnet test` 전체 940개 통과.

---

## 2026-12-17 v0.1.117 — 자아성찰·심층 감사 (일시중지 애니메이션, 로그 대상 검증)

### 감사 범위와 수정 내용

- **일시중지 작업이 "진행 중" 애니메이션으로 표시되던 문제**: v0.1.115의 작업 애니메이션은 "비종료" 작업 전체에 적용되어, 일시중지(`paused`) 상태에서도 점멸 점과 흐르는 진행 바가 동작했습니다. 일시중지는 진행 중이 아니므로, 대시보드 작업 목록·상세와 모니터 작업·에이전트 행 모두에서 일시중지에는 애니메이션을 적용하지 않습니다.
- **알 수 없는 로그 대상이 성공으로 응답되던 문제**: `ClearLogs` 요청의 `LogTarget`이 `all`/`agent`/`installer`/`service`가 아니면 어떤 로그도 지우지 않으면서 `Success=true`와 "제거할 로그가 없습니다."를 반환했습니다. 이제 지원하지 않는 대상은 실패로 응답하고 아무 로그도 지우지 않습니다.

### 회귀 테스트 갱신·추가

- `JobsAnimationTests.Dashboard_UsesWorkingAnimationOnlyWhenNotPaused`, `Monitor_UsesWorkingAnimationOnlyWhenNotPaused`: 일시중지 제외 조건 고정.
- `LogRemovalTests.ClearLogs_UnknownTarget_FailsInsteadOfPretendingSuccess`: 잘못된 대상은 실패하며 로그가 유지됨.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 932개 통과.

---

## 2026-12-17 v0.1.116 — 테스트 시나리오 확장 (단위 테스트 6개 추가)

### 감사 범위와 수정 내용

- **테스트 가능성 개선**: `LabManagerAutoDiscoveryService`가 탐색 함수(`Func<int?, CancellationToken, Task<LabManagerDiscoveryResult>>`)를 주입받을 수 있게 해, 실제 네트워크 스캔 없이 고정 결과로 검증합니다. 기본값은 기존 `LabManagerDiscovery.DiscoverAsync`입니다.

### 확장한 단위 테스트 6개

- `LabManagerAutoDiscoveryTests.TryAutoDiscover_SavesDiscoveredCandidate`: 후보를 찾으면 agent.json에 주소·CheckInEnabled가 저장되고 true를 반환.
- `SelfUpdateResultConfirmationTests.CheckPendingSelfUpdateOnce_NoPending_ReturnsFalse`: 진행 표시가 없으면 확정할 것도 없이 false.
- `SelfUpdateResultConfirmationTests.CheckPendingSelfUpdateOnce_WithinGrace_ReturnsTrueWithoutResult`: 유예 시간 안에는 실패로 단정하지 않고 대기를 유지.
- `LogRemovalTests.ClearLogs_RemovesRequestedTargets`("agent" 케이스): `agent` 대상은 설치·서비스 로그를 모두 제거.
- `LogRemovalTests.ClearTerminalJobsAsync_RemovesTerminalJobsAndKeepsActive`: 종료 작업의 전환 이력(자식 행)까지 삭제되는지 추가 확인.
- `GitHubReleaseCheckerTests.DescribeHttpFailure_UsesResetHeaderForTooManyRequestsWithoutRetryAfter` / `ForbiddenWithoutLimitHeaders_StaysGeneric`: 429 + Reset 헤더 안내, 한도 헤더 없는 403은 일반 오류 유지.

### 검증

- 1차: `dotnet test` 925개 통과.
- 확장 후 2차: `dotnet build UpdateAgent.sln -c Release` 경고 0·오류 0, `dotnet test` 전체 931개 통과.

---

## 2026-12-17 v0.1.115 — 진행 중 작업 애니메이션 추가

### 감사 범위와 수정 내용

- **작업 진행 중 애니메이션**: 정지된 진행 바와 상태 칩만으로는 작업이 실제로 돌고 있는지 한눈에 알기 어려웠습니다.
  - `styles.css`: 진행 중 작업용 `.work-dot`(점멸 점)과 `.progress.working > div`(흐르는 그라데이션) 애니메이션(`work-pulse`, `progress-flow`)을 추가했습니다.
  - `app.js`: 업데이트 작업 목록과 작업 상세에서 활성(비종료) 작업에만 점멸 점과 흐르는 진행 바를 적용합니다.
  - `monitor.js`: 활성 작업 목록과 "작업 중" 에이전트 행의 진행 바에도 같은 애니메이션을 적용합니다.
  - 접근성: `prefers-reduced-motion: reduce`에서는 애니메이션을 끕니다.

### 회귀 테스트 3개 추가

- `JobsAnimationTests.Styles_DefineWorkingAnimationsWithReducedMotionFallback`: 키프레임·클래스·감소 모션 대체 규칙 확인.
- `JobsAnimationTests.Dashboard_UsesWorkingAnimationForActiveJobs`: 대시보드가 활성 작업에만 적용하는지 확인.
- `JobsAnimationTests.Monitor_UsesWorkingAnimationForActiveJobs`: 모니터의 진행 바·작업 중 표시 확인.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 925개 통과.

---

## 2026-12-17 v0.1.114 — 로그 정리/작업 정리 분리와 즉시 삭제 동작

### 감사 범위와 수정 내용

- **"정리 후 새로고침 해도 정리 안됨"**: 기존 "로그 정리" 버튼은 `CleanupRetentionAsync`(명령 7일·감사 30일 초과분만 삭제)를 호출해 최근 데이터는 그대로 남았습니다. 사용자가 기대하는 즉시 정리로 바꿨습니다.
  - `LabStore.ClearLogsAsync`: 감사 로그와 작업 전환 이력을 지금 모두 삭제하고, 정리 사실 1건만 감사 로그에 남긴 뒤 공간을 회수합니다.
  - `LabStore.ClearTerminalJobsAsync`: 완료·실패·취소된 작업과 자식 행(전환·Maestro·롤아웃)을 트랜잭션으로 모두 삭제합니다. 진행 중 작업은 유지합니다.
- **버튼 2개로 분리**: 대시보드의 업데이트 작업 패널에 "업데이트 작업 정리", 감사 로그 패널에 "로그 정리" 버튼을 각각 배치했습니다.
  - `POST /api/admin/logs/clear` → 감사 로그·전환 이력 정리
  - `POST /api/admin/jobs/clear` → 종료된 작업 이력 정리
  - 두 동작 모두 확인 창을 거치며, 완료 후 목록을 즉시 새로 고칩니다.

### 회귀 테스트 2개 추가·1개 갱신

- `LogRemovalTests.ClearLogsAsync_RemovesAuditAndKeepsClearRecord`: 감사 로그 전체 삭제 후 정리 기록 1건만 남음.
- `LogRemovalTests.ClearTerminalJobsAsync_RemovesTerminalJobsAndKeepsActive`: 종료 작업은 삭제되고 진행 중 작업은 유지.
- `LogRemovalTests.Dashboard_ExposesSeparateLogAndJobClearButtons`: 두 버튼·두 API·호출 코드 연결 확인.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 922개 통과.

---

## 2026-12-17 v0.1.113 — 로그 제거 단위 테스트 보강과 메시지 카운트 수정

### 감사 범위와 수정 내용

- **로그 제거 메시지 카운트 오류**: `LocalUpdateTrigger.HandleClearLogs`가 설치 로그 제거 메시지에 누적값(`removed`)을 출력해, 서비스 로그까지 제거된 뒤에는 설치 로그 수치가 실제와 달랐습니다. 단계별 개수(`installerRemoved`)를 출력하도록 수정했습니다.
- **로그 디렉터리 테스트 가능성**: `UpdateAgentConstants.LogDirectory` 정적 경로에 직접 접근하던 것을 `LocalUpdateTrigger.LogDirectory`(internal, 테스트에서 주입)로 바꿔 실제 `%ProgramData%`를 건드리지 않고 검증할 수 있게 했습니다.

### 테스트 시나리오 7개 추가

- `ClearLogs_RemovesRequestedTargets` (이론 4케이스): 대상별 `installer`/`service`/`all`/기본값에서 해당 로그만 제거되는지 확인.
- `ClearLogs_NoLogs_ReportsNothingToRemove`: 빈 폴더에서 성공 + "제거할 로그가 없습니다."
- `Resolve_VersionMatchWinsOverInstallerRunning`: 설치 프로그램 실행 중이어도 버전 일치 시 성공 확정.
- `PruneInstallers_RemovesStalePartFiles`: 잔여 `.part` 파일이 정리되고 최신 2개는 보존.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 920개 통과.

---

## 2026-12-17 v0.1.112 — 셀프 업데이트 watch 테스트 불안정(CI 실패) 수정

### 감사 범위와 수정 내용

- **CI에서 간헐 실패하던 `Watch_RetriesAfterTransientPendingReadFailure`**: 테스트 정리 단계에서 watch 루프가 아직 SQLite를 쓰는 중이면 `Directory.Delete`가 `IOException`(파일 사용 중)으로 실패했습니다. 로컬에서는 통과하고 GitHub Actions에서 간헐 실패해 v0.1.111 릴리스 빌드가 실패했습니다.
  - `CommandExecutor.SelfUpdateWatchTask`(internal)를 추가해 테스트가 루프 종료를 결정적으로 기다릴 수 있게 했습니다.
  - 테스트 정리에서 watch 종료 대기 후 `SqliteConnection.ClearAllPools()`와 재시도 삭제를 수행합니다.
  - 수정 후 해당 테스트를 5회 반복 실행해 모두 통과(exit=0)함을 확인했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 913개 통과.
- `Watch_RetriesAfterTransientPendingReadFailure` 5회 반복: 5/5 통과.

---

## 2026-12-17 v0.1.111 — 미적용 기능 점검·복구

### 감사 범위와 수정 내용

- **대시보드에 로그 정리 UI가 없던 문제**: v0.1.109에서 `POST /api/admin/logs/clear` API와 트레이의 로그 제거 기능은 추가했지만, LabManager 대시보드에서 이 API를 호출하는 버튼/코드가 없어 웹 화면에서는 사용할 수 없었습니다. 감사 로그 패널에 "로그 정리" 버튼을 추가하고, 확인 창을 거쳐 API를 호출한 뒤 결과를 토스트로 표시하고 목록을 새로 고칩니다.
- **모니터에 자동 재시도·롤백 정보가 표시되지 않던 문제**: 대시보드 작업 상세(`app.js`)는 `autoRetryCount`·`rolledBackItems`를 표시하지만, 작업 현황 모니터(`monitor.js`)의 활성 작업 목록에는 재부팅 횟수만 표시되어 같은 작업이 화면마다 다르게 보였습니다. 모니터 목록에도 `자동 재시도 N회`, `롤백 재설치 N건`을 표시합니다.
- **미사용(죽은) 코드 제거**: `LabManagerAutoDiscoveryService.RunOnce`(사용처 없음), `CommandExecutor.TryLoadPendingSelfUpdateAsync`(v0.1.107 수정 후 호출처 없음)를 제거했습니다.

### 회귀 테스트 2개 추가

- `LogRemovalTests.Dashboard_ExposesLogClearButton`: 서버 API·대시보드 버튼·호출 코드 연결 확인.
- `LogRemovalTests.Monitor_ShowsAutoRetryAndRollback`: 모니터의 재시도·롤백 표시 확인.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 913개 통과.

---

## 2026-12-17 v0.1.110 — 서버 자동 탐색 범위를 설치 PC의 실제 서브넷으로 제한

### 감사 범위와 수정 내용

- **자동 탐색이 가상 어댑터까지 스캔하던 문제**: `/24` 네트워크인데 506개 주소를 확인한다는 보고를 받았습니다. `LabManagerDiscovery.GetLocalSubnets()`가 활성 상태인 모든 사설 IPv4 서브넷(VMware/Hyper-V/VirtualBox 등 가상 어댑터 포함)을 스캔 대상에 넣어, 실제 교실망 `/24`(약 253개)와 가상 어댑터 `/24`(약 253개)가 합쳐진 값이었습니다.
  - 기본값을 **기본 게이트웨이가 있는 인터페이스(설치된 컴퓨터가 실제로 통신하는 서브넷)만 스캔**하도록 변경했습니다.
  - 가상 어댑터 서브넷 검색은 `includeVirtualAdapters` 옵션으로 제공하며, 트레이 서버 주소 설정 창의 "가상 네트워크 어댑터 서브넷도 검색" 체크박스로 선택합니다. **기본값은 체크 해제**입니다.
  - 판정 규칙은 `LabManagerDiscovery.ShouldIncludeSubnet(hasGateway, includeVirtualAdapters)`로 분리해 테스트합니다.

### 회귀 테스트 1개 추가

- `LabManagerAutoDiscoveryTests.ShouldIncludeSubnet_ExcludesVirtualAdaptersByDefault`: 기본은 게이트웨이 있는 서브넷만 포함, 옵션 켜짐 시 게이트웨이 없는 서브넷도 포함.
- `ServiceAndTrayTests.AgentTray_CanSetServerUrlLater`: 설정 창이 옵션을 전달하고 체크박스 기본값이 꺼짐인지 확인.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 911개 통과.

---

## 2026-12-16 v0.1.109 — 로그 기록·작업 내역 제거 기능 추가

### 감사 범위와 수정 내용

- **로그 기록·작업 내역 제거 기능 추가**: 에이전트와 LabManager에서 로그 기록 및 작업 내역을 수동으로 제거할 수 있게 했다.
  - `src\UpdateAgent.Service\Comms\LocalUpdateTrigger.cs`: `ClearLogs` 로컬 제어 액션 추가. 에이전트 설치 로그(`agent-update-*.log`)와 서비스 로그(`service-*.log`)를 제거한다. `LogTarget`으로 제거 대상을 지정할 수 있다.
  - `src\UpdateAgent.LabManager/Program.cs`: `POST /api/admin/logs/clear` 엔드포인트 추가. LabManager의 명령(7일)·감사 로그(30일)·작업 이력을 즉시 정리한다.
  - `src\UpdateAgent.Shared/Models/LocalControlModels.cs`: `ClearLogs` 액션 상수와 `LocalControlRequest.LogTarget` 속성 추가.
  - `src\UpdateAgent.Tray/TrayApplication.cs`: 트레이 메뉴에 "로그 제거..." 항목 추가. 서비스에 로그 제거를 요청하고 결과를 풍선 메시지로 표시한다.
  - 기존 자동 정리 기능(1시간 주기, 30일 보존)과 함께 수동 제거 기능을 제공한다.

### 회귀 테스트 4개 추가

- `LogRemovalTests.PruneUpdateLogs_KeepNewestZero_RemovesAllAgentUpdateLogs`: 설치 로그 전체 제거
- `LogRemovalTests.PruneUpdateLogs_KeepNewestTwo_KeepsLatestTwo`: 최신 2개 보존
- `LogRemovalTests.CleanupRetentionAsync_ManualCall_RunsWithoutError`: LabManager 수동 정리 실행
- `LogRemovalTests.LocalControlActions_ClearLogs_IsDefined`: ClearLogs 액션 정의 확인

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 910개 통과(신규 회귀 테스트 4개 포함).
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.109) 컴파일 성공.

---

## 2026-12-16 v0.1.108 — 에이전트 서버 IP 자동 탐색 기능 추가

### 감사 범위와 수정 내용

- **에이전트 서버 IP 자동 탐색 기능 추가**: 에이전트 서비스가 서버 주소 없이 시작될 때, 같은 교실 네트워크에서 LabManager를 자동으로 탐색해 `agent.json`에 저장한다. 트레이의 "서버 주소 설정..." 창 없이도 학생 PC가 서버를 찾을 수 있다.
  - `src\UpdateAgent.Service\Comms\LabManagerAutoDiscoveryService.cs`: `LabManagerDiscovery.DiscoverAsync()`를 호출해 같은 서브넷의 5080~5084 포트를 스캔하고, `/api/health` 응답으로 LabManager 서버를 확인한다. 발견된 첫 번째 서버를 `AgentServerConfigStore.TrySetLabManagerUrl()`로 저장한다.
  - `src\UpdateAgent.Service\Worker.cs`: `ExecuteAsync()` 시작 시 `_autoDiscovery.TryAutoDiscoverAsync()`를 호출해 서버 주소가 없으면 자동 탐색을 수행한다.
  - `src\UpdateAgent.Service/Program.cs`: `AgentServerConfigStore`와 `LabManagerAutoDiscoveryService`를 DI 싱글턴으로 등록한다.
  - 이미 기존에 존재하던 `src\UpdateAgent.Core\Comms\LabManagerDiscovery.cs` (서브넷 스캔, 포트 확인, health 체크)를 재사용한다.

- **트레이 서버 주소 설정 가드 완화**: `_serverUrlKnown`가 false여도 서버 주소 설정 창을 열 수 있도록 변경했다. 이전에 창이 열리지 않아 주소를 등록할 수 없었던 문제를 수정했다.

- **환경 변수 우선순위 문제 수정**: `WaitForServerConfigReloadAsync`에서 `CheckInEnabled`도 확인하도록 변경했다. `Agent__LabManagerUrl` 등 환경 변수가 `agent.json` 설정을 덮어쓸 경우 "즉시 적용되지 않았습니다" 오류가 올바르게 안내된다.

### 회귀 테스트 5개 추가

- `LabManagerAutoDiscoveryTests.TryAutoDiscover_SkipsWhenUrlAlreadyConfigured`: URL이 이미 구성되면 탐색 건너뜀
- `LabManagerAutoDiscoveryTests.TryAutoDiscover_SkipsWhenCheckInDisabled`: 체크인 비활성화 시 탐색 건너뜀
- `LabManagerAutoDiscoveryTests.TryAutoDiscover_SavesDiscoveredServer`: 탐색 시 agent.json에 저장되지 않음 확인 (테스트 환경에는 서버 없음)
- `LabManagerAutoDiscoveryTests.DefaultPorts_Includes5080To5084`: 기본 포트 5080~5084 포함 확인
- `LabManagerAutoDiscoveryTests.IsPrivateIPv4_RecognizesPrivateRanges`: 사설 IP 범위 확인

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 906개 통과(신규 회귀 테스트 5개 포함).

---

## 2026-12-16 v0.1.107 — 셀프 업데이트 확인 루프 복구와 GitHub 제한 안내 개선

### 감사 범위와 수정 내용

- **셀프 업데이트 결과 확인 루프가 일시 저장소 오류 후 종료되던 문제**: `CommandExecutor.StartSelfUpdateWatch`의 보조 루프가 진행 표시를 읽을 때 일시적 DB/파일 오류를 삼켜 `null`로 처리했고, 루프가 `return`으로 종료돼 서비스 재시작 전까지 결과가 확정되지 않았습니다. 읽기 오류는 호출자로 전달해 루프가 다음 주기에 재시도하도록 바꾸고, 각 반복의 예외를 잡아 경고 로그 후 계속 진행합니다.
- **GitHub API 2차(남용) 제한 재시도 시각 누락**: `GitHubReleaseChecker.DescribeHttpFailure`가 403 응답에 `Retry-After`가 있어도 `X-RateLimit-Remaining`이 0이 아니면 단순 "응답 403"만 반환해 사용자가 언제 재시도할지 알 수 없었습니다. 403 + Retry-After 조합도 한도 초과로 판정해 재시도 시각을 안내합니다.
- **회귀 테스트**: watch 루프의 일시 읽기 실패 후 재시도/결과 확정 테스트, 403 2차 제한 `Retry-After` 안내 테스트를 추가했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 899개 통과(신규 회귀 테스트 2개 포함).
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.107) 컴파일 성공.

---

## 2026-12-15 v0.1.106 — 셀프 업데이트 결과 확인 루프 복구

### 감사 범위와 수정 내용

- **셀프 업데이트 결과 확정 루프가 예외 후 종료되던 문제**: `CommandExecutor.StartSelfUpdateWatch`는 설치가 아직 진행 중일 때 10초마다 결과를 다시 확인하는 보조 루프입니다. 하지만 루프 전체를 한 번의 `try/catch`로 감싸 예외가 나면 루프가 종료됐고, 이미 `_selfUpdateWatch` 작업은 완료 상태라 다시 시작되지 않았습니다. 이 경우 설치가 끝나거나 버전이 바뀐 뒤에도 서비스 재시작 전까지 서버에 성공/실패 결과가 확정되지 않을 수 있었습니다. 각 반복마다 예외를 잡고 경고를 남긴 뒤 다음 주기에 재시도하도록 바꿨습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 897개 통과.
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.106) 컴파일 성공.

---

## 2026-12-15 v0.1.105 — 자아성찰·심층 감사와 오류 수정

### 감사 범위와 수정 내용

- **자동 재시도 상태가 서버에 반영되지 않던 문제**: 자동 재시도 대기는 작업 상태를 `Pending`으로 되돌려 저장하지만, LabManager의 `JobStateGuard.CanAccept`는 진행 중 상태가 `Pending`으로 돌아가는 것을 모두 거부했습니다. 그 결과 5분간 이어지는 재시도 대기 단계와 `AutoRetryCount`가 대시보드에 표시되지 않았습니다. `AutoRetryCount`가 실제로 증가한 경우에만 대기 전환을 허용하고, 서버는 이미 확인한 재시도 횟수를 오래된 보고로 되돌리지 않도록 정규화했습니다.
- **체크인 상세 확인 처리 오류**: 작업 상세를 생략한 체크인의 응답으로도 이전에 보낸 상세가 확인된 것으로 처리했습니다. 응답이 끊긴 뒤 더 오래된 상태로 되돌아간 요청의 응답이 도착하면 서버가 받지 못한 상세를 건너뛸 수 있었습니다. 이번 요청에 실제로 실은 상세의 지문이 일치할 때만 확인하도록 바꿨습니다.
- **예약 전원 소유권 저장 시점**: 서비스 재시작 후 `ResumeIfNeededAsync`가 메모리에서만 소유권 플래그를 지웠습니다. 재개 전에 취소 명령이 도착하면 DB에 남은 플래그로 인해 `shutdown.exe /a`가 다른 도구의 예약까지 취소할 수 있으므로, 재개 시 소유권 해제를 저장소에도 즉시 반영했습니다.
- **회귀 테스트**: 자동 재시도 대기 허용/거부, 재시도 횟수 단조성, 상세 미포함 응답 처리, 재개 시 소유권 영속화 테스트를 추가했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 897개 통과(신규 회귀 테스트 4개 포함).
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.105) 컴파일 성공.

---

## 2026-12-14 v0.1.104 — DB 공간 회수·재시도/롤백 표시·셀프 업데이트 로그 보존

### 변경 내용

- **LabManager DB 공간 회수**: 보존 정리로 행을 지워도 SQLite 파일은 줄지 않던 문제를 보완했습니다. 정리 후 여유 페이지가 전체의 1/4 이상이고 DB가 8MB 이상일 때만 `VACUUM`으로 크기를 회수하며, 다른 프로세스가 DB를 사용 중이어서 압축하지 못하면 다음 정리에서 다시 시도합니다.
- **대시보드 상세 표시**: 작업 상세에 `롤백 재설치 N`(항목 줄)과 `자동 재시도 N회`(재부팅 줄)를 표시해 새로 추가된 안전 동작을 교사가 바로 확인할 수 있게 했습니다.
- **셀프 업데이트 로그 보존**: `agent-update-*.log`도 버전마다 쌓이므로 최신 10개만 남기고 정리합니다. Serilog의 `service-*.log`는 건드리지 않습니다.
- **예약 배치 조회 상한**: `maxJobs * 10` 계산이 int 범위를 넘지 않도록 방어했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 893개 통과(신규 회귀 테스트 2개 포함).
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.104) 컴파일 성공.

---

## 2026-12-14 v0.1.103 — 실패 작업 자동 재시도(1회)

### 변경 내용

- **작업 자동 재시도**: 일시 오류로 작업이 실패하면 같은 실행에서 한 번 더 시도합니다. 재시도 전 대기(기본 5분) 동안 Windows Update가 정착할 시간을 주고, 대기 중 교사 일시중지·취소·서비스 종료를 존중합니다.
- **반복 방지**: 재시도 횟수를 `JobSummary.AutoRetryCount`로 저장해 서비스가 재시작돼도 같은 실패를 반복하지 않습니다. 최대 횟수는 `UpdateJobRunnerOptions.MaxAutoRetries`(기본 1)로 제한합니다.
- **재시도 제외**: 작업 제한 시간 초과·최대 재부팅 횟수 도달처럼 다시 시도해도 같은 결과인 실패는 재시도하지 않습니다(`JobFailureException.Retryable`). 검색 실패·진행 없음 같은 일시 오류만 대상입니다.
- **표시**: 대기 중에는 `자동 재시도 대기` 단계와 사유가 대시보드에 표시되고, 서버는 재시도 횟수를 음수 없이 정규화합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 891개 통과(신규 회귀 테스트 2개 포함).
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.103) 컴파일 성공.

---

## 2026-12-14 v0.1.102 — 에이전트 DB·설치 파일 보존 정책·유지보수 창 전송 시점 적용

### 변경 내용

- **에이전트 SQLite 보존 정책**: 종료된 작업이 저장될 때마다 최신 50건만 남기고 오래된 이력을 지웁니다(`SqliteJobStore.MaxTerminalJobs`). 진행 중 작업은 나이와 무관하게 절대 지우지 않으며, 작업 ID·상태가 바뀌어도 DB가 무한히 커지지 않습니다.
- **유지보수 창을 예약 배치 발급 시점에도 적용**: 지금까지 유지보수 창은 작업 시작 요청 한 번만 검사했습니다. 단계적 롤아웃의 배치가 몇 시간 뒤 발급되면 창이 닫힌 뒤에도 시작 명령이 나갈 수 있었습니다. 이제 `DispatchDueRolloutJobsAsync`가 배치를 발급하기 직전에 창을 다시 확인하고, 창 밖이면 `dispatched_at`을 남기지 않고 창이 열린 뒤 다음 틱에서 발급합니다. 창 밖 행 때문에 다른 작업이 굶지 않도록 조회 상한을 넉넉히 잡고 실제 발급 수는 제한합니다.
- **에이전트 설치 파일 정리**: 셀프 업데이트가 끝날 때마다 `%ProgramData%\UpdateAgent\updates`의 이전 Setup EXE(버전당 100MB 이상)를 최신 2개만 남기고 지웁니다. 실행 중이라 지울 수 없는 파일은 다음에 다시 시도합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 889개 통과(신규 회귀 테스트 3개 포함).
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.102) 컴파일 성공.

---

## 2026-12-14 v0.1.101 — 부분 실패 표시·GitHub 한도 안내·업데이트 폴더 ACL·체크인 경량화

### 변경 내용

- **부분 실패 표시**: 작업이 `완료`로 끝나도 실패/제외된 항목이 있으면 `JobSummary.HasWarnings`가 참이 되어 대시보드·모니터·학생용 상태 앱이 초록 `완료` 대신 `완료(실패 N)`(주황)을 표시합니다. 초록 완료만 보고 일부 업데이트 실패를 놓치지 않게 합니다.
- **GitHub 요청 한도 안내**: 릴리스 조회가 403/429로 거절될 때 단순 상태 코드 대신 `GitHub API 요청 한도 초과`와 재시도 가능 시각(`X-RateLimit-Reset`/`Retry-After`)을 표시합니다. 교사가 언제 다시 시도해야 하는지 알 수 있습니다.
- **업데이트 폴더 ACL**: 서비스가 SYSTEM으로 실행하는 설치 파일을 두는 `%ProgramData%\UpdateAgent\updates` 폴더의 상속 ACL을 끊고 SYSTEM·Administrators에만 쓰기 권한을 줍니다. 표준 사용자가 설치 파일을 미리 만들거나 바꿔치기하지 못하며, ACL 적용에 실패하면 설치를 시작하지 않습니다.
- **체크인 경량화**: 매 체크인마다 반복 전송되던 전체 작업 상세(항목·정책·사전 점검)를 서버가 마지막으로 확인한 내용과 같으면 생략합니다. 응답을 못 받으면 다시 보내고, 5분마다 한 번은 재전송해 서버가 놓쳐도 스스로 회복합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 886개 통과(신규 회귀 테스트 13개 포함).
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.101) 컴파일 성공.

---

## 2026-12-14 v0.1.100 — 셀프 업데이트 결과 확정·예약 전원 회계·롤백 재검증

### 변경 내용

- **셀프 업데이트 결과 확정**: 원격 에이전트 업데이트 명령은 설치 프로그램을 시작했다는 이유로 성공을 먼저 보고하지 않습니다. 설치 직전 `pending-self-update` 표시를 SQLite 설정에 남기고 명령 ID를 처리 목록에 영속화한 뒤 설치 프로그램을 실행하며, 서비스가 다시 시작된 뒤 현재 버전과 대상 버전을 비교해 성공/실패를 확정합니다. 설치 프로그램이 서비스를 멈추기 전 실패로 단정하지 않도록 60초 유예를 두고, 30분이 지나도 끝나지 않으면 실패로 보고합니다. 설치 로그는 `%ProgramData%\UpdateAgent\logs\agent-update-<버전>.log`에 남기고, 설치 프로그램이 서비스를 재시작하지 않고 끝나는 경우를 대비해 백그라운드 확인 루프도 둡니다.
- **예약 전원 소유권·회계 일치**: 작업이 직접 예약한 재부팅만 `PowerActionScheduled`로 표시해 취소·일시중지 대상으로 삼습니다. 다른 도구가 이미 예약한 재부팅(1190)은 소유하지 않으며, 일시중지/취소가 소유한 예약을 취소하면 소모한 `RebootCount`와 재확인 `RecheckCount`/`RecheckPending`을 되돌립니다. 서비스 재시작 후에는 소유권 표시를 지워 다른 도구의 새 예약을 취소하지 않습니다.
- **재부팅 후 롤백 재검증**: 설치 항목이 있는 상태에서 재부팅하면 `RollbackCheckPending`을 남기고, 재개 후 첫 WUA 검색에서 이전에 `Installed`로 기록한 항목이 다시 나타나면 롤백으로 판정해 재설치 큐로 되돌립니다. 반복 롤백은 `MaxItemFailureCount` 상한으로 제외하며, `RolledBackItems` 건수를 요약·완료 메시지에 표시합니다.
- **모델**: `JobSummary`에 `PowerActionScheduled`·`RollbackCheckPending`·`RolledBackItems`를 추가해 서버와 대시보드가 진행 상태를 볼 수 있게 했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 873개 통과(신규 회귀 테스트 19개 포함).
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.100) 컴파일 성공.

---

## 2026-12-13 v0.1.99 — 업데이트 완료 후 자동 재부팅·재확인 옵션

### 변경 내용

- **완료 후 재확인 옵션**: 학생용 **업데이트 설정**의 `동작` 그룹에 **업데이트 완료 후 자동 재부팅하고 다시 업데이트 확인** 체크박스와 **다시 확인 반복 횟수(최대)** 선택(0~10회)을 추가했습니다. 업데이트 설치가 끝나고 남은 항목·재부팅 요구가 모두 없으면, 설정한 횟수만큼 자동 재부팅한 뒤 Windows Update를 다시 검색합니다. 재확인 검색에서 새 업데이트가 없으면 더 재부팅하지 않고 완료합니다.
- **설정 유지**: 재확인은 같은 작업(job)을 재개하는 경로를 사용하므로, 재부팅 후에도 사용자가 설정한 업데이트 범위·자동 재부팅·오버레이·재확인 옵션이 `JobDetail.Policy`에 저장된 그대로 복원됩니다.
- **안전 제약**: 이번 작업에서 설치한 항목이 없으면(이미 최신) 불필요한 재부팅을 하지 않습니다. 서버 정책이 자동 재부팅을 금지(`RebootPolicy.Never`)하거나 최대 재부팅이 0이면 재확인도 비활성화되며, 재확인 횟수는 서버 정책 상한(`MaxRecheckCount`)과 사용자가 고른 값을 함께 넘지 않습니다. DRY RUN에서는 재확인 재부팅을 하지 않습니다.
- **모델/표시**: `UpdatePolicy`·`ManualUpdateOptions`에 `RecheckAfterReboot`/`MaxRecheckCount`를 추가하고, `JobSummary`에 `RecheckCount`/`RecheckPending`을 추가해 서버·대시보드로 진행 상황을 전달합니다. 설정 요약 문구에 `완료 후 재확인 최대 N회`를 표시합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 854개 통과(신규 재확인 회귀 테스트 11개 포함).
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.99) 컴파일 성공.

---

## 2026-12-13 v0.1.98 — 업데이트 설정의 교사 정책 사전 표시·제한 제거

### 변경 내용

- **설정 화면 단순화**: 학생용 상태 앱의 **업데이트 설정**에서 `(교사 정책 제외)` 표시, 정책 제한 안내 문구, **정책 허용만 선택** 버튼을 제거했습니다. 설정 화면은 학생이 요청할 범위·동작만 저장합니다.
- **서버 명령 기반 정책**: 항목 제한·자동 재부팅·화면 표시 등 모든 정책은 서버가 내리는 명령(`ApplyPolicy` 포함)으로만 적용된다는 점을 설정 화면과 문서에 명시했습니다. 학생용 앱은 로컬 DB의 정책을 미리 읽거나 선택값을 잘라내지 않습니다.
- **서비스 경로 유지**: 서비스는 서버 명령으로 캐시된 정책을 기준으로 로컬 업데이트 요청을 계속 검증하므로, 학생이 서버 정책을 넘어서는 값을 적용할 수는 없습니다.
- **정리**: 사용하지 않게 된 `LocalPolicyReader`를 제거하고, `ManualUpdateOptionsWindow` 생성자에서 정책 인자를 없앴습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: 전체 테스트 통과.
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.98) 컴파일 성공.

---

## 2026-12-13 v0.1.97 — 에이전트의 같은 교실 LabManager 자동 검색

### 변경 내용

- **같은 교실 서버 자동 찾기**: 트레이의 **서버 주소 설정...** 창에 `같은 교실 서버 자동 찾기` 버튼을 추가했습니다. 주소가 비어 있으면 창을 열 때 자동으로 검색을 시작합니다.
- **검색 규칙**: 현재 PC의 IPv4 서브넷(프리픽스 /16-/30)에서 프리셋 포트(5080-5084)의 TCP 연결을 확인하고, `/api/health`가 `status=ok`, `product=UpdateAgent`, 비어 있지 않은 `version`, 응답 포트 일치를 모두 만족하는 서버만 후보로 인정합니다.
- **안전한 선택**: 후보가 1대면 주소를 자동으로 채우고, 2대 이상이면 찾은 서버 목록에서 선택하게 합니다. 어느 경우든 **저장**을 눌러야 `agent.json`과 `CheckInEnabled`가 바뀌므로, 자동 검색만으로 연결이 몰래 바뀌지 않습니다.
- **검색 범위 제한**: 한 서브넷과 전체 합계 모두 최대 1022개 주소까지만 확인합니다. 더 큰 서브넷은 건너뛰고 직접 입력을 안내해, 큰 망에서 UI가 오래 멈추는 문제를 막습니다.
- **구현 위치**: `src/UpdateAgent.Core/Comms/LabManagerDiscovery.cs`(자체 C# 구현, 외부 패키지 없음), `src/UpdateAgent.Tray/ServerUrlSettingForm.cs`(검색 UI). 루프백/터널/APIPA 주소는 검색 대상에서 제외하고 게이트웨이가 있는 어댑터를 먼저 확인합니다.
- **문서**: `README.md`, `docs/INSTALLER.md`, `docs/PILOT.md`, `docs/DEPLOYMENT.md`에 자동 검색 사용법과 제한을 추가했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **843개 통과**, 실패 0, 건너뜀 0.
- `LabManagerDiscoveryTests`에서 서브넷 주소 계산(네트워크/브로드캐스트/자기 주소 제외, 상한), 사설 대역 제한, 헬스 응답 검증, 실제 로컬 HTTP 서버를 통한 후보 검색을 확인했습니다.
- `scripts\build-inno.ps1`로 두 설치 파일(0.1.97) 컴파일 성공. 실제 로컬 네트워크에서 자동 검색을 실행해 예외 없이 506개 주소를 약 9초에 확인하는 것도 점검했습니다.

---

## 2026-12-13 v0.1.96 — 자아성찰·심층 감사와 오류 수정

### 감사 범위와 수정 내용

- **설치/설정 스크립트**: `configure-agent.ps1`, `install-agent-msi.ps1`, `install-service.ps1`이 서버 주소를 설정하면서 `CheckInEnabled`를 켜지 않아, 서버 없이 설치된 PC에서 주소만 넣고 성공으로 표시돼도 계속 로컬 전용으로 남던 문제를 수정했습니다. `configure-agent.ps1`은 빈 주소로 로컬 전용 해제도 할 수 있습니다.
- **에이전트 설치 프로그램**: INI BOM 검사가 명령줄/화면 확정보다 먼저 실행돼 INI를 읽지 않는 경우에도 설치가 중단되던 순서를 수정했습니다. 빈 객체(`{ }`)에 JSON 속성을 넣을 때 잘못된 JSON이 되던 삽입 로직도 수정했습니다(Agent/LabManager 공통).
- **서비스 설정 검증**: 로컬 전용 모드의 조기 반환 때문에 무효한 `MaxCommandsPerCheckIn`이 통과했다가 나중에 주소만 채우면 실시간 다시 읽기에서 Worker가 죽을 수 있던 문제를 수정했습니다. 체크인 루프에 예외 보호를 추가했습니다.
- **복구 프로그램 확인 우회 차단**: 설정에서 복구 확인을 꺼도 실제로 복구 프로그램이 감지되면 확인을 생략하지 않습니다. 감지 실패도 확인 불가로 취급합니다.
- **서버 주소 설정 응답**: 파일에는 저장됐지만 실시간 설정에 적용되지 않은 경우(환경 변수 덮기 등) 성공으로 보고하지 않고 실패로 알립니다. `agent.json` 교체 시 기존 ACL을 유지하고 임시 파일을 정리합니다.
- **스냅샷 경합**: 설치 목록 스냅샷 확정에 오래된 값으로 새 스냅샷을 지우지 않도록 원자적 조건 삭제로 바꾸고, 저장 실패 시 목록 조회 명령을 실패로 보고해 재시도되게 했습니다.
- **세션 조회**: WTS 사용자 이름 조회 실패를 "사용자 없음"으로 보지 않고 조회 실패(fail-closed)로 처리합니다.
- **작업 제어 보고**: 실제로 일시중지/취소한 작업이 없을 때 지난 종료 요약으로 성공을 보고하지 않습니다.
- **학생용 앱**: `정책 허용만 선택`이 범위 외 선호(재부팅·오버레이)까지 덮어쓰던 동작을 범위만 조정하도록 수정했습니다. 교사 정책 읽기 실패를 기본 정책으로 숨기지 않습니다. 설정 저장 임시 파일 이름을 유일하게 만들어 동시 저장 충돌을 막았습니다. 트레이 서버 주소 창은 현재 주소를 확인하기 전에는 열지 않습니다.
- **LabManager 서버/대시보드**: 일반 명령 API로도 전용 검증이 필요한 작업 시작·에이전트 업데이트·설치 제거를 보낼 수 있던 우회로를 차단했습니다. 아직 시작하지 않은 예약 작업에 대한 일시중지/재개를 거부합니다. 저장 정책에 빈 범위를 저장할 수 없도록 서버에서 막습니다. 대시보드 최대 재부팅 `0`이 `5`로 바뀌던 문제와 프리셋 선택 시 최신 업데이트/타사 제품 선택이 풀리던 문제를 수정했습니다. 일괄 작업 중 5초 새로고침이 버튼을 다시 활성화하지 않도록 상태를 유지하고, 서버 오류 목록(`errors[]`)을 화면에 표시합니다. 명령 만료 처리를 전달 경로와 같은 트랜잭션으로 묶고, PC 폐기 시 무결성 기준선도 함께 삭제합니다.
- **빌드**: `build-inno.ps1`이 예전 게시본을 새 버전 설치 파일로 포장할 수 있던 문제를 게시본 버전 스탬프 검사로 수정했습니다.
- **버전 관리**: 버전 동기화 테스트를 `PURE-DLL.md`뿐 아니라 `NEXT-STAGE-FEATURES.md`, `IMPROVEMENT-ROADMAP.md`, `RELEASE.md`, `MSI.md`의 현재 버전 서술까지 확장했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **822개 통과**, 실패 0, 건너뜀 0.
- `scripts\build-inno.ps1`로 두 설치 파일 모두 컴파일 성공(오래된 0.1.51 게시본을 감지해 자동 재게시하는 것도 확인).

---

## 2026-12-13 v0.1.95 — 업데이트 범위 체크 강화: 설정 저장과 빈 범위 차단

### 변경 내용

- 업데이트 설정을 파일(`manual-update-settings.json`)에 저장하도록 했습니다. 앱을 다시 열어도 이전에 적용한 범위·동작·복구 프로그램 확인 설정이 유지됩니다. 파일이 없거나 손상됐으면 교사 정책 기본값을 사용합니다.
- 업데이트 설정 창의 범위 요약을 실제 적용 기준으로 강화했습니다. 선택된 범위 수와 교사 정책을 적용한 실제 적용 범위를 함께 표시하고, 정책으로 모두 제외되는 경우 경고 문구를 표시합니다. **정책 허용만 선택** 버튼으로 현재 선택을 정책 허용 범위로 바로 맞출 수 있습니다.
- 교사 대시보드에서 업데이트 시작 시 범위를 하나 이상 선택하지 않으면 시작하지 않도록 했습니다.
- 서버(`JobStartService`)에서도 최종 정책에 업데이트 범위가 하나도 없으면 해당 PC에 작업을 만들지 않고 오류로 보고합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **810개 통과**, 실패 0, 건너뜀 0.

---

## 2026-12-13 v0.1.94 — 업데이트 설정 분리: 복구 프로그램 확인 설정과 범위 체크 강화

### 변경 내용

- 학생용 앱의 **수동 업데이트 옵션** 버튼을 **업데이트 설정**으로 이름을 바꾸고, 실제 시작 흐름과 분리했습니다.
- **업데이트 시작** 버튼은 저장된 설정 요약과 컴퓨터 복구 프로그램 확인만 표시하는 전용 확인 창을 엽니다. 범위·동작 설정은 시작 창에서 고르지 않고 **업데이트 설정**에서 미리 적용해 둡니다.
- **업데이트 설정**에 **컴퓨터 복구 프로그램 사용 확인** 체크를 추가했습니다. 켜져 있으면(기본값) 시작 시 Maestro 복원 보호 해제 확인을 요구하고, 끄면 이 PC는 복구 프로그램을 사용하지 않는 것으로 보고 시작 시 확인을 생략합니다. 서비스도 설정이 꺼진 경우에만 확인 없이 시작합니다.
- 업데이트 범위 체크를 강화했습니다. 선택된 범위 수를 실시간으로 표시하고(하나도 없으면 경고 문구 표시), 전체 선택/전체 해제 버튼을 추가했으며, 교사 정책에서 제외되는 항목명은 체크 항목에 `(교사 정책 제외)`로 바로 표시합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **805개 통과**, 실패 0, 건너뜀 0.

---

## 2026-12-13 v0.1.93 — 서버 주소 없이 에이전트 설치 후 트레이에서 설정

### 변경 내용

- 에이전트 설치 시 LabManager 서버 주소를 더 이상 필수로 요구하지 않습니다. 대화형 설치에서 주소를 비우거나, 무인 설치에서 명령줄/INI/기존 설정 어디에도 주소가 없어도 설치가 진행됩니다. 이 경우 빈 `LabManagerUrl`과 `CheckInEnabled: false`로 로컬 전용 모드 설치됩니다.
- 기존 설정이 있는 업그레이드에서는 주소 입력이 없으면 기존 `agent.json`을 그대로 유지합니다(주소 비어 있던 설정도 구조를 유지해 재사용). 명시적으로 `/LabManagerUrl=`를 비우거나 화면에서 지우면 서버 없이 설치하는 것으로 확정합니다.
- 에이전트 트레이 아이콘에 **서버 주소 설정...** 메뉴를 추가했습니다. 주소를 저장하면 서비스가 로컬 제어 파이프로 받아 `agent.json`을 갱신하고, 서비스를 재시작하지 않고 다음 체크인부터 새 주소로 연결합니다. 주소를 비우고 저장하면 서버 연결이 해제됩니다.
- 서비스는 `agent.json`을 실시간 다시 읽도록(`reloadOnChange`) 바꾸고, 주소가 비어 있으면 검증에 실패하지 않고 로컬 전용으로 시작하도록 했습니다. 잘못된 형식의 주소는 여전히 거부합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **802개 통과**, 실패 0, 건너뜀 0.
- Inno Setup Agent 설치 파일 실제 컴파일 성공.

---

## 2026-12-13 v0.1.92 — 원격 에이전트 업데이트 시 설치 프로그램이 함께 종료되던 문제 수정

### 변경 내용

- 서버에서 원격 에이전트 업데이트를 하면 설치가 실패하던 원인을 수정했습니다. 에이전트 서비스가 다운로드한 Setup EXE를 자식 프로세스로 실행하는데, 설치 프로그램이 기존 앱을 종료할 때 `taskkill /F /T /IM UpdateAgent.Service.exe`를 사용해 서비스의 **전체 프로세스 트리**를 종료했습니다. 그 결과 설치 프로그램 자신까지 함께 종료되어 설치가 중단됐습니다.
- Inno Setup의 `KillAndWait`에 `KillTree` 매개변수를 추가했습니다. 서비스를 종료할 때는 `/T` 없이 서비스 프로세스만 종료하고(`False`), SessionHelper·Tray·Desktop·Cli 등 다른 앱은 기존처럼 트리째 종료합니다(`True`).
- LabManager 설치 프로그램에도 같은 수정을 적용했습니다(서비스가 설치 프로그램을 자식으로 실행하는 경우 대비).
- 회귀 테스트(`AgentInstaller_KillsServiceWithoutProcessTree`, `LabManagerInstaller_KillsServiceWithoutProcessTree`)로 서비스 종료 호출에 트리 종료가 다시 들어가지 않도록 고정했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **790개 통과**, 실패 0, 건너뜀 0.
- `scripts\build-inno.ps1`로 Agent·LabManager 설치 파일 모두 컴파일 성공(두 `.iss`의 UTF-8 BOM 유지 확인).

---

## 2026-12-12 v0.1.91 — 릴리스 파이프라인에서 MSI 생성 제거

### 변경 내용

- GitHub Actions 릴리스 워크플로에서 WiX MSI 빌드·ICE 검증·Release 자산 업로드 단계를 제거했습니다.
- 릴리스 자산은 Inno Setup 설치 파일 2개(`Agent`, `LabManager`)만 허용합니다. 릴리스 노트의 MSI 크기·SHA-256 줄도 더 이상 만들지 않습니다.
- 기존 `v0.1.90` 릴리스의 MSI 자산은 삭제하지 않았습니다.
- `scripts\build-msi.ps1`과 WiX 소스는 수동 대안으로 남겨 두었습니다. 필요할 때만 로컬에서 MSI를 빌드할 수 있으며 GitHub Release에는 첨부하지 않습니다.
- `docs/RELEASE.md`, `docs/INSTALLER.md`, `docs/MSI.md`, `README.md`의 릴리스 자산·MSI 설명을 현재 파이프라인에 맞췄습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **788개 통과**, 실패 0, 건너뜀 0.
- 릴리스 워크플로 회귀 테스트가 MSI 자산·`build-msi.ps1` 호출이 없음을 확인합니다.

---

## 2026-12-11 v0.1.90 — 서버 전체 대상 일괄 명령 확장과 사전 점검 순서 개선

### 변경 내용

- **사전 점검 순서 개선**: Windows가 이미 받아 둔 업데이트로 재부팅이 필요하면, `TrustedInstaller`/WUA가 실행 중이어도 "다른 설치 작업 진행 중"으로 작업 시작을 막지 않습니다. 사전 점검은 `재부팅 대기 → Windows Update 점검` 순서로 판정하고, 자동 재부팅 정책은 검색 전에 재부팅한 뒤 작업을 이어갑니다. 수동 재부팅 정책은 재부팅 후 다시 시작하라는 안내를 표시하며, WU가 실제로 사용 중이면 같은 안내와 함께 시작을 차단합니다.
- 학생 PC 목록 위 일괄 명령 바에 **대상 범위 선택**을 추가했습니다. `선택한 PC`, `현재 필터 PC`, `전체 PC` 중 하나를 고르면 체크박스 선택 없이도 서버에서 바로 명령할 수 있습니다. 대상 대수·온라인 대수·진행 중 작업 수를 함께 표시합니다.
- 기존 WoL, 설치 내역 확인, Windows Update 일시중지/재개, 잠금 해제, 재부팅, 종료에 더해 다음 명령을 일괄 실행할 수 있습니다.
  - **정보 새로고침**: OS·디스크·세션 등 인벤토리를 다음 체크인에서 다시 보고합니다.
  - **업데이트 시작**: 기존 업데이트 작업 시작 창을 대상 범위 전체로 엽니다.
  - **에이전트 업데이트**: 기존 서버 일괄 업데이트 API로 대상 범위의 에이전트를 최신 릴리스로 올립니다.
  - **자동 로그온 해제**: 대상 PC의 Windows 자동 로그온과 저장된 암호를 제거합니다.
  - **진행 중 작업 일시중지/재개/취소/강제 중단**: 대상 PC의 진행 중 작업만 골라 일괄 제어합니다.
- 재부팅·종료·자동 로그온 해제·작업 강제 중단은 대상 대수와 온라인 대수를 포함한 확인 창을 먼저 표시합니다. 즉시성 명령의 기존 유효 시간(10분)은 그대로 적용됩니다.
- 상단 **업데이트 작업 시작**, **에이전트 업데이트** 버튼도 같은 대상 범위를 따르도록 통일했습니다. PC 행의 개별 `업데이트` 버튼은 해당 PC 한 대만 대상으로 엽니다.
- 에이전트 명령 형식·서버 DB 스키마는 바꾸지 않고 기존 개별 API를 재사용합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **788개 통과**, 실패 0, 건너뜀 0.
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 통과.
- 실제 다수 PC에 대한 재부팅·종료·자동 로그온 해제는 이 환경에서 실행하지 않았습니다. 파일럿에서 1~2대를 먼저 대상으로 확인해야 합니다.

---

## 2026-12-11 v0.1.89 — 작업 시작 전 재부팅과 30초 안내

### 변경 내용

- 자동 업데이트 작업을 시작할 때 Windows가 **이미 받아 둔 업데이트** 때문에 재부팅이 필요하면
  검색/설치 전에 먼저 재부팅합니다. 기존 `PendingReboot`/`Rebooting` 상태와 Maestro 재개 마커를
  그대로 사용하며, 재부팅이 예약되면 런루프를 끝내고 부팅 후 `ResumeIfNeededAsync`가 작업을 이어받습니다.
- 재부팅 전 안내 시간을 정책 `preStartRebootNoticeSeconds`(기본 **30초**, 10~600초)로 추가하고,
  교사 대시보드의 **업데이트 시작** 창과 **PC별 업데이트 옵션**에
  **시작 전 재부팅 안내(초)** 입력을 노출했습니다. 기존 저장 정책에는 값이 없으므로
  업그레이드 직후에도 기본 30초가 적용됩니다.
- 안내 중에는 오버레이에 설정한 안내 시간이 포함된 재부팅 메시지가 표시되고,
  Windows 종료 알림에는 남은 시간이 표시됩니다. 취소/일시중지가 들어오면 예약된 재부팅을 취소합니다(`shutdown /a`).
- `DRY RUN`과 **자동 재부팅 안 함(수동)** 정책에서는 사전 재부팅을 하지 않습니다.
- 자동 업데이트 명령이 재부팅으로 중단되어도 서비스(`LocalSystem`, 자동 시작)가 로그온 여부와
  무관하게 부팅 직후 작업을 재개합니다. 오버레이는 로그온 후에 표시됩니다.
- 위 동작을 고정하는 회귀 테스트 7건을 추가했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **781개 통과**, 실패 0, 건너뜀 0.
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 통과.
- 실제 재부팅·로그온 전 WUA 설치·Windows Update 다운로드 대기 동작은 이 환경에서 확인하지 못했습니다.
  파일럿 PC에서 실제 재부팅으로 확인해야 합니다.

---

## 2026-12-10 v0.1.88 — 이미 설정된 자동 로그온의 암호 재요구 제외

### 변경 내용

- 교사 대시보드 자동 로그온 창에 **자동로그인 설정됨 암호요구 제외** 옵션(기본 켜짐)을 추가했습니다.
  마지막 체크인 기준으로 이미 자동 로그온이 설정된 PC에서 계정이 같으면 암호를 비워 두고
  현재 구성을 유지할 수 있으며, 서버는 새 명령을 만들지 않고 감사 로그에 계정만 남깁니다.
- 계정이 다르거나 아직 자동 로그온이 설정되지 않은 PC는 기존과 같이 Windows 암호를 요구합니다.
  저장된 암호를 재사용하지 않으므로 계정 변경 시 새 암호가 필요합니다.
- 학생 PC 상태 창의 **Windows 자동 로그온**도 같은 규칙을 적용해, 이미 설정된 계정과 같으면
  암호 입력 없이 현재 구성을 유지합니다.
- 서버 검증 로직을 `AutoLogonRequestPolicy`로 분리하고, 계정 비교 규칙을
  `AutoLogonAccount.MatchesConfigured`로 공유해 회귀 테스트를 추가했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **774개 통과**, 실패 0, 건너뜀 0.
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 통과.
- 실제 WPF 클릭 흐름과 Winlogon/LSA 재부팅 로그온은 이 환경에서 확인하지 못했습니다.

---

## 2026-12-10 v0.1.87 — WUA 오류 문구와 자동 로그온 상태 판정 보정

### 변경 내용

- `0x8024001F`(`WU_E_NO_CONNECTION`)를 네트워크 일시 오류로 분류하고 한국어 안내를 추가했습니다.
- `0x80240020`을 실제 의미인 `WU_E_NO_INTERACTIVE_USER`(대화형 사용자 없음)로 정정했습니다.
- DPAPI/JSON 자격 증명 레코드가 손상된 경우 자동 로그온을 **구성됨**으로 잘못 보고하지 않도록
  파싱 성공 여부를 기준으로 상태를 계산합니다.
- 위 동작을 고정하는 회귀 테스트 4건을 추가했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **764개 통과**, 실패 0, 건너뜀 0.
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 통과.
- 실제 Winlogon/LSA 재부팅 로그온과 WUA 오류 복구는 이 환경에서 확인하지 못했습니다.

---

## 2026-12-10 v0.1.86 — WUA 검색 안정화와 Windows 자동 로그온

### 문제

- WUA 검색 실패가 `알 수 없는 오류`로만 표시되고, 재시도해도 회복되지 않는 오류까지 재시도해 작업 시간을 낭비했습니다.
- 재부팅 후 학생이 로그온하기 전에는 오버레이가 표시되지 않아, 무인 업데이트 진행 상황을 화면에서 확인할 수 없었습니다.
- 기존 문서는 학생 계정 암호 저장과 자동 로그온을 의도적으로 구현하지 않는 항목으로 안내했습니다.

### 변경 내용

- **WUA 검색 안정화**
  - 검색 세션에 `ClientApplicationID = "UpdateAgent"`를 설정해 Windows Update 로그/텔레메트리에서 앱을 구분할 수 있게 했습니다.
  - 네트워크 시간 초과·DNS·HTTP 5xx·WU 서비스 중지/작업 중 등 **일시 오류만 선별해 재시도**합니다(`WuaClient.IsTransientScanHResult`). 잘못된 검색 조건·권한 오류처럼 재시도해도 같은 실패는 즉시 작업 실패로 처리합니다.
  - 재시도 간격은 5초→15초이고, 최종 실패 메시지에 HRESULT를 포함합니다. 주요 WUA/HTTP 오류는 한국어 원인과 조치를 표시하도록 `DescribeHResult`를 확장했습니다.
- **Windows 자동 로그온(선택)**
  - 학생 PC 상태 창에 **Windows 자동 로그온** 설정(사용자 이름/도메인/암호, 설정/해제, 상태)을 추가했습니다.
  - 교사 대시보드의 PC 행 **자동 로그온**에서 같은 설정을 원격 전송할 수 있습니다. 암호는 입력 후 다시 표시하지 않습니다.
  - **로컬 Windows 계정만** 지원하며 도메인 값은 PC 이름과 같아야 합니다. UPN/도메인 계정은 거부합니다.
  - 학생 PC에는 Winlogon `AutoAdminLogon`/`DefaultUserName`/`DefaultDomainName`을 쓰고, 암호는 평문 `DefaultPassword` 레지스트리 값이 아니라 **LSA 비밀 `DefaultPassword`**와 **DPAPI(LocalMachine)** 보호 `%ProgramData%\UpdateAgent\autologon.dat`(SYSTEM/Administrators 전용 ACL)에 저장합니다.
  - LabManager는 암호를 `commands.payload_json`/감사 로그/명령 목록에 남기지 않고 `command_secrets` 테이블에 **DPAPI(LocalMachine)** 로 보호합니다. 체크인 응답으로 배달할 때만 복호화하고 결과 확인·만료·거부·에이전트 삭제 시 삭제합니다.
  - 자동 로그온 설정은 전용 API(`/auto-logon/configure`, `/auto-logon/clear`)로만 발급하며 일반 `/commands` API는 거부합니다. 새 설정/해제 명령은 이전 자동 로그온 명령을 대체하고, 설정 명령 TTL은 10분입니다.
  - 작업이 완료/실패/취소 등 **종료 상태**가 되면 서비스가 자동 로그온을 해제합니다. `PendingReboot`/`Rebooting` 중에는 무인 재개를 위해 유지합니다.
  - 자동 로그온 상태를 체크인 텔레메트리에 포함해 대시보드에 `자동 로그온` 칩과 평문 `DefaultPassword` 잔존 경고를 표시합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **760개 통과**, 실패 0, 건너뜀 0.
- 자동 로그온 서비스의 로컬 계정 검증·롤백·상태, DPAPI 보호 payload 왕복, 서버 `command_secrets` 배달/확인 후 삭제, capability 게이팅, 명령 실행기 설정/해제를 회귀 테스트로 고정했습니다.
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 통과.
- 실제 Winlogon/LSA 재부팅 로그온, WUA 실제 스캔 오류 복구, WPF 클릭 흐름은 이 환경에서 확인하지 못했습니다. 파일럿에서 실제 재부팅으로 확인해야 합니다.
- LabManager↔에이전트 기본 전송은 TLS/인증이 없는 HTTP이므로 자동 로그온 암호는 신뢰된 VLAN/HTTPS에서만 사용해야 합니다.

---

## 2026-12-08 v0.1.85 — 오버레이에 서버 명령 작업 중지 버튼 추가

### 문제

- 서버(교사 대시보드) 명령으로 업데이트가 시작되면 전체 화면 잠금이 걸리는데, 학생이 이를 중지하려면 화면에 보이지 않는 `Ctrl+Shift+U` 두 번 입력만 사용할 수 있었습니다.
- 상태 앱과 트레이에는 취소 기능이 있었지만, 전체 화면 잠금 중에는 상태 앱을 열 수 없어 실질적으로 접근할 수 없었습니다.

### 변경 내용

- **전체 화면/오른쪽 위 알림판 오버레이에 `업데이트 중지` 버튼**을 추가했습니다. 서버 명령으로 시작된 작업도 이 PC에서 중지 요청을 보냅니다.
- 오조작을 줄이기 위해 **두 번 눌러 확인**합니다. 첫 번째 입력은 5초 안에 한 번 더 누르라는 안내를 표시하고, 두 번째 입력에서 로컬 제어 파이프로 중단 요청을 보냅니다.
- 전체 화면 잠금은 그대로 마우스·키보드를 차단하되, **중지 버튼 위에서 시작한 마우스 입력만 예외로 통과**시킵니다. 버튼에서 누른 마우스를 밖으로 끌어도 up 이벤트까지 통과시켜 버튼이 눌린 상태로 남지 않게 했습니다. 키보드는 계속 차단하며 기존 `Ctrl+Shift+U` 두 번도 그대로 동작합니다.
- 커서는 전체 화면에서 계속 숨기되, **중지 버튼 위에서는 화살표 커서를 표시**해 버튼을 찾을 수 있게 했습니다.
- 오른쪽 위 알림판은 버튼을 클릭할 수 있도록 창 전체 클릭 통과(`WS_EX_TRANSPARENT`)를 해제했습니다. 알림판이 차지하는 오른쪽 위 영역만 입력을 받고 나머지 데스크톱은 그대로 사용할 수 있습니다.
- 상태 앱의 기존 `업데이트 취소` 버튼 이름을 **`작업 중지`**로 바꾸고, 서버 명령으로 시작한 작업도 중지한다는 설명을 명확히 했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **734개 통과**, 실패 0, 건너뜀 0.
- 오버레이 중지 버튼의 두 모드 표시, 로컬 중단 액션 연결, 마우스 예외 처리, 상태 앱 버튼 문구를 고정하는 회귀 테스트를 추가했습니다.
- 실제 WPF 클릭 흐름과 전체 화면 잠금 화면은 이 환경에서 직접 확인하지 못했습니다.

---

## 2026-12-08 v0.1.84 — 업데이트 시작 전 안내와 전체화면/알림판 표시 방식 추가

### 문제

- 수동 업데이트를 시작하면 사용자 안내 없이 곧바로 전체화면 오버레이가 떠서, 저장하지 않은 작업을 정리할 시간이 없었습니다.
- 오버레이는 화면 표시 방식이 전체화면 하나뿐이었고, 전체화면 모드에서도 일부 단축키만 막을 뿐 **마우스 입력은 차단하지 않았습니다**.

### 변경 내용

- **시작 전 30초 안내**: 실제 작업을 서비스에 요청하기 전에 카운트다운 창을 띄웁니다. 남은 초와 함께 어떤 화면 방식이 적용되는지 안내하고, **지금 시작**으로 즉시 시작하거나 **취소**로 되돌릴 수 있습니다.
- **화면 표시 방식 선택**: 수동 업데이트 옵션 창에 **전체 화면 잠금**과 **오른쪽 위 알림판** 선택을 추가했습니다. 선택값은 교사 정책 상한(`LimitTo`)을 거쳐 서비스로 전달됩니다.
  - 전체 화면 잠금: 화면 전체를 덮고 **마우스·키보드를 모두 차단**합니다. 긴급 중단(Ctrl+Shift+U 두 번)만 통과하며, Ctrl+Alt+Del은 소프트 오버레이로 막을 수 없어 항상 사용할 수 있습니다.
  - 오른쪽 위 알림판: 화면을 잠그지 않고 오른쪽 위에 큰 진행판만 표시하며 입력을 막지 않습니다(클릭 통과).
- **모델/전송 확장**: `OverlayMode.NotificationPanel`(값 2)을 추가하고, `ManualUpdateOptions.OverlayMode`·`OverlayMessage.Mode`로 표시 방식을 전달합니다. `OverlayJobProgressSink`는 정책의 표시 방식을 그대로 헬퍼에 넘깁니다.
- **세션 헬퍼**: 표시 방식에 따라 전체화면 레이아웃과 오른쪽 위 알림판 레이아웃을 전환합니다. 전체화면에서는 `WH_KEYBOARD_LL`/`WH_MOUSE_LL` 저수준 훅으로 입력을 삼키되 `BlockInput`·키보드 필터 드라이버·HID 비활성화는 사용하지 않습니다. 서비스 연결이 끊기거나 작업이 끝나면 훅을 즉시 해제합니다.
- 긴급 중단 판정 창을 UI 문구(2초)와 일치하도록 3000ms에서 2000ms로 조정했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **733개 통과**, 실패 0, 건너뜀 0.
- 표시 방식 모델 전달, 카운트다운 시간 흐름, 전체화면 마우스·키보드 차단/해제, 시작 전 카운트다운 순서를 고정하는 회귀 테스트를 추가했습니다.

---

## 2026-12-07 v0.1.83 — 수동 업데이트 프리셋이 교사 정책에 가려지던 문제 수정

### 문제

- 옵션 창의 **OS별 업데이트 프리셋**을 골라도 체크박스가 바뀌지 않는 것처럼 보였습니다. 프리셋 값을 화면에 반영하는 단계에서 이미 교사 정책 상한(`LimitTo`)을 적용해, 캐시된 기본 정책(선택/드라이버/정의 제외)에서는 `전체`·`서버 안전` 프리셋의 항목이 조용히 사라졌습니다.

### 수정 내용

- 프리셋과 기존 선택값을 화면에 반영할 때는 교사 정책으로 미리 자르지 않고, 사용자가 고른 값을 그대로 보여줍니다.
- 대신 프리셋 아래에 **교사 정책 제한** 안내를 표시해, 선택한 항목 중 실제 작업에서 빠지는 항목(선택적 업데이트·드라이버·Defender 정의 업데이트·최대 재부팅 횟수)을 명시합니다.
- 실제 **업데이트 시작**에서만 `LimitTo(_teacherPolicy, _os)`를 적용해 서비스로 보냅니다. 모든 범위가 정책으로 막히면 정책 변경이 필요하다는 오류를 표시합니다.
- **수동 업데이트 옵션** 적용 모드에서는 사용자가 고른 값을 그대로 저장해, 다음 시작 창에 프리셋 선택과 체크 상태가 유지되도록 했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **728개 통과**, 실패 0, 건너뜀 0.
- 프리셋 적용/정책 제한/시작 시 클램프를 고정하는 회귀 테스트를 추가·보강했습니다.

---

## 2026-12-07 v0.1.82 — 수동 업데이트 옵션/시작 버튼 동작 분리

### 문제

- 학생용 `UpdateAgent 상태` 창에서 **수동 업데이트 옵션** 버튼과 **업데이트 시작** 버튼이 모두 같은 `StartUpdateAsync()`를 호출해, 옵션 버튼을 눌러도 업데이트가 시작되는 동일한 동작이었습니다.

### 수정 내용

- **수동 업데이트 옵션** 버튼은 업데이트를 시작하지 않고, 다음 시작에 사용할 옵션만 적용합니다. 이 모드에서는 Maestro 복원 보호 해제 확인란을 숨기고 버튼을 `적용`으로 표시합니다.
- **업데이트 시작** 버튼은 적용해 둔 옵션을 미리 채운 창을 열고, Maestro 복원 보호 해제 확인을 다시 받은 뒤에만 작업을 요청합니다.
- 옵션 창이 기존 선택값을 교사 정책 범위 안에서 복원하도록 `initial` 인자를 추가했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **726개 통과**, 실패 0, 건너뜀 0.
- 버튼 핸들러와 옵션 창 모드를 고정하는 회귀 테스트 3개를 추가했습니다.

---

## 2026-12-07 v0.1.81 — Windows 자체 업데이트 일시중지/재개 제어 추가

### 변경 내용

- 교사 대시보드에 PC별 **WU 일시중지/재개** 버튼과 선택 PC 일괄 **Windows 일시중지/재개** 버튼을 추가했습니다. Windows 자체 업데이트가 일시중지 중이면 상태 칸에 종료 예정 시각을 표시합니다.
- 학생 PC 트레이 메뉴와 **UpdateAgent 상태** 창에 Windows 업데이트 일시중지/재개 버튼을 추가했습니다. 버튼은 현재 일시중지 상태에 따라 자동으로 바뀝니다.
- 새 명령 `PauseWindowsUpdate`(17)·`ResumeWindowsUpdate`(18)를 추가했습니다. 두 명령은 지원 목록을 보고하는 에이전트에만 발급되며(구버전 에이전트는 업데이트 필요), 기존 체크인 명령/로컬 제어 파이프 구조를 그대로 사용합니다.
- 일시중지 기간은 그 PC의 Windows가 허용하는 **숨은 최대 일수**를 사용합니다. `HKLM\SOFTWARE\Microsoft\WindowsUpdate\UX\Settings\FlightSettingsMaxPauseDays`가 있으면 그 값을, 없으면 OS 버전별 기본 상한(클라이언트 35일, LTSC/Server 30일)을 씁니다. 값은 안전 상한(3650일)으로 자릅니다.
- 일시중지는 Windows 설정의 "업데이트 일시중지"와 같은 UX 설정 값(`PauseFeatureUpdatesStartTime/EndTime`, `PauseQualityUpdatesStartTime/EndTime`, `PauseUpdatesStartTime`, `PauseUpdatesExpiryTime`)을 UTC ISO 문자열로 기록하고, 재개는 그 값들을 지웁니다. Windows의 다른 일시중지 설정을 임의로 덮어쓰지 않습니다.
- UpdateAgent 작업 일시중지와 Windows 업데이트 일시중지는 서로 별개이며, 확인 대화상자에서 이를 안내합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release`: **723개 통과**, 실패 0, 건너뜀 0.
- 임시 LabManager에서 체크인한 에이전트에 일시중지/재개 명령을 발급해 다음 체크인에 `pauseWindowsUpdate`·`resumeWindowsUpdate`가 배달되는 것을 확인했습니다.
- 관리자 권한으로 실제 이 PC(Windows 11 Education 25H2, 숨은 상한 365일)에서 일시중지→조회→재개를 실행해 레지스트리 값이 기록되고 재개 후 제거되는 것을 확인했습니다. 확인 전 상태는 일시중지 아님(none)이었습니다.

---

## 2026-12-06 v0.1.80 — 다른 Microsoft 제품 업데이트 받기 옵션 추가

### 변경 내용

- 정책에 `ReceiveOtherMicrosoftProductUpdates`("다른 Microsoft 제품 업데이트 받기") 옵션을 추가했습니다. 대시보드 시작/PC별 옵션 대화상자, 학생용 수동 업데이트 옵션, CLI `--microsoft-products`에서 설정할 수 있습니다.
- 옵션을 켜면 에이전트가 검색 전에 Microsoft Update 서비스 등록(`AllowMUUpdateService=1` 및 서비스 등록)을 적용해 Office·Visual Studio 등 다른 Microsoft 제품 업데이트까지 검색에 포함합니다.
- 옵션을 끄면 기기 설정을 되돌리지 않습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **717개 통과**, 실패 0, 건너뜀 0.
- 이 PC에서 `--microsoft-products` 스캔을 실행해 레지스트리 등록이 켜지고 Visual Studio 보안 업데이트 2건이 선택 목록에 포함되는 것을 확인했습니다. 확인 뒤 레지스트리는 원래 값(0)으로 되돌렸습니다.

---

## 2026-12-06 v0.1.79 — 모니터·작업 상세 일시중지 버튼 추가

### 문제

- 작업 현황 모니터의 진행 중 작업 행에는 상세 버튼만 있었고 일시중지/취소 버튼이 없었습니다.
- 대시보드 작업 상세 화면에도 제어 버튼이 없었습니다.

### 수정 내용

- 모니터 작업 행에 일시중지/재개와 취소 버튼을 추가했습니다.
- 대시보드 작업 상세에 일시중지/재개, 취소, 강제 중단 버튼을 추가했습니다. 종료된 작업에서는 버튼을 숨깁니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **716개 통과**, 실패 0, 건너뜀 0.
- 임시 LabManager에서 진행 중 작업을 등록하고 일시중지 명령을 발급해 다음 체크인에 배달되는 것을 확인했습니다.

---

## 2026-12-06 v0.1.78 — 최신 업데이트 제공 즉시 받기 옵션 추가

### 변경 내용

- 정책에 `GetLatestUpdatesImmediately`("최신 업데이트 제공 즉시 받기") 옵션을 추가했습니다. 대시보드 시작/PC별 옵션 대화상자, 학생용 수동 업데이트 옵션, CLI `--latest-updates`에서 설정할 수 있습니다.
- 옵션을 켜면 에이전트가 검색 전에 Windows의 "최신 업데이트가 제공되는 즉시 받기" 등록(`IsContinuousInnovationOptedIn=1`)을 적용하고, 선택적(BrowseOnly) 업데이트까지 검색해 설치 대상으로 포함합니다.
- 옵션을 끄면 기기 설정을 되돌리지 않습니다(사용자가 설정에서 직접 켠 상태를 이 도구가 끄지 않습니다).

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **716개 통과**, 실패 0, 건너뜀 0.
- 이 PC에서 `--latest-updates` 스캔을 실행해 레지스트리 등록이 켜지는 것을 확인했고, 확인 뒤 원래 값(0)으로 되돌렸습니다. 현재 제공 중인 선택적 업데이트가 없어 목록 자체의 변화는 이 환경에서 확인하지 못했습니다.

---

## 2026-12-06 v0.1.77 — 드라이버 검색 누락 수정

### 문제

- 설정 화면의 선택적 업데이트(드라이버 등 사용자가 직접 눌러 설치하는 항목)가 있는데 앱 검사에서는 없다고 나왔습니다.
- 원인은 드라이버 검색을 정책 `IncludeDrivers`가 켜진 경우에만 수행하던 것입니다. 기본 정책에서는 드라이버를 아예 검색하지 않아 제외 목록에도 나타나지 않았습니다.
- 온라인 모드 설정에 실패해도 조용히 넘어가 캐시 결과로 "없음"을 보고할 수 있었습니다.

### 수정 내용

- 드라이버도 항상 검색하고, 정책이 제외 사유와 함께 선별하도록 했습니다(스캐너와 작업 러너 모두).
- 온라인 모드 설정 실패는 캐시 검색으로 대체하지 않고 실패로 드러냅니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **714개 통과**, 실패 0, 건너뜀 0.
- 이 PC에서 실제 스캔을 실행했습니다. 수정 전에는 드라이버 3건이 결과에 없었지만, 수정 후에는 기본 정책에서도 제외 목록에 드라이버 제외 사유와 함께 표시됩니다.

---

## 2026-12-06 v0.1.76 — 작업 현황 모니터 전체/진행 업데이트 수 표시

### 변경 내용

- 실시간 스냅샷에 에이전트별 전체·완료·설치·실패 건수와, 진행 중인 작업 전체의 합계를 실었습니다.
- 모니터 통계 카드에 "진행 중 업데이트"(완료/전체)를 추가했습니다.
- 모니터 에이전트 행에 "전체 N건 중 M건 진행"을 표시하고, 작업 목록의 수치는 "완료 M/N건"으로 라벨을 붙였습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **713개 통과**, 실패 0, 건너뜀 0.
- 임시 LabManager에 전체 12건·완료 5건 작업을 보고하는 모의 에이전트를 체크인하고, 실시간 스냅샷에 합계와 에이전트별 수치가 실리는 것을 확인했습니다.

---

## 2026-12-06 v0.1.75 — 작업 현황 모니터 독립 창 실행 수정

### 문제

- 대시보드는 Edge/Chrome 앱 모드 창으로 열리며, 이 창에서는 `window.open` 팝업이 차단돼 "작업 현황 모니터" 버튼을 눌러도 별도 창이 열리지 않았습니다.

### 수정 내용

- 대시보드 버튼이 서버의 `POST /api/admin/monitor/open`을 호출하게 했습니다.
- 서버는 교사 PC의 상주 트레이에 이름 있는 파이프로 열기 요청을 보내고, 트레이가 모니터 전용 런처(`--monitor`)를 실행해 별도 앱 모드 창으로 엽니다. 트레이가 없거나 열기에 실패하면 409를 돌려주고, 대시보드는 일반 브라우저 탭 환경을 위해 `window.open`으로 폴백합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **712개 통과**, 실패 0, 건너뜀 0.
- 트레이 파이프 서버의 명령/응답 프로토콜을 단위 테스트로 확인했고, 임시 서버에서 트레이가 없을 때 409 응답을 확인했습니다. 실제 모니터 창이 뜨는 클릭 흐름은 이 환경에서 열지 않았습니다.

---

## 2026-12-06 v0.1.74 — 에이전트 로컬에서 서버 명령 작업 취소·일시중지·재개

### 변경 내용

- 학생용 상태 앱의 진행 중 작업 카드에 일시중지/재개와 업데이트 취소 버튼을 추가했습니다. 서버가 시작한 작업도 이 PC에서 취소할 수 있으며, 취소 전 확인을 받습니다.
- 트레이 메뉴에도 업데이트 일시중지/재개와 업데이트 취소를 추가했습니다. 작업이 진행 중일 때만 활성화되고, 상태에 따라 재개로 이름이 바뀝니다.
- 서비스 상태 조회 응답에 현재 작업 상태를 포함해 트레이가 활성화 조건을 판정할 수 있게 했습니다.
- 로컬 재개 액션(`resume-update`)을 추가했습니다. 기존 일시중지·협력적 취소 경로와 같은 검증·게이트를 사용합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **711개 통과**, 실패 0, 건너뜀 0.
- 이 PC에 설치된 서비스의 로컬 파이프에 취소 요청을 보내 실제 응답("중단할 작업이 없습니다")을 확인했습니다. 화면 클릭 흐름은 이 환경에서 직접 누르지 못했습니다.

---

## 2026-12-06 v0.1.73 — 선택한 PC 일괄 원격 명령 버튼 추가

### 변경 내용

- 대시보드 학생 PC 목록 위에 "선택한 PC에 적용" 일괄 실행 바를 추가했습니다. WoL 깨우기, 설치 내역 확인, 잠금 해제, 재부팅, 종료를 체크박스로 선택한 PC 전체(전체 선택 시 화면에 보이는 PC 전체)에 적용합니다.
- 선택한 PC가 없으면 버튼을 비활성화하고, 재부팅/종료는 대수 확인을 먼저 받습니다. 실행 결과는 성공/실패 대수를 알립니다.
- 서버 API는 기존 개별 엔드포인트를 그대로 사용하므로 에이전트·명령 체계 변경은 없습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **709개 통과**, 실패 0, 건너뜀 0.
- 임시 LabManager에 모의 에이전트 두 대를 등록하고 일괄 버튼이 호출하는 엔드포인트들을 순서대로 실행했습니다. 두 대 모두 명령이 발급됐고 다음 체크인에 배달됐습니다.

---

## 2026-12-06 v0.1.72 — 서버의 에이전트 버전 확인 경로 검증·표시 수정

### 확인한 경로

- 에이전트 보고: 서비스가 체크인마다 `AgentInfo.AgentVersion`(빌드 버전, `+커밋` 접미사 제거)을 보냅니다.
- 서버 저장·판정: 최신 보고값을 저장하고, 기대 버전(`LabManager:ExpectedAgentVersion`)과 비교해 불일치/확인 불가 플래그를 만듭니다.
- 화면: 대시보드와 모니터에 무결성 칩으로만 표시됐고, 보고 버전 자체는 어디에도 표시되지 않았습니다.
- 원격 업데이트 발급: 저장된 보고 버전과 최신 릴리스를 비교해 이미 최신이면 건너뜁니다.

### 수정 내용

- 대시보드 PC 행과 모니터 PC 셀에 보고된 에이전트 버전을 표시합니다(없으면 "버전 정보 없음").
- 기대 버전이 설정되지 않은 경우에도 항상 붙던 "버전 확인 불가" 칩을, 기대 버전이 설정됐는데 비교할 수 없을 때만 표시하도록 고쳤습니다(판정에 `VersionExpected`를 추가).
- 버전 비교에서 `+커밋`·프리릴리스 접미사를 제외해 거짓 불일치를 막았습니다.
- 실시간 스냅샷(`LiveAgentView`)에도 보고 버전을 실어 모니터가 표시할 수 있게 했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **709개 통과**, 실패 0, 건너뜀 0.
- 임시 LabManager에 기대 버전 `0.1.71`을 설정하고 모의 에이전트 세 대를 체크인했습니다. 구버전(0.1.65)은 불일치, 일치 버전과 `+접미사` 버전은 일치로 판정됐습니다.

---

## 2026-12-06 v0.1.71 — 설치 시 이전 버전 프로세스 종료 강건성 수정

### 문제

- 설치 사전 작업(이전 버전 앱 종료)이 느리거나 다시 실행되는 프로세스가 있으면 실패할 수 있었습니다.
- 종료 순서가 세션 앱 먼저라, 서비스의 SessionWatcher가 종료한 SessionHelper를 다시 띄울 수 있었습니다.
- `taskkill`은 한 번만 시도했고, 서비스 정지 확인은 약 5초만 기다렸습니다. 종료에 실패해 설치가 중단되면 서비스가 멈춘 채 남을 수 있었습니다.
- LabManager 설치 프로그램은 SCM 복구 비활성화가 없었고, 서비스 정지 확인 결과를 사용하지 않았습니다.

### 수정 내용

- 종료 순서: 서비스를 먼저 확실히 내린 뒤 세션 앱들을 정리합니다.
- `KillAndWait`: 사라질 때까지 `taskkill`을 반복 시도합니다(최대 약 15초).
- 서비스 정지 확인: 약 20초까지 기다리고, 프로세스가 사라진 경우도 정지로 인정합니다.
- LabManager 설치에도 SCM 복구 비활성화/복원을 추가하고 정지 확인 결과를 반영합니다.
- 종료에 실패해 설치를 중단하는 경우 기존 서비스를 다시 시작해 반쪽 상태로 두지 않습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **709개 통과**, 실패 0, 건너뜀 0.
- 수정한 두 설치 스크립트를 Inno 컴파일러로 빌드해 문법 오류가 없음을 확인했습니다.
- 이 PC에서 수정본 에이전트 설치 프로그램으로 무인 재설치를 실행했습니다. SessionHelper·Tray·Desktop 종료가 로그에 남았고 종료 코드 0으로 완료됐습니다. 이후 공식 `v0.1.70` 설치 파일로 다시 설치해 정상 상태(0.1.70 체크인)로 복귀했습니다.

---

## 2026-12-06 v0.1.70 — 전체 코드 미실행·미연결 코드 점검 및 제거

### 점검 범위

- 타입·public/private 메서드·정책/옵션 필드의 전수 사용처 집계, JS 함수와 DOM id 연결, 서버 엔드포인트와 화면 호출 대조, XAML 핸들러, 게시/설치 파일 목록과 실행 시 참조 경로 대조, 스크립트 참조를 확인했습니다.

### 제거한 코드 (어디에서도 참조되지 않음)

- 본제품: `UpdatePolicyPresets.Label()`(호출 0건), `LabStore.SupersedePendingCommandsAsync()` 래퍼(운영 경로의 대체 로직은 `AddCommandWithAuditAsync` 인라인 처리와 중복 — 테스트를 `RejectPendingCommandsAsync` 직접 호출로 전환), 모니터 페이지의 `toast-host` 요소(JS 참조 없음), 세션헬퍼의 미사용 `PhaseText` 이름.
- 참조 도구(PowerController): 쓰이지 않던 `ScheduleRuleKind` 열거형, 구현체·소비자 없는 `IIdleTimeProvider`, `PowerCommandAliases.ToWire()`, `SendResult.Confirmed()`, `CommandLine.Has()`, 운영에서 쓰이지 않고 테스트만 참조하던 `FailureLedger` 클래스(전용 테스트 포함).

### 유지한 것 (사용처가 있거나 의도된 구조)

- 정책/옵션 필드는 전수 확인 결과 모두 실행 경로에서 읽고 있었습니다.
- 문서·테스트로 고정된 운영자 API(`/api/admin/policy`, 전원 프로필, 명단 WoL, 작업 보고서)는 화면 호출이 없어도 유지합니다.
- Guards 규칙 라이브러리 항목과 롤아웃 단일 조회 API처럼 테스트로 규칙을 고정하는 항목은 유지합니다.
- 없는 네이티브 DLL(`PowerExecNative.dll`)을 향한 P/Invoke는 관리 폴백이 있어 의도된 구조로 유지합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **709개 통과**, 실패 0, 건너뜀 0.

---

## 2026-12-06 v0.1.69 — 셀프 업데이트 완주 검증 릴리스

### 목적

- `v0.1.68`(리다이렉트 호스트 수정)이 들어간 에이전트로, 서버 발급 명령만으로 다운로드·해시 검증·설치·재시작 후 복귀 보고까지 실제로 완주하는지 검증합니다.
- `v0.1.68` 설치 파일의 무인 설치(`/VERYSILENT`)는 게시 직후 이 PC에서 실행해 확인했습니다. 기존 에이전트 설정은 보존됐고 새 버전이 서버에 체크인했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **710개 통과**, 실패 0, 건너뜀 0.
- 서버 발급 실행 결과는 이 릴리스 검증 과정에서 확인합니다.

---

## 2026-12-06 v0.1.68 — 셀프 업데이트 다운로드 리다이렉트 호스트 오류 수정

### 발견 경위

- `v0.1.67` 게시 후 이 PC의 실제 에이전트(0.1.65)로 서버 발급 셀프 업데이트를 실행했습니다.
- 명령은 배달됐으나 에이전트가 "다운로드 리다이렉트 주소가 GitHub 주소가 아닙니다"로 실패했습니다.
- 원인은 GitHub 릴리스 자산의 리다이렉트 대상이 `objects.githubusercontent.com`에서 `release-assets.githubusercontent.com`으로 바뀐 것인데, 에이전트 허용 목록에 없어 **모든 서버 발급 셀프 업데이트가 다운로드 직후 실패**하고 있었습니다. 모의 에이전트 E2E로는 잡을 수 없는 실제 네트워크 동작이었습니다.

### 수정 내용

- 다운로드 최종 주소 허용 범위를 `github.com`과 `*.githubusercontent.com`으로 넓혔습니다. 사칭 호스트(`evilgithubusercontent.com`, `githubusercontent.com.evil.com` 등)는 허용하지 않으며, 내용물은 기존처럼 서버가 고정한 크기와 SHA-256으로 검증합니다.
- `v0.1.67`의 검증 수정(주소 태그 구간, 발급 시 최신 강제 확인, 대기 상한)은 그대로 유지됩니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **710개 통과**, 실패 0, 건너뜀 0.
- 허용 호스트 단위 테스트와 `release-assets.githubusercontent.com` 최종 주소를 흉내 낸 다운로드 테스트를 추가했습니다.
- 수정 전의 실패는 이 PC의 실제 서버·에이전트로 재현해 확인했습니다. 수정본 설치 파일의 실제 무인 설치 통과 여부는 릴리스 검증에 기록합니다.

---

## 2026-12-06 v0.1.67 — 서버 발급 에이전트 자동 업데이트 구조 검증·오류 수정

### 검증 범위

- 서버 발급: 최신 릴리스 조회·자산 선택, 에이전트별 지원/버전 검사, 명령+감사 원자 발급, 대체(supersede), 대기 상한, 배달/만료/결과 확정.
- 에이전트 실행: payload 검증, 사용자 확인, 다운로드(주소·리다이렉트·크기·해시), 설치기 시작, 결과 먼저 확정, 재시작 후 대기 결과 재전송.
- 설치 프로그램: 무인 설치 시 기존 앱 종료, 구버전 제거, `appsettings.json` 백업/복원, LabManager URL 보존, 서비스 재등록·시작 대기.

### 수정 내용

- 다운로드 주소 검증: 에이전트와 서버 모두 URL의 태그 구간(`v<버전>`)까지 현재 버전과 일치하는지 확인합니다. 이전에는 파일명만 맞아도 다른 태그의 주소가 통과할 수 있었습니다. 서버 발급 조건도 주소 구간 정확히 6개·파일 구간 일치로 에이전트와 맞췄습니다.
- 발급 시 최신 강제 확인: 원격 업데이트 발급이 캐시(최대 10분)를 재사용하던 것을 강제 확인으로 바꿔 방금 게시된 릴리스를 놓치지 않게 했습니다.
- 대기 명령 상한: 일반 명령 API와 같은 500건 상한을 원격 업데이트 발급에도 적용해 오래된 명령이 쌓인 에이전트에는 건너뜀으로 응답합니다.
- 트레이 확인 창: 겹치던 버튼 위치를 바로잡고, 이미 묻는 요청을 기억하는 목록을 정리하는 순서를 고쳐 같은 요청이 다시 뜨지 않게 했습니다.

### 검증 결과

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **702개 통과**, 실패 0, 건너뜀 0.
- 임시 LabManager 인스턴스(포트 5199, 임시 DB)에 모의 에이전트를 연결했습니다. 발급→체크인 배달→payload(`requireUserConfirmation`, 크기, 해시)→거절 보고(실패 확정)→재발급→성공 보고(성공 확정)→지원 목록 없는 구버전 건너뜀까지 확인했습니다.
- 실제 설치 파일을 내려받아 서비스를 교체하는 설치 프로그램 무인 설치는 아래 릴리스 검증 항목에 기록합니다.

---

## 2026-12-06 v0.1.66 — 셀프 업데이트 사용자 확인 구조

### 변경 내용

- 원격 에이전트 업데이트에 사용자 확인 단계를 추가했습니다. 서버가 `RequireUserConfirmation`을 실어 명령을 발급하면(대시보드 기본값), 에이전트는 설치 전에 로그온한 사용자에게 확인을 요청하고 승인한 경우에만 설치합니다.
- 확인 전달 경로: 서비스가 대기 중인 확인 요청을 `GetStatus` 응답에 실어 보내고, 상주하는 트레이 앱이 남은 시간과 함께 확인 창을 띄웁니다. 사용자의 답변은 `answer-self-update` 로컬 요청으로 돌아와 대기 중인 요청을 완료합니다. 요청 ID가 맞지 않거나 이미 만료된 답변은 반영하지 않습니다.
- 보류 규칙: 사용자가 연기했거나 5분 안에 응답이 없으면 설치하지 않고 보류/연기 결과를 서버에 보고합니다. 로그온 사용자가 없으면 확인할 대상이 없으므로 교사 지시대로 바로 설치합니다. 세션 조회에 실패하면 사용자가 있는 것으로 취급합니다.
- 서버: `POST /api/admin/agents/update`는 기본으로 사용자 확인을 요구하며, `requireUserConfirmation: false`를 명시한 경우에만 무인 설치를 지시합니다. 감사 로그와 발급 응답 메시지에도 확인 방식을 남깁니다.
- 하위 호환: payload 필드가 없는 기존 명령은 종전처럼 무인 설치로 동작합니다. 사용자 확인을 지원하는 이 버전부터는 서버 기본 발급이 확인을 요구하므로, 처음 한 번은 구버전 에이전트에 설치 파일로 갱신해야 이후 확인 구조가 적용됩니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **701개 통과**, 실패 0, 건너뜀 0.
- 승인 후 실제 설치 파일을 내려받아 서비스를 교체하는 과정과 다중 PC 동시 업데이트, 트레이 확인 창의 실제 클릭 흐름은 이 환경에서 검증하지 못했습니다. 확인 대기·답변·시간 초과와 거절 시 설치하지 않는 경로는 단위 테스트로 확인했습니다.

---

## 2026-12-06 v0.1.65 — 설치된 업데이트 목록 확인·제거

### 변경 내용

- 교사 대시보드: PC 행에 "설치 내역" 버튼을 추가했습니다. 모달에서 마지막으로 확인한 설치 업데이트 목록을 보여 주고, 에이전트에 확인을 다시 요청하거나 목록을 새로고침할 수 있습니다.
- 제거 가능/불가 구분: 항목마다 "제거 가능" 또는 "제거 불가"와 불가 사유를 표시합니다. 드라이버, 기능 업데이트(OS 업그레이드), 서비스 스택은 제거하지 않고, 가능 여부 조회에 실패한 항목도 제거 가능으로 단정하지 않습니다. 여러 항목을 선택해 한 번에 제거할 수 있으며(최대 50건), 제거 전 KB 목록을 확인받습니다.
- 판정 경로: Windows가 제거를 허용(IsUninstallable)한 항목은 WUA 제거를, 최신 누적 업데이트처럼 WUA가 막아도 설치 완료 CBS 패키지(`Package_for_*`)가 있는 항목은 DISM `Remove-Package`를 사용합니다. WUA가 WSUS 경유 설치가 아니라며 거부한 경우에는 wusa KB 제거를 한 번 더 시도합니다.
- 에이전트 명령: `ListInstalledUpdates`(15)와 `RemoveInstalledUpdates`(16)를 추가하고 지원 목록 게이트를 적용했습니다. 제거 시 서버가 보낸 목록을 믿지 않고 현재 항목을 다시 찾아 설치/제거 가능 여부를 재확인하며, 업데이트 작업 중이거나 DryRun이면 실행하지 않습니다. 제거 후 목록을 자동으로 다시 확인합니다.
- 서버 저장: 스냅샷은 PC별 최신 1건만 `installed_updates` 표에 보관하고, 에이전트 행에는 싣지 않습니다. 체크인 응답으로 수령을 확정하면 에이전트는 대기 중인 스냅샷 사본을 지웁니다. 제거 발급 전에는 스냅샷에 있고 제거 가능으로 표시된 항목만 허용합니다.
- CLI: `installed`로 목록(제거 가능 여부·설치일 포함)을 확인하고, `uninstall --kb/--id`로 로컬에서 제거할 수 있게 했습니다. 서비스가 실행 중이면 대시보드로 안내하고 중단합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **690개 통과**, 실패 0, 건너뜀 0.
- 이 PC에서 읽기 전용으로 목록 조회를 확인했습니다. 전체 11건 중 최신 누적·.NET Framework 롤업 2건이 CBS 패키지로 제거 가능으로 판정됐고, 나머지는 제거 불가 사유와 함께 표시됐습니다. 실제 제거 실행은 이 PC의 업데이트를 지우지 않기 위해 하지 않았고, 다중 PC E2E는 이 환경에서 검증하지 못했습니다.

---

## 2026-12-06 v0.1.64 — 심층 감사 후속 수정과 문서·버전 정정

### 변경 내용

- 포트 프리셋: 런처 `--preset`은 서버가 실제로 그 포트에서 응답한 뒤에만 설정 파일에 저장합니다. 잘못된 프리셋 인자(빈 값, 다른 옵션, 충돌하는 반복)는 오류로 드러냅니다. 설정 저장은 고유한 임시 파일로 원자 교체하고 실패해도 이번 실행을 막지 않습니다.
- 셋업 스크립트: 실행 중인 서비스가 있으면 설정을 바꾼 뒤 재시작해 새 포트를 적용하고, 최종 헬스 확인에 실패하면 완료로 보고하지 않고 중단합니다. 방화벽/셋업 포트 검증을 1025-65535로 통일하고 버전 문자열을 엄격히 검증합니다.
- 배포 검색: 포트 스캔 배치에 공통 제한시간을 적용해 죽은 주소가 수 분을 끌지 않게 합니다. 헬스 응답의 포트가 스캔/설정 포트와 다르면 후보로 인정하지 않습니다. 명시한 기본 포트(80/443)는 프리셋으로 조용히 바꾸지 않습니다.
- 인스톨러 방화벽 포트 파싱을 첫 `Urls` 항목 기준으로 바꾸고 대소문자와 한 줄 JSON, IPv6, 스킴 기본 포트를 올바르게 처리합니다.
- 에이전트: STA 대기 호출이 취소 토큰으로 즉시 깨어나게 했습니다. 재부팅 예약 후 취소/일시중지가 도착하면 예약을 취소하고, 예약 실패 시 재부팅 횟수와 복원 검증 상태를 되돌립니다. 설치 재시도는 설치기 자체의 바쁨 신호에만 적용하고 일시중지를 존중합니다. 검색은 일시 오류에 제한적으로 재시도합니다. 저장 중 취소되면 런루프를 새로 만들지 않고, 실행 중 일시중지의 마감 시각을 즉시 기록합니다.
- 로컬 저장소: 비공유 캐시로 바꾸고 BUSY/LOCKED에 제한적 백오프 재시도를 적용했습니다.
- 명령 실행: 일시중지/재개/취소/잠금 해제를 긴 일반 명령보다 먼저 실행하는 우선순위 레인을 추가했습니다. 처리 완료 저장이 실패하면 재부팅/종료를 예약하지 않습니다. 자기 업데이트는 다운로드 주소 형식을 정확히 검증하고, 리다이렉트 최종 주소와 설치 직전 작업 상태를 재확인합니다.
- 서버: 같은 명령 ID의 중복 결과는 첫 번째만 처리해 성공한 시작 작업을 실패로 뒤집지 않습니다. 만료된 시작 명령은 보존 정리 경로에서도 연결 작업을 실패로 확정합니다. 체크인 저장은 이전 상태를 조건으로 걸어 그 사이 교사 취소를 덮어쓰지 않고, 새 작업 저장은 상한 확인과 삽입을 한 트랜잭션으로 묶었습니다. 명령+감사 기록은 한 트랜잭션으로 확정합니다.
- 서버 운영: 종료 작업 정리를 임시 테이블 한 번 확정 + 단일 트랜잭션으로 바꾸고, 명령/롤아웃 없이 남은 Pending 고아 작업을 정리합니다. 거부 감사 스로틀 키를 사유별로 분리하고 오래된 항목부터 제거합니다.
- 실시간 스냅샷: 기준 시각을 읽기 전에 잡고 무결성 상태를 일괄 조회합니다. 작업 목록은 요약만 읽고 주의 작업 수는 SQL로 셉니다. 같은 버스 버전의 스냅샷은 SSE 클라이언트가 공유합니다.
- 업데이트 확인: 제품별 단일 비행(single-flight)으로 바꾸고 공유 요청을 호출자 취소와 분리했습니다. 캐시는 동시성 안전하게 보관합니다.
- WoL 명단: 전체 제한시간이 도래하면 진행 중이던 기기의 부분 결과까지 응답에 포함합니다.
- 문서: 고정 5080 단정을 프리셋 기본값으로 qualifying하고, INSTALLER 교사 PC 절과 NEXT-STAGE 토큰 행을 과거 기록/현재 동작에 맞게 정리했으며, 헬스 검증 내용과 태그 패턴 서술을 실제 코드와 맞췄습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **664개 통과**, 실패 0, 건너뜀 0.
- 실제 OS 업그레이드 설치, 다중 PC 동시 배포·재부팅 E2E, 같은 대역 다중 교사 PC 환경은 이 환경에서 검증하지 못했습니다. 자기 업데이트의 게시자 서명 검증은 신뢰할 게시자 지문이 저장소에 없어 추가하지 않았습니다.

---

## 2026-12-06 v0.1.63 — 같은 대역의 여러 LabManager 서버를 구분하는 포트 프리셋

### 변경 내용

- Guard에 포트 프리셋 카탈로그(`class-a` 5080 기본 ~ `class-e` 5084)를 추가했습니다. 프리셋 ID/약칭/포트로 조회하고, 커스텀 포트 허용 범위(1025-65535)를 판정합니다.
- 교사 PC 설정 스크립트에 `-PortPreset`을 추가했습니다. `configure-labmanager.ps1`은 프리셋 포트로 수신 URL을 바꾸고 5080 고정을 해제해 프리셋/커스텀 포트(1025-65535)를 허용합니다. `setup-labmanager-lab.ps1 -PortPreset`은 설정·방화벽·헬스 확인을 해당 포트로 수행하고, `allow-labmanager.ps1 -PortPreset`은 해당 포트 방화벽 규칙을 등록합니다. 명시한 포트와 프리셋이 다르면 중단합니다.
- LabManager Inno 설치 파일의 방화벽 등록이 복원된 `appsettings.json`의 `Urls` 포트를 따르므로, 프리셋으로 설정한 서버를 업그레이드해도 같은 포트가 유지됩니다. 파싱할 수 없는 값은 기존 기본값 5080으로 되돌립니다.
- 교사용 런처에 `--preset=`/`--port-preset=` 인자를 추가했습니다. 프리셋으로 서버 주소의 포트만 바꿔 저장하고 대시보드/모니터를 엽니다.
- 학생 배포 자동 검색(`deploy-agents.ps1 -DiscoverLabManager`)이 프리셋 포트 5080-5084를 모두 스캔해 IP:포트 후보를 찾습니다. 후보가 정확히 하나일 때만 INI에 기록하고, `-PortPreset`을 주면 해당 포트만 스캔합니다. 포트가 없는 명시 URL에는 프리셋 포트를 적용하고, 명시 포트와 프리셋이 다르면 중단합니다.
- `/api/health`에 현재 포트와 프리셋 이름을 싣고, 대시보드 버전 배지에 표시합니다. 학생용 상태 앱과 트레이에도 연결 프리셋 이름을 표시합니다.
- 문서: DEPLOYMENT에 프리셋 표와 운용 흐름을 추가하고, README/PILOT/INSTALLER의 포트 설명을 프리셋 기준으로 맞췄습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **662개 통과**, 실패 0, 건너뜀 0.
- 실제 같은 대역의 교사 PC 여러 대로 자동 검색이 후보를 구분하는지는 이 환경에서 검증하지 못했습니다. 한 대의 교사 PC에 서버를 여러 개 띄우는 것은 지원하지 않습니다.

---

## 2026-12-06 v0.1.62 — 심층 감사 후속 수정과 문서·버전 정정

### 변경 내용

- 러너: 완료되지 않은 이전 작업이 있을 때 새 작업을 시작하지 않고 기존 작업을 돌려줍니다. 시작(사전 점검) 중 도착한 일시중지/취소 의도를 보존해 루프 시작 시 사라지지 않게 했습니다. 일시중지는 예약된 재부팅을 취소하고, 재부팅 예약 직전에도 취소/일시중지를 다시 확인합니다. 작업 스냅샷은 저장 잠금 안에서 만들어 순서 역전을 막았습니다. 실행 시간 제한은 남은 작업이 있을 때 적용하고, 이번 실행에서 설치를 마쳤으면 완료를 우선합니다.
- CLI: 서비스가 실행 중이면 `run`/`resume`이 별도 러너를 만들지 않고 거부합니다. 폴링 중 Ctrl+C도 작업을 취소한 뒤 종료합니다. 일시중지 안내 출력을 상태가 바뀔 때만 내보냅니다. 로컬 파이프 응답에 연결 실패 종류를 구분해(`ConnectionFailed`) 폴백이 오작동하지 않게 했습니다.
- 서버 저장소: `busy_timeout`을 모든 연결에 적용합니다. 에이전트 삭제는 트랜잭션으로 묶고, 시작 전 취소는 상태 조건부 저장으로 에이전트가 진행시킨 작업을 덮어쓰지 않습니다. PC별 종료 작업은 최신 200건만 보존합니다.
- 서버 체크인: 원본 텔레메트리 ID 불일치를 실제로 검사하고, Maestro 목록·정책 유지보수 창·재부팅 사유를 절단합니다. 상태 변경은 더 늦은 보고 시각을 요구하며 미래 시작 시각은 잘라냅니다. 거부 감사 쓰기를 키당 1분 1건으로 제한하고, 첫 제출 실패 커밋 후 재시도해도 작업 실패 정리를 다시 시도합니다. 본문 처리 전 전역 동시 체크인 수를 제한합니다.
- 서버 발급: 명령이 저장되기 전에 실패한 대상은 Pending 작업을 실패로 보상하고, 명령 저장 후 감사에서 실패하면 작업 ID를 응답에 포함합니다. PC별 정책은 발급 성공 뒤에 저장합니다.
- 서버 운영: 온라인/오래됨 판정을 하나의 기준 시각으로 통일했습니다. 업데이트 확인은 제품별 게이트와 대기 중 갱신 캐시 재사용을 적용합니다. WoL은 클라이언트를 재사용하고 포트/MAC/제한시간 상한을 둡니다. 명단 WoL에는 전체 제한시간을 둡니다.
- 파이프/오버레이: 읽기 전용 상태 조회는 변경 요청 게이트를 우회하고 첫 줄 읽기에 짧은 제한을 둡니다. 종료 시 진행 중 핸들러/브로드캐스트를 기다린 뒤 동기화 프리미티브를 해제합니다. 오버레이 브로드캐스트는 클라이언트별 병렬 전송으로 바꾸고 재동기화는 한 번에 하나로 제한합니다. 예약 전원 만료 처리는 항목마다 게이트를 다시 읽습니다. 명령 실행에는 타입별 제한시간을 걸고, 재부팅/종료 명령은 실행 의도를 먼저 저장합니다.
- 데스크톱/트레이/헬퍼: 학생용 앱 새로고침을 합쳐 시작 직후 스냅샷이 남지 않게 하고, 창을 닫는 중에는 옵션 대화상자를 열지 않습니다. 트레이는 explorer 조회 프로세스를 정리하고 오래된 연결 결과를 버립니다. 세션 헬퍼는 긴급 중단 안내를 진행률 갱신으로 지우지 않고, 메시지 처리 실패가 연결을 끊지 않게 했습니다. 브라우저 탐색 예외도 `false` 계약 안에서 처리합니다.
- 스크립트: 빌드 버전의 접미사를 조용히 자르지 않고 거부합니다. 재귀 삭제 전에 부모/보호 경로를 검증하고, 제거 스크립트는 예상 잎 이름을 확인합니다. Inno는 모든 에이전트 폴더의 Guard DLL을 검증하고 LabManager 설정의 구 토큰 키를 제거합니다. MSI 차단 목록을 Inno와 맞췄습니다.
- 릴리스 워크플로: 태그 패턴을 `v*.*.*`으로 좁히고, 버전/노트 단계에 네이티브 명령 오류 기본 설정을 명시했습니다.
- 문서: MSI/INSTALLER/PILOT/DEPLOYMENT의 토큰 주입·토큰 준비·토큰 게이팅 서술을 현재 URL 전용 흐름에 맞췄고, INSTALLER 토큰 하위 절을 과거 기록으로 격리했습니다. RELEASE의 CI 서명 서술을 실제 워크플로(미서명 릴리스, 로컬 서명만)에 맞추고, NEXT-STAGE/PURE-DLL의 토큰 수명주기 서술을 과거 설계로 표기했습니다. MSI 레이아웃에 Tray를 추가하고 오래된 크기 실측의 시점을 명시했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **657개 통과**, 실패 0, 건너뜀 0.
- 실제 OS 업그레이드 설치, 다중 PC 동시 배포·재부팅 E2E는 이 환경에서 검증하지 못했습니다.

---

## 2026-12-05 v0.1.61 — 심층 감사 후속 수정과 문서·버전 정정

### 변경 내용

- 에이전트 러너: 일시중지 구간을 실행 시간에서 제외하고, `RebootPolicy.Never` 스캔 경로 우회를 차단했습니다. 최대 기간 만료로 자동 재개한 뒤에도 수동 일시중지 플래그가 남아 다시 멈추던 문제를 고쳤습니다. 재부팅 필요 시 일시중지에 `PauseUntil`을 기록하며, 실행 중이 아닌 재개 요청과 재부팅 예약 실패(1190 포함)를 올바르게 처리합니다. 러너 `finally`의 세대 확인과 dispose 시 실행 중 잠금 해제도 고쳤습니다.
- 에이전트 통신: WUA busy 신호와 `-1` 실패를 분리하고 서버 시각 오프셋을 ±48시간으로 제한했습니다. SQLite 연결별 `busy_timeout`, 연결 신선도 판정(오래된 성공은 Offline), 빈 본문 200 성공 기록, WUA probe 2초 타임아웃을 적용했습니다. 자기 업데이트는 저장소 핀·해시 필수·다운로드 상한을 검증합니다.
- CLI 일시중지/취소는 서비스가 실행 중이면 로컬 파이프로 서비스 러너에 전달합니다(협력 취소와 강제 중단 구분). 서비스가 없으면 기존 직접 실행 경로를 사용합니다.
- 긴 원격 명령은 체크인 루프와 분리해 백그라운드로 실행합니다. 실행 중에는 다음 체크인에서 명령을 다시 전달받으며, 결과가 쌓이면 체크인을 앞당깁니다.
- 예약 전원 병합은 `IsActive` 토글만 바뀐 경우도 반영하고, 실행 스케줄이 바뀐 규칙의 발화 슬롯을 정리합니다. 워커는 삭제된 규칙과 지난 날짜의 발화 기록을 정리합니다.
- WUA 분류에 한국어 범주 이름(드라이버/보안/업그레이드 등)을 추가했습니다. 로컬 제어 파이프 핸들러에 동시 실행 상한을 두고, 오버레이 재동기화는 명시적으로 숨긴 작업을 다시 띄우지 않습니다. 학생용 앱은 서비스가 실제로 사용하는 LabManager URL을 우선 표시하고 `sc.exe` 조회에 3초 제한을 둡니다.
- 서버: 명령 전달을 원자화(`BEGIN IMMEDIATE` + 상태 가드)하고 만료 명령을 확정해 연결된 시작 작업을 정리합니다. 리포트 전이 집계를 대상 작업으로 제한하고, `job_rollout.agent_id` 소문자 마이그레이션을 추가했습니다.
- 서버 발급: 거부된 작업 상태가 텔레메트리에 실제 진행처럼 남지 않도록 정규화/거부 요약을 표시합니다. 다중 대상 발급 루프는 PC별 예외를 격리하고, 발급 입력(확인자·지연·payload·대기 명령)에 상한을 둡니다. 중첩 텔레메트리는 절단·정규화하며, PC별 정책 PUT은 롤아웃 검증을 적용합니다.
- 서버 운영: SSE 스냅샷 재구축을 합치고 이탈 판정에 DB `LastSeen`을 사용합니다. CSV 수식 주입을 방어하고, 업데이트 확인 실패는 1분간 캐시해 폴링이 GitHub API를 반복 호출하지 않게 했습니다. WoL 반복 횟수를 제한하고 null MAC을 방어합니다.
- `RebootDelay`를 Guard 프로젝트로 옮겨 서버와 에이전트가 같은 규칙을 사용합니다.
- 빌드 가드: Inno/MSI 빌드 스크립트가 3파트 버전만 허용하고, MSI payload `appsettings.json`이 없으면 중단합니다.
- 문서: README와 `DEPLOYMENT`/`INSTALLER`/`PILOT`/`RELEASE`/`MSI`/`NEXT-STAGE-FEATURES`/`IMPROVEMENT-ROADMAP`/`AI-WORK-INSTRUCTIONS`/`POWERCONTROLLER-CSHARP-PORT`의 토큰·버전·동작 설명을 현재 코드와 맞췄고, `build.bat` 헤더와 `github-push.ps1`의 폴백 항상 동기화를 정정했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **652개 통과**, 실패 0, 건너뜀 0.
- 실제 OS 업그레이드 설치, 35일 경과 후 자동 재개, 다중 PC 동시 배포·재부팅 E2E는 이 환경에서 검증하지 못했습니다.

---

## 2026-12-05 v0.1.60 — 업데이트 일시중지를 윈도우 버전별 최대 일수로 확대

### 변경 내용

- `OsInfo.MaxPauseDays`를 추가했습니다. Windows 11/10은 35일, LTSC/Server/Server Core는 30일을 사용합니다.
- `UpdatePolicy.MaxPauseHours` 기본값을 12시간에서 0(OS별 최대값 사용)으로 바꾸고, 정책 정규화 시 OS 상한으로 제한합니다. 더 짧은 양수 값은 그대로 유지합니다.
- 교사 수동 일시중지도 최대 기간이 지나면 자동 재개합니다. 로그온 일시중지와 같은 만료 판정을 공유하며, 실행 중이 아닌 작업도 `PauseUntil`을 기록합니다.
- 대시보드 일시중지 확인 문구에 자동 재개를 명시했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **641개 통과**, 실패 0, 건너뜀 0.
- 실제 윈도우 업데이트 일시중지 설정 자체는 변경하지 않으며, 이 앱의 작업 일시중지 상한만 OS별 최대 일수에 맞췄습니다. 실제 PC에서 35일 경과 후 자동 재개는 검증하지 못했습니다.

---

## 2026-12-05 v0.1.59 — 서버에서 에이전트 원격 업데이트

### 변경 내용

- `CommandType.UpdateAgent=14`를 추가하고 지원 목록 게이팅에 등록했습니다. 이 기능을 모르는 구버전 에이전트에는 발급하지 않습니다.
- 서버 `POST /api/admin/agents/update`가 GitHub 최신 릴리스의 에이전트 Setup 자산을 골라 선택한 PC에 업데이트 명령을 발급합니다. 이미 최신이거나 지원하지 않는 PC는 건너뜀 사유와 함께 응답합니다.
- `GET /api/admin/update?product=agent|labmanager`로 제품별 확인을 지원하고, 릴리스 자산 다이제스트(SHA-256)를 payload에 포함합니다.
- 에이전트는 GitHub 릴리스 Setup EXE, 버전 우위, 크기/해시를 검증한 뒤 `%ProgramData%\UpdateAgent\updates`에 내려받아 `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`로 설치합니다. 현재 LabManager 주소는 보존하고, 업데이트 작업 중이거나 DryRun이면 설치를 시작하지 않습니다.
- 대시보드 상단과 행별 동작에 에이전트 업데이트 버튼을 추가했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **634개 통과**, 실패 0, 건너뜀 0.
- 실제 설치 파일을 내려받아 서비스를 교체하는 과정과 다중 PC 동시 업데이트는 이 환경에서 검증하지 못했습니다. 이 기능을 처음 지원하는 에이전트부터 원격 업데이트가 가능하며, 그 이전 버전은 설치 파일로 한 번 수동 설치해야 합니다.

---

## 2026-12-05 v0.1.58 — 가짜·임시·죽은 코드 정리

### 변경 내용

- 토큰 인증 제거 후 남은 `TokenGuard`를 삭제하고 필요한 ID 정규화만 `AgentIdGuard`로 옮겼습니다. 브라우저 전용 URL 중복(`IsSafeBrowserUrl`/`NormalizeBrowserUrl`/`CombineBrowserUrl`)도 실제 사용하는 LabManager 규칙으로 통일했습니다.
- 기능 업데이트 승인 레거시(`ApprovedFeatureRelease`, `WithoutFeatureUpdates`, 항상 참인 `SupportsFeatureUpdates`)와 평가기의 미사용 `OsInfo` 매개변수를 제거했습니다.
- 제품 호출자가 없는 표면을 제거했습니다: `JobAssignment` DTO, 오버레이 `Ping`/`OverlayReply`/`ShowKbDetails`, `CompositeJobProgressSink`, `SessionLauncher.TryLaunchCurrentUser`, `WuaUpdate.NativeObject`, 로컬 `job_events` API, 실패 정보를 버리던 구 인터페이스 기본 메서드(`GetInteractiveSessions`/`IsRebootPending`), `CommandPolicy.IsDurable`, 호환 오버로드, 죽은 CSS(`token-*`, `option-disabled`, `modal-card.narrow`), 미사용 상수.
- 항상 `Unknown`인 Maestro WU 상태 필드와 도달할 수 없는 사전 점검 분기를 제거하고, 호출되지 않던 Maestro 복원 확인 메서드를 삭제했습니다.
- 서버 연결 실패 안내와 주석에서 존재하지 않는 기본 토큰 설명을 걷어냈습니다. WoL은 설정된 포트만 사용하고 대상별 성공/실패를 보고하며, 오래됨 기준은 LabStore 설정을 LiveSnapshot/Overview/JS가 공유합니다. Overview는 `snapshotAt`/`staleCount`/`staleThresholdSeconds`를 실제로 전송합니다.
- 에이전트는 WUA ID 폴백을 결정적 해시로 바꾸고, 서버 `Notice`를 기록하며, CLI 알 수 없는 명령의 종료 코드를 2로 고쳤습니다. 예약 전원 지문/ID에서는 실행에 영향 없는 와이어 필드를 제외하고, 트레이는 실행 중 역할 아이콘을 실제로 표시합니다. DryRun이 켜져 있으면 시작 경고를 남깁니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **621개 통과**, 실패 0, 건너뜀 0.
- 실제 OS 업그레이드 설치·재부팅·다중 PC 네트워크 환경은 이 환경에서 검증하지 못했습니다.

---

## 2026-12-05 v0.1.57 — 앱 목적별 아이콘 교체 및 적용

### 변경 내용

- 학생 PC용 아이콘을 모니터 + 업데이트 순환 화살표 + 완료 체크 배지로 교체했습니다. 학생용 상태 앱, 에이전트 트레이 아이콘 파일, Agent 인스톨러, MSI 제품 아이콘에 적용됩니다.
- 교사 PC용 아이콘을 중앙 대시보드 + 연결된 학생 PC들로 교체했습니다. 교사용 런처, LabManager 트레이 아이콘 파일, LabManager 인스톨러에 적용됩니다.
- 같은 교사용 아이콘을 대시보드/모니터 웹 앱 `favicon.ico`로 적용했습니다.
- 두 ICO 모두 16~256px 다중 해상도로 생성했고, 역할별 적용 참조를 회귀 테스트로 고정했습니다. 이미지 생성 서비스 인증 오류로 로컬 벡터 스타일 렌더링으로 생성했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **627개 통과**, 실패 0, 건너뜀 0.
- 빌드된 학생용/교사용 실행 파일에서 새 아이콘이 임베드된 것을 확인했습니다.

---

## 2026-12-05 v0.1.56 — 기능 업데이트(OS 업그레이드) 제한 해제

### 변경 내용

- `UpdatePolicy.ForExecution`/`SanitizeFor`, 서버 기본·PC별 정책, 에이전트 체크인 캐시에서 기능 업데이트 강제 제거를 제거했습니다.
- `OsInfo.SupportsFeatureUpdates`는 모든 OS에서 선택 가능하게 했습니다. Windows 10/LTSC/Server에서도 명시 선택 시 WU 항목을 평가합니다.
- `UpdatePolicyEvaluator`는 `Upgrade`/`FeaturePack`/기능 업데이트 항목을 `IncludeFeatureUpdates`로만 판정합니다. 이전 `ApprovedFeatureRelease` 일치 조건은 선택에 사용하지 않습니다.
- 관리자 대시보드(`p-feature`/`ap-feature`)와 학생용 수동 옵션 창의 기능 업데이트 체크박스를 활성화했습니다. 학생은 이번 작업에서 명시적으로 선택하면 적용됩니다.
- CLI `--feature-updates`(별칭 `--feature-update`)를 추가했습니다.
- ISO 기반 업그레이드와 `TargetReleaseVersion` 정책 우회는 지원하지 않으며, WU가 배포한 항목만 설치합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **622개 통과**, 실패 0, 건너뜀 0.
- 실제 OS 업그레이드 설치·재부팅·다중 PC 네트워크 환경은 이 환경에서 검증하지 못했습니다.

---

## 2026-12-04 v0.1.55 — 에이전트 상태 창/트레이 서버 연결 표시 개선

### 변경 내용

- 서비스의 로컬 제어 파이프에 읽기 전용 `get-status` 요청을 추가했습니다. 이 요청은 작업 상태를 바꾸지 않으므로 즉시 체크인을 앞당기지 않습니다.
- `LabManagerClient`가 체크인 루프의 메모리 상태(마지막 성공/실패 시각, 연속 실패 횟수, 마지막 오류)를 `LabManagerConnectionStatus`로 노출합니다.
- 연결 상태 판정은 `LabManagerConnectionResolver` 순수 함수로 분리해 OS/네트워크 없이 테스트합니다.
  - `LocalOnly`: 체크인 꺼짐 또는 URL 없음
  - `Waiting`: URL은 유효하지만 첫 성공 전
  - `Connected`: 최근 체크인 성공
  - `Offline`: URL 오류 또는 연속 실패 발생
- 학생용 상태 창은 10초 자동 새로고침과 함께 색상 점/상세 문구로 연결 상태를 표시합니다. 서비스가 중지됐으면 파이프를 시도하지 않고 `확인 불가`/`서비스 중지`로 표시합니다.
- 에이전트 트레이 메뉴/도움말에 `서버 연결` 항목을 추가했습니다(LabManager 트레이는 제외).

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: **612개 통과**, 실패 0, 건너뜀 0(연결 상태 회귀 테스트 18개 포함).
- 실제 서비스/트레이 UI 상호작용과 다중 PC 네트워크 환경은 이 환경에서 검증하지 못했습니다.

---

## 2026-12-03 v0.1.53 — 4차 심층 감사: server↔agent 명령 수명·호환성·입력 경계

### 감사 범위

- 3차 수정본과 4차 변경분을 서버(`LabManager`)·에이전트(`Service`)·공유 계약(`Shared`) 경계에서 다시 대조했습니다.
- 명령 발급→전달→실행→ACK→정리, 구버전 호환, 로컬/서버 시계 차이, 취소 경합, 입력 상한을 중점 확인했습니다.
- 실 PC 50대 동시 배포·재부팅·방화벽 E2E와 네이티브 DLL 런타임 검증은 환경상 수행하지 못했습니다.

### 수정한 결함

| 심각도 | 결함 | 수정 |
|---|---|---|
| 높음 | 예약 전원 명령이 12시간 TTL로 오프라인 PC에서 사라지고, Apply/Clear가 순서대로 쌓여 오래된 규칙이 나중에 적용될 수 있음 | `CommandPolicy`로 예약 전원을 만료 없는 영속 명령으로 발급. 새 Apply/Clear 발급 시 이전 pending/delivered 전원 명령을 `Rejected`로 대체하고, 7일 정리는 유효한 미전달 명령만 보존 |
| 높음 | 신규 `CommandType`을 모르는 구버전 에이전트에 명령을 보내면 체크인 응답 전체 역직렬화가 실패해 기존 명령까지 차단 | `AgentInfo.SupportedCommandTypes`와 `CommandCapabilities` 추가. 발급 API는 미지원 시 409/건너뜀, 체크인은 남아 있던 미지원 명령을 `Rejected` 처리 |
| 높음 | PC 로컬 시계가 틀어지면 서버가 발급한 TTL 명령이 즉시 만료되거나 반대로 오래 유효 | 체크인 응답 `serverTime`으로 오프셋을 계산하고 `CommandExecutor`가 서버 기준 시각으로 만료 판정 |
| 중간 | 시작 전(`Pending`) 작업 취소가 에이전트 응답을 기다려 서버/대시보드 상태가 늦게 바뀌고, 늦게 도착한 `StartJob`이 실행될 수 있음 | 서버에서 즉시 `Cancelled` 반영, 해당 작업의 미전달/미확정 `StartJob` 거부, 이미 전달된 명령에는 `CancelJob`을 함께 발급 |
| 중간 | 재부팅/종료/입력 해제 명령의 12시간 TTL 때문에 오래 오프라인이던 PC가 한참 뒤 재부팅될 수 있음 | `Reboot`/`Shutdown`/`UnlockInput`은 발급 후 10분, `StartJob`은 12시간, 예약 전원은 영속으로 분리 |
| 중간 | null 체크인 본문/Agent/Telemetry, null 명령 결과, null 작업 상세 요약이 500을 유발 | 본문 400 거부, 명령 결과 null 필터, `DetailSummaryMatches` null 허용 |
| 중간 | 긴 컴퓨터 이름/IP/MAC/명령 결과/작업 상세가 DB·SSE·대시보드를 팽창시키고 null 상세 항목이 렌더링을 중단 | 저장 전 길이 제한, 작업 항목 500/사전 점검 100 상한, null 항목 제거, Kestrel 본문 4MB 제한, 예약 규칙 텍스트 상한 |
| 중간 | 체크인마다 전체 에이전트 목록을 읽어 단일 PC 조회 비용이 전체 규모에 비례 | `GetAgentAsync`를 단건 SQL 조회로 변경 |
| 중간 | 에이전트 삭제 후에도 미전달 명령/미발송 롤아웃이 남아 같은 ID로 재등록된 PC에 실행될 수 있음 | 삭제 시 pending/delivered 명령과 미발송 `job_rollout`을 함께 정리 |
| 낮음 | `ResumeIfNeededAsync`/`StartAsync` 응답이 백그라운드 런루프와 경쟁해 `Pending`/`Scanning`이 뒤섞여 반환 | 런루프 시작 전에 일관된 응답 스냅샷을 캡처 |
| 낮음 | `PowerScheduleRequest.Overwrite` 기본값이 문서/프리셋과 달라 병합/교체를 혼동 | 기본값을 `true`(교체)로 통일하고, 필드가 없는 이전 페이로드는 병합으로 유지 |
| 낮음 | 평문 HTTP, 공유 에이전트 토큰, `MachineGuid` 복제, 90초 stale vs 300초 백오프의 잔여 위험이 문서에 없음 | 서버 시작 경고 추가, `DEPLOYMENT.md` 9-A에 완화 조치와 미검증 범위 문서화 |

### 검증

- `dotnet build UpdateAgent.sln -c Release --nologo`: 경고 0, 오류 0.
- `dotnet test tests\UpdateAgent.Tests\UpdateAgent.Tests.csproj -c Release --no-build --nologo`: **665개 통과**, 실패 0, 건너뜀 0(4차 회귀 테스트 18개 추가).
- 실 PC 50대 E2E, 방화벽·재부팅 실제 동작, `NetBeaconEngine.dll`/`ScheduleCrypto.dll` 네이티브 경로는 검증하지 못했습니다.
- 커밋·태그·릴리스·푸시는 하지 않았습니다.

---

## 2026-11-30 v0.1.53 — 3차 심층 감사: 동시성·와이어 호환·문서 정합성

### 감사 범위

- 코드(동시성·예외 경로 9건), Python 와이어 호환(7건), 문서-코드 정합성(3건)을 병렬 교차 감사했습니다.
- 1·2차에서 이미 수정한 항목은 제외하고, 실제 코드 또는 실행 대조 근거가 있는 결함만 선별했습니다.

### 수정한 결함

| 심각도 | 결함 | 수정 |
|---|---|---|
| 중간 | 잘못된 JSON payload가 `null`로 변환돼 기본 정책/기본 지연으로 fail-open 실행 | `TryDeserialize`로 파싱 실패를 구분해 명령 실패 ACK 반환(빈 payload만 기본값 허용) |
| 중간 | 처리 완료 ID가 배치 끝에만 저장되고 저장 실패가 `LogDebug`로 흡수돼 재시작 후 명령 재실행 | 명령마다 저장하고 `finally`에서 취소와 무관하게 저장, 실패는 경고로 기록 |
| 중간 | 내용 변경 0건이면 디스크 저장을 생략해 이전 저장 실패/외부 삭제가 영구화 | 변경 0건이어도 항상 저장해 디스크 상태를 복구 |
| 높음 | `shutdown.exe` 실행 실패 후 슬롯이 소모돼 해당일 재시도 없음 | `ReleaseSlot`으로 슬롯 일치 시 되돌리고, 취소도 예약 성공 여부로 구분 |
| 중간 | 틱 시작 스냅샷으로 유예 중 `Clear`/교체를 무시 | 만료 시점에 저장소를 다시 읽어 지문·활성 상태 재검증 |
| 중간 | 재부팅 지연 상한 미보호, 음수 지연 ACK가 실제값과 다름 | `RebootDelay.Normalize`(10~315360000초) 적용 후 정규화 값을 ACK에 사용 |
| 낮음 | `reason:null`이 `NullReferenceException`으로 명령 전체 실패 | `SanitizeReason(string?)`에서 null을 빈 문자열로 처리 |
| 중간 | 일반 작업 취소가 `shutdown.exe /a`로 예약 전원까지 취소 | 강제 중단(`force=true`)에서만 예약 취소 호출 |
| 저~중 | 명단 WOL API의 본문·행 수 무제한 | CSV 1,000,000자·200대 상한, 초과 시 413/400 응답 |
| 중간 | canonical JSON이 float·지수·비BMP 키 정렬에서 Python과 달라 HMAC 불일치 | Python float repr·코드 포인트 정렬 적용, 5개 Python 계산 벡터 추가 |
| 중간 | TCP 전송 성공·ACK 미확인 결과가 원장에 없어 같은 ID 재호출이 중복 전송 | 미확인 응답도 원장에 기록하고 재호출 시 `(cached)` 반환 |
| 중간 | Core `ScheduleEngine`의 interval이 `Time` 게이트·밀리초 모듈로 원본과 다른 슬롯 생성 | `diff_seconds//60` 분 단위 판정으로 변경, `GetSoonestTrigger`도 `Time` 무시 |
| 중간 | `created_at` 없는 interval 재전송이 새 위상을 만들어 발화 슬롯 초기화 | 자동 생성된 생성 시각을 기존 값으로 승계 |
| 중간 | 비콘 HMAC 검증이 모델 재직렬화·`client_ip` 덮어쓰기로 Python과 불일치 | 수신 원문에서 서명만 제외해 검증, 신원은 송신지 IP로 판정 |
| 낮음 | 제외 기능이 호환 레퍼런스 도구에 잔존, HMAC 키가 문서에 평문 노출 | 제외 범위를 “통합 서비스 경로”로 명시하고 문서에서 키 평문 제거 |
| 낮음 | 로드맵 v0.1.52 게시 이력 누락, MSI 실측값 시점 불명, 감사 이벤트 `token-rotated` 누락 | 각각 게시 이력·현재 실측값·이벤트 목록 정정 |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test ... -c Release`: **647개 통과**, 실패 0, 건너뜀 0(3차 회귀 테스트 10개 추가).
- `git diff --check`, PowerShell 파서 3개 파일, `github-push.ps1 -DryRun -SkipBuild -SkipTests -Bump none`(269개 파일 스캔) 통과.
- 커밋·태그·릴리스·푸시는 하지 않았습니다.

---

## 2026-11-30 v0.1.53 — 2차 자아성찰: 수정본 재감사와 잔여 결함 정리

### 감사 범위

- 1차 수정본 전체를 다시 감사(코드 10건, 문서 8건, 배포 5건 발견).
- 세 영역(코드/문서/배포)을 병렬로 교차 검토하고 실제 동작 근거가 있는 결함만 선별했습니다.

### 수정한 결함

| 심각도 | 결함 | 수정 |
|---|---|---|
| 높음 | `overwrite=true` 재적용 시 `FiredSlot`/`IsActive`가 유실되어 `once` 규칙이 부활 | append·overwrite 모두 실행 상태를 ID별 승계. 같은 ID upsert는 멱등 처리 |
| 높음 | 생성자의 포괄 `catch`가 일시적 IO 오류도 "손상 JSON"으로 취급해 `.bad`를 덮어씀 | `JsonException`/`NotSupportedException`만 격리, IO 오류는 원본 보존, 격리본은 고유 이름 |
| 높음 | 전원 동작을 예약한 뒤 상태를 저장해 실패 시 재시작 중복 실행 | 디스크 슬롯을 먼저 확정하고 성공 로그도 그 뒤에 기록 |
| 중간 | ACK가 payload 건수를 그대로 반영해 무변경 재전송도 N건 적용으로 응답 | `TryApply`로 저장 성공/실제 변경 건수를 분리, 결과 ACK에 사용 |
| 중간 | Python 원본의 `time=""` interval 규칙이 400으로 거부 | interval에서는 시각 검사 생략 |
| 중간 | interval 생성 시각을 벽시계로 빼 DST 경계에서 슬롯 중복/누락 | `DateTimeOffset` 기준 절대 경과 분으로 판정, 생성 시각 변경 시 슬롯 폐기 |
| 중간 | `grace_period_sec`가 대기+최소 10초로 두 번 더해짐 | 대기는 `grace-10초`, 최종 예약은 10초로 총 경고 시간 유지 |
| 중간 | 유예 중 규칙이 바뀌면 예약 시각 조건으로 실행 | 대기 항목에 지문을 저장하고 만료 시 불일치면 건너뜀 |
| 높음(배포) | `github-push.ps1` 시크릿 스캔이 문서 경로/예시 때문에 항상 실패 | 개인 경로를 중립 표기로, 비밀번호 예시를 빈 문자열 서술로 변경(스캔 268개 파일 통과) |
| 높음(배포) | 버전 상승 시 하드코딩 버전 테스트가 다음 릴리스를 차단 | 두 테스트가 `Directory.Build.props`에서 현재 버전을 읽도록 변경 |
| 중간(문서) | README API 요약에 신규 전원 API 5개 등 누락 | 구현된 엔드포인트 8개 추가 |
| 낮음 | DEPLOYMENT 변경 이력 순서 역전·최신 누락, PURE-DLL 작성일/버전 불일치, INSTALLER 표 열 불일치, NEXT-STAGE 소제목 누락 | 각각 정정 |
| 낮음 | `build-inno.ps1`의 agent 참조 폴더 삭제는 실제 경로가 없는 dead code | 주석 정리(labmanager 스테이징만 삭제 대상) |
| 낮음 | RELEASE 체크리스트의 "고정 문구 아님"이 워크플로 예외와 모순 | 제품 범위 불변 문구는 예외로 명시 |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test ... -c Release`: **637개 통과**, 실패 0, 건너뜀 0(신규 회귀 테스트 10개 추가).
- `github-push.ps1 -DryRun -SkipBuild -SkipTests -Bump none`: 시크릿 스캔 통과(커밋/태그/푸시 없음).
- `git diff --check`, PowerShell 파서 검사 통과.

---

## 2026-11-30 v0.1.53 — 자아성찰 심층 감사, 오류 수정, 문서 일괄 갱신

### 감사 범위

- 코드 감사: 신규 예약 전원 DTO/저장소/워커/명령 처리/관리자 API/테스트(12건 발견).
- 문서·배포 감사: README, `docs/` 전체, 게시·인스톨러·릴리스 스크립트(17건 발견).
- Python 원본(`main.py:3525-3558`)과 interval 판정을 대조해 워커 타이머와의 불일치를 확인했습니다.

### 수정한 실제 결함

| 심각도 | 결함 | 수정 |
|---|---|---|
| 높음 | `interval` 규칙이 `Time` 게이트 + 밀리초 모듈로 연산 때문에 15초 워커에서 사실상 미발화 | `Time`을 무시하는 분 단위 슬롯 판정으로 변경하고 Python 원본 의미를 복원 |
| 높음 | 손상된 `power-schedule.json`이 `JsonException`으로 서비스 전체 기동 실패 유발 | 예외를 흡수해 빈 규칙으로 시작하고 `.bad`로 격리 |
| 높음 | ID 누락/중복 시 규칙 중복 등록 → 동시각 전원 동작 중복 | 내용 기반 결정적 ID, 페이로드 중복 거부, 같은 ID upsert |
| 중간 | `MarkExecuted` 저장 실패 무시, 재시작 시 같은 분 중복 실행 | 발화 슬롯을 규칙에 영속화하고 저장 실패 시 메모리 롤백 |
| 중간 | 전원 동작 실패 후 같은 분 재시도 불가 | 실패 시 예약 슬롯 해제, 성공 후에만 슬롯 확정 |
| 중간 | 유예 시간 동안 안전 게이트 미재확인 | 대기열 기반으로 만료 직전 게이트 재확인 |
| 낮음 | `interval_min` 폴백 도달 불가, `agentIds:null` 500, 잘못된 규칙 1개가 전체 폐기, 데드 `PolicyId` | 폴백 순서 정정, null 처리, 관대한 로드, 필드 제거 |

### 문서·배포 정합성

- 버전을 `0.1.53`으로 상향했습니다(`Directory.Build.props`, 두 `.iss`, WiX 폴백, RELEASE/PURE-DLL/NEXT-STAGE).
  태그와 Release는 생성하지 않았습니다.
- `build-inno.ps1`과 LabManager `.iss`에서 `powercontroller` 참조 도구를 제외해
  "제품 경로 아님" 문구와 실제 패키지를 일치시켰습니다.
- `publish.ps1`의 독립 수신 서비스/Commander 실행 안내를 제품 예약 전원 API 안내로 교체했습니다.
- `DEPLOYMENT.md`의 구 예약 작업 안내를 `UpdateAgentLabManager` 서비스로 정정하고 예약 전원 운영 섹션을 추가했습니다.
- README/INSTALLER/MSI/PILOT/IMPROVEMENT-ROADMAP/RELEASE/POWERCONTROLLER 문서를
  제품 경로(`UpdateAgent`)와 참조 도구(`WinAutoUpdate`)로 명확히 분리했습니다.
- 브랜드/경로 혼용과 "완전 이식" 과장 표현을 수정하고 미검증 항목을 문서 상단에 명시했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test ... -c Release`: **637개 통과**, 실패 0, 건너뜀 0(예약 전원 통합 테스트 25개). 2차 심층 감사 수정 반영 값.
- PowerShell 파서 검사(`publish.ps1`, `build-inno.ps1`), `git diff --check` 통과.
- 실 PC 50대 예약 전원 E2E와 네이티브 DLL 로드는 이 환경에서 수행하지 못했습니다.

---

## 2026-11-30 — PowerController 기능 선별 후 WinAutoUpdate 제품 경로에 통합

### 배경

- 전날 이식한 독립 PowerController 에이전트/Commander에 대해 정적 감사를 수행한 결과,
  공개 키·기본 마스터 키·서명 미검증·빈 토큰 와일드카드·인스톨러 미연동 등
  WinAutoUpdate의 보안/운영 모델과 충돌하는 항목이 확인되었습니다.
- 따라서 기능을 선별해 **새 포트/새 서비스 없이 기존 체크인 명령 채널에 통합**했습니다.

### 변경

| 항목 | 내용 |
|---|---|
| `UpdateAgent.Shared` | `CommandType`에 `ApplyPowerSchedule=12`, `ClearPowerSchedule=13` 추가(기존 숫자 값 유지). 예약 규칙 DTO와 `shutdown`/`reboot` 허용 검증 추가 |
| `UpdateAgent.Service` | 예약 규칙 저장소(원자적 저장·실패 롤백), 15초 주기 워커, 두 신규 명령 처리 추가. 실행 전 업데이트 진행/재부팅 대기/로그온 사용자를 확인 |
| `UpdateAgent.LabManager` | 예약 규칙 배포·삭제, 프리셋 목록/적용, 명단 MAC 기반 WOL API 5개 추가. 모두 `/api/admin` 아래 기존 관리자 토큰·감사 로그 사용 |
| `WinAutoUpdate.PowerController.Core` | 스케줄 판정·명단 CSV·교실 프리셋을 공유 계층으로 재사용 |
| `docs/POWERCONTROLLER-CSHARP-PORT.md`, `README.md` | 통합 경로/제외 기능/API/검증 결과 갱신. 독립 에이전트·Commander는 와이어 호환 레퍼런스로 명시 |

- 제외: `lock`, `logout`, `screenOff`, `alarm`, `pre_command`, 자체 서명 채널, UDP 9986 비콘,
  빈 토큰 허용, 마스터 키 우회. 세션 0 서비스에서 안전하지 않거나 기존 정책과 충돌하기 때문입니다.
- `grace_period_sec`는 유예 대기 시간으로 사용하고, 만료 직전에 안전 게이트를 다시 확인한 뒤
  기존 `IRebootManager`에 최소 10초 지연·사유 기록·취소 규칙으로 전달합니다(감사에서 수정).
- 프리셋의 `alarm`/`lock` 규칙은 적용 시 자동으로 걸러지고 건수가 응답됩니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test ... -c Release`: 621개 통과(신규 통합 테스트 9개), 실패 0, 건너뜀 0.
- 신규 테스트: 허용 동작 선별, 와이어 필드 정규화, 규칙 저장/롤백,
  업데이트·재부팅 대기 중 실행 차단, 요일/interval 판정, 프리셋 필터링.
- 실 PC 50대 예약 전원 E2E는 이 환경에서 수행하지 못했습니다.

---

## 2026-11-29 — PowerController 2.9.2 C# 재작성 (참조 구현, WinAutoUpdate 브랜드)

### 배경

- `<원본 소스 폴더>\powercontroller-python`의 Python/Tkinter 에이전트와 함대 스케줄러를
  원본 그대로 보존한 채, 현재 WinAutoUpdate 저장소에 C# 참조 구현으로 다시 구현했다.
- 단순 표시명 변경이 아니라 10·11회 자아성찰 감사에서 확정한 프로토콜/보안 규칙까지
  C# 계층으로 옮기는 것이 목표였다.

### 변경

| 항목 | 내용 |
|---|---|
| `src/WinAutoUpdate.PowerController.Core` (신규) | canonical JSON/HMAC·봉투 암호, 스케줄 판정, 문맥 바인딩 `request_id` 원장, 회신 상관, 호스트 판정, WOL, CSV 명단·교실 프리셋, 규칙/설정 저장소 |
| `src/WinAutoUpdate.PowerController.Agent` (신규) | Windows 서비스. TCP 9988(동시 128, 64KiB 상한, 증분 JSON), UDP 9985 우회 채널, UDP 9986 비콘/허브, 전원 실행기(네이티브 우선·managed fallback), 스케줄 워커 |
| `src/WinAutoUpdate.PowerController.Commander` (신규) | 교사 PC CLI. 병렬 전송, 실패 원장/동일 ID 재시도, 상태·예약·전원·토큰·WOL·프리셋 명령 |
| `UpdateAgent.sln`, `tests/UpdateAgent.Tests.csproj` | 3개 프로젝트 솔루션 연결 및 23개 테스트 참조 추가 |
| `tests/UpdateAgent.Tests/PowerController` (신규) | Python HMAC 정합, 봉투 변조, 원장 동시성·문맥, 회신 상관, 스케줄, 저장 롤백, TCP ACK 확인/미확인, WOL·CSV 테스트 |
| `scripts/publish.ps1` | `publish\agent\powercontroller`, `publish\labmanager\powercontroller` 게시 및 `-AgentOnly` 필터/안내 갱신 |
| `README.md`, `docs/POWERCONTROLLER-CSHARP-PORT.md` (신규) | 아키텍처·프로젝트 표·설정 경로·서비스 등록·CLI 예제·호환 규칙·검증 결과 문서화 |

- 참조 도구의 이름/네임스페이스는 `WinAutoUpdate`로 통일했고, 와이어 호환을 위해
  프로토콜 버전 `2.9.2`, 포트 `9988/9985/9986`, HMAC 기본 키는 유지했다.
  제품명·서비스명·데이터 경로는 기존 `UpdateAgent` 체계를 유지한다(11-30 감사에서 정정).
- ACK 파싱 실패 시 UDP 재전송을 하지 않도록 수정하고, UDP 대기를 단일 예산의
  소켓 1.65초 + 허브 0.35초로 분리해 무한 대기를 방지했다.
- Python 원본 디렉터리는 수정하지 않았다. 이식 대상은 현재 WinAutoUpdate 저장소뿐이다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests\UpdateAgent.Tests\UpdateAgent.Tests.csproj -c Release`: 612개 통과, 실패 0, 건너뜀 0.
- Python `json.dumps(sort_keys=True, ensure_ascii=False)`로 계산한 HMAC 벡터와 C# canonical HMAC이 일치.
- `git diff --check`: 공백 오류 0.
- 50대 동시 배포·재부팅 E2E와 `NetBeaconEngine.dll`/`ScheduleCrypto.dll` 바이너리 로드는
  이 환경에서 수행하지 못해 문서에 남은 과제로 기록했다.

### 다음 작업 (11-30 결정으로 일부 변경)

- ~~Inno/MSI 인스톨러에 PowerController 산출물 포함~~ → 제품 경로 통합으로 대체.
  독립 산출물은 참조 도구로 남기고 설치 파일에서는 제외합니다.
- ~~실 PC 50대 TCP 차단/UDP 우회 E2E~~ → 제품 검증은 예약 전원 API/체크인 경로 E2E로 변경.
  UDP 우회 검증은 참조 도구 실험실에 한정합니다.
- Tkinter 전용 위젯 설정은 기존 UpdateAgent 데스크톱/트레이 UX로 흡수 완료.

---

## 2026-11-29 v0.1.52 — IP 기반 UpdateAgent↔LabManager 연결성 강화

### 자아성찰 10회 요약

1. **기본 주소 재검토**: 배포·설치의 암묵적 DNS 별칭을 제거하고, IP 또는 명시 URL이 없으면 fail-closed로 바꿨습니다.
2. **명시 우선순위**: `-LabManagerUrl`은 자동 검색보다 항상 우선하고, 검색 후보가 0개 또는 2개 이상이면 선택하지 않습니다.
3. **헬스체크 신뢰도**: 단순 2xx 대신 `status=ok`, `product=UpdateAgent`, 비어 있지 않은 `version`을 확인하도록 통일했습니다.
4. **검증 재실행**: `-Verify`가 보고서와 INI만 대조하던 문제를 고쳐 저장된 주소로 헬스체크를 다시 수행합니다.
5. **프록시 개입**: 학생 서비스, 배포/부하 테스트/교사 헬스체크가 시스템 프록시를 상속하지 않도록 우회했습니다.
6. **URL 규칙 일원화**: http(s), 사용자 정보 거부, 빈 값 거부, 포트/IP 유지 규칙을 인스톨러·스크립트·런타임에 적용했습니다.
7. **교사 콘솔**: 사설 IP 리터럴 HTTP 대시보드 주소를 허용하되 임의 호스트와 사용자 정보는 여전히 거부합니다.
8. **방화벽 정합성**: 교사 PC는 TCP 5080만 Domain/Private로 열고, 사용자 지정 수신 포트는 거부해 불일치를 막았습니다.
9. **토큰 위생**: 오류 로그에는 host:port만 남기고 토큰·URL 자격증명·쿼리를 제거했습니다. 토큰 원문은 어디에도 기록하지 않습니다.
10. **실환경 한계**: 50대 동시 재부팅 E2E는 이 환경에서 수행할 수 없어 문서 체크리스트로 대체하고 승인 후 실 PC 검증을 요청합니다.

### 수정 사항

- `scripts/deploy-agents.ps1`: 필수 IP/명시 URL, 프록시 우회 헬스체크, `-Verify` 재헬스체크, `DiscoveryMode`를 `explicit`/`discovered`로 제한.
- `installer/InnoSetup/UpdateAgent.Agent.iss`: 첫 설치 기본 DNS 별칭 제거, 사용자 정보 거부, 주소 화면 오류 출처 표시.
- `src/UpdateAgent.Service`: 체크인 주소 재검증, 절대 URI 요청, 프록시 우회, 시간 초과/연결 실패 진단.
- `src/UpdateAgent.Guards`, 교사/학생 데스크톱: 사설 IP HTTP 허용, 주소 정규화, 상태 화면 자격증명 은닉.
- `scripts/configure-labmanager.ps1`, `scripts/load-rehearsal.ps1`, `scripts/setup-labmanager-lab.ps1`: 포트 5080 고정, 프록시 우회, 헬스 응답 검증.
- 테스트·문서: IP 연결 회귀 테스트와 배포/설치/파일럿/릴리스 노트 안내를 갱신했습니다.

### 검증

- `dotnet test`: 589개 통과, 0개 실패, 0개 건너뜀(기존 574개 + 신규 15개).
- Inno Setup: 학생용/교사용 EXE 2개 재빌드 성공, `artifacts`에 INI 파일 0개.
- WiX/MSI: Agent MSI 재빌드 성공, 경고 0개·오류 0개, ICE 검증 통과(ICE60은 .NET 호스트 때문에 억제).
- `git diff --check`: 공백 오류 0개(줄바꿈 정규화 경고만 존재).
- 토큰 원문 스캔: 추적 파일과 신규 테스트 파일에서 0건. 오류 메시지도 원본 URL 대신 일반 문구를 사용합니다.
- 인코딩: `.iss`는 UTF-8 BOM, 샘플 INI는 무-BOM, 한국어 문서/릴리스 노트는 U+FFFD 0개.
- 로컬 패키지 해시는 작업 트리 기준 임시값이며, 최종 해시는 아래 CI/Release 항목을 기준으로 합니다.
- Release DryRun: Release 빌드 경고 0개·오류 0개, 테스트 589/589 통과, 시크릿/개인정보 스캔 통과.
- CI: `46246670257` 성공(5m01s, 테스트·인스톨러·MSI·릴리스 생성 전체 통과).
- 태그 커밋: `c5d45c3`(`v0.1.52`). 버전 4곳(`Directory.Build.props`, 두 `.iss`, WiX 폴백) 모두 `0.1.52`.
- 게시 Release: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.52 (자산 3개: EXE 2개 + MSI 1개).
- 최종 SHA-256(GitHub 자산 digest 및 릴리스 노트 대조 완료):
  - `UpdateAgent.Agent-Setup-0.1.52-x64.exe`: `edfe320d520f6f6808ba7fa99b0abf068a83144dbd34d80a848900092a2a6892`
  - `UpdateAgent.LabManager-Setup-0.1.52-x64.exe`: `b71cf336a346ecf26a799fd69f425ad32eaae39b694cbc9f08713fd9acd01819`
  - `UpdateAgent.Agent-0.1.52-x64.msi`: `8454737971e321f208231efef6200190d2a0c5382568c1ebf028eac9d2b5db13`
- 릴리스 노트 한글 정상(원본 UTF-8 직접 디코드, `?` 0개/U+FFFD 0개), 토큰 원문 없음.

### 게시 전 자아성찰 10회 요약

1. **변경 범위**: 연결성 관련 파일만 수정하고 기능 업데이트/트레이 제어 정책은 건드리지 않았습니다.
2. **자산 수**: EXE 2개 + MSI 1개 구조는 유지하고 INI는 배포 패키지에만 포함합니다.
3. **인코딩**: `.iss`는 UTF-8 BOM, 샘플 INI는 무-BOM을 유지했습니다.
4. **문서 언어**: 한국어 문서와 영어 스크립트 도움말을 분리했습니다.
5. **토큰 스캔**: 저장소·리포트·로그·명령줄에 토큰 원문을 넣지 않았습니다.
6. **회귀 테스트**: 정적 계약과 C# 단위 테스트로 우회/검증/은닉 경로를 고정했습니다.
7. **실패 모드**: 주소 누락·중복 검색·잘못된 헬스 응답은 모두 설치/배포 중단으로 처리합니다.
8. **재사용 경로**: 업그레이드 재사용과 무인 설치는 기존 URL/토큰을 유지합니다.
9. **사용자 안내**: 교사 IP를 모르면 `-LabManagerUrl` 수동 지정이 필요함을 문서에 명시했습니다.
10. **승인 완료**: 검증 완료 후 별도 승인을 받아 v0.1.52 게시를 마쳤습니다.

### 게시 검증 자아성찰 10회 요약

1. **승인 확인**: 커밋·태그·Release 전에 별도 게시 승인을 확인했습니다.
2. **버전 일관성**: 버전 단일 소스와 세 폴백, 태그 `v0.1.52`가 모두 일치합니다.
3. **DryRun 검증**: 실제 push 전 Release 빌드·테스트·시크릿 스캔을 먼저 통과했습니다.
4. **스캔 오탐 처리**: 비밀번호 필드를 빈 문자열 상수로 대체해 스캔을 통과시키고 값은 기록하지 않았습니다.
5. **커밋 범위**: 연결성 개선 35개 파일을 단일 커밋으로 묶어 브랜치와 태그를 푸시했습니다.
6. **CI 결과**: 워크플로 `46246670257`이 5m01s 만에 성공했습니다.
7. **자산 구성**: EXE 2개와 MSI 1개만 업로드하고 INI·사이드카·문서는 제외했습니다.
8. **해시 대조**: GitHub 자산 digest와 릴리스 노트의 SHA-256 세 값이 일치합니다.
9. **인코딩 재검증**: 릴리스 노트를 원본 UTF-8로 다시 디코드해 한글 깨짐과 물음표가 없음을 확인했습니다.
10. **실환경 한계**: 50대 동시 재부팅 E2E와 코드 서명은 이 환경에서 수행하지 못해 문서 체크리스트와 후속 실 PC 검증으로 대체합니다.

---

## 2026-11-29 v0.1.51 — 구버전 설정 업그레이드의 DataDirectory 누락 수정

### 자아성찰 10회 요약

1. **장애 확인**: 업그레이드 중 `LabManager 데이터 경로를 appsettings.json에 설정하지 못해 설치를 중단합니다.` 오류가 보고됐습니다.
2. **보존 경로**: LabManager 설치는 `appsettings.json`을 `onlyifdoesntexist`로 유지하고 백업/복원하므로 구버전 설정이 그대로 남습니다.
3. **근거**: `v0.1.49`에서 `LabManager:DataDirectory`가 추가되기 전 설정에는 해당 키가 없었습니다.
4. **실패 지점**: `SetJsonStringValueAnywhere`는 키가 없으면 `False`를 반환해 `EnsureLabManagerDataDirectoryConfig`가 실패했습니다.
5. **수정 방향**: 키를 찾지 못하면 실패가 아니라 `LabManager` 개체 안에 문자열 속성을 추가하도록 변경했습니다.
6. **범위 제한**: 토큰·경로 키는 `LabManager` 개체에서만 찾고 바꾸도록 개체 경계 검사를 추가했습니다.
7. **JSON 안전성**: 닫는 중괄호 앞에 쉼표와 키를 삽입하고, 문자열 내부의 중괄호는 무시합니다.
8. **fail-closed 유지**: `LabManager` 개체 자체가 없거나 깨진 설정이면 여전히 설치를 중단합니다.
9. **토큰 위생**: 토큰 값을 읽거나 로그에 남기지 않고, 키 이름과 개체 위치만 검사합니다.
10. **회귀 방지**: 누락된 키 추가 경로와 버전 폴백을 정적 테스트로 고정했습니다.

### 수정 사항

- `installer/InnoSetup/UpdateAgent.LabManager.iss`:
  - `FindLabManagerObject`로 `LabManager` 개체의 시작/끝을 찾습니다.
  - `SetJsonStringValueAnywhere`가 기존 키는 교체하고, 없는 키는 개체 안에 추가합니다.
  - `DataDirectory`, `AdminToken`, `AgentToken` 모두 같은 안전한 경로를 사용합니다.
- 테스트: 구버전 설정의 누락 키 삽입 경로와 버전 `0.1.51` 기대값을 추가했습니다.
- 문서: 설치/파일럿 안내에 구버전 업그레이드 검증 항목을 추가했습니다.
- 버전: `0.1.50` → `0.1.51`로 단일 소스, 두 `.iss`, WiX 폴백, 관련 문서·테스트를 갱신했습니다.

### 검증

- 전체 테스트: 574/574 통과(실패 0, 건너뜀 0), `git diff --check` 오류 0.
- 로컬 패키징: Inno EXE 2개와 WiX MSI 1개 빌드 성공, WiX 경고 0개.
- 로컬 임시 해시(게시 CI에서 다시 생성되므로 최종 해시는 아래 릴리스 항목에 기록):
  - `UpdateAgent.Agent-Setup-0.1.51-x64.exe`: `99eaffffe18b8df1608d6d97a101151c6db326072064f347cf7e612adab60f0d`
  - `UpdateAgent.LabManager-Setup-0.1.51-x64.exe`: `59291151e9d2fd8526962899f31f30f887b6749a3460a0c741f06a0b2071ea77`
  - `UpdateAgent.Agent-0.1.51-x64.msi`: `10d0d9626788c7f72398348c0364380a109a11ef64658fcfb049b9995204972f`
- CI: `46240826651` 성공(테스트·인스톨러·MSI·릴리스 생성 전체 통과).
- 게시 Release: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.51 (자산 3개: EXE 2개 + MSI 1개).
- 최종 SHA-256(GitHub 자산 digests 및 릴리스 노트 대조 완료):
  - `UpdateAgent.Agent-Setup-0.1.51-x64.exe`: `7a71cf5d0aeb7bc0f964da03173fd6e2fdb6d98651a2fd7b2e09a15bd438e992`
  - `UpdateAgent.LabManager-Setup-0.1.51-x64.exe`: `5cb140b1e5deb1f491b098cd899939118792adca4d669a0d50404544874b4561`
  - `UpdateAgent.Agent-0.1.51-x64.msi`: `b5f7a0a7d27d23ed2e4539d771c0db226eab0b5ffbe36899b24322165f1e97c2`
- 릴리스 노트 한글 정상(UTF-8 직접 디코드, 한글 378자/`?` 0개/U+FFFD 0개), 토큰 원문 없음.

### 게시 검증 자아성찰 10회 요약

1. **장애 재현 경로**: 구버전 `appsettings.json`이 보존될 때 키가 없어 실패하는 경로를 확인했습니다.
2. **수정 범위**: `LabManager` 개체에만 키를 추가/교체해 다른 설정 영역을 건드리지 않았습니다.
3. **JSON 유효성**: 닫는 중괄호 앞 삽입 결과를 파싱해 유효한 JSON임을 확인했습니다.
4. **기존 키**: 이미 `DataDirectory`가 있는 최신 설정은 값만 교체됩니다.
5. **토큰 키**: 같은 helper를 쓰는 관리자/에이전트 토큰도 누락 시 안전하게 추가됩니다.
6. **fail-closed**: 개체가 없거나 깨진 설정은 계속 중단되어 잘못된 구성을 넘기지 않습니다.
7. **컴파일 검증**: Inno Setup이 수정된 helper를 오류 없이 컴파일했습니다.
8. **테스트**: 574/574 통과, `git diff --check` clean, BOM 규칙과 토큰 스캔 0건을 재확인했습니다.
9. **자산 수**: EXE 2개 + MSI 1개만 게시됐고 해시가 노트와 일치합니다.
10. **한계**: 실제 구버전 교사 PC에서의 업그레이드는 사용자가 새 설치 파일로 최종 확인해야 합니다.

---

## 2026-11-29 v0.1.50 — 대화형 설치의 LabManager 서버 주소 확인/수정

### 자아성찰 10회 요약

1. **요청 확인**: 설치 중 교사 PC IP를 읽어 보여 주고, 수동 입력도 가능하게 해 달라는 요청을 확인했습니다.
2. **기존 흐름**: `agent-install.ini`와 명령줄 값은 이미 읽었지만 대화형 설치에서 확인/수정 화면이 없었습니다.
3. **표시 위치**: 기존 토큰 선택 화면 뒤에 `LabManager 서버 주소` 입력을 넣어 설치 초기에 값을 확인하게 했습니다.
4. **자동 읽기**: 명령줄 → INI → 기존 `agent.json` → 기본값 순으로 초기값을 정해 화면에 출처와 함께 표시합니다.
5. **불완전 INI**: INI가 있는데 주소 키가 없으면 기본값으로 덮지 않고 입력란을 비워 직접 입력을 요구합니다.
6. **우선순위**: 대화형에서 수정한 값은 명령줄/INI보다 최우선이며, 무인 설치는 화면을 건너뛰고 기존 규칙을 유지합니다.
7. **fail-closed**: 입력란을 비우고 다음으로 진행하면 기존 설정으로 조용히 되돌아가지 않고 설치를 중단합니다.
8. **토큰 위생**: 주소만 화면에 표시하고 토큰 값은 읽거나 로그에 남기지 않습니다.
9. **문서 정합성**: 설치 순서, INI 안내, 파일럿 체크리스트, 샘플 INI 주석을 새 화면에 맞췄습니다.
10. **검증 계획**: 인스톨러 정적 회귀 테스트, 전체 테스트, 로컬 패키징과 Release 자산 해시를 확인합니다.

### 수정 사항

- `installer/InnoSetup/UpdateAgent.Agent.iss`:
  - `TInputQueryWizardPage` 기반 `LabManager 서버 주소` 화면 추가.
  - 읽은 값의 출처(명령줄/`agent-install.ini`/기존 `agent.json`/기본값)를 화면에 표시.
  - `WizardLabManagerUrl`로 화면 값을 최종 URL로 적용하고, 빈 값이면 설치 중단.
  - `ShouldSkipPage`에서 `/VERYSILENT` 무인 설치는 화면을 건너뛰도록 처리.
- 테스트: 화면 생성·우선순위·fail-closed·무인 건너뛰기 정적 회귀 테스트 추가.
- 문서: `INSTALLER.md`, `PILOT.md`, `scripts/agent-install.sample.ini`에 새 화면과 수동 입력 안내 추가.
- 버전: `0.1.49` → `0.1.50`로 단일 소스, 두 `.iss`, WiX 폴백, 테스트 기대값 갱신.

### 검증

- 전체 테스트: 573/573 통과(실패 0, 건너뜀 0), `git diff --check` 오류 0.
- 로컬 패키징: Inno EXE 2개와 WiX MSI 1개 빌드 성공, WiX 경고 0개.
- 로컬 임시 해시(게시 CI에서 다시 생성되므로 최종 해시는 아래 릴리스 항목에 기록):
  - `UpdateAgent.Agent-Setup-0.1.50-x64.exe`: `cae43cf4227b306f762a8fc8d7bfe41c3b0cd116dcfa415ca7696fc3f657a5c4`
  - `UpdateAgent.LabManager-Setup-0.1.50-x64.exe`: `fe862fdeb6af0f127e5799ac5b0f4fa995c56258fceaa31de89525e716ff421f`
  - `UpdateAgent.Agent-0.1.50-x64.msi`: `54e6d9dc38bbd80b82dd4788b56ec017755da4c366024a0c163af42f3ea9cd1f`
- CI: `46237834629` 성공(테스트·인스톨러·MSI·릴리스 생성 전체 통과).
- 게시 Release: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.50 (자산 3개: EXE 2개 + MSI 1개).
- 최종 SHA-256(GitHub 자산 digests 및 릴리스 노트 대조 완료):
  - `UpdateAgent.Agent-Setup-0.1.50-x64.exe`: `3f246c8553236acb117a86c8c78cbb225ebe43e8158d6eff3165ef36694151e6`
  - `UpdateAgent.LabManager-Setup-0.1.50-x64.exe`: `a0922ae2a8b7325d06833ff99a8bc14149e49e090563175d7f9eb77ed9fdc674`
  - `UpdateAgent.Agent-0.1.50-x64.msi`: `16921406e3a1af4287f992b764558d26df4cb924c361237496f894dd9936d491`
- 릴리스 노트 한글 정상(UTF-8 직접 디코드, 한글 378자/`?` 0개/U+FFFD 0개), 토큰 원문 없음.

### 게시 검증 자아성찰 10회 요약

1. **요청 반영**: INI 주소 표시와 수동 입력이라는 요청이 화면·검증·문서에 모두 반영됐습니다.
2. **초기값 출처**: 명령줄/INI/기존 설정/기본값 순서가 화면 설명에도 그대로 드러납니다.
3. **불완전 INI**: 주소 키가 없는 INI에서 기본값으로 조용히 넘어가지 않는 경로를 유지했습니다.
4. **무인 경로**: `/VERYSILENT`에서 새 화면을 건너뛰어 기존 배포 자동화가 변경되지 않았습니다.
5. **우선순위**: 대화형 수정값이 최종 URL로 적용되고 값이 비면 fail-closed가 확인됐습니다.
6. **컴파일 검증**: Inno Setup이 새 페이지 코드를 오류 없이 컴파일했습니다.
7. **테스트**: 573/573 통과, `git diff --check` clean, BOM 규칙과 토큰 스캔 0건을 재확인했습니다.
8. **자산 수**: EXE 2개 + MSI 1개만 게시됐고 해시가 노트와 일치합니다.
9. **인코딩**: 노트 UTF-8 직접 디코드 결과 한글 378자, 깨진 문자 0개입니다.
10. **한계**: 실제 대화형 설치 화면은 사용자가 교사 PC/학생 PC에서 최종 확인해야 합니다.

---

## 2026-11-29 v0.1.49 — 에이전트/서버 서비스 등록과 트레이 아이콘

### 자아성찰 10회 요약

1. **경계 확인**: Windows 서비스는 Session 0에서 실행되므로 트레이 아이콘을 서비스 프로세스에 넣을 수 없음을 확인했습니다.
2. **기존 상태 확인**: 학생 에이전트는 이미 `UpdateAgentService`로 등록되어 있고, 교사 LabManager는 로그온 예약 작업만 있었다는 점을 확인했습니다.
3. **중복 방지**: LabManager를 `UpdateAgentLabManager` 서비스로 전환하면서 구 예약 작업을 설치/런북에서 제거해 두 서버가 동시에 뜨지 않게 했습니다.
4. **사용자 세션 UI**: `UpdateAgent.Tray`(WinForms)를 별도 프로세스로 추가해 서비스 상태를 표시하고 상태 창/대시보드만 엽니다(서비스 제어는 범위 외).
5. **자동 시작 범위**: 사용자가 고른 '모든 사용자 로그온'에 맞춰 Inno는 `{commonstartup}`, MSI는 HKLM Run을 사용합니다.
6. **중복 실행 방지**: 세션별 로컬 뮤텍스로 같은 로그온 세션에서 트레이가 한 개만 실행되도록 했습니다.
7. **헤드리스 감지**: `Environment.UserInteractive`, 세션 0, Server Core, explorer 부재를 확인해 헤드리스에서는 조용히 종료합니다.
8. **기존 UI 유지**: 대시보드는 여전히 시스템 Edge/Chrome `--app=` 창으로만 열며 WebView2를 추가하지 않았습니다.
9. **보안 제약 유지**: 토큰은 파일 첫 줄만 사용하고 저장소·로그·명령줄·리포트에 원문을 남기지 않으며 IP 배포 규칙도 바꾸지 않았습니다.
10. **검증 계획**: 인자 파싱, 서비스 등록 문구, 인스톨러/런북 정합성, 전체 테스트와 릴리스 자산 해시를 확인합니다.

### 수정 사항

- `src/UpdateAgent.Tray`: 공용 트레이 앱 추가. `--mode=agent|labmanager`만 허용하고, 아이콘은 역할별 `.ico`를 사용하며 없으면 시스템 아이콘으로 대체합니다.
- `src/UpdateAgent.LabManager`: SCM에서 실행될 때만 `UseWindowsService()`를 적용하고, 일반 런처/예약 작업 경로는 유지합니다.
- 인스톨러: Agent는 기존 서비스를 유지하고 Tray 폴더·공용 시작 프로그램을 추가했습니다. LabManager는 `UpdateAgentLabManager` 서비스 등록/시작/삭제를 추가했습니다.
- `scripts/setup-labmanager-lab.ps1`: 구 로그온 예약 작업을 제거하고 `UpdateAgentLabManager` 서비스를 등록합니다.
- `scripts/publish.ps1`, `scripts/build-inno.ps1`, `scripts/build-msi.ps1`, WiX `Package.wxs`: 트레이 실행 파일과 아이콘을 게시·스테이징·패키징합니다.
- 서비스 계정(LocalSystem)이 사용자 프로필을 쓰지 않으므로 LabManager 데이터/로그/런타임 토큰 경로를
  `%PROGRAMDATA%\UpdateAgent\LabManager`로 명시하고 구 `%LOCALAPPDATA%` 데이터를 최초 1회 마이그레이션합니다.
- 버전: `0.1.48` → `0.1.49`로 단일 소스와 폴백을 모두 올렸습니다.

### 감사 자아성찰 10회 요약

1. **세션 격리**: 서비스는 Session 0, 트레이는 로그온 세션으로 분리되어 있고 트레이에는 서비스 제어 메뉴가 없습니다.
2. **자동 시작**: Inno `{commonstartup}`와 MSI HKLM Run이 모두 모든 사용자 로그온을 대상으로 합니다.
3. **중복 기동**: LabManager 인스톨러와 런북이 모두 구 예약 작업을 삭제하고 서비스만 자동 시작합니다.
4. **헤드리스**: 현재 세션의 explorer만 확인하도록 보강해 다른 세션의 explorer가 있어도 트레이가 뜨지 않습니다.
5. **뮤텍스 복구**: 비정상 종료로 남은 abandoned mutex를 새 트레이가 이어받도록 처리했습니다.
6. **데이터 경로**: 서비스가 SYSTEM 프로필을 쓰는 문제를 발견해 공유 ProgramData 경로와 1회 마이그레이션을 추가했습니다.
7. **서비스 복구**: LabManager 서비스에도 실패 시 재시작(`sc failure`, `failureflag`)을 설정했습니다.
8. **인코딩**: 두 `.iss`는 UTF-8 BOM, 샘플 INI는 무-BOM을 유지했습니다.
9. **토큰 위생**: 토큰 값은 로그·리포트·테스트에 남기지 않고 첫 줄만 읽는 기존 규칙을 유지했습니다.
10. **패키지**: Release 자산은 EXE 2개 + MSI 1개이며 CI가 이름/해시/한글 노트를 검증합니다.

### 검증

- 전체 테스트: 572/572 통과(실패 0, 건너뜀 0), `git diff --check` 오류 0.
- 로컬 패키징: Inno EXE 2개와 WiX MSI 1개 빌드 성공, WiX 경고 0개.
- 로컬 임시 해시(게시 CI에서 다시 생성되므로 최종 해시는 아래 릴리스 항목에 기록):
  - `UpdateAgent.Agent-Setup-0.1.49-x64.exe`: `25ce4822a208349aee061c639042d765364083e7aa1246813cf1236071781f04`
  - `UpdateAgent.LabManager-Setup-0.1.49-x64.exe`: `5286e79914800734cc3eec750036520494dbd3dc6e7a479af809a88215ec26af`
  - `UpdateAgent.Agent-0.1.49-x64.msi`: `147637e03cfb58563da286e04ba0d3cc84e4312d3f97f95d27f0f59efc5ffa29`
- CI: `46235245240` 성공(테스트·인스톨러·MSI·릴리스 생성 전체 통과).
- 게시 Release: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.49 (자산 3개: EXE 2개 + MSI 1개).
- 최종 SHA-256(GitHub 자산 digests 및 릴리스 노트 대조 완료):
  - `UpdateAgent.Agent-Setup-0.1.49-x64.exe`: `50a6d97f6c27ac0f72d003b17fd64d5eccb0dd64d4532692c2a0e49876fa9966`
  - `UpdateAgent.LabManager-Setup-0.1.49-x64.exe`: `7a22c2375044793e327a648a10d1b99bc28ecf99e4c30e6584693d92aeb7af6d`
  - `UpdateAgent.Agent-0.1.49-x64.msi`: `9efba5258157cb3c771227d39a66ff34bda5f810b80a00ab481d0b4e079dc7d7`
- 릴리스 노트 한글 정상(UTF-8 직접 디코드), 토큰 원문 없음.

### 게시 검증 자아성찰 10회 요약

1. **CI 결과**: `46235245240`이 테스트/인스톨러/MSI/릴리스 생성까지 성공했습니다.
2. **자산 수**: EXE 2개 + MSI 1개, 총 3개만 게시되었고 stale 자산은 없습니다.
3. **해시 대조**: GitHub 자산 digest와 릴리스 노트 SHA-256이 세 자산 모두 일치합니다.
4. **인코딩**: 노트 본문을 UTF-8로 직접 디코드해 한글 378자, `?` 0개, U+FFFD 0개를 확인했습니다.
5. **토큰 위생**: 노트 본문에 로컬 시크릿 원문이 없고, 추적 파일도 이전 스캔에서 0건이었습니다.
6. **태그 정합성**: `v0.1.49`는 코드 커밋 `d5eec63`을 가리키며 원격에도 동일하게 등록되었습니다.
7. **후속 문서 커밋**: 태그 이후 문서만 추가 커밋했으므로 설치 자산과 해시는 변경되지 않았습니다.
8. **인코딩 파일 규칙**: 두 `.iss`는 UTF-8 BOM, 샘플 INI는 무-BOM을 유지했습니다.
9. **회귀 테스트**: 최종 코드 기준 572/572 통과와 `git diff --check` clean을 재확인했습니다.
10. **남은 한계**: 실 PC 50대 동시 재부팅 E2E, 실제 교사 IP, 코드 서명은 현장 검증 항목으로 남겨 체크리스트에 명시했습니다.

---

## 2026-11-29 v0.1.48 릴리스 노트 한글 깨짐 복구

### 자아성찰 10회 요약

1. **증상 확인**: 사용자가 v0.1.48 Release의 한글 깨짐을 보고.
2. **원본 바이트 검사**: GitHub REST API 응답을 UTF-8로 직접 디코드해 `?` 157개, 한글 295개 확인.
3. **원인 추적**: 이전 수동 갱신에서 Windows PowerShell 5.1이 `gh` 표준출력을 OEM 코드페이지로 읽어 한글을 `?`로 치환.
4. **영역 구분**: 새로 넣은 줄만 정상이고 기존 줄이 깨져 있어 파이프라인 왕복이 원인임을 확인.
5. **복구 방법**: 워크플로 템플릿(`release.yml`)과 태그 범위 커밋 제목으로 노트 전체를 재생성.
6. **인코딩 처리**: `[Console]::OutputEncoding = UTF8` 설정 후 `.NET UTF8(no BOM)` 파일로 저장해 업로드.
7. **산출물 확인**: 자산 이름·크기·SHA-256은 GitHub API 값을 그대로 사용.
8. **재검증**: 재업로드 후 원본 바이트에서 `?` 0개, 대체 문자 0개, 한글 378개 확인.
9. **재발 방지**: `docs/RELEASE.md`에 수동 갱신 시 인코딩 주의 사항 추가.
10. **영향도**: 설치 자산과 해시는 변경하지 않았고 릴리스 노트만 복구했습니다.

### 수정 사항

- v0.1.48 릴리스 노트 전체를 정상 한글로 다시 게시했습니다(IP 주소·내장 토큰 안내 유지).
- `docs/RELEASE.md`: Windows PowerShell 5.1에서 `gh`/`git` 출력 왕복 시 인코딩 주의 사항 기록.
- `docs/WORKLOG.md`: 원인과 복구·검증 결과 기록.

### 검증

- 원격 릴리스 본문: 한글 378개, `?` 0개, U+FFFD 0개.
- 릴리스 자산 3개와 SHA-256은 변경 전과 동일합니다.

---

## 2026-11-29 다섯 번째 자아성찰·심층 감사 (docs 전체 정합성)

### 자아성찰 10회 요약

1. **문서 범위**: `docs/`의 10개 파일과 현재 HEAD(`ab02583`), 버전(`0.1.48`)을 확인.
2. **릴리스 사실 확인**: GitHub API로 자산 3개와 SHA-256, CI `46138061537` 성공 기록을 대조.
3. **토큰 상태 문서**: `NEXT-STAGE-FEATURES.md`가 감사 로그·변경 시각·회전 상태가 없다고 적었으나 이미 구현됨.
4. **배포 자동화 문서**: 사전 점검·리포트·`-Verify`가 없다고 적었으나 `deploy-agents.ps1`에 모두 있음.
5. **모니터링 문서**: stale 구분과 `없음`/`확인 불가` 표시가 없다고 적었으나 `LiveSnapshot`·`monitor.js`에 구현됨.
6. **재시도 문서**: 고정 주기 재시도라고 적었으나 지수 백오프·연속 실패·마지막 실패 시각이 구현됨.
7. **범위 외 목록**: 이미 완료된 토큰 회전 스케줄러와 대시보드 필터 공유가 여전히 '범위 외'에 남음.
8. **설치 안내**: `INSTALLER.md`가 DNS 별칭을 '가장 단순한' 방법으로 소개해 IP 우선 배포와 충돌.
9. **검증 명령**: `DEPLOYMENT.md`가 `labmanager` DNS를 가정해 IP만 쓰는 실습실에서 실패할 수 있음.
10. **영향도**: 설치 코드·버전·secrets는 변경하지 않았으므로 Release 자산 교체는 불필요.

### 수정 사항

- `docs/NEXT-STAGE-FEATURES.md`: v0.1.48 기준으로 '현재 상태' 4건을 갱신하고, 이미 적용된 두 기능을
  '후속 단계(이번 범위 외)'에서 제거했습니다.
- `docs/INSTALLER.md`: 무인 설치 예제를 IP 주소 INI + 내장 토큰 방식으로 정정했습니다.
- `docs/DEPLOYMENT.md`: 연결 확인 명령을 `<교사-PC-IP>`로 바꾸고 문제 해결 문구에 IP를 명시했습니다.
- DNS 별칭 자체는 `UpdateAgent.Agent.iss`의 폴백으로 남아 있어 '선택적 대안'으로 정확히 유지했습니다.

### 검증

- 전체 테스트 553/553 통과, `git diff --check` 오류 0.
- 설치 프로그램·서버 코드·버전·GitHub secrets는 변경되지 않았습니다.

---

## 2026-11-28 네 번째 자아성찰·심층 감사 (릴리스 노트 정합성)

### 자아성찰 10회 요약

1. **자동 노트 경로**: 태그 게시 시 `release.yml`이 릴리스 노트를 직접 생성한다는 점을 재확인.
2. **IP 배포 정합성**: 샘플 INI·README는 IP로 고쳤지만 생성 노트는 DNS 별칭을 예시로 남겨둠.
3. **토큰 안내**: 노트는 외부 토큰 파일을 필수처럼 설명해 내장 토큰 첫 설치 경로와 충돌.
4. **우선순위 규칙**: 외부 토큰 파일이 있으면 내장 토큰보다 우선한다는 문서 규칙과 노트 문구 비교.
5. **회귀 테스트**: 기존 워크플로 테스트는 노트의 주소·토큰 문구를 검사하지 않음.
6. **배포 스크립트**: `-LabManagerUrl`/`-DiscoverLabManager` 자동 생성을 노트에도 안내해야 함.
7. **산출물 영향**: 워크플로·테스트·문서만 수정하며 설치 exe/MSI와 버전은 그대로임.
8. **게시 상태**: 이미 게시된 v0.1.48 노트는 예전 문구가 남으므로 갱신 승인이 필요하면 별도 요청.
9. **보안 검사**: 토큰 값·명령줄 노출은 없고 주소/파일 경로만 노트에 기록됨.
10. **마무리**: 수정 후 전체 테스트와 `git diff --check`를 재실행해 회귀 없음을 확인.

### 수정 사항

- `.github/workflows/release.yml`: 릴리스 노트의 예시를 `http://<교사-PC-IP>:5080`으로 바꾸고,
  배포 스크립트 자동 생성과 내장 토큰 첫 설치 경로를 명시했습니다. 외부 토큰은 선택 사항으로 정리했습니다.
- `tests/UpdateAgent.Tests/Audit50Round3ScriptsTests.cs`: 노트가 IP 주소·자동 검색·내장 토큰 경로를
  포함하고 이전 DNS 예시를 포함하지 않는지 검사했습니다.
- 설치 프로그램·서버 코드·버전·GitHub secrets는 변경하지 않았으므로 Release 자산과 해시는 그대로입니다.

### 검증

- 전체 테스트 553/553 통과, `git diff --check` 오류 0.
- 2026-11-29 사용자 승인 후 게시된 v0.1.48 릴리스 노트도 동일한 IP·내장 토큰 안내로 갱신했습니다.
  설치 exe/MSI와 SHA-256 해시는 변경하지 않았습니다.

---

## 2026-11-28 세 번째 자아성찰·심층 감사 (기능 검증)

### 자아성찰 10회 요약

1. **검증 경로**: `-Verify`가 INI 해시뿐 아니라 실제 URL을 확인하는지 실패 케이스까지 점검.
2. **패키지 생성**: 임시 목 설치 파일과 재고 목록으로 `agent-install.ini`/보고서가 생성되는지 확인.
3. **정상 검증**: 생성 직후 `-Verify` 성공과 `Discovery: explicit` 출력을 확인.
4. **단순 위조**: INI의 IP만 바꾼 경우 해시 불일치로 중단되는지 확인.
5. **해시까지 위조**: 보고서 해시도 맞춘 경우 URL 불일치로 중단되는지 확인.
6. **토큰 파일**: `-UseEmbeddedToken` 패키지에 토큰 파일이 없고 검증도 이를 확인하는지 재확인.
7. **오류 메시지**: 두 실패가 각각 `config SHA-256 mismatch`, `config LabManagerUrl mismatch`로 구분되는지 확인.
8. **게시 영향**: 이번 라운드는 코드·산출물 변경 없이 확인만 수행.
9. **문서 정합성**: 확인 결과를 WORKLOG에 기록해 이후 회귀 판단 근거로 남김.
10. **마무리**: 남은 미검증 항목은 실제 50대 PC E2E뿐이며 문서 체크리스트로 유지.

### 결과

- 임시 패키지 생성 → `-Verify` 성공, 보고서 `DiscoveryMode=explicit`.
- INI IP 변경 → `config SHA-256 mismatch`로 종료(코드 1).
- 보고서 해시까지 변경 → `config LabManagerUrl mismatch`로 종료(코드 1).
- 새 코드 오류는 발견되지 않았습니다. 버전·Release 자산·토큰 값은 변경하지 않았습니다.

### 검증

- 전체 테스트 553/553 통과, `git diff --check` 오류 0.

---

## 2026-11-28 추가 자아성찰·심층 감사 (문서·샘플 정합성)

### 자아성찰 10회 요약

1. **인증 흐름**: `/api/agents`와 `/api/admin`이 헤더별 토큰을 고정 시간 비교로 검사하는지 재확인.
2. **토큰 내장**: `build-inno.ps1`의 첫 줄 정규화, 최소 길이, 관리자/에이전트 분리 검증 확인.
3. **CI 검증**: secrets 3개 주입, `containsSecrets` 일치 검사, 값 숨김 로그 확인.
4. **샘플 설정**: 배포 스크립트는 IP INI를 만드는데 복사용 샘플은 DNS 기본값으로 남아 있음.
5. **README 예제**: 루트 README도 DNS 주소를 예시로 보여 IP 방식과 충돌.
6. **문서 상호 참조**: `INSTALLER.md`·`PILOT.md`가 샘플 파일을 복사하라고 안내하므로 샘플 정정 필요.
7. **테스트 정합성**: 샘플 INI가 DNS 문자열을 기대해 샘플 수정 시 테스트도 함께 갱신해야 함.
8. **BOM/형식**: 샘플 INI는 무-BOM 유지, `.iss`는 BOM 유지 요구 사항 재확인.
9. **게시 영향도**: 이번 변경은 문서·샘플·테스트뿐이며 설치 산출물과 버전에는 영향 없음.
10. **마무리**: 릴리스 자산 해시는 그대로이고, 저장소의 안내만 실제 배포 방식과 일치시킴.

### 수정 사항

- `scripts/agent-install.sample.ini`: 예시 주소를 `http://<교사-PC-IP>:5080`으로 바꾸고
  `-LabManagerUrl`/`-DiscoverLabManager` 자동 생성 안내를 추가했습니다.
- `README.md`: 학생 배포 예제를 IP 주소로 갱신하고 배포 스크립트 자동 생성 경로를 명시했습니다.
- `tests/UpdateAgent.Tests/Audit50Round3ScriptsTests.cs`: 샘플 INI 기대값을 IP 형식으로 갱신했습니다.
- 설치 프로그램·서버 코드·버전·GitHub secrets는 변경하지 않았으므로 Release 자산 교체는 없습니다.

### 검증

- 전체 테스트 553/553 통과, 샘플 INI 무-BOM 유지, `git diff --check` 오류 0.
- 설치 산출물과 버전(`v0.1.48`)은 변경되지 않았으므로 Release 해시는 그대로입니다.

---

## 2026-11-28 v0.1.48 — 자아성찰·심층 감사와 오류 수정

### 자아성찰 10회 요약

1. **요구사항 정합성**: 고정 토큰 양쪽 내장, 첫 설치 자동 연결, IP 기반 INI, 자동 검색 구현 확인.
2. **토큰 보안**: CI 로그/저장소에 원문 0건 확인. 로컬 시크릿 파일에 상속된 AppContainer SID가 있어 ACL 강화.
3. **서브넷 연산**: `/24`·`/30`·`/16` 계산을 재검산. `0xFFFFFFFF` 리터럴이 PowerShell에서 `-1`로 해석되는
   치명적 결함 발견.
4. **fail-closed**: 후보 0개/중복, 명시 URL 우선, 검색 건너뛰기 상태값, URL 자격증명 차단 점검.
5. **설치 경로**: 첫 설치/재사용 업그레이드/교체 선택에서 IP INI와 내장 토큰 적용 경로 재확인.
6. **문서 정합성**: `DEPLOYMENT.md`는 갱신됐지만 `INSTALLER.md`·`PILOT.md`에 DNS 기본값 설명이 남아 있음.
7. **테스트 품질**: 기존 테스트는 문자열 상수 검사뿐이라 연산 오류를 잡지 못함 → 연산/검증 회귀 테스트 추가.
8. **버전·게시**: v0.1.47 자산과 노트 해시 일치 확인. 코드 수정분은 새 버전으로만 재게시 가능.
9. **회귀 호환성**: 명시 URL, `-SkipPreflight`, `-Verify`, DNS 별칭 사용 경로가 깨지지 않는지 확인.
10. **운영 관측**: `DiscoveryMode` 값과 INI URL을 `-Verify`에서 검증하고 문제 해결 문서를 보강.

### 발견한 오류와 수정

- **치명적**: `scripts/deploy-agents.ps1`의 `[uint64]0xFFFFFFFF`가 PowerShell에서 `Int32 -1`로 해석돼
  서브넷 계산이 항상 예외로 실패했습니다. `-DiscoverLabManager`가 실제로 동작하지 않았으므로
  `[uint64]4294967295`로 교체하고 `/24`·`/30`·`/16` 경계를 재검산했습니다.
- `DiscoverLabManager`와 명시 URL을 함께 쓰면 상태값이 `explicit (discovery skipped)`로 기록돼
  문서의 허용값(`explicit`/`discovered`/`default`)과 어긋났습니다. `explicit`으로 통일했습니다.
- `user:password@`가 포함된 URL이 INI에 그대로 기록될 수 있었습니다. URL 파싱 후 자격증명이 있으면
  설치 패키지 생성 전에 중단하도록 fail-closed를 추가했습니다.
- `-Verify`가 INI 해시만 확인하고 실제 `LabManagerUrl`이 보고서와 같은지 확인하지 않았습니다.
  INI의 URL과 `DiscoveryMode` 허용값 검증을 추가했습니다.
- 교사 PC 로컬 토큰 파일 두 개에 상속된 AppContainer SID가 FullControl을 갖고 있었습니다.
  상속을 제거하고 Administrators/SYSTEM/현재 계정만 남겼습니다.
- `docs/INSTALLER.md`, `docs/PILOT.md`에 DNS 기본값 중심 설명이 남아 있어 IP 방식·자동 검색·고정 토큰
  교체 권고를 반영했습니다. `docs/DEPLOYMENT.md`에 자동 검색 문제 해결 절차를 추가했습니다.

### 검증과 게시 결과

- 서브넷 재검산: `192.168.0.10/24` → `192.168.0.1`~`192.168.0.254`,
  `10.0.0.5/30` → `10.0.0.6`, `172.16.5.9/16` → `172.16.0.1`~`172.16.255.254`.
  `Get-SubnetScanAddresses`를 목 IP로 실제 실행해 253개 주소와 자기 IP 제외를 확인했습니다.
- 커밋 `50ab7cf`, 태그 `v0.1.48`, CI 실행 `46138061537`(`success`, 4분 28초),
  Release <https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.48>
- CI 로그에 첫 설치용 에이전트 토큰·LabManager 토큰 파일 내장(값 숨김)이 기록됐습니다.
  토큰 값은 변경하지 않았고 CI 로그·저장소에서 원문 검색 결과 0건입니다.
- 전체 테스트 553/553 통과, 빌드 경고 0/오류 0, PowerShell 파서 오류 0, 비밀 스캔 통과,
  `git diff --check` 오류 0, `.iss` BOM 유지.
- Release 자산 3개(인스톨러 EXE 2개 + MSI 1개)와 SHA-256:
  - `UpdateAgent.Agent-Setup-0.1.48-x64.exe`: `59349e9e88fe39c459dc93aba8261f11de2b19f70db278543685c1e251797482`
  - `UpdateAgent.LabManager-Setup-0.1.48-x64.exe`: `1aa360d6697b0670e0bfeca560510dc8bd5149e7f9ceb561bafe4a8ded017cd3`
  - `UpdateAgent.Agent-0.1.48-x64.msi`: `c4cea5d8e121ee1166301dad96b1a7b35ce211443e2bbea9949ccddbf717d952`

---

## 2026-11-28 v0.1.47 — 지정 토큰 내장 + IP 기반 배포

### 요청과 결정

사용자가 지정한 에이전트 토큰을 Agent/LabManager 설치 프로그램에 동일하게 내장하고,
관리자 토큰은 별도 값으로 내장하도록 GitHub Secrets를 갱신했습니다. 토큰 원문은 저장소·로그·
리포트·명령줄에 기록하지 않았고, 교사 PC의 로컬 시크릿 파일 첫 줄만 사용했습니다.
연결 방식은 DNS 기본값(`labmanager`)에서 **IP 방식**으로 전환했습니다.

- Agent 첫 설치: 외부 INI/명령줄이 없으면 배포 스크립트가 만든 `agent-install.ini`의
  `http://<교사-PC-IP>:5080`을 읽어 설치 직후 에이전트가 체크인합니다.
- 대시보드 로그인: 관리자 토큰(내장 파일 1행)을 입력합니다. 에이전트 토큰(2행)과 다릅니다.
- 기존 설치의 재사용/무인 업그레이드는 내장 토큰을 적용하지 않습니다. 새 토큰을 쓰려면
  **기존 토큰을 삭제하고 새 토큰 기록**을 선택하거나 `/LabManagerTokenFile`을 지정합니다.

### IP 자동 검색

`scripts/deploy-agents.ps1`에 `-DiscoverLabManager`를 추가했습니다.

- `-LabManagerUrl`을 명시하면 항상 우선하고 검색을 건너뜁니다.
- 명시값이 없으면 로컬 IPv4 서브넷(/16-/30, 최대 4094개/인터페이스)의 TCP 5080을 32개 단위로 병렬
  탐색하고, `GET /api/health`의 `status=ok`, `product=UpdateAgent`, 버전 존재 여부로 교사 PC를 확인합니다.
- 후보가 정확히 1개면 `http://<IP>:5080`을 기본 `agent-install.ini`에 기록하고, 0개 또는 2개 이상이면
  fail-closed로 중단하며 `-LabManagerUrl` 수동 지정을 요구합니다.
- `deployment-report.json`의 `DiscoveryMode`(`explicit`/`discovered`/`default`)에 주소 출처를 기록합니다.
- 검색된 주소는 INI에만 들어가며 Release 자산은 기존 EXE 2개 + MSI 1개로 유지합니다.

### 검증과 게시 결과

- 커밋 `ddf0470`, 태그 `v0.1.47`, CI 실행 `46128702177`(`success`, 3분 57초),
  Release <https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.47>
- CI 로그에 첫 설치용 에이전트 토큰·LabManager 토큰 파일 내장(값 숨김)이 기록됐고,
  두 에이전트 토큰 동일성과 관리자/에이전트 토큰 별개성 검증을 통과했습니다.
- 토큰 원문은 CI 로그와 저장소 소스 파일 모두에서 검색 결과 0건입니다.
- 전체 테스트 550/550 통과, 빌드 경고 0/오류 0, PowerShell 파서 오류 0, `git diff --check` 오류 0.
- Release 자산 3개(인스톨러 EXE 2개 + MSI 1개)와 SHA-256:
  - `UpdateAgent.Agent-Setup-0.1.47-x64.exe`: `006364cddc9c9563017aa5a713872ff9e5dc1ff27347cf3e1e483310c99299b8`
  - `UpdateAgent.LabManager-Setup-0.1.47-x64.exe`: `d8ef23dea144385930a806b9031015717a611e1a526ef7d11487abea590dc769`
  - `UpdateAgent.Agent-0.1.47-x64.msi`: `c5cf9785c6b79487c4eee86b71a988214f9907ce1ed31d39eace45397eae1320`

### 실 PC 확인 사항

- 교사 PC: TCP 5080 Domain/Private 인바운드 허용, LabManager 서비스 자동 시작, 대시보드 로그인은
  관리자 토큰(내장 파일 1행) 사용.
- 학생 PC: 같은 서브넷에서 `-DiscoverLabManager`로 검색하거나 `-LabManagerUrl`로 IP 명시.
  첫 설치 후 `agent.json`의 `LabManagerUrl`이 `http://<교사-PC-IP>:5080`인지 확인.
- 실제 50대 동시 설치·재부팅 E2E는 이 환경에서 수행하지 못했습니다.

---

## 2026-11-28 v0.1.46 — 관리자 토큰 안내 정정

### 증상과 원인

대시보드에서 `관리자 토큰이 올바르지 않습니다.`가 표시되고 토큰 창에
`sample-*-replace-before-pilot` 안내가 보여 실제 토큰이 내장되지 않았다고 판단됐습니다.
확인 결과 v0.1.45 설치 프로그램에는 시크릿의 **첫 줄만** 읽어 실제 관리자/에이전트 토큰이
내장됐고(CI 로그에 "값 숨김 내장" 기록), 서버는 샘플 토큰이면 시작 단계에서 거부합니다.
문제가 된 문구는 대시보드의 **고정 안내 문구**였습니다. 관리자 토큰은 내장 파일의 1행,
에이전트 토큰은 2행이며 서로 다른 값이어야 합니다.

### 조치

- `src/UpdateAgent.LabManager/wwwroot/index.html`: 샘플 토큰 언급을 제거하고 실제 토큰 위치
  (`C:\Program Files\UpdateAgent\LabManager\appsettings.json`의 `LabManager:AdminToken`)를
  안내하는 문구로 교체했습니다. 대시보드 소스나 저장소에 토큰 원문은 넣지 않았습니다.
- `docs/INSTALLER.md`: 관리자 토큰(1행)/에이전트 토큰(2행) 구분, 재사용 업데이트는 내장 토큰을
  적용하지 않는다는 점과 새 내장 토큰을 쓰는 방법(교체 선택 또는 `/LabManagerTokenFile`)을
  문제 해결 항목으로 추가했습니다.
- 버전 단일 소스와 Inno/MSI 폴백 버전, 문서 예제와 버전 검증 테스트를 `0.1.46`으로 올렸습니다.
- 기존 토큰 값과 GitHub secrets는 변경하지 않았습니다. 토큰 원문은 저장소·로그·리포트·명령줄에
  기록하지 않았습니다.

### 검증과 게시 결과

- 커밋 `aa5954d`, 태그 `v0.1.46`, CI 실행 `46123432928`(`success`, 5분 34초),
  Release <https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.46>
- CI 로그에 첫 설치용 에이전트 토큰·LabManager 토큰 파일 내장(값 숨김)이 기록됐습니다.
  두 에이전트 토큰의 동일성과 관리자/에이전트 토큰의 별개성 검증도 통과했습니다.
- 전체 테스트 546/546 통과, `git diff --check` 공백 오류 0.
- Release 자산 3개(인스톨러 EXE 2개 + MSI 1개)와 SHA-256:
  - `UpdateAgent.Agent-Setup-0.1.46-x64.exe`: `7a9c781ef7f1096ef21e8f062fcc0da80827f24df1a091a1e8df36d4e3a3572e`
  - `UpdateAgent.LabManager-Setup-0.1.46-x64.exe`: `26dc4d7408f87661e1979939e722bec4fede7f685d76f13fdfc205e6754698f9`
  - `UpdateAgent.Agent-0.1.46-x64.msi`: `a52e3965fbc7bca13d169963effcad180f5618f0e4bf1e63273e2284565cb1ed`

---

## 2026-11-28 게시 완료 v0.1.45

`docs/IMPROVEMENT-ROADMAP.md`의 개선 1~10을 정해진 순서대로 모두 완료했고,
각 개선마다 자아성찰 10회를 마쳤습니다. 게시 전 최종 검증을 통과한 뒤
**사용자 명시 승인을 받아 커밋·태그·푸시·Release·게시를 완료했습니다.**

- 게시 결과: 커밋 `53a9d88`, 태그 `v0.1.45`, 최초 CI `46118328743`(`success`),
  공유 토큰 내장 재빌드 CI `46120663675`(`success`, 5분 47초),
  Release <https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.45>
- 공유 에이전트 토큰을 새로 생성해 `UPDATEAGENT_AGENT_TOKEN`과
  `UPDATEAGENT_LABMANAGER_AGENT_TOKEN`에 같은 값으로 등록하고, 관리자 토큰은 별도 값으로
  `UPDATEAGENT_LABMANAGER_ADMIN_TOKEN`에 등록했습니다. 두 설치 프로그램의 첫 설치용 토큰으로
  내장되었으며, 값은 저장소·로그·리포트·명령줄에 기록하지 않았습니다. 교사 PC 설정 파일은
  `%LOCALAPPDATA%\UpdateAgent\secrets`에만 보관합니다.
- Release 자산 3개(인스톨러 EXE 2개 + MSI 1개)와 SHA-256(재빌드 후 최종값):
  - `UpdateAgent.Agent-Setup-0.1.45-x64.exe`: `cbcca6660daf596148c6e007547348a2f826d17b35ebc8d7243b662f91cf951b`
  - `UpdateAgent.LabManager-Setup-0.1.45-x64.exe`: `c44f140f0c2612f3a164dba8e3f254f319e73e068cc35309dd8cdf4c0b132a32`
  - `UpdateAgent.Agent-0.1.45-x64.msi`: `787227aab6cfcc068c57a1a25fca4c397346c0248cb163a3f5b9d9cffe20cce2`
- 개선 1~10 누적 신규 회귀 테스트: 411 → 425 → 451 → 464 → 475 → 493 → 514 → 523 → 532 → 546
- 버전 단일 소스(`Directory.Build.props`)와 Inno/MSI 폴백 버전, 문서 예제를 `0.1.45`로 갱신했습니다.
- 이미 게시된 `v0.1.44`(커밋 `c88b65f`, 태그, Release, 산출물 SHA-256)는 변경하지 않았습니다.
- 최종 검증: 빌드 경고 0/오류 0, 전체 테스트 546/546(실패 0, 건너뜀 0),
  PowerShell 파서 21개 파일 오류 0, JS `node --check` 2개 통과, YAML 파싱 통과,
  `.iss` 2개 BOM 유지, 샘플 INI 무-BOM 유지, 변경 59개 파일 예상 외 BOM 0,
  `git diff --check` 공백 오류 0(기존 LF→CRLF 안내만 존재).
- 미해결 블로커: 실 PC 50대 동시 재부팅 검증, 실제 코드 서명 인증서/signtool,
  실제 교사 PC 설치 재현은 수행하지 못했습니다(각 개선 문서에 명시). 게시된 빌드에는
  코드 서명이 적용되지 않았으므로 SmartScreen 경고가 나타날 수 있습니다.

---

## 2026-11-28 개선 10 — 내장 첫 설치 토큰 경로 재검토

### 범위

`docs/IMPROVEMENT-ROADMAP.md`의 개선 10(내장 첫 설치 토큰 경로 재검토)만 재검토했습니다.
이미 올바르게 동작하던 결정 매트릭스(첫 설치/재사용/교체, 명시적 외부 토큰 파일 우선)는
유지하고, 검증 과정에서 확인된 불일치만 보강했습니다. 토큰 원문은 GitHub secret과
교사 PC 설정 파일에만 두며, 로그·리포트·명령줄·저장소·테스트 소스에 기록하지 않았습니다.
방화벽 규칙, 기능 업데이트 비활성화, Server Core 오버레이, 토큰 파일 ACL, 릴리스 자산
3개(인스톨러 EXE 2개 + MSI 1개), 게시 버전 v0.1.44는 변경하지 않았습니다.
본 개선 단계에서는 커밋·태그·푸시·Release·게시와 버전 상승을 하지 않았고,
이후 릴리스 후보 준비에서 `0.1.45`로 상승했으며 게시는 승인 대기 중입니다.

### 변경 사항

- `scripts/build-inno.ps1`: `Get-FirstLine`이 서버의 `TokenGuard.Normalize`와 같은 순서로
  앞 공백과 BOM을 제거하고, 8자 미만 토큰과 관리자/에이전트 동일 값을 빌드 전에 거부합니다.
- `.github/workflows/release.yml`: 게시 전 검증이 시크릿 **전체 값**이 아니라 내장되는
  **첫 줄**을 비교하도록 수정하고, LabManager 관리자/에이전트 동일 값도 거부합니다.
- 두 Inno 스크립트: 내장/명시적 외부 토큰 모두 `TokenGuard.MinimumLength`(8자)를
  적용합니다. 기존 재사용 경로는 내장 토큰을 읽지 않는 동작을 유지합니다.
- 문서: `docs/INSTALLER.md`, `docs/RELEASE.md`에 첫 줄·BOM·최소 길이·역할 분리 검증을
  반영했습니다. 회귀 테스트 `Improvement10EmbeddedTokenTests.cs`를 추가했습니다.

### 10회 자아성찰

| 회차 | 발견 | 조치 | 검증 명령/결과 |
|---|---|---|---|
| 1 | 요구사항과 범위 재확인. 개선 9 산출물과 게시 자산은 그대로 두어야 함. | 내장 토큰 경로 외 파일은 수정하지 않고, 미수정 영역은 테스트로만 고정. | `git status --short`, `git diff --stat`: 개선 10 관련 파일만 추가 수정, v0.1.44 태그/자산 무변경 확인 |
| 2 | 결정 매트릭스가 문서에는 10행으로 완비되어 있음. 외부 토큰 우선, 재사용 무시, 교체 선택만 내장 사용은 이미 올바름. | 동작을 바꾸지 않고 `docs/INSTALLER.md`의 10행을 회귀 테스트로 고정. | `dotnet test --filter DecisionMatrix_IsDocumentedForBothProducts`: 통과 |
| 3 | `build-inno.ps1`의 `Get-FirstLine`이 앞의 BOM을 제거하지 않아 `change-me-*`가 헤더를 통과할 수 있고, 8자 미만 토큰도 서버·배포 스크립트와 달리 허용됨. | `Trim().TrimStart([char]0xFEFF).Trim()` 적용 및 `$minimumTokenLength = 8` 검사 추가. | `powershell.exe -File` 임시 프로브: BOM+플레이스홀더/짧은 토큰 거부, 첫 줄만 검증 확인; `BuildScript_UsesFirstLineOnlyWithBomNormalization`, `BuildScript_RejectsTokensShorterThanTheServerMinimum` 통과 |
| 4 | 빌드는 에이전트 토큰 일치와 LabManager 쌍 설정만 검사하고, 관리자=에이전트인 경우는 인스톨러/서버까지 갔다가 거부됨. `containsSecrets`는 내장 파일 존재로 정확히 기록됨. | 빌드 단계에서 `-ceq`로 역할 분리 검사 추가, `containsSecrets` 동작은 유지하고 테스트로 고정. | `BuildScript_ChecksCrossInstallerConsistencyAndRoleSeparation`, `BuildScript_WritesConstantFileSetAndReportsContainsSecrets` 통과 |
| 5 | `agent.json`이 임시 파일+ACL 후 원자적 교체를 사용하고, `-KeepStaging` 없는 실패/성공 경로 모두 스테이징을 삭제함. 토큰 파일은 정리 후 주입됨. | 정리 순서를 바꾸지 않고 trap/최종 삭제를 테스트로 고정. | `BuildScript_RemovesStagingOnFailureAndSuccess`, `AgentInstaller_UsesEmbeddedTokenOnlyOnFirstInstallOrExplicitReplacement` 통과 |
| 6 | 토큰 값은 `value hidden` 로그만 남기고, 배포 리포트는 해시만 기록함. 테스트 소스에 실제 토큰 리터럴이 없어야 함. | 로그/리포트/테스트 소스에 토큰 원문이 없는지 정적 검사 추가. | `TokenValuesAreNeverLoggedWrittenToReportsOrStoredInTheRepo`, `TestSource_DoesNotContainPlaintextTokenValues` 통과 |
| 7 | CI가 시크릿 **전체 값**을 비교해 첫 줄만 다른 정상 조합을 오탐할 수 있고, 문서가 주장한 관리자/에이전트 차이 검증이 없음. | 워크플로도 `Get-SecretFirstLine`으로 정규화해 비교하고 역할 분리·`containsSecrets` 기대값을 동일하게 검사. 자산 3개 제한은 유지. | `ReleaseWorkflow_ValidatesTheSameFirstLineAsTheBuild`, `ReleaseWorkflow_StillPublishesExactlyThreeAssets` 통과; YAML 파싱 및 BOM 검사 통과 |
| 8 | 한국어 문서/UI와 영어 PowerShell 메시지가 섞이지 않음. `RELEASE.md`의 워크플로 검증 주장이 실제와 달랐음. | 문구를 실제 동작에 맞추고 새 빌드 오류 메시지는 영어로 유지. | `Docs_DescribeEmbeddedTokenFailClosedRules` 통과; 신규 PowerShell 메시지 영어, 인스톨러 메시지 한국어 확인 |
| 9 | 기존 감사 테스트는 내장 토큰 신규 보강 사항을 검증하지 않음. | `Improvement10EmbeddedTokenTests.cs` 14개 테스트 추가. | `dotnet test -c Release --no-build --filter FullyQualifiedName~Improvement10EmbeddedTokenTests`: 통과 14, 실패 0, 건너뜀 0 |
| 10 | 최종 회귀: 빌드 경고/오류, 전체 테스트, 파서, JS/YAML/BOM, 공백 차이, 자산 목록 확인. | 문제 없으면 변경을 유지하고 커밋/게시하지 않음. | `dotnet build UpdateAgent.sln -c Release`(경고 0/오류 0), `dotnet test`(전체 통과), YAML/JS 파서·BOM·`git diff --check` 통과, 자산 3개 유지 확인 |

### 검증 결과

- scoped 테스트: `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build --filter FullyQualifiedName~Improvement10EmbeddedTokenTests` → 통과 14/실패 0/건너뜀 0.
- 전체 테스트: `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build` → 통과 546/실패 0/건너뜀 0.
- 빌드: `dotnet build UpdateAgent.sln -c Release` → 경고 0/오류 0.
- 정적 검사: YAML/JS 파서, UTF-8 BOM(두 Inno 스크립트), `git diff --check`, 릴리스 자산 3개 목록 모두 통과.

---

## 2026-11-28 개선 9 — `desktop/tauri` 실험 스캐폴드 정리

### 범위

`docs/IMPROVEMENT-ROADMAP.md`의 개선 9만 구현했습니다. LabManager/에이전트와 연결되지
않고 빌드·릴리스·인스톨러에도 포함되지 않았던 Tauri 2 실험 스캐폴드를 저장소에서
제거했습니다. 내장 WebView2 런타임과 Node/Rust 도구를 요구하므로 프로젝트의
"WebView2 미사용, 교사 콘솔은 시스템 Edge/Chrome `--app=` 창" 결정과 맞지 않았습니다.
교사 콘솔 실행 경로, 토큰 취급, 인스톨러 출력, 릴리스 자산(EXE 2개 + MSI 1개)은
그대로입니다. 커밋·태그·푸시·Release·게시와 버전 상승은 하지 않았습니다.

### 변경 사항

- 추적 소스 17개 삭제: `desktop/tauri`의 `.gitignore`, `README.md`, `index.html`,
  `package.json`, `package-lock.json`, `vite.config.js`, `src/main.js`, `src/styles.css`,
  `src-tauri/`의 `.gitignore`, `Cargo.lock`, `Cargo.toml`, `build.rs`, `tauri.conf.json`,
  `capabilities/default.json`, `icons/icon.ico`, `src/lib.rs`, `src/main.rs`.
- `.gitignore`: 섹션 10의 재포함 패턴(`!desktop/`, `!desktop/tauri/**`)을 제거하고
  `desktop/tauri/` 전체를 명시적으로 무시하도록 변경했습니다. 다른 허용 목록과
  마지막 안전망은 유지했습니다.
- `README.md`: 스캐폴드를 경로 표에 올리지 않고, 제거 사유·추가 릴리스 자산 없음·
  시스템 Edge/Chrome `--app=` 유지 안내를 추가했습니다.
- `docs/DEPLOYMENT.md`: 0장 토폴로지에 같은 제거/실행 경로 안내를 추가했습니다.
- `docs/WORKLOG.md`: 2026-11-17 스캐폴드 추가 이력에 "과거 이력이며 현재 실행 절차가
  아님"을 명시하고, 개선 9 섹션을 개선 8 위에 추가했습니다.
- `tests/UpdateAgent.Tests/Improvement09TauriCleanupTests.cs` (신규): 추적 소스 부재,
  `.gitignore` 무시/허용 목록, 내장 웹뷰 의존성 부재, 릴리스 자산 3개 유지,
  stale 빌드 지시 제거, 한국어 정합성, 비밀값 배제 회귀 9개를 추가했습니다.

### 자아성찰 10회

요구사항 정합성 → 추적 파일 목록·제거 완전성 → `.gitignore` 허용 목록 안전성 →
출시 소스·빌드·릴리스 워크플로 비변경 → 내장 웹뷰 의존성·API 부재 →
문서 정확성·stale 지시 제거 → 로컬 무시 산출물 보존 → 한국어 문서 일관성 →
회귀 범위 → 최종 검증 순서로 10회를 수행했습니다. 아래 발견/조치는 실제로
재현·수정한 내용만 적었습니다.

| 회차 | 점검 차원 | 발견 | 조치 | 검증 명령/결과 |
|---:|---|---|---|---|
| 1 | 요구사항 정합성 | 결함 없음 | 스캐폴드 소스만 제거하고 출시 코드·토큰·자산·버전·로드맵은 건드리지 않음 | `git status --short`, `git diff --cached --name-only`: 스테이징 변경은 17개 삭제뿐, 로드맵은 상위 미추적 상태 유지 |
| 2 | 추적 파일 목록·제거 완전성 | 결함 없음 | `git ls-files` 기준 17개를 명시적으로 `git rm` | `git ls-files desktop/tauri`: 출력 없음; `git status --short desktop/tauri`: `D` 17개뿐 |
| 3 | .gitignore 허용 목록 안전성 | 결함 없음 | 재포함 22개 패턴 제거 후 단일 무시 규칙 배치, 마지막 안전망 유지 | `git check-ignore -v`: 소스/산출물 6경로 모두 `.gitignore:107:desktop/tauri/`; 기존 허용 대상 8개는 `TRACKABLE` |
| 4 | 출시 소스·빌드·릴리스 워크플로 비변경 | 결함 없음(상위 개선 1~8분만 존재) | 이번 항목에서는 `src`, `installer`, `scripts`, 워크플로를 수정하지 않음 | `git diff --cached --name-only`: 17개 삭제만; `git diff --name-only -- src installer scripts .github/workflows`: 기존 상위 개선 파일만 표시 |
| 5 | 내장 웹뷰 의존성·API 부재 | 결함 없음 | 새 NuGet/npm 패키지나 WebView2 API를 추가하지 않음 | PowerShell `Select-String`: 143개 출시 파일에서 `@tauri-apps`, `tauri::`, `Microsoft.Web.WebView2`, `CoreWebView2` 등 0건 |
| 6 | 문서 정확성·stale 지시 제거 | 결함 없음 | 활성 문서의 Tauri 빌드·실행 명령 제거, 과거 이력은 제거 사실로 표시 | 문서 6개 `Select-String`: 활성 빌드 지시 0건, 과거 이력에 "현재 빌드·실행 절차가 아닙니다" 확인 |
| 7 | 로컬 무시 산출물 보존 | 결함 없음 | `node_modules`, `dist`, `target`, `gen`은 디스크에 그대로 두고 Git 무시만 적용 | 삭제 전/후 파일 수 3258, SHA-256 `4B6BECC5…E42A8` 동일(316 + 3 + 2935 + 4) |
| 8 | 한국어 문서 일관성 | DEPLOYMENT에 영어 단어가 섞인 문장, WORKLOG에 두 가지 비한국어/오기 문자열을 입력함 | `학생 → 학생 통신 없음.`, `현재 빌드·실행 절차… 실제 절차는`, `제거/실행 경로 안내`로 수정하고 회귀 테스트 강화 | `KoreanDocs_RemainConsistentAfterCleanup` 통과, 오기 문자열 검사 0건 |
| 9 | 회귀 범위 | 개선 9 구간 누락으로 2개 실패(7/9), 이어 WORKLOG 표에 금지 문자열을 그대로 적어 2개 재실패 | 개선 9 섹션을 개선 8 위에 추가하고, 표에는 금지 명령·오기 문자열을 설명형으로만 기재 | 수정 후 scoped `Improvement09TauriCleanupTests`: 9/9 통과 |
| 10 | 최종 검증 | 결함 없음 | 빌드·전체 테스트·PowerShell AST·JS/YAML/BOM·`git diff --check`·`git ls-files` 재실행 | 빌드 경고 0/오류 0, 전체 532/532, 파서/구문/공백 오류 0, `git ls-files desktop/tauri` 출력 없음 |

### 검증 메모

- `dotnet build UpdateAgent.sln -c Release --no-restore`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Improvement09TauriCleanupTests"`: 통과 9, 실패 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: 통과 532, 실패 0.
- `git ls-files desktop/tauri`: 출력 없음. `git status --short desktop/tauri`: 삭제 17개뿐.
- `git check-ignore -v`: 스캐폴드 소스/빌드 산출물 6경로가 모두 신규 무시 규칙에 매칭.
- PowerShell AST 파서, `node --check`, YAML 파싱, UTF-8 BOM, `git diff --check`: 이상 없음.
- 로컬 실험 산출물 3258개 파일의 수와 manifest SHA-256이 삭제 전후 동일합니다.

---

## 2026-11-28 개선 8 — 설치 패키지 경량화 (Framework-dependent 옵션)

### 범위

`docs/IMPROVEMENT-ROADMAP.md`의 개선 8만 구현했습니다. 기본 게시/설치 파일은
self-contained(`win-x64`)로 유지하고, 프레임워크 종속(경량) 패키지는
`-FrameworkDependent`로 명시적으로 선택할 때만 만듭니다. 대상 PC의 Microsoft
.NET Desktop Runtime(win-x64) 전제를 명시하고, 레이아웃이 불명확하거나 요청과
다르면 fail-closed로 중단합니다. 토큰·URL·설정 파일 규칙과 방화벽 규칙은
바꾸지 않았습니다. 커밋·태그·푸시·Release·게시와 버전 상승은 하지 않았습니다.

### 변경 사항

- `scripts/package-layout.ps1` (신규): `*.runtimeconfig.json`의
  `includedFrameworks`/`framework` 구분, 자체 포함 런타임 파일 5종, 어셈블리 수
  임계값(80)으로 레이아웃을 판별하고 불명확하면 `unknown`을 반환합니다.
- `scripts/publish.ps1`: 기존 `-FrameworkDependent` 옵트인에 게시 후 레이아웃
  검증과 실측 크기/모드 출력을 추가하고, 후속 빌드·배포 스위치를 안내합니다.
- `scripts/build-inno.ps1`: `-FrameworkDependent`를 추가해 게시 위임 시 스위치를
  전달하고, 게시물·스테이징의 런타임 파일을 검증하며 `build-info.json`에 실제
  모드/전제를 기록합니다.
- `scripts/build-msi.ps1`: 동일한 옵트인과 게시물/스테이징 검증을 추가하고
  `build-info.json`의 `selfContained` 하드코딩을 제거했습니다.
- `scripts/deploy-agents.ps1`: `-FrameworkDependent`를 추가해 설치 파일의
  `build-info.json` 모드를 확인하고, 불일치 시 중단하며 report/README에
  런타임 전제(확인 불가 포함)를 기록합니다. 토큰은 여전히 파일 첫 줄만 사용합니다.
- `docs/INSTALLER.md`, `docs/MSI.md`, `docs/PILOT.md`, `docs/DEPLOYMENT.md`:
  한국어 옵트인 절차, 사전 조건, 확인 방법과 제한을 추가했습니다.
- `tests/UpdateAgent.Tests/Improvement08PackageSlimmingTests.cs` (신규):
  기본 self-contained 유지, 스위치 배선, 임계값/레이아웃 판별, fail-closed 문구,
  비밀값 배제, BOM 규칙, 문서/테이블 정합성 회귀 테스트.

### 자아성찰 10회

요구사항 정합성 → 하위 호환성 → 프레임워크 종속 레이아웃 감지 정확성 →
fail-closed 불일치/런타임 전제 정직성 → 크기 보고의 실측성 →
패키지/로그의 토큰·설정 배제 → BOM/인코딩/문서 정합성 →
한국어 문서/영문 도움말 정합성 → 회귀 범위 → 최종 검증 순서로 10회를 수행했습니다.

| 회차 | 점검 차원 | 발견 | 조치 | 검증 명령/결과 |
|---:|---|---|---|---|
| 1 | 요구사항 정합성 | 결함 없음(옵트인·기본 self-contained·런타임 전제·문서·테스트 범위 충족) | 스위치는 네 스크립트에만 추가하고 버전/로드맵/태그는 변경하지 않음 | 신규 테스트 9개가 범위를 검증 |
| 2 | 하위 호환성 | `build-info.json` 필드 정렬 중 기존 서명 테스트가 기대하는 `signed` 간격이 깨짐 | 원래 간격으로 복원하고 신규 테스트에 문자열 고정 | `DefaultBuildRemainsSelfContained` 통과, 기존 서명 테스트와 신규 Assertion 통과 |
| 3 | 프레임워크 종속 레이아웃 감지 정확성 | self-contained `runtimeconfig.json`도 `includedFrameworks`를 가지므로 runtimeconfig만 보면 오판 가능 | `includedFrameworks` 대신 `framework` 참조 여부 + 런타임 파일 5종 + 어셈블리 수(79/80 경계)를 함께 판별 | `LayoutDetection_UsesRuntimeConfigMarkersAndThresholds` 통과, 기존 publish 5개 폴더 모두 `self-contained`로 판별 |
| 4 | fail-closed 불일치/런타임 전제 정직성 | PowerShell에서 문자열 연결 뒤 `-f`가 마지막 문자열에만 적용되어 오류에 `{0}`이 남음. `-Verify`도 모드를 영문 `unknown`으로 표시 | `$message = (...) -f ...` 후 `throw $message`로 변경, `unknown`은 `확인 불가`로 표시, 배포 시 모드 불명확/opt-in 불일치 중단 | `MismatchAndUnknown_FailClosedWithRuntimeGuidance` 통과, 시뮬레이션에서 치환된 오류와 fail-closed 확인 |
| 5 | 크기 보고의 실측성 | 결함 없음 | 새 문서/도움말에 추정 MB를 넣지 않고 기존 실측 `Length` 합계와 `build-info.json`만 안내 | `SizeReporting_UsesMeasuredValues_NotFabricatedNumbers` 통과 |
| 6 | 패키지/로그의 토큰·설정 배제 | 결함 없음 | 리포트에는 해시/모드/안전한 주소만 기록, 첫 줄 토큰 파일 규칙과 내장 토큰 검증 유지 | `NoTokensOrSecrets_InNewHelpStagingAndReports` 통과 |
| 7 | BOM/인코딩/문서 정합성 | BOM 없는 `deploy-agents.ps1`에 한국어 문자열을 넣어 Windows PowerShell 5.1이 파싱/실행에 실패 | 해당 스크립트를 UTF-8 BOM으로 저장하고 회귀 테스트 추가. `.iss` BOM과 샘플 INI 무-BOM은 유지 | `IssBomAndSampleIniNoBom_RulesArePreserved` 통과, AST 파서/실제 스크립트 실행 확인 |
| 8 | 한국어 문서/영문 도움말 정합성 | `deploy-agents.ps1` 영문 도움말에 한국어 `확인 불가`를 넣어 기존 영문 도움말 테스트가 실패 | 도움말은 영문으로 복원하고 한국어 출력은 README/리포트에 유지, 신규 테스트가 도움말 비한글을 검증 | `FrameworkDependentSwitch_IsWiredThroughAllScripts`와 `Docs_StatePrerequisiteOptInFlowAndLimits` 통과 |
| 9 | 회귀 범위 | 신규 테스트가 xUnit 3인자 `DoesNotMatch` 오버로드로 컴파일 실패 | `Assert.False(Regex.IsMatch(...), 메시지)`로 교체하고 전체 테스트를 재실행 | 빌드 성공, 신규 테스트 통과 확인 |
| 10 | 최종 검증 | 결함 없음 | 빌드·전체 테스트·PowerShell AST·JS/YAML/BOM·`git diff --check` 재실행 | 빌드 성공(경고 0/오류 0), 전체 523/523, 구문·공백 오류 0 |

### 검증 메모

- `dotnet build UpdateAgent.sln -c Release --no-restore`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Improvement08PackageSlimmingTests"`: 통과 9, 실패 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: 통과 523, 실패 0.
- `package-layout.ps1` 판별 확인: 기존 publish 5개 폴더 모두 `self-contained`로 판별,
  `framework`/`runtimeconfig` 시뮬레이션 폴더는 `framework-dependent`, 불완전한
  레이아웃은 `unknown`, 모드 불일치 시 치환된 영문 오류와 fail-closed 확인.
- `deploy-agents.ps1` 시뮬레이션: `selfContained:false` 빌드 정보는
  `-FrameworkDependent`로 생성 성공, 스위치 없이는 중단, 빌드 정보 없음은
  `확인 불가`로 표시하고 옵트인 요청은 중단.
- PowerShell AST 파서: 스크립트 16개 파싱, 오류 0. `node --check`: JS 2개 통과.
  PyYAML: YAML 1개 파싱 통과.
- BOM: `.iss` 2개는 BOM 유지, 샘플 INI·빌드 스크립트 3개·신규 도우미는 무-BOM,
  한국어 문자열을 포함한 `deploy-agents.ps1`은 UTF-8 BOM 확인.
- `git diff --check`: 공백 오류 0(줄바꿈 정규화 경고만 존재).

## 2026-11-28 개선 7 — 대시보드 필터 URL 공유 / 다중 모니터 동기화

### 범위

`docs/IMPROVEMENT-ROADMAP.md`의 개선 7만 구현했습니다. 교사 대시보드의 OS 필터와
전용 모니터의 검색어/상태 필터를 브라우저 URL에 담아 링크로 공유하고, 여러 모니터
창·탭의 필터를 같은 브라우저 프로필 안에서 동기화합니다. 관리자 토큰은 URL·쿼리·
클립보드·브로드캐스트·저장 이벤트 어디에도 실지 않습니다. 커밋·태그·푸시·Release·
게시와 버전 상승은 하지 않았습니다.

### 변경 사항

- `src/UpdateAgent.LabManager/wwwroot/app.js`: `?os=` 허용 목록 파싱, 필터 변경 시
  `history.replaceState`, `popstate` 복원, 알 수 없는 값 안내, 기존 `?job=` 딥 링크 유지.
- `src/UpdateAgent.LabManager/wwwroot/monitor.js`: `?q=`/`?state=` 허용 목록 파싱,
  입력 디바운스 URL 갱신, `popstate`, `필터 링크 복사`, `BroadcastChannel` 동기화와
  `storage` 폴백, 같은 탭 source id 에코 방지, 원격 변경의 재전파 금지.
- `src/UpdateAgent.LabManager/wwwroot/monitor.html`는 수정하지 않고 `monitor.js`가
  복사 버튼·상태·안내 요소를 런타임에 추가합니다.
- `src/UpdateAgent.LabManager/wwwroot/styles.css`: 모니터 필터 영역 줄바꿈과 작은 버튼 스타일.
- `docs/DEPLOYMENT.md`: 8-H 필터 링크 공유/멀티 모니터 동기화 런북 추가.
- `tests/UpdateAgent.Tests/Improvement07FilterSharingTests.cs` (신규): 허용 목록/길이 제한,
  비밀값 비직렬화, `replaceState`/`popstate`/디바운스, 에코 방지와 원격 적용,
  클립보드 실패 안내, 한국어 UI/문서, `job=` 딥 링크 회귀 테스트.

### 자아성찰 10회

요구사항 정합성 → 하위 호환성 → 토큰/비밀 배제 → URL 파싱 허용 목록과 길이 제한 →
히스토리/popstate/디바운스 → 창 간 에코 방지와 원격 적용 → 클립보드 실패·알 수 없는 값 →
한국어 문서/UI 정합성 → 회귀 범위 → 최종 검증 순서로 10회를 수행했습니다.
아래 발견/조치는 실제로 재현·수정한 내용만 적었습니다.

| 회차 | 점검 차원 | 발견 | 조치 | 검증 명령/결과 |
|---:|---|---|---|---|
| 1 | 요구사항 정합성 | 결함 없음(URL 공유·동기화·비밀값 배제·문서·테스트 범위 충족) | 토큰 입력은 기존 로컬 저장소에만 두고 링크/메시지 스키마는 필터 필드로 한정 | 신규 테스트가 8개 축을 검증 |
| 2 | 하위 호환성 | 결함 없음 | 쿼리 없음·`BroadcastChannel` 없음·기존 `job=` 딥 링크를 그대로 유지, 로드 시 URL 재기록 없음 | `JobDeepLinkAndNoQueryDefaults_ArePreserved`, `NoBroadcastChannel_IsInert` 통과 |
| 3 | 토큰/비밀 배제 | 무해한 키(`note` 등)에 토큰 같은 값이 들어 있어도 URL에 남았음 | `SENSITIVE_KEY_PATTERN`을 키와 값 양쪽에 적용하고 현재 토큰과 같은 값도 제거. 메시지/저장 상태는 `q`/`state`/`sourceId`/`at`만 사용 | `TokenLikeValues_AreDroppedFromUrls`, `BroadcastPayload_HasOnlyFilterFields` 통과 |
| 4 | URL 파싱 허용 목록과 길이 제한 | `?os=`처럼 값이 비어 있는 경우를 '알 수 없는 값'으로 표시해 불필요한 `확인 불가` 안내가 나옴 | 두 파서 모두 빈 값은 '없음'으로 보고, 값이 있을 때만 허용 목록을 검사하는 회귀 테스트 추가 | Node 실행 하네스 파싱 8+8건 통과, `UnknownValues_AreIgnored_AndBounded` 통과 |
| 5 | 히스토리/popstate/디바운스 정확성 | 입력 직후 `필터 링크 복사`를 누르면 디바운스 전 낡은 URL이 복사됨 | 복사 전에 보류 중인 검색어를 즉시 반영하고 URL을 갱신하도록 수정, `popstate`는 URL 재기록 없이 복원 | `CopyLink_FlushesPendingFilterText`, `MonitorHistoryWiring_DebouncesAndRestores` 통과 |
| 6 | 창 간 에코 방지와 원격 적용 | 미래 시각으로 찍힌 메시지가 그대로 적용됨 | source id 자기 메시지 무시, 시간 허용 오차(60초) 검사, 원격 적용 시 `broadcast: false`, 대기 중 로컬 디바운스 취소, `storage` 폴백은 채널 없을 때만 | `RemoteMessage_RejectsInvalidTimestamp`, `BroadcastSourceIdGuard_AndRemoteApply` 통과 |
| 7 | 클립보드 실패·알 수 없는 값 | 결함 없음 | API 없음/거부 시 `확인 불가`와 수동 복사 안내, 성공/실패 문구 구분, 허용 목록 밖 값은 무시 | `ClipboardFailure_ShowsUnavailableGuidance` 통과 |
| 8 | 한국어 문서/UI 정합성 | 결함 없음 | `필터 링크 복사`, `확인 불가`, `없음` 문구와 8-H 런북을 한국어로 통일 | `KoreanUiAndDocs_AreConsistent` 통과 |
| 9 | 회귀 범위 | 결함 없음 | 개선 1~6 테스트와 JS 문법 검사를 함께 실행 | 전체 테스트 514개 통과(신규 21개 포함) |
| 10 | 최종 검증 | 결함 없음 | 빌드·전체 테스트·Node 하네스·JS/YAML/BOM·`git diff --check` 재실행 | 빌드 성공, 전체 514/514, 구문 오류 0, 공백 오류 0 |

### 검증 메모

- `dotnet build UpdateAgent.sln -c Release --no-restore`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Improvement07FilterSharingTests"`: 통과 21, 실패 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: 통과 514, 실패 0.
- `node --check app.js`, `node --check monitor.js`: 통과.
- Node VM 하네스로 실제 파서/직렬화/에코 방지 함수 실행: 통과.
- PowerShell AST 파서, YAML 파싱, UTF-8 BOM, `git diff --check`: 이상 없음.

## 2026-11-28 개선 6 — 토큰 회전 스케줄러

### 범위

`docs/IMPROVEMENT-ROADMAP.md`의 개선 6(토큰 회전 스케줄러)만 구현했습니다.
자동 회전은 명시적 옵트인이며 기본 설치에서는 아무 토큰도 바꾸지 않습니다.
토큰 원문은 저장 파일 외의 로그·감사·리포트·응답·화면·명령줄에 남기지 않습니다.
커밋·태그·푸시·Release·게시와 버전 상승은 하지 않았습니다.

### 변경 사항

- `src/UpdateAgent.LabManager/Auth/TokenAuditLog.cs`: `token-rotated` 이벤트 추가.
- `src/UpdateAgent.LabManager/Auth/AdminTokenStore.cs`: BCL 난수 256비트 URL 안전 토큰 생성,
  현재/에이전트 토큰과의 충돌·플레이스홀더 reject, 기존 `SetTokenAsync` 경로 재사용,
  지문 전용 감사, 상태에 `RotationEnabled` 추가, 토큰 파일 첫 줄만 읽기 유지.
- `src/UpdateAgent.LabManager/Configuration/LabManagerOptions.cs`: `TokenRotation:Enabled`
  (기본 `false`)와 `CheckIntervalMinutes`(기본 60, 최소 5, 최대 1440) 추가.
- `src/UpdateAgent.LabManager/Services/AdminTokenRotationService.cs` (신규): 주기 확인,
  시작 시 미실행, 동시 틱 직렬화, 취소 준수, 실패 시 다음 주기 재시도.
- `src/UpdateAgent.LabManager/Program.cs`: 옵트인 hosted service 등록,
  `POST /api/admin/token/rotate`와 LabManager 감사 `token-rotate` 추가.
- `src/UpdateAgent.LabManager/wwwroot/app.js`, `index.html`, `styles.css`: 자동 회전/마지막
  변경/회전 필요 표시, `지금 회전` 버튼, 회전 후 이전 토큰 지우기와 재입력 안내.
- `docs/DEPLOYMENT.md`: 8-G 옵트인 활성화, 90일 규칙, 토큰 기록 위치, 재입력,
  감사/개인정보 규칙 추가.
- `tests/UpdateAgent.Tests/Improvement06TokenRotationTests.cs` (신규): 옵트인/시작 무동작,
  1회 회전, 강한 토큰, 첫 줄 파일, 충돌·플레이스홀더 거부, 롤백/fail-closed, 상태 정직성,
  UI/문서 정합성, 비밀값 비누출 회귀 테스트.

### 자아성찰 10회

요구사항 정합성 → 하위 호환성 → 토큰 생성 강도 → 원자성·롤백·fail-closed →
스케줄러 반복·취소 → API 인증·상태 정직성 → 교사 UI 재입력 → 한국어 문서/UI 정합성 →
회귀 범위 → 최종 검증 순서로 10회를 수행했습니다. 아래 발견/조치는 실제로 재현·수정한 내용만 적었습니다.

| 회차 | 점검 차원 | 발견 | 조치 | 검증 명령/결과 |
|---:|---|---|---|---|
| 1 | 요구사항 정합성 | 결함 없음(옵트인·생성·스케줄러·API·UI·문서·테스트 범위 충족) | 회전은 관리자 토큰 override만 바꾸고 에이전트 토큰은 건드리지 않음 | 신규 18개 테스트가 8개 축을 검증 |
| 2 | 하위 호환성 | hosted service 등록은 했지만 DI가 4인자 테스트 생성자를 선택해 실패할 가능성이 검증되지 않음 | 상태 레코드 끝에 기본값 필드·`SetTokenAsync` 끝에 선택 인자 유지, DI 컨테이너에서 `IHostedService` 해석 회귀 테스트 추가 | `DependencyInjection_ResolvesHostedService_WithoutManualIntervalRegistration` 통과 |
| 3 | 토큰 생성 강도 | 결함 없음 | `RandomNumberGenerator` 256비트 → base64url, 최소 길이·플레이스홀더·현재/에이전트 충돌 검사 후에만 저장 | 충돌/플레이스홀더 거부 테스트 통과 |
| 4 | 원자성·롤백·fail-closed | 감사 실패 회귀 테스트가 플레이스홀더 토큰을 사용해 실제 회전 경로에 닿지 않음 | 유효한 설정 토큰으로 테스트를 수정해 감사 실패 → 롤백 → fail-closed 경로 확인 | `RotationAuditFailure_FailsClosed_WithoutTokenInMessage`, `RotationWriteFailure_RollsBack_PreservingPreviousToken` 통과 |
| 5 | 스케줄러 반복·취소 | 결함 없음 | 첫 확인은 주기 대기 뒤, 세마포어 직렬화, 회전 후 상태 갱신으로 중복 방지, 취소 토큰 준수 | 동시 호출 1회 회전·취소 테스트 통과 |
| 6 | API 인증·상태 정직성 | 결함 없음 | 경로가 `/api/admin`이라 기존 미들웨어가 인증, 응답은 상태만, 없는 값은 `없음`/`확인 불가` | 401 미들웨어 테스트·상태 직렬화 테스트 통과 |
| 7 | 교사 UI 재입력 | 버튼 문구를 `app.js`에서 찾아 테스트가 실패(실제 위치는 `index.html`) | 회전 핸들러는 `app.js`, 버튼 문구는 `index.html`로 테스트 범위 수정 | `TeacherUiDocsAndApi_ShowRotationFields_AndReentryFlow` 통과 |
| 8 | 한국어 문서/UI 정합성 | 결함 없음 | WORKLOG 개선 6과 배포 런북 8-G를 한국어로 추가하고 `없음`/`확인 불가` 표현 통일 | 문서 정합성 테스트 통과 |
| 9 | 회귀 범위 | 로그 비누출 테스트가 없고 `TokenRotation=null` 설정에서 상태 조회가 예외를 낼 수 있음 | 상태/서비스/주기 계산에 null-conditional 적용, 로그 캡처·누락 설정 회귀 테스트 추가 | `MissingRotationConfig_StaysDisabled_AndNeverThrows`, `NoPlaintextToken_InApplicationLogs` 통과 |
| 10 | 최종 검증 | 결함 없음 | 최종 명령을 다시 실행 | 빌드·전체 테스트·파서/JS/YAML/BOM/`git diff --check` 통과 |

### 검증 메모

- `dotnet build UpdateAgent.sln -c Release --no-restore`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Improvement06TokenRotationTests"`: 통과 18, 실패 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: 통과 493, 실패 0.
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 통과.
- PowerShell AST 파서로 `scripts/*.ps1` 전수 검사: 구문 오류 0.
- `python -c "import yaml; ..."`로 `.github/workflows/release.yml` 파싱: 통과.
- 변경/신규 텍스트 11개 파일 UTF-8 BOM 검사: BOM 없음.
- `git diff --check`: 공백 오류 없음(기존 CRLF 설정 경고만 있음).
- 비밀값 누출 테스트: 토큰 원문이 로그·감사·상태 응답·LabManager 감사·UI에 없음을 확인.

## 2026-11-28 개선 5 — 에이전트 변조·이탈 탐지

### 범위

`docs/IMPROVEMENT-ROADMAP.md`의 개선 5(에이전트 변조·이탈 탐지)만 구현했습니다.
학생이 로컬 관리자라는 전제를 바꾸지 않으며, 입력 차단·키보드 필터·HID 비활성화·
변조 방지 서비스는 추가하지 않았습니다. 목적은 차단이 아니라 다음 체크인 또는
체크인 공백(이탈)으로 교사에게 알리는 것입니다. 커밋·태그·푸시·Release·게시와
버전 상승은 하지 않았습니다.

### 변경 사항

- `src/UpdateAgent.Shared/Models/JobModels.cs`: 체크인에 `ConfigFingerprint`,
  `ConfigFingerprintUnavailable`, `ServiceAlive` 필드 추가. 이전 에이전트/서버도
  새 필드를 무시하거나 기본값(확인 불가)으로 처리합니다.
- `src/UpdateAgent.Service/Integrity/ConfigFingerprint.cs` (신규): 명시적 허용 목록의
  비밀성이 없는 설정과 실행 중 유효 설정만 정규화해 SHA-256 지문을 만듭니다.
  토큰/암호/비밀 키는 읽지 않고, 의심스러운 값이 나오면 원문을 남기지 않고
  `null`/확인 불가로 반환합니다.
- `src/UpdateAgent.Service/Worker.cs`: 실행 중 서비스 관점의 `ServiceAlive=true`와
  구성 지문을 체크인에 실습니다. 서비스가 멈추면 체크인이 없으므로 정지 신호를
  위조하지 않습니다.
- `src/UpdateAgent.LabManager/Services/AgentIntegrityService.cs` (신규): 첫 유효
  체크인의 지문을 기준선으로 저장하고, 변경을 감지해 플래그를 유지합니다. 기대
  버전이 없으면 버전 비교를 확인 불가로 남기고, 오래된 체크인은 `체크인 없음`
  사유와 함께 이탈로 판정합니다. 교사 재설정은 현재 지문을 새 기준선으로 삼습니다.
- `src/UpdateAgent.LabManager/Services/AgentCheckInHandler.cs`: 검증을 통과한
  체크인에서 무결성을 관찰합니다. 관찰 실패는 체크인을 막지 않고 확인 불가로 남습니다.
- `src/UpdateAgent.LabManager/Live/LiveSnapshot.cs`: `LiveAgentView`에 무결성/이탈
  플래그 추가. 기존 생성자 호출은 기본값(확인 불가)으로 동작합니다.
- `src/UpdateAgent.LabManager/Storage/LabStore.cs`: `AgentRecord`에 화면용 판정 추가.
  기준선은 기존 `settings` 테이블에 저장하므로 DB 스키마 마이그레이션이 없습니다.
- `src/UpdateAgent.LabManager/Program.cs`: 관리자 토큰이 필요한 기준선 재설정 API,
  스냅샷/에이전트 목록의 판정 연결. 지문 원문과 토큰은 응답·로그에 남기지 않습니다.
- `src/UpdateAgent.LabManager/wwwroot/monitor.js`, `app.js`: `무결성 확인 불가`,
  `설정 변경`, `버전 불일치`, `이탈`과 이탈 사유 표시. 데이터가 없으면 확인 불가로
  표시하며 정상이라고 단정하지 않습니다. 모니터에는 기준 재설정 버튼을 추가했습니다.
- `docs/DEPLOYMENT.md`: 탐지 가능/불가 범위, 기준선 재설정, 개인정보 규칙 추가.
- `tests/UpdateAgent.Tests/Improvement05TamperDetectionTests.cs` (신규): 허용 목록과
  비밀값 제외, 읽기 실패, 기준선/변경/재설정, 버전 확인 불가, 이탈 표시, 비밀값
  비누출, 문서 정합성 회귀 테스트.

### 자아성찰 10회

요구사항 정합성 → DTO/DB 마이그레이션 호환성 → 지문 허용 목록/비밀값 제외 →
기준선/변경 감지·재설정 → 버전 불일치·이탈 정직성 → UI 표시 정확성 →
실패 모드/설정 읽기 불가 → 한국어 문서/UI 정합성 → 회귀 범위 → 최종 검증 순서로
10회를 수행했습니다. 아래 발견/조치는 실제로 재현·수정한 내용만 적었습니다.

| 회차 | 점검 차원 | 발견 | 조치 | 검증 명령/결과 |
|---:|---|---|---|---|
| 1 | 요구사항 정합성 | 결함 없음(지문·기준선·버전·이탈·UI·문서·테스트 범위 충족) | 탐지 전용 범위를 유지하고 차단 API는 추가하지 않음 | 신규 11개 테스트가 7개 축을 검증 |
| 2 | DTO/DB 마이그레이션 호환성 | 결함 없음 | 새 필드는 기본값이 있고 기존 `settings` 테이블을 재사용. `LiveAgentView`/`ProcessAsync`는 기존 호출용 오버로드 유지 | 전체 테스트 기존 항목 회귀 없음 |
| 3 | 지문 허용 목록/비밀값 제외 | 머신 설정 파일만 해시하면 `appsettings.json`/환경 변수의 유효 설정 변경을 놓침 | 같은 허용 목록의 유효 `AgentOptions` 값을 함께 해시. 의심 값은 `확인 불가`로 반환 | 허용 목록/유효 설정/토큰 유사 값 테스트 통과 |
| 4 | 기준선/변경 감지·재설정 | 변경 상태 체크인 반복 시 감사 중복, 첫 체크인에 지문이 없으면 이후 지문이 기준선이 되지 않음 | 감사는 `false → true` 전환 시 1회만 기록. 처음 읽은 유효 지문을 기준선으로 저장 | `Baseline_IsFirstSeenThenSticksUntilTeacherReset`, `Baseline_IsSetWhenFirstReadableFingerprintArrives` 통과 |
| 5 | 버전 불일치·이탈 정직성 | 결함 없음 | 기대 버전/보고 버전이 없으면 `null`로 두어 화면에 `버전 확인 불가`. 오래됨은 `체크인 없음` 사유의 이탈 | 버전·이탈 테스트 통과 |
| 6 | UI 표시 정확성 | 결함 없음 | 플래그가 없는 이전 스냅샷도 확인 불가 칩 표시. `정상` 문구 사용하지 않음 | JS 문자열 정합성 테스트 통과 |
| 7 | 실패 모드/설정 읽기 불가 | 관찰이 실패해 저장된 지문과 화면 값이 달라도 기존 상태만 보면 정상처럼 보일 수 있음 | 마지막 관찰값 불일치도 확인 불가로 처리하고 기준선과 다르면 설정 변경으로 표시 | `UnobservedFingerprintDifference_NeverReportsHealthy`, 읽기 불가 테스트 통과 |
| 8 | 한국어 문서/UI 정합성 | 결함 없음 | WORKLOG 개선 5 섹션과 배포 런북 8-F를 한국어로 추가하고 `없음`/`확인 불가` 표현 통일 | 문서 정합성 테스트 통과 |
| 9 | 회귀 범위 | 결함 없음 | 신규 테스트와 기존 개선 1~4 테스트를 함께 실행 | 빌드 경고 0/오류 0, scoped/전체 테스트 통과 |
| 10 | 최종 검증 | 결함 없음 | 최종 명령을 다시 실행 | `dotnet build`: 경고 0/오류 0. scoped 11/11, 전체 475/475. PowerShell 파서/JS 문법/YAML/BOM/`git diff --check` 통과 |

### 검증 메모

- `dotnet build UpdateAgent.sln -c Release --no-restore`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Improvement05TamperDetectionTests"`: 통과 11, 실패 0.
- `dotnet test UpdateAgent.sln -c Release --no-build`: 통과 475, 실패 0.
- `node --check src/UpdateAgent.LabManager/wwwroot/monitor.js`, `node --check .../app.js`: 통과.
- PowerShell AST 파서로 `scripts/*.ps1` 전수 검사: 구문 오류 0.
- `python -c "import yaml; ..."`로 `.github/workflows/release.yml` 파싱: 통과.
- 변경/신규 텍스트 37개 파일 UTF-8 BOM 검사: BOM 없음.
- `git diff --check`: 공백 오류 없음(기존 CRLF 설정 경고만 있음).
- 비밀값 누출 테스트: 토큰/암호 문자열이 지문·기준선·감사·응답·UI에 없음을 확인.

---

## 2026-11-28 개선 4 — 작업 타임라인·관측 강화

### 범위

`docs/IMPROVEMENT-ROADMAP.md`의 개선 4(작업 타임라인·관측 강화)만 구현했습니다.
개선 1~3의 기존 동작과 게시된 `v0.1.44` 산출물/버전은 변경하지 않았습니다.
커밋·태그·푸시·Release·게시와 버전 상승은 하지 않았습니다.

### 변경 사항

- `src/UpdateAgent.Shared/Models/JobModels.cs`: 시작/취소 명령 payload에 선택적
  `CorrelationId` 추가. 에이전트는 새 필드를 무시할 수 있습니다.
- `src/UpdateAgent.LabManager/Models/ApiContracts.cs`: 시작 요청/응답에 상관관계
  ID 추가. 요청 값이 없거나 형식이 잘못되면 서버가 식별자를 발급합니다.
- `src/UpdateAgent.LabManager/Storage/LabStore.cs`: `jobs`/`audit`에
  `correlation_id` 컬럼을 추가하는 마이그레이션, 새 `job_transitions` 테이블과
  중복 키 인덱스, 타임라인/리포트 조회 메서드. 예약 배치 발급 전이는 같은
  트랜잭션에 기록됩니다.
- `src/UpdateAgent.LabManager/Services/JobStartService.cs`: 작업 생성, 첫 명령
  발급, 감사 로그에 상관관계 ID를 전파하고 전이를 기록합니다.
- `src/UpdateAgent.LabManager/Services/AgentCheckInHandler.cs`: 에이전트가 보고한
  상태 변화와 시작 명령 거부 실패를 타임라인에 기록합니다.
- `src/UpdateAgent.LabManager/Services/JobReportBuilder.cs` (신규): 기간/상한 기반
  리포트와 CSV 변환. 잘린 목록은 `truncated`/`omittedCount`로 명시하고 없는 값은
  `없음`/`확인 불가`로 표시합니다.
- `src/UpdateAgent.LabManager/Program.cs`: 상세 API에 `Timeline`/`CorrelationId`,
  교사용 `GET /api/admin/reports/jobs`, 정지 명령의 타임라인·감사·payload 메타데이터.
- `src/UpdateAgent.LabManager/Observability/` (신규): BCL 기반 회전 JSONL 기록기와
  Serilog 싱크. 현재 256 KiB, 회전본 5개, 쓰기 실패 시 한 번만 경고합니다.
- `src/UpdateAgent.LabManager/wwwroot/index.html`, `app.js`: 작업 상세에 상관관계
  ID와 타임라인 표시. 기록이 없으면 `없음`을 표시합니다.
- `docs/DEPLOYMENT.md`: 관측/운영 런북 추가.
- `tests/UpdateAgent.Tests/Improvement04ObservabilityTests.cs` (신규): 상관관계 ID,
  전이 멱등성, 리포트 절단/누락, 로그 회전/비밀값 마스킹, 문서 정합성 회귀 테스트.

### 자아성찰 10회

요구사항 정합성 → DTO/DB 마이그레이션 호환성 → 상관관계 ID 전파 →
전이 완전성/멱등성 → 리포트 절단/누락 정직성 → 로그/리포트/UI 비밀값 →
동시성/파일 로그 안전성 → 한국어 문서/UI 정합성 → 회귀 범위 → 최종 검증 순서로
10회를 수행했습니다. 아래 발견/조치는 실제로 재현·수정한 내용만 적었습니다.

| 회차 | 점검 차원 | 발견 | 조치 | 검증 명령/결과 |
|---:|---|---|---|---|
| 1 | 요구사항 정합성 | 범위 누락 없음(요청 사항 6개 축 모두 구현) | 상관관계 ID·타임라인·리포트·JSONL·문서·테스트를 개선 4 범위로 한정 | scoped 13개 테스트가 6개 축을 모두 검증 |
| 2 | DTO/DB 마이그레이션 호환성 | 이전 DB에 `correlation_id`가 없음. 테스트도 이미 초기화된 DB를 재사용해 실패 | `PRAGMA table_info` 후 `ALTER TABLE`로 추가하고 기존 행은 null 유지. 테스트는 별도 legacy DB로 분리 | `LegacyDatabase_GainsCorrelationColumn_AndReportsAbsent` 통과 |
| 3 | 상관관계 ID 전파 | 누락 없음 | 요청 값 검증 후 서버 발급, DB·감사·명령 payload·상세 API에 동일 값 전달 | `StartRequest_Generates...`, `StartRequest_WithValid...` 통과 |
| 4 | 전이 완전성/멱등성 | 같은 체크인 재전송·같은 배치 재발급으로 전이가 중복될 수 있음 | `(job_id, dedupe_key)` 유니크 인덱스와 `INSERT OR IGNORE` 적용, 배치 전이는 기존 트랜잭션에 기록 | 중복 삽입·rollout·agent-state 테스트 통과 |
| 5 | 리포트 절단/누락 정직성 | 잘린 목록만 보면 전체로 오인됨. 테스트 기대값도 날짜 경계/상한 밖 행을 잘못 가정 | DB 전체 건수와 반환 건수로 `truncated`/`omittedCount` 산출. 테스트 데이터와 기대값을 실제 상한 결과로 정정 | 5건 중 2건 반환·생략 3건, CSV `true`/`4` 확인 |
| 6 | 로그/리포트/UI 비밀값 | 토큰 유사 `adminToken123`이 상관관계 ID로, 에이전트 보고 메시지의 `token=...`가 타임라인·리포트·화면에 저장될 수 있었음. JSONL은 한글 마커를 `\u...`로 이스케이프했음 | 시작 요청와 저장/조회 경로에서 토큰 유사 값을 `확인 불가`로 마스킹하거나 재발급. JSONL은 허용 필드만 기록하고 relaxed 인코더로 마커를 사람이 읽게 함 | `StartRequest_WithValid...`, agent-state, report, 비밀값 마스킹 테스트에서 토큰·본문 부재 확인 |
| 7 | 동시성/파일 로그 안전성 | **회전할 때 현재 파일을 삭제해 이전 이벤트가 사라짐** | `lock`으로 회전+기록을 직렬화하고 현재 파일을 `.1`로 이동한 뒤 `.5`까지 보존. 실패는 한 번만 경고 | 20회 기록 후 `.1`~`.5` 존재, `.6` 없음, 상한 이내, 실패 경고 1회 확인 |
| 8 | 한국어 문서/UI 정합성 | RUNBOOK 문장에 비한국어 단어가 잘못 들어감 | `필요한`으로 수정하고 `없음`/`확인 불가` 표현을 문서·UI·리포트에 통일 | `ProgramAndDocs_DescribeTimelineReportAndRotationContract` 통과 |
| 9 | 회귀 범위 | 초기 컴파일 오류(`Property`)와 xUnit 분석기 경고 | Serilog `LogEventProperty`로 수정하고 `Assert.Single` 조건자 오버로드 적용 | 빌드 경고 0/오류 0, scoped 13/13, 전체 464/464 |
| 10 | 최종 검증 | 추가 결함 없음 | - | 빌드 0/0, scoped 13/13, 전체 464/464, PowerShell 15개·JS 2개·YAML·BOM·`git diff --check` 통과 |

### 검증 메모

- `dotnet build UpdateAgent.sln -c Release --no-restore`: 오류 0, 경고 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Improvement04ObservabilityTests"`: **13/13 통과**, 실패 0, 건너뜀 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: **464/464 통과**(기존 451 + 신규 13), 실패 0, 건너뜀 0.
- PowerShell 파서 15개 파일 오류 0, `wwwroot` JS 2개 `node --check` 오류 0, `.github/workflows/release.yml` YAML 파싱 성공.
- BOM 스캔: 변경 파일 28개 무-BOM, 두 `.iss`는 UTF-8 BOM 유지, 샘플 INI는 무-BOM 유지.
- `git diff --check`: 오류 0(LF→CRLF 변환 안내만 존재), 후행 공백/충돌 표시 없음.
- 토큰 원문, 요청 본문, 원시 헤더는 로그·리포트·UI·저장소에 남기지 않았습니다.

---

## 2026-11-27 개선 3 — 단계적 롤아웃 / 유지보수 창

### 범위

`docs/IMPROVEMENT-ROADMAP.md`의 개선 3만 구현했습니다. 개선 1/2의 코드·문서
섹션, 게시된 `v0.1.44` 산출물과 버전은 변경하지 않았습니다. 기본 동작은 여전히
선택한 모든 PC에 작업과 명령을 즉시 생성하는 것이고, 유지보수 창과 배치는 옵션을
명시할 때만 적용됩니다. 커밋·태그·Release·게시는 하지 않았습니다.

### 변경 사항

- `src/UpdateAgent.Shared/Models/UpdatePolicy.cs`: `RolloutBatchSize`,
  `RolloutIntervalSeconds`, `MaintenanceWindowStart`, `MaintenanceWindowEnd` 추가.
  기본값 `0`/`null`이라 기존 정책과 직렬화 형태가 그대로 동작합니다.
- `src/UpdateAgent.LabManager/Services/RolloutConfiguration.cs` (신규): 한국어
  fail-closed 검증, 자정 넘는 창 판정, 배치 계산.
- `src/UpdateAgent.LabManager/Services/JobStartService.cs` (신규):
  `/api/admin/jobs/start` 본문 이전. 창 밖/잘못된 설정은 부작용 전에 400으로
  거부합니다. 배치 옵션이 없으면 기존처럼 바로 명령을 발급하고, 옵션이 있으면
  모든 대상 작업을 `Pending`으로 만든 뒤 첫 배치만 즉시 명령화합니다.
- `src/UpdateAgent.LabManager/Storage/LabStore.cs`: `job_rollout` 테이블과 원자적
  dispatch, 취소 표시. 명령 삽입과 `dispatched_at` 갱신을 같은 트랜잭션에 담아
  재시작·중복 틱에도 한 번만 발급합니다.
- `src/UpdateAgent.LabManager/Services/JobRolloutDispatcherService.cs` (신규):
  저장된 예약을 약 1초 간격으로 확인하는 백그라운드 서비스. 종료 토큰을 존중합니다.
- `src/UpdateAgent.LabManager/Program.cs`: 서비스 등록, 시작/정책 검증 엔드포인트
  연결, 취소·강제 중단 시 남은 예약 중단 전파.
- `src/UpdateAgent.LabManager/Models/ApiContracts.cs`: 배치 수 응답 필드 추가.
- `docs/DEPLOYMENT.md`: 유지보수 창·배치·재시작·남은 배치 중단 한국어 안내 추가.
- `tests/UpdateAgent.Tests/Improvement03RolloutTests.cs` (신규): 기본 동작,
  창 경계/자정/오류, 배치 순서, 영속 예약과 멱등 dispatch, 취소, cap·Maestro,
  문서/코드 정합성 회귀 테스트.

### 자아성찰 10회

| 회차 | 점검 차원 | 발견 | 조치 | 검증 명령/결과 |
|---:|---|---|---|---|
| 1 | 요구사항 정합성 | 기본 경로에도 예약 행이 생겨 옵트인 원칙과 어긋남 | 배치 옵션이 없으면 기존 `AddCommandAsync`로 바로 발급하고 예약 상태를 만들지 않음 | `DefaultBehavior_StartsAllTargetsImmediatelyWithoutWindowOrSchedule`가 예약 행 없음 확인, scoped 26/26 통과 |
| 2 | 기존 정책/직렬화 호환성 | 결함 없음 | - | `UpdatePolicy` 기본값 `0`/`null`, 이전 JSON 재질렬화 테스트 통과 |
| 3 | 유지보수 창(자정 포함) | 결함 없음 | - | 내부·자정·경계·형식 오류 테스트 통과(16:59 허용, 17:00 거부, 22:00~06:00 자정 포함) |
| 4 | 배치 멱등성/재시작 안전성 | SQLite null 바인딩 오류, 실패한 앞 배치의 즉시 발급 오보 | `DBNull.Value` 사용, 실제 발급/예약 배치만 응답에 반영 | 회귀 2건 추가 후 scoped 테스트 통과, 중복 틱·재시작도 메모 |
| 5 | 취소/중단 동작 | 결함 없음 | - | 취소 전 예약 건너뛰기, 이미 발급된 예약 취소 불가 테스트 통과 |
| 6 | 비밀값/감사 로그 | 결함 없음 | - | 신규 코드 토큰 명칭 부재, payload·감사·warnings에 토큰 없음 확인 |
| 7 | 동시성/취소 토큰 | 결함 없음 | - | 취소된 디스패처 무발급, 트랜잭션 기반 중복 틱 방지 확인 |
| 8 | 한국어 문서/메시지 | WORKLOG 개선 3 섹션 누락 | 개선 2 위에 한국어 섹션과 10회 표 추가 | `Docs_DescribeWindowBatchingRestartAndAbort` 통과, 개선 1/2 섹션 비변경 확인 |
| 9 | 회귀 범위 | 결함 없음 | - | 개선 3 회귀 26개(기본·창·배치·재시작·취소·cap·Maestro·문서) 포함 |
| 10 | 최종 검증 | 결함 없음 | - | 빌드 경고 0/오류 0, scoped 26/26, 전체 451/451, 파서·JS·YAML·BOM·`git diff --check` 0 |

### 검증 메모

- `dotnet build UpdateAgent.sln -c Release --no-restore`: 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --filter "FullyQualifiedName~Improvement03RolloutTests"`: 26/26 통과.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 통과.
- PowerShell 파서, `app.js`/`monitor.js` 구문 검사, YAML 파싱, BOM 스캔,
  `git diff --check` 모두 오류 없음(개행 정규화 안내 제외).
- 토큰 원문은 로그·리포트·저장소에 남기지 않았고, placeholder 토큰은 계속
  fail-closed입니다. 기능 업데이트 비활성과 Server Core 오버레이 비활성도 유지했습니다.

---

## 2026-11-27 개선 2 — 코드 서명 도입 (빌드 스크립트 지원)

### 범위

`docs/IMPROVEMENT-ROADMAP.md`의 개선 2만 구현했습니다. 제품 버전, 게시 상태,
기존 인스톨러/서비스/에이전트 코드는 변경하지 않았습니다. 아래 작업은 로컬
검증만 수행했으며 커밋·태그·Release·게시를 하지 않았습니다.

### 변경 사항

- `scripts/sign-artifacts.ps1` (신규): 지문 해석(파라미터 →
  `UPDATEAGENT_SIGN_THUMBPRINT`), 40자리 SHA-1 형식 검사, `signtool.exe`
  확인, 서명, `signtool verify /pa /all` 검증을 두 빌드 스크립트가 공유합니다.
- `scripts/build-inno.ps1`: `-Sign`, `-CertificateThumbprint`, `-TimestampUrl`
  추가. 스테이징 어셈블리는 ISCC **전에**, 두 `*Setup*.exe`는 ISCC **후에**
  서명·검증하고 서명된 바이트의 SHA-256을 기록합니다.
- `scripts/build-msi.ps1`: 기존 공개 파라미터를 그대로 유지하면서 로컬
  `Invoke-SignTool`을 공유 helper로 교체하고 최종 MSI 검증을 추가했습니다.
- `docs/MSI.md`, `docs/INSTALLER.md`, `docs/RELEASE.md`: 공통 서명 흐름,
  준비물, 파일럿 미서명 대안, 검증 명령, non-secret 공급 원칙, 릴리스
  체크리스트를 반영했습니다.
- `tests/UpdateAgent.Tests/Improvement02CodeSigningTests.cs` (신규): 옵트인,
  fail-closed, 서명 순서, 검증 호출, 비밀값 부재, 문서 정합성에 대한 정적
  회귀 테스트 14건을 추가했습니다.

### 코드로 입증되어 수정한 결함 4건

1. `build-msi.ps1`은 `-Sign`으로 서명하면서 `signtool verify`를 호출하지 않아
   `docs/MSI.md` 9장의 검증 단계와 불일치했습니다. 공유 helper의
   `Assert-AuthenticodeSignature`로 최종 MSI와 스테이징 어셈블리를 모두 검증하도록
   수정했습니다.
2. 기존 MSI 서명 경로는 지문만 먼저 검사하고 `signtool.exe` 유무는 스테이징
   이후에 확인했습니다. 도구가 없으면 스테이징을 남긴 채 실패하므로,
   `New-SigningContext`가 스테이징 전에 지문 형식과 도구를 함께 검증하도록
   수정했습니다.
3. 신규 테스트에서 xUnit `Assert.DoesNotMatch`의 인자 순서를 반대로 사용해
   비밀값 검사가 예외로 중단되고 한글 검사가 무효화되었습니다. pattern-first
   시그니처로 수정해 실제로 검사하도록 했습니다.
4. `signtool` 스텁을 이용한 실제 실행에서 `$LASTEXITCODE`가 설정되지 않은
   명령을 호출하면 이전 값(또는 빈 값) 때문에 서명이 실패한 것으로 보고됐습니다.
   각 네이티브 호출 직전에 `$global:LASTEXITCODE = 0`으로 초기화하도록 수정했습니다.

### 10회 자아성찰

| 회차 | 차원 | 발견 | 수정 | 검증 명령/결과 |
|---:|---|---|---|---|
| 1 | 요구사항 정합성 | 결함 없음 | `-Sign` 파라미터 3개와 문서 요구사항을 대조 | `InnoSigning_IsOptInAndLoadsTheSharedHelperOnlyWhenRequested` 통과 |
| 2 | MSI 서명 호환성 | 서명 후 검증 호출 누락(위 1번) | 공유 helper로 검증 추가, 공개 파라미터 유지 | `MsiPublicParameters_AreUnchangedAndUnsignedBuildInfoIsPreserved` 통과 |
| 3 | 비밀값/지문 | 결함 없음 | 지문은 파라미터/환경 변수로만 전달, 리터럴 없음 | `NoHardCodedThumbprintPasswordTokenOrSecretInScripts` 통과(리터럴 0건) |
| 4 | fail-closed 검증 | signtool 확인이 스테이징 이후(위 2번) | 스테이징 전 지문·도구 검증 | `Helper_FailsClosedWithoutAValidThumbprintOrSigntool` 통과 |
| 5 | 스테이징 순서 | 결함 없음 | 어셈블리 → ISCC → 최종 EXE → 해시 | `InnoPayload_IsSignedBeforeISCC_SetupsAfterISCC_AndHashesLast` 통과 |
| 6 | PowerShell 5.1 | 종료 코드 미설정 시 거짓 실패(위 4번) | 네이티브 호출 전 `$LASTEXITCODE` 초기화 | PowerShell 5.1 `Parser::ParseFile` 오류 0 + 스텁 실행 sign 3/verify 3/timestamp 3 |
| 7 | 검증 증적/로그 | 결함 없음 | 서명 파일마다 `verify /pa /all`, 지문 미로깅 | `Verification_IsInvokedForStagedFilesAndFinalInstallers` 통과 |
| 8 | 한국어 문서/영어 메시지 | 결함 없음 | 문서는 한국어, helper는 영어 | `NewHelperIsEnglishAndFileEncodingsAreUnchanged` 통과 |
| 9 | 회귀 범위 | 테스트 인자 순서 오류(위 3번) | pattern-first로 수정, 종료 코드 회귀 추가 | 스코프 테스트 14건 통과 |
| 10 | 최종 검증 | 결함 없음 | - | `dotnet build` 경고 0/오류 0, 전체 테스트 통과, 파서·JS·YAML·BOM·`git diff --check` 0 |

### 검증

- `dotnet build UpdateAgent.sln -c Release --no-restore`: 경고 0, 오류 0
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --filter FullyQualifiedName~Improvement02CodeSigningTests`:
  **14개 통과, 0 실패, 0 건너뜀**
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`:
  전체 통과(신규 14건 포함), 실패 0, 건너뜀 0
- PowerShell 5.1 파서 검사: `build-inno.ps1`, `build-msi.ps1`,
  `sign-artifacts.ps1` 오류 0
- PowerShell 5.1 helper 스텁 실행: 미서명 컨텍스트 `null`, 지문 누락/형식 오류
  fail-closed, sign 3회·verify 3회·타임스탬프 3회 호출, 스테이징 필터가
  `notes.txt` 제외 확인
- JS 구문 검사와 `.github/workflows/release.yml` YAML 파싱 성공
- 두 `.iss` 파일 UTF-8 BOM 유지, 샘플 `agent-install.ini` 무-BOM 유지,
  신규 스크립트/테스트 무-BOM
- `git diff --check` 오류 0, 변경 파일 후행 공백 0
- 실제 인증서가 없어 `-Sign` 실제 서명/검증 실행은 하지 않았습니다. 정적
  회귀와 파서 검증으로 대체했으며, 서명 빌드는 인증서 준비 후 실행해야 합니다.

### 게시 상태

커밋·태그·Release·버전 변경 없음. `docs/IMPROVEMENT-ROADMAP.md`의 상태도
부모 에이전트가 갱신합니다.

---

## 2026-11-27 개선 1 — 실 PC 파일럿 + 50대 부하 리허설 자동화

### 범위

`docs/IMPROVEMENT-ROADMAP.md`의 개선 1만 구현했습니다. 제품 버전, 게시 상태,
기존 인스톨러/서비스/에이전트 코드는 변경하지 않았습니다. 아래 작업은 로컬
검증만 수행했으며 커밋·태그·Release·게시를 하지 않았습니다.

### 변경 사항

- `scripts/load-rehearsal.ps1` (신규): 실제 LabManager에 대해 기본 50개 가상
  에이전트의 `POST /api/agents/checkin`을 실제 `X-Agent-Token` 헤더와 camelCase
  DTO로 전송합니다. 토큰 **파일 경로만** 받아 첫 줄만 읽고, 플레이스홀더·빈 값·
  짧은 값·동일한 관리자/에이전트 토큰은 즉시 중단합니다. 동시성 상한, 취소,
  요청/하드 타임아웃, 정리, 상태·지연·복구 지표, 토큰을 제외한 UTF-8(JSON)
  보고서와 SHA-256을 제공합니다. 관리자 토큰이 있으면 소수 합성 작업
  시작/취소와 SSE 재연결도 확인합니다.
- `docs/PILOT.md`: 실 PC 파일럿 전 교사 PC 체크리스트(설치, 토큰 교체, ACL,
  방화벽 그룹, 양쪽 `/api/health`, 설치 로그 보관)를 추가했습니다. 합성
  리허설이 실 PC 증적을 대체하지 않는다는 점을 명시했습니다.
- `docs/DEPLOYMENT.md`: 50대 부하 리허설 런북(명령, 보고서 필드, 종료 코드별
  합격 기준, `SkipPreflight`/관리자 확인의 한계)을 추가했습니다.
- `tests/UpdateAgent.Tests/Improvement01LoadRehearsalTests.cs` (신규): 스크립트
  계약·보안·시간 제한·보고서·문서 정합성에 대한 정적 회귀 테스트를 추가했습니다.

### 코드로 입증되어 수정한 결함 6건

1. Windows PowerShell 5.1에는 `CancellationTokenSource(int, CancellationToken)`
   생성자 오버로드가 없습니다. 실제 실행에서 `ArgumentException`이 발생해
   요청별 제한이 동작하지 않았습니다. `New-RequestCts`에서 명시적으로 부모
   토큰을 등록하고 `Dispose-RequestCts`에서 등록을 먼저 해제하도록 수정했습니다.
2. Windows PowerShell 5.1에서 `@($genericList)`는 `Argument types do not match`
   오류를 냅니다. 대기 중 요청 목록과 실패 기록을 `.ToArray()`로 복사하도록
   수정해 취소 경로와 보고서 기록이 정상 동작하게 했습니다.
3. `truncatedFailureCount`가 저장된 실패건까지 모두 증가시켜, 15건 저장 시
   "생략 15건"으로 잘못 보고했습니다. 50건 상한을 넘어 실제로 생략된 건만
   세도록 수정했습니다.
4. URL 검증 실패 시 보고서의 `labManagerUrl`가 저장소 루트 경로로 기록됐습니다.
   검증 전에는 빈 문자열을 유지하도록 수정했습니다.
5. 실행마다 임의 ID를 만들어 서버의 200대 등록 상한에 5번째 리허설부터 429가
   발생했습니다. `rehearsal-pc-000`~`049` 같은 안정 ID를 사용하도록 수정하고
   병렬 실행 금지를 문서화했습니다.
6. PowerShell 기본 Ctrl+C는 파이프라인을 중단해 `finally` 뒤의 보고서 기록을
   건너뜁니다(재현 완료). `ConsoleCancelEventHandler`에서 `Cancel=true`로 취소
   요청으로 바꾸고, 취소 시 미완료 요청 수와 하드 타임아웃 여부를 보고서에
   기록했습니다. 취소가 정상 완료 루프에서 발생해도 `passed`로 보고되던 문제를
   추가 재현해 `cancelled`/종료 코드 1로 fail-closed 하도록 수정했습니다.

### 10회 자아성찰

요구사항 → API/DTO → 동시성·취소·타임아웃·정리 → 비밀값 → fail-closed →
Windows PowerShell 파서 → 보고서 무결성 → 한국어 문서/영어 스크립트 →
회귀 범위 → 최종 빌드·테스트·파서·JS·YAML·BOM·`git diff --check` 순서로
10회를 수행했습니다. 각 회차에서 발견된 위 두 결함만 수정하고 근거 없는
변경은 반영하지 않았습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release --no-restore`: 경고 0, 오류 0
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`:
  **411개 통과, 0 실패, 0 건너뜀**(신규 16건 포함)
- PowerShell 19개 파일 파서 오류 0, `app.js`/`monitor.js`/`main.js`/`vite.config.js`
  구문 검사 0, `.github/workflows/release.yml` YAML 파싱 성공
- 두 `.iss` 파일 UTF-8 BOM 유지, 샘플 `agent-install.ini` 무-BOM 유지,
  신규 스크립트/테스트 무-BOM
- `git diff --check` 오류 0, 변경 파일 후행 공백 0
- 모의 LabManager 실제 실행: 정상 0, HTTP 5xx 2, 401 4, 전송 실패 3,
  토큰/URL 오류 1, Ctrl+C 취소 1(보고서 생성 확인). 생성된 JSON에 토큰 원문 없음.

### 게시 상태

커밋·태그·Release·버전 변경 없음. `docs/IMPROVEMENT-ROADMAP.md`의 상태도
`예정`으로 유지했습니다.

---

## 2026-11-27 자아성찰·심층 감사 50회, 3차 (고유 결함 13건 수정, v0.1.44 예정)

### 방법

인스톨러 / 스크립트·릴리스 워크플로 / Core·Shared / 에이전트 런타임 /
LabManager 서버·웹 / 문서의 6개 영역을 병렬로 다시 감사했습니다.
코드 검사와 최소 재현으로 입증된 결함만 수정했고, 추정은 반영하지 않았습니다.
문서 영역에서는 새로운 결함이 확인되지 않았습니다.

| 영역 | 확인·수정 건수 |
|---|---:|
| 인스톨러(.iss) | 5 |
| 스크립트·릴리스 워크플로 | 3 |
| Core·Shared | 2 |
| 에이전트 런타임 | 1 |
| LabManager 서버·웹 | 2 |
| 문서 | 0 |
| **합계** | **13** |

### 주요 수정

| 영역 | 수정 내용 |
|---|---|
| 인스톨러 | 서비스 상태 파일 읽기 실패 fail-closed, 토큰 임시 백업 정리 재시도·실패 중단, 명시적 빈 CLI 값 fail-closed, LabManager 첫 설치에서도 외부 토큰 파일 우선, 교사 방화벽 5080 고정 주석 정리 |
| 스크립트·워크플로 | `setup-labmanager-lab.ps1`의 토큰 파일 첫 줄 읽기, `install-agent-msi.ps1` 도움말 예제 첫 줄 읽기, `github-push.ps1` 시크릿 스캔 상한을 파일별로 변경 |
| Core·Shared | `MaxPauseHours` 오버플로 시 작업 실패 대신 일시중지 유지, 재개 시 저장된 `PauseUntil`을 마감 시각으로 해석해 최대 일시중지 시간이 연장되던 문제 수정 |
| 에이전트 런타임 | `sc.exe`의 `WIN32_EXIT_CODE`를 서비스 상태로 오인하던 문제 수정. `STATE` 줄만 파싱해 중지 서비스가 '실행 중'으로 표시되지 않도록 함 |
| LabManager | 상세 체크인 시 `machine_name` 갱신 누락 수정, 교사 StartJob도 에이전트별 활성 작업 500건 상한을 공유 판정으로 적용 |
| 문서 | 결함 없음. 현재 버전·동작 설명과 코드가 일치함을 확인 |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0
- `dotnet test tests\UpdateAgent.Tests\UpdateAgent.Tests.csproj -c Release`:
  **395개 통과, 0 실패, 0 건너뜀**(3차 신규 32건 포함)
- PowerShell 18개 파일 파서 오류 0, `app.js`/`monitor.js` 구문 검사 0,
  `.github/workflows/release.yml` YAML 파싱 성공
- 두 `.iss` 파일 UTF-8 BOM 유지, 샘플 `agent-install.ini` 무-BOM 유지
- `scripts\publish.ps1` → `scripts\build-inno.ps1 -NoPublish` → `scripts\build-msi.ps1` 성공

| 산출물(로컬 검증 빌드) | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.44-x64.exe` | `e7e720cfc43fb41c119e07b20b4096e6f52078abea08c4f43897fed10c092601` |
| `UpdateAgent.LabManager-Setup-0.1.44-x64.exe` | `bf06f302516f4214d0b1a4a396be0e8ead7f628c0677c18b276619b0203d03c5` |
| `UpdateAgent.Agent-0.1.44-x64.msi` | `24b9f8ad056e1f94a1e892d491d8e576244e922122f65a1c1dd0a9f18a2697ec` |

### 게시 상태

커밋·태그·Release는 아직 게시하지 않았습니다. 사용자 승인 후 `v0.1.44`로 게시합니다.

---

## 2026-11-27 CI 환경 의존 테스트 수정 (v0.1.43)

### 원인

`v0.1.42` 태그 푸시 후 GitHub Actions `Test` 단계가 실패했습니다.
`Audit50Round2BuildScriptTests.GithubPush_SecretScanContinuesAfterPerFileCap`이
`.gitignore`로 저장소에 포함되지 않는 `scripts/github-push.ps1`을 항상 읽어
CI 체크아웃에서 `Missing repository file`이 발생했습니다.

### 수정

| 파일 | 수정 |
|---|---|
| `tests/UpdateAgent.Tests/Audit50Round2BuildScriptTests.cs` | 로컬 스크립트가 없으면 `.gitignore`의 제외 항목만 검증하고, 있으면 시크릿 스캔 안전 장치를 검증 |

이미 푸시된 `v0.1.42` 태그와 실패한 워크플로 실행은 변경하지 않았습니다.
동일 버전 재게시 대신 빌드 번호를 올려 `v0.1.43`으로 게시했습니다.

### 검증

- 로컬 `dotnet test tests\UpdateAgent.Tests\UpdateAgent.Tests.csproj -c Release`:
  **363개 통과, 0 실패, 0 건너뜀**

### 게시 상태

`v0.1.43` 커밋·태그·Release를 GitHub Actions로 생성했습니다.
설치 파일 SHA-256은 해당 Release 노트를 기준으로 합니다.

---

## 2026-11-26 자아성찰·심층 감사 50회, 2차 (고유 결함 37건 수정, v0.1.42 예정)

### 방법

인스톨러 / 스크립트·릴리스 워크플로 / Core·Shared / 에이전트 런타임 /
LabManager 서버·웹 / 문서·테스트의 6개 영역을 병렬로 감사했습니다.
코드 실행·재현으로 입증된 결함만 수정했고, 추정은 반영하지 않았습니다.
재부팅/세션 조회 실패는 Core와 런타임 양쪽에서 보고되어 하나의 결함으로 합쳤습니다.

| 영역 | 확인·수정 건수 |
|---|---:|
| 인스톨러(.iss) | 7 |
| 스크립트·릴리스 워크플로 | 7 |
| Core·Shared | 10 |
| 에이전트 런타임(중복 2건 제외) | 6 |
| LabManager 서버·웹 | 4 |
| 문서·테스트 | 3 |
| **합계** | **37** |

### 주요 수정

| 영역 | 수정 내용 |
|---|---|
| 인스톨러 | Agent 서비스 `sc query` 따옴표 수정, INI BOM 원본 바이트 검사, 언인스톨 종료 실패 시 방화벽 변경 전 중단, 토큰 백업 삭제 실패 fail-closed, LabManager 무인 설치에서 `/LabManagerTokenFile=` 교체 인식 |
| 스크립트·워크플로 | 토큰 파일 첫 줄만 읽기, 빌드 스테이징 토큰 검증 순서·실패 정리, 플레이스홀더 2종 거부, 배포 `-Verify`가 `install-agent.cmd` 해시 검증, 시크릿 스캔 파일 간 계속, 릴리스 노트 절단 표시, 64비트 PowerShell 요구, 명시적 빈 토큰 파일 거부 |
| Core·Shared | 재시작 시 in-flight 항목 재큐잉, 체크리스트 손상 시 타 작업 확인 보존, 보조 마커 실패 fail-closed, 무진행 카운터 영속화, `MaxRuntimeHours` 오버플로 제거, 재부팅/세션 조회 tri-state, 비수동 일시정지 고정, 종료를 교사 취소로 오기록하지 않음, WUA `LastError` 확인 불가 처리 |
| 에이전트 런타임 | `--pause-on-user` 정책 반영, 오프라인 백오프 상한 300초, 복구 알림 우선, 오버레이 정지 클라이언트 차단 방지, 설정 확인 실패 시 URL `확인 불가`, StartJob 페이로드의 Maestro 게이트 무효화 차단 |
| LabManager | 대소문자 중복 정책 키 충돌 제거, 에이전트 ID 단일 정규화, 중복 행 마이그레이션, 활성 작업 상한과 숨은 작업 `확인 불가` 표시 |
| 문서·테스트 | 고정 테스트 수 제거, Agent/LabManager 언인스톨 차이 명시, 패치 버전 예시 정정 |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0
- `dotnet test tests\UpdateAgent.Tests\UpdateAgent.Tests.csproj -c Release`:
  **363개 통과, 0 실패, 0 건너뜀**(신규 50건 포함)
- PowerShell 13개 파일 파서 오류 0, `app.js`/`monitor.js` 구문 검사 0,
  `.github/workflows/release.yml` YAML 파싱 성공
- 두 `.iss` 파일 UTF-8 BOM 유지, 샘플 `agent-install.ini` 무-BOM 유지
- `scripts\publish.ps1` → `scripts\build-inno.ps1 -NoPublish` → `scripts\build-msi.ps1` 성공

| 산출물(로컬 검증 빌드) | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.42-x64.exe` | `a41ff16c52b7c9e6696fecbbe6c7eb2a1a318e899831496147952fad1c89ecc4` |
| `UpdateAgent.LabManager-Setup-0.1.42-x64.exe` | `8a98dbd71cbfbde2be10b8997dbc6df3882e81e9f8a6d62ba35d0f6ed9883ae9` |
| `UpdateAgent.Agent-0.1.42-x64.msi` | `da424116dd43cd98c4634cbb21424917b49b2120c9ec3f8e4023fe7faca2126a` |

### 게시 상태

사용자 승인 후 `v0.1.42` 태그를 푸시했으나 CI `Test` 단계가 실패해 Release는 생성되지 않았습니다.
동일 버전을 재게시하지 않고 위 `v0.1.43` 항목에서 재게시했습니다.

---

## 2026-11-26 LabManager 토큰 교체 설치 ACL 실패 수정 (v0.1.41)

### 보고

`Runtime error (at 94:1625): 새 LabManager 토큰을 설정에 반영하지 못해 설치를 중단합니다.
appsettings.json 접근 권한을 제한하지 못했습니다.` 및 "기존 appsettings.json이 언인스톨 과정에서
강제 삭제된다"는 추가 보고가 있었습니다.

### 원인

- `GetCurrentUserSid`가 `cmd /c "whoami.exe" ... > "파일" 2>&1` 형태로 명령을 만들었습니다.
  `cmd.exe`는 인용부호가 2쌍이면 첫/마지막 따옴표를 제거하므로 `whoami` 경로가 깨지고 출력 파일이
  만들어지지 않습니다. 같은 파일의 `IsProcessRunning`은 `/c ""...2>&1"`로 감싸 정상 동작합니다.
  SID를 얻지 못해 `RestrictLabManagerConfigAcl`이 실패했습니다.
- v0.1.39의 토큰 교체 경로는 토큰이 든 백업본 **전체를 삭제**해 `appsettings.json`의 다른 설정까지
  복원되지 않았습니다.

### 수정

| 파일 | 수정 |
|---|---|
| `UpdateAgent.LabManager.iss` | `GetCurrentUserSid`의 `cmd /c` 명령을 이중 따옴표로 감싸 SID 추출 정상화 |
| 위 동일 | `RestrictLabManagerConfigAcl`이 3회 재시도하고, 실패 시 SID/ICACLS 종료 코드를 오류 메시지에 포함 |
| 위 동일 | `SanitizeTokenBackup` 추가: 백업본의 `AdminToken`/`AgentToken` 값만 비우고 나머지 설정은 보존 |
| 위 동일 | 토큰 교체 시에도 sanitize된 백업을 복원해 주소·로깅 등 기존 설정 유지, 이전 토큰 값만 제거 |
| 문서 | `docs/INSTALLER.md`에 ACL 실패 진단·설정 보존 동작 반영 |

### 검증

- 로컬 재현: 기존 형태는 SID 출력 파일이 생성되지 않고, 수정 형태는 SID를 정상 추출
- 동일 `icacls` 인자 로컬 실행 종료 코드 0
- `scripts\build-inno.ps1 -NoPublish` 두 인스톨러 컴파일 성공

---

## 2026-11-26 다음 단계 기능 개선 설계 및 적용

### 설계

`docs/NEXT-STAGE-FEATURES.md`에 4개 영역(토큰·보안 수명주기, 무인 배포·운영 자동화,
대시보드·실시간 모니터링, 오프라인·실패 복구)의 현재 상태·설계·수용 기준을 확정했습니다.
`README.md` 문서 표와 본문에 연결했습니다.

### 적용

| 영역 | 수정 파일 | 적용 내용 |
|---|---|---|
| 토큰·보안 수명주기 | `Auth/TokenAuditLog.cs`(신규), `Auth/AdminTokenStore.cs` | UTC·이벤트·지문만 기록하는 감사 로그(원문 금지, 256 KiB 상한, ACL 제한), 90일 회전 상태(`LastChangedAt`/`RotationDue`/`AuditAvailable`), 저장 실패 시 이전 토큰 복구 및 `rolled-back`, 거부 이벤트는 지문 없이 기록 |
| 무인 배포·운영 자동화 | `scripts/deploy-agents.ps1` | 생성 전 `/api/health` 사전 점검과 토큰 8자·placeholder 검증, `deployment-report.json`(해시만 기록, 원문 금지), `-Verify` 무쓰기 검증 모드, `-SkipPreflight` |
| 대시보드·실시간 모니터링 | `Live/LiveSnapshot.cs`, `wwwroot/monitor.js`, `app.js`, `index.html`, `styles.css` | 90초 기준 `StaleCount`/`IsStale`, `없음`/`확인 불가` 명시, 상태 필터와 검색 결합, 최종 갱신·재연결 횟수 표시, 정상 종료 시에도 재연결 |
| 오프라인·실패 복구 | `Shared/Comms/CheckInRetryPolicy.cs`(신규), `Service/Comms/LabManagerClient.cs`, `Worker.cs` | 순수 C# 지수 백오프(기본 30초 → 최대 300초), 연속 실패·마지막 실패 시각 추적, 토큰/URL 자격증명 마스킹, 복구 후 `오프라인 복구:` 알림 |

### 검증

- `dotnet test tests\UpdateAgent.Tests\UpdateAgent.Tests.csproj -c Release`: **313개 통과, 0 실패**
  (감사 50회 회귀 3개 파일 + 기능 개선 회귀 3개 파일 포함)
- `scripts\*.ps1` 13개 PowerShell 파서 오류 0, 배포 스크립트 기능 테스트(생성→검증 성공,
  설치 파일 1바이트 변조 후 검증 실패, 토큰 원문 비포함, 생성 전 실패 시 산출물 없음)
- `.github/workflows/release.yml` YAML 파싱 성공, `app.js`/`monitor.js` 구문 검사 성공
- 두 `.iss` 파일 UTF-8 BOM 유지

### 릴리스 결과

- 커밋: `b080f8b` (master push 완료), 태그: `v0.1.40`
- 워크플로: `45808236329` 성공 (3m54s)
- Release: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.40

| 산출물 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.40-x64.exe` | `af7a8155ce7a08531da8a6deae821a48bb5d2442af40c8b3f93d781770c4bbff` |
| `UpdateAgent.LabManager-Setup-0.1.40-x64.exe` | `99ac37af5eaff3f87e2fc60febb1f2d3f25b4fea227040d9700c6e9de4e97ab6` |
| `UpdateAgent.Agent-0.1.40-x64.msi` | `7fec45c1d783750dd37ed9ccdb3401cfc078a57e04e170854dcaa36bac48e7c3` |

---

## 2026-11-26 자아성찰·심층 감사 50회 (결함 68건 수정)

### 방법

인스톨러 / 스크립트·릴리스 워크플로 / Core·Shared / 에이전트 런타임 /
LabManager 서버·웹 / 문서의 6개 영역을 병렬로 감사했습니다.
가설이나 추정이 아닌 **코드로 입증된 결함만** 수정했고, 영역별로 신규 회귀 테스트를 추가했습니다.

### 수정 건수

| 영역 | 수정 | 주요 내용 |
|---|---:|---|
| 인스톨러(`.iss`) | 12 | BOM/따옴표 경로 처리, 서비스 복구 실패 fail-closed, 언인스톨 실패 중단, 방화벽 포트 고정, 토큰 동일 값 거부 |
| 스크립트·워크플로 | 12 | 대소문자 구분 태그 검증, 시크릿 정규식, 기존 태그 재사용 차단, INI 토큰 파일 덮어쓰기 방지, BOM 트리밍, 원자적 설정 저장, 포트 범위 검증 |
| Core·Shared | 13 | dry-run 재개/재부팅 플래그, 승인되지 않은 기능 업데이트 차단, Maestro 프로세스 증거, 사전검사 Warn, 동시성, DB 경로, 릴리스 태그 검증 |
| 에이전트 런타임 | 10 | 만료 명령 중복, 토큰·URL·명령 수 검증, 오버레이 DRY RUN/재부팅 경고, ASCII 식별자, IPv6 loopback |
| LabManager·웹 | 11 | 작업 머신명 갱신, 서버 소유 정책 필드 보호, Maestro 게이트, 대소문자 정책 재정의, 토큰 충돌 재검증, WoL MAC 엄격 검증, 대시보드 플래그 |
| 문서 | 10 | 방화벽·서비스 우선순위·기본 토큰·인증 범위·재게시 절차·빌드 선결 조건 등 실제 동작과 불일치 정정 |
| **합계** | **68** | |

### 회귀 테스트

신규 테스트 3개 파일(`Audit50CoreTests.cs`, `Audit50AgentTests.cs`, `Audit50LabManagerTests.cs`)에
영역별 1건씩 총 39개 테스트를 추가했습니다. 최종 `dotnet test` 결과 **291개 통과, 0 실패**입니다.

### 검증

- `dotnet test tests\UpdateAgent.Tests\UpdateAgent.Tests.csproj -c Release`: 291/291 통과
- 두 `.iss` 파일 UTF-8 BOM 유지, `scripts\*.ps1` 13개 PowerShell 파서 오류 0
- `.github/workflows/release.yml` YAML 파싱 성공, `app.js`/`monitor.js` 구문 검사 성공
- `git diff --check`: 공백 오류 없음(CRLF 변환 경고만 존재)

---

## 2026-11-25 토큰 교체 시 기존 토큰 삭제 보강 (v0.1.39)

### 요구사항

"기존 토큰을 삭제하고 새 토큰 기록"을 선택하면 언인스톨이 끝나는 시점에
기존 토큰이 설치 결과에 남지 않도록 반드시 삭제한다.

### 수정

| 파일 | 수정 |
|---|---|
| `installer/InnoSetup/UpdateAgent.LabManager.iss` | 언인스톨 완료 직후 기존 토큰이 든 `appsettings.json` 백업본 삭제 |
| 위 동일 | 런타임 관리자 토큰 재정의 파일(`runtime-admin-token.json`)도 같은 단계에서 삭제 |
| 위 동일 | 삭제 실패 시 설치 중단(fail closed) |
| 위 동일 | 토큰 교체 시에는 백업을 복원하지 않고 릴리스 기본 설정 위에 새 토큰만 기록 |
| 위 동일 | 단계 안내에 기존 토큰 삭제 문구 추가 |
| 버전 4개 소스 | `0.1.38` → `0.1.39` 상향 |

검증: `dotnet test` 252개 통과, `scripts\build-inno.ps1 -NoPublish`, `scripts\build-msi.ps1` 성공.

### 릴리스 결과

- 커밋: `0c562c9`, 태그: `v0.1.39`
- 워크플로: `45609596340` 성공 (4m18s)
- Release: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.39

| 산출물 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.39-x64.exe` | `03ce2c9bb669d0cc7dd6a8fd02ebea89bcb86ec81492f0801b22157bc0fc174c` |
| `UpdateAgent.LabManager-Setup-0.1.39-x64.exe` | `573c5c4a87e385e93d0bcd4e78ef22c96ff0c653ac44b2cacc20036b5b1b2f26` |
| `UpdateAgent.Agent-0.1.39-x64.msi` | `7130f7d56f380d7935ea64e135a893be15a7f1cbe7b6e9011700269a78296aa3` |

---

## 2026-11-25 토큰 교체 시 기존 앱 언인스톨 선행 보강 (v0.1.38)

### 요구사항

업데이트 설치에서 "기존 토큰을 삭제하고 새 토큰 기록"을 선택하면
기존 앱 언인스톨을 반드시 먼저 끝낸 뒤 새 파일 설치를 시작해야 한다.

### 수정

| 파일 | 수정 |
|---|---|
| `installer/InnoSetup/UpdateAgent.LabManager.iss` | 레지스트리 흔적이 없어도 `{app}\appsettings.json`과 `unins000.exe`가 남아 있으면 기존 설치로 인식 |
| 위 동일 | 제거 프로그램을 찾지 못하면 건너뛰지 않고 설치 중단(fail closed) |
| 위 동일 | 언인스톨 완료 로그에 토큰 교체 선택 여부 기록 |
| 위 동일 | 단계 안내 문구에 "언인스톨 완료 후 설치" 순서 명시 |
| 버전 4개 소스 | `0.1.37` → `0.1.38` 상향 |

검증: `dotnet test` 252개 통과, `scripts\build-inno.ps1 -NoPublish`, `scripts\build-msi.ps1` 성공.

### 릴리스 결과

- 커밋: `2bab9c7`, 태그: `v0.1.38`
- 워크플로: `45599512916` 성공 (4m57s)
- Release: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.38

| 산출물 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.38-x64.exe` | `de801f7aa931d98314b279989d6263260aa767771f439396a606cc6614547d86` |
| `UpdateAgent.LabManager-Setup-0.1.38-x64.exe` | `49bec231388229f732c75e7fdc7567f7100173748b93ba73b0cd2b41c73d44ff` |
| `UpdateAgent.Agent-0.1.38-x64.msi` | `d966d56186dfecdafc859fd22df45cc8fdf52726b3bac69281053e027c32296b` |

---

## 2026-11-25 LabManager 토큰 교체 설치 실패 추가 대응 (v0.1.37 게시)

### 배경

 교사가 기존 LabManager를 업데이트하면서 "기존 토큰을 삭제하고 새 토큰 기록"을 선택하면
 설치가 토큰 반영 단계에서 중단된다는 보고가 반복됐다. 대소문자 불일치 수정(`1291fca`)에
 더해 설치를 막을 수 있는 나머지 경로를 보강했다.

### 수정

| 파일 | 수정 |
|---|---|
| `installer/InnoSetup/UpdateAgent.LabManager.iss` | `CopyFile`가 유지한 읽기 전용 속성을 토큰 저장/설정 복원 전에 해제 |
| 위 동일 | 토큰 적용 실패 원인을 오류 창 메시지에도 표시(`LastTokenApplyError`) |
| 위 동일 | 첫 설치·교체 경로의 모든 실패 지점에 원인 문구와 로그 기록 |

### 검증

- `scripts\build-inno.ps1 -NoPublish`: 두 Setup 인스톨러 컴파일 성공.
- 로컬 `-NoPublish` 빌드는 시크릿이 내장되지 않아 게시 산출물과 해시가 다르다.

### 릴리스 결과

- 커밋: `e81f78e` (master push 완료), 태그: `v0.1.37`
- 워크플로: `45594195574` 성공 (8m24s)
- Release: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.37

| 산출물 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.37-x64.exe` | `83a3d3788bb26fcde2a8f8fc039fc81fa18d808123a1373d46249c5378bb5d38` |
| `UpdateAgent.LabManager-Setup-0.1.37-x64.exe` | `7e5b3aff4e4f6bafcef6f30287380039508dfba74a0aadda94af7be450bcb5ca` |
| `UpdateAgent.Agent-0.1.37-x64.msi` | `d4202dcdf309ee497a7811523437e9e8fa723fc33635c68e43a29a3cf806a04d` |

---

## 2026-11-24 표시 데이터 실제 소스 감사

### 배경

대시보드·실시간 모니터·학생용 앱·오버레이에서 실제 값 대신 추정값이나 잘린 목록이
표시되는 경로를 찾아 실제 데이터 소스로 연결했습니다. 확인된 결함만 수정했습니다.

### 확인된 결함과 수정

| 영역 | 결함 | 수정 |
|---|---|---|
| 개요 API | `CompletedJobs`/`FailedJobs`를 최근 200건에서 집계 | 전체 테이블 `CountFinishedJobsAsync` 사용 |
| 실시간 모니터 | `AttentionCount`를 최근 100건에서 집계해 오래된 대기 작업이 0으로 표시 | 전체 활성 작업 `CountAttentionJobsAsync` 사용 |
| 에이전트 목록 | IP가 없으면 `agentId` 앞 13자를 IP처럼 표시 | `IP 주소 없음`으로 명시 |
| 작업 상세 | KB 번호가 없으면 `KB-` 표시 | `KB 번호 없음`으로 명시 |
| 에이전트 목록 | 종료된 작업도 "현재 작업"에 표시 | 활성 상태만 표시 |
| 작업/감사 목록 | 60건을 받아 40/25건만 표시하면서 캡션은 60건으로 안내 | 받은 데이터를 모두 표시 |
| 업데이트 확인 | 조회 실패 시 `LatestVersion`을 현재 버전으로 채움 | 빈 값 반환 |
| 오버레이 | 에이전트가 보고한 실제 `Phase` 대신 상태별 일반 문구 표시 | 실제 단계 우선, 없을 때만 상태 문구 |
| 런처 오류 안내 | `change-me-*` 기본 토큰만 안내 | `sample-*`도 포함 |
| Dry-run | 시뮬레이션 설치를 `설치 N건`으로 표시 | `IsDryRun` 플래그와 `DRY RUN` 문구로 구분 |
| WU 사용 중 | 확인 실패를 `false`(유휴)로 보고 | `WuBusyProbeFailed`로 "WU 확인 실패" 표시 |
| Maestro 감지 | 감지 실패를 `NotInstalled`로 보고 | `DetectionFailed`로 "확인 실패" 표시, API·대시보드 시작 확인 게이트 유지 |
| 실시간 작업 목록 | 최근 100건만 담아 활성 작업이 "없음"으로 표시 | 전체 활성 작업을 추가해 표시 |
| 디스크 여유 공간 | 조회 실패를 `0MB`로 보고 | `-1`을 보내 "확인 불가"로 표시 |
| 노트북 감지 | WMI 조회 실패를 "데스크톱"으로 단정 | `LaptopDetectionFailed`로 "확인 불가" 표시 |
| 문서 | 현재 테스트 수를 195개/244개로 안내 | 실제 결과인 252개로 갱신 |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests\UpdateAgent.Tests\UpdateAgent.Tests.csproj -c Release`: 252개 통과, 실패 0, 건너뜀 0.
- `node --check app.js`, `node --check monitor.js`: 구문 오류 없음.
- `scripts\publish.ps1`, `scripts\build-inno.ps1 -NoPublish`, `scripts\build-msi.ps1`: 성공.
- 회귀 테스트 추가: 전체 테이블 집계 2건, 조회 실패 버전 1건, 오버레이 단계 2건,
  Dry-run 플래그 저장 1건, Maestro 감지 실패 구분 1건, 스냅샷 플래그 전달 1건.
  기존 스냅샷 테스트를 100건 초과 활성 작업 포함으로 강화.

최종 표시 데이터 수정 이후 로컬 산출물 SHA-256(게시 전 상태, 시크릿 없는 빌드):

| 파일 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.37-x64.exe` | `67803f50c644aacab151a0407e37bec42ecbcaf6fd7adb3e01624c710d0f05f7` |
| `UpdateAgent.LabManager-Setup-0.1.37-x64.exe` | `f5cc605cc1dd66fd04cffe240c11890bf8a62343b9ec188d8f1d638d362ff2a0` |
| `UpdateAgent.Agent-0.1.37-x64.msi` | `effa242b9f0a84eb3c6b5edc16fa9db56ea0c4dcd3b85c83f806ff2d0325296d` |

### 남은 작업

- 실 PC에서 토큰 교체 설치 로그를 확보한 뒤 v0.1.37 게시 여부 결정.

---

## 2026-11-24 LabManager 토큰 교체 설치 실패 분석 및 v0.1.37

### 배경

v0.1.36 LabManager Setup에서 기존 설치를 업데이트하며 토큰 선택 화면의
"기존 토큰을 삭제하고 새 토큰 기록"(내장 토큰)을 선택하면
`Runtime error ... 새 LabManager 토큰을 설정에 반영하지 못해 설치를 중단합니다.`가 발생했습니다.

### 자아성찰 감사 결과

| 회차 | 영역 | 확인 내용 | 조치 |
|---|---|---|---|
| ① | 실패 지점 추적 | 오류는 `UpdateAgent.LabManager.iss`의 `ApplyReplacementLabManagerTokens` 반환 `False` | 단계별 로그 추가 |
| ② | 키 검색 규칙 | `HasUsableLabManagerConfig`는 소문자 변환 후 `"admintoken"`을 찾는데, `SetJsonStringValueAnywhere`는 원본에서 대소문자를 구분해 `"AdminToken"`을 찾음 | `FindTextNoCase` 도입(원본 인덱스 유지) |
| ③ | 주석 정합성 | `PrepareToInstall` 주석은 "교체는 외부 토큰 파일만 사용"이라 했지만 코드는 없으면 내장 토큰을 사용 | 주석 정정 |
| ④ | 첫 설치 경로 | 같은 실패 지점에 진단 로그가 없어 원인 추적 불가 | 대칭 로그 추가 |
| ⑤ | 패키징/버전 | 4개 버전 소스와 문서 예제가 v0.1.36으로 고정 | v0.1.37로 일괄 상향 |

### 수정

- `FindTextNoCase`: `CompareText`로 원본 인덱스를 유지하며 대소문자 무관 검색.
  토큰 값에 유니코드가 있어도 위치가 밀리지 않음.
- `SetJsonStringValueAnywhere`: 위 함수를 사용해 `AdminToken`/`AgentToken` 키를 찾음.
- 토큰 반영 함수 2곳에 단계별 `Log` 추가(런타임 재정의 삭제, 설정 읽기, 키 누락, 쓰기 실패).

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test ... -c Release --no-build`: **244개 통과**, 실패 0, 건너뜀 0.
- `scripts\publish.ps1`, `scripts\build-inno.ps1 -NoPublish`, `scripts\build-msi.ps1`: 성공.
  Inno Setup 6.7.1에서 `CompareText` 지원 확인.
- 버전 4개 소스와 문서 예제: `0.1.37` 일치.

토큰 교체 수정 직후 로컬 산출물 SHA-256(이후 표시 데이터 수정으로 해시가 바뀜):

| 파일 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.37-x64.exe` | `eb347ef42ec10c8c873885bee6c2703969562ba384203abd49230d77cea8ee04` |
| `UpdateAgent.LabManager-Setup-0.1.37-x64.exe` | `eb8c2faa0ae8272669b9272546b449235f5f2dc108114e68c905013280ac0aa9` |
| `UpdateAgent.Agent-0.1.37-x64.msi` | `aefcd7c3343ac220d2f7e12231bfce5db0b72d0e098c1c0700057899612dc9e0` |

로그 확보 및 재현 확인 전이므로 게시 여부는 결정하지 않습니다.

---

## 2026-11-24 순수 DLL 5회 반복 감사 및 v0.1.36

### 배경

`UpdateAgent.Guards.dll` 도입(v0.1.35) 이후 기능 중 순수 DLL로 만들면 좋은 기능과
기존 DLL/라이브러리의 오류·개선점을 5회 반복 감사했습니다. 회차별 영역은
①Guard DLL 자체 ②Core DLL ③UI DLL ④LabManager DLL ⑤패키징·문서로 나누어
병렬로 코드 근거를 확인했습니다. 확인된 결함만 수정했고 화장품성 변경은 배제했습니다.

### 회차별 결과

| 회차 | 영역 | P0 | P1 | P2 |
|---|---|---|---|---|
| ① | Guard DLL 자체 | 0 | 0 | 5 |
| ② | Core DLL | 0 | 2 | 3 |
| ③ | UI DLL | 0 | 1 | 6 |
| ④ | LabManager DLL | 0 | 5 | 다수 |
| ⑤ | 패키징·문서 | 0 | 0 | 3(누락 3, 검증기 1, 잔여 산출물 1) |

### 결정

- 하위 호환 버그 수정과 공통 규칙 추가이므로 PATCH 올림(`0.1.35` → `0.1.36`).
- 새 규칙도 외부 NuGet 의존성·OS 전용 API 없는 순수 C# DLL에만 추가했습니다.
  ACL/파이프/WUA/WPF/방화벽은 기존 프로젝트에 유지했습니다.

### 주요 변경

| 영역 | 파일 | 내용 |
|---|---|---|
| Guard 규칙 보강 | `src/UpdateAgent.Guards/TokenGuard.cs`, `UrlGuard.cs`, `UtcClock.cs` | 앞의 BOM만 제거, 빈 토큰 fail-closed, 비교 시간 문구 정정, URL 경로 결합, 시각 파싱 엄격화 |
| 신규 순수 규칙 | `VersionGuard.cs`, `TextGuard.cs`, `JobStateRules.cs`, `JobIdGuard.cs`, `ProgressGuard.cs`, `WindowSizeGuard.cs` | 버전/ID/상태/진행률/창 크기 규칙 단일 정의 |
| Core 일원화 | `UpdateJobRunner.cs`, `SqliteJobStore.cs`, `UpdateScanner.cs` 외 | UTC 저장, `ForExecution` 검색 적용, `WuBusyWaitMinutes` 연결, ID/진행률/상태 규칙 위임 |
| 공유 DTO | `Shared/Models/*`, `Shared/Updates/*` | 기본 시각 UTC화, 종료 상태/버전 판정 DLL 위임 |
| LabManager | `AgentCheckInHandler.cs`, `JobStateGuard.cs`, `LabStore.cs`, `LiveSnapshot.cs`, `CheckinGateRegistry.cs`, `UpdateCheckService.cs` | 체크인 검증 순서·ack, 결과/감사 상한, 미래 시각 clamp, 에이전트 수 상한, 활성 작업 전체 집계, 캐시·게이트 정리 |
| UI | `MainWindow.xaml.cs`, `LabManagerServer.cs`, `DesktopSettings.cs`, `BrowserLauncher.cs` | 훅 설치 실패 보고, stale notice 제거, health URL 통일, 시작 실패 정리, 창 크기 clamp |
| 패키징·문서 | `build-inno.ps1`, `build-msi.ps1`, `docs/PURE-DLL.md`, `docs/RELEASE.md`, `docs/MSI.md`, `docs/DEPLOYMENT.md` | 필수 DLL 검증, 5회 감사 표·cross-link·버전 예제 갱신 |
| 테스트 | `GuardsLibraryTests.cs`, `JobStateGuardTests.cs`, `Audit25LabManagerTests.cs` | 신규 규칙와 회귀(내부 BOM, 미래 시각, 대량 배치 ack, 감사 절단) 보강 |

### 검증 (로컬 중앙 빌드 기준)

- `dotnet build UpdateAgent.sln -c Release --nologo`: 경고 0, 오류 0.
- `dotnet test ... -c Release --nologo`: **244개 통과**, 실패 0, 건너뜀 0(기존 230 + 신규 14).
- `scripts\publish.ps1`, `scripts\build-inno.ps1 -NoPublish`, `scripts\build-msi.ps1`: 성공.
- 실 PC 설치/토큰 교체/50대 동시 체크인·감사·SSE 부하 검증: **미실행**(환경 없음).

로컬 산출물 SHA-256(게시 전 상태, 시크릿 없는 빌드):

| 파일 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.36-x64.exe` | `0d36e194a044011bf68e2829dd07eaaaed129775de1023371ac34aace8fe2604` |
| `UpdateAgent.LabManager-Setup-0.1.36-x64.exe` | `f36453108039d3bb23b6f2c752a2e78b26e71a0e0e4daa9633123be450d1040d` |
| `UpdateAgent.Agent-0.1.36-x64.msi` | `3376cf87ed909890c39e16b254cef7df5628ba4d89c7a20a0ed384761f6b8f79` |

### 게시 결과

사용자 승인 후 master에 3개 커밋(v0.1.34·v0.1.35·v0.1.36)을 푸시하고 lightweight 태그
`v0.1.36`을 커밋 `c04664e`에 만들었습니다. 태그 푸시로 워크플로 `45379783041`이 실행되어
4분 54초 만에 성공했고, 시크릿 3개가 모두 설정되어 첫 설치 토큰 내장과 `containsSecrets`
검증을 통과했습니다. 게시 자산은 설치 파일 3개뿐입니다.

| 파일 | SHA-256 (게시 자산) |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.36-x64.exe` | `567970df9cbdcc5c4118161f3d80ebc8602175c7b54c3b04577395f623886f9b` |
| `UpdateAgent.LabManager-Setup-0.1.36-x64.exe` | `eab4ef179d6d70ebedb2d5f86ae9d0851a9456aa2fba0811e4c0701ddce7fbdf` |
| `UpdateAgent.Agent-0.1.36-x64.msi` | `2c71194d6c0c9f6421ed81200117b3277c7a3fb4ed2581490e227a8616c00d55` |

게시 자산은 CI에서 `UPDATEAGENT_*` 시크릿을 내장해 빌드되므로 위의 시크릿 없는 로컬 빌드 해시와 다릅니다.

- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.36
- 성공 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45379783041

---

## 2026-11-24 순수 창작 공통 Guard DLL 도입 및 v0.1.35

### 배경

기존 기능 중 여러 프로젝트가 중복 사용하고 보안에 직접 영향을 주는 규칙을 찾고,
기존 DLL 산출물의 오류·개선점을 점검했습니다. 그 결과 토큰 규칙·브라우저 URL 규칙·UTC 시각 규칙을
외부 패키지 의존성 없는 자체 제작 DLL로 분리하는 것이 적합하다고 판단했습니다.

### 결정

- 새 프로젝트 `src/UpdateAgent.Guards`(`net10.0`, `PackageReference` 없음)를 만들고
  `UpdateAgent.Guards.dll`을 솔루션에 등록했습니다.
- DLL에는 순수 함수만 둡니다. ACL(`icacls`), 명명 파이프, WUA, WPF 훅, 방화벽은 기존 프로젝트에 유지합니다.
- 버전 판정: 하위 호환 버그 수정과 내부 공통 기능 추가이므로 PATCH 올림(`0.1.34` → `0.1.35`).

### 주요 변경

| 영역 | 파일 | 내용 |
|---|---|---|
| 새 DLL | `src/UpdateAgent.Guards/*` | `TokenGuard`(정규화·기본값·고정 시간 비교), `UrlGuard`(스킴/호스트/브라우저 주소), `UtcClock`(UTC 통일) |
| 연결 | `UpdateAgent.sln`, 4개 `csproj` | Shared·LabManager·LabManager.Desktop·테스트가 DLL 참조 |
| 공통 규칙 | `UpdateAgentConstants.cs`, `GitHubReleaseChecker.cs` | 기본 토큰 판별·외부 URL 검증을 DLL에 위임 |
| LabManager | `Program.cs`, `TokenAuthMiddleware.cs`, `UtcTimestamps.cs` | 시작 검증·고정 시간 비교·UTC 어댑터를 DLL에 위임 |
| 토큰 저장 | `Auth/AdminTokenStore.cs` | 런타임 override가 에이전트 토큰과 같으면 저장/로드 모두 거부, 최소 길이 적용, 내용 해시로 재기록 감지 |
| 런처 | `DesktopSettings.cs`, `BrowserLauncher.cs` | 설정 로드와 `--app=` 전달 전 URL 2중 검증 |
| 문서 | `docs/PURE-DLL.md`, `README.md`, `docs/DEPLOYMENT.md`, `docs/RELEASE.md`, `docs/MSI.md` | 동작 원리·호출부·기존 DLL 점검 결과 기록 및 등록, 버전 예제 갱신 |
| 테스트 | `tests/UpdateAgent.Tests/GuardsLibraryTests.cs` | 규칙 8건 + 토큰 충돌·짧은 override·동일 크기 재기록·안전하지 않은 URL 회귀 6건 |

### 기존 DLL 점검 결과

- Git 추적 DLL 없음; 로컬 자체 DLL 24개는 모두 당시 `0.1.34`이며 게시/스테이징 중복은 정상.
  오래된 `bin\Debug` DLL(`0.1.33`, `0.1.14`)는 로컬 잔해로 배포 대상이 아님.
- P1 1건 수정: 런타임 관리자 토큰을 에이전트 토큰과 같게 하면 학생 토큰으로 관리자 API 호출 가능.
- P2 3건 수정: 짧은 override 토큰 허용, 같은 크기·수정 시각 재기록 미감지, 대시보드 URL 스킴 미검증.
- P2 잔여: PowerShell 기본 토큰 목록 중복, `GitHubReleaseChecker` 기본 생성자의 비엄격 호환 모드,
  공유 DTO의 로컬 시각 기본값, Authenticode 미서명. `docs/PURE-DLL.md`에 기록.

### 검증 (로컬 중앙 빌드 기준)

- `dotnet build UpdateAgent.sln -c Release --nologo`: 경고 0, 오류 0.
- `dotnet test ... -c Release --nologo`: **230개 통과**, 실패 0, 건너뜀 0(기존 216 + 신규 14).
- `scripts\publish.ps1`: 5개 게시 폴더 모두 `UpdateAgent.Guards.dll`(8,704B) 포함.
- `scripts\build-inno.ps1 -NoPublish`: Agent/LabManager 설치 exe 컴파일 성공, `containsSecrets=false`.
- `scripts\build-msi.ps1`: MSI 빌드·ICE 검증 성공, `containsSecrets=false`.
- 실 PC 설치/토큰 교체/50대 부하 검증: **미실행**(환경 없음).

로컬 산출물 SHA-256(게시 전 상태, 시크릿 없는 빌드):

| 파일 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.35-x64.exe` | `c7b546189d1de8a4c2d939a7043490d23d52aec268b271e1d945f4f421ddb05e` |
| `UpdateAgent.LabManager-Setup-0.1.35-x64.exe` | `46519411f0f26d4f02ce69fd49b85286180d9cd9aff9d5ec7eebbe36dee38b9b` |
| `UpdateAgent.Agent-0.1.35-x64.msi` | `04b220e598c8dda8ecb4812115b02054240d6300551f5de5364f64f0d1121824` |

커밋/태그/릴리스 게시: 사용자 승인 후 진행. 게시 완료 전에는 결과를 기재하지 않습니다.

---

## 2026-11-24 자아성찰 25회 감사 및 v0.1.34

### 배경

v0.1.33 릴리스 이후 설치 관리자, 스크립트/CI, 에이전트 런타임, LabManager 런타임,
문서/UI 다섯 영역을 **각 5회씩, 총 25회** 자아성찰 심층 감사를 수행했습니다.
목적은 토큰 교체 선택 도입 후 남은 경계 조건을 정리하고, 재사용/교체 의미를 설치 관리자·스크립트·
런타임·문서/UI에 일관되게 반영하는 것입니다. 과거 로그의 '업데이트에서 내장 토큰 미사용' 설명은
**재사용 경로에만 해당**하며, v0.1.33 이상에서는 교체 선택 시 릴리스 내장 토큰을 사용합니다.
아래 건수는 최초 감사 기준이며, 교차 보완으로 추가된 항목은 주요 수정란에 함께 반영했습니다.
검증 결과와 로컬 산출물 정보는 중앙 빌드 기준으로 기입합니다.

### 수정 내역 (25회)

| 영역 | 라운드 | P1 | P2 | 주요 수정 |
|---|---:|---:|---:|---|
| 설치 관리자 | 5회 | 5 | 4 | 재사용/무인 업그레이드는 기존 토큰·URL 유지(내장 토큰 무시), 교체는 릴리스 내장 토큰 기본·명시한 외부 토큰 파일 우선·URL 미지정 시 기존 URL 유지; `agent.json`은 ACL 적용 후 원자 기록; LabManager 토큰 파일 ACL 제한과 런타임 재정의 삭제 fail-closed; 설정 백업본은 토큰 적용 성공 뒤 삭제; 학생 MSI 인바운드 방화벽 규칙 제거; 안내 문구에 `change-me-*`와 `sample-*-replace-before-pilot` 함께 표기 |
| 스크립트/CI | 5회 | 5 | 7 | 패키지 재생성 시 오래된 토큰 복사본 정리; `-DryRun`에서 git config 변경 제거; 명시한 빈 토큰 파일은 환경 변수 폴백 없이 실패; PowerShell 5.1에서 ISCC 탐지 안전; 모든 작업 디렉터리에서 dotnet tool 매니페스트 탐지; 이전 태그 이후 커밋으로 릴리스 노트 생성; 태그 직접 조회로 릴리스 존재 확인; 두 에이전트 토큰 시크릿 동일 검증; LabManager 관리자/에이전트 토큰 상이 강제 |
| 에이전트 런타임 | 5회 | 2 | 3 | 명령 결과 포이즌 큐 수정(체크인마다 ID별 결과 반환, 수락/거부 ID 모두 확인); 대기 명령 결과 영속화·복원; `ApplyPolicy`에서 Maestro 확인 강제; 오버레이 파이프 읽기 상한; 원시 예외 텍스트를 학생 화면에 노출하지 않음 |
| LabManager 런타임 | 5회 | 2 | 6 | 체크인 200 응답에 ID별 결과 포함; 관리자 토큰 재정의 파일 변경 시 재로드; UTC 타임스탬프 일관성; `completed_at` 서버 권위; 시작 시 관리자/에이전트 토큰 동일 값 거부; 보존 정리·gate 상한 정리·감사 로그 스팸 상한·SSE 연결 상한; GitHub 릴리스 URL 스킴/호스트 검증; 설치/서버 시작 전 토큰 교체 안내; 토큰 입력 `aria-label` 추가 |
| 문서/UI | 5회 | 5 | 8 | 재사용/교체 토큰 서술 정합성 정정(README, INSTALLER, DEPLOYMENT, PILOT, AI WORK 지침, 샘플 INI); 현재 버전 예제 `0.1.34` 반영; 릴리스 체크리스트에 시크릿 일치·토큰 상이·이전 태그 노트·학생 방화벽·UTC 확인 추가 |

### 검증 (로컬 중앙 빌드 기준)

- `dotnet build UpdateAgent.sln -c Release --nologo`: 경고 0, 오류 0.
- `dotnet test tests\UpdateAgent.Tests\UpdateAgent.Tests.csproj -c Release --nologo`: **216개 통과**, 실패 0, 건너뜀 0.
- PowerShell 파서: 일반 스크립트 18개와 `release.yml`의 `run` 블록 4개 모두 파싱 오류 없음; YAML `safe_load` 통과.
- Inno Setup 6로 Agent/LabManager 설치 exe 컴파일 성공; 두 `.iss`의 UTF-8 BOM(`239 187 191`)과 샘플 INI의 무-BOM 유지.
- MSI 빌드 및 `dotnet wix msi validate` 통과(ICE60 제외); WiX 방화벽 확장 참조 제거 확인.
- 버전 4개 파일 일치: `Directory.Build.props`, 양쪽 `.iss` fallback, `.wixproj` fallback 모두 `0.1.34`.
- `git diff --check`: 공백 오류 0(개행 정규화 안내만 있음).
- 시크릿 검사: 추적 파일 173개 중 이메일 형식 문자열 0건; 토큰 유사 리터럴 8개 파일은 모두 샘플/테스트 픽스처·식별자였으며, 로컬 설치 토큰과의 일치 0건; `build-info.json`의 `containsSecrets`는 `false`.
- 토큰 교체 경로 실제 설치 재확인, 50대 동시 체크인·감사·SSE 부하 확인: **파일럿 필요**.
- 커밋/태그/릴리스 게시: 사용자 승인 후 진행. 게시 완료 전에는 결과를 기재하지 않음.

로컬 산출물 SHA-256(시크릿 없는 빌드, 게시용 자산과 동일한 파일):

| 파일 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.34-x64.exe` | `9434e0be132fe623ef1372aef3b1b1a6b4dba44ad7c44bfbcfdd841123dcc749` |
| `UpdateAgent.LabManager-Setup-0.1.34-x64.exe` | `f95869612a5615f16167262cbd4c8d8be66dd342f8d634f489c526f47f191613` |
| `UpdateAgent.Agent-0.1.34-x64.msi` | `8be4cee88f0577133a3feaed14b4344bc751a66d095fd0bd50fcd03ed9401e32` |

### 향후 개선점

1. (높음) 코드 서명 인증서 도입과 SmartScreen 신뢰 구축 — 미서명 경고로 학생 배포가 지연되는 문제 해소.
2. (높음) 토큰 교체(재사용/교체/무인/빈 파일) 경로의 파일럿 재검증 — 내장 토큰과 외부 토큰 우선순위를 실제 PC에서 확인.
3. (높음) 인스톨러 통합 테스트 자동화 — 재사용·교체·빈 토큰·ACL 실패·백업 복원 실패 시나리오를 CI에서 재현.
4. (중간) 구조화 텔레메트리 도입과 보존 기간/감사 스팸 상한 튜닝 — 실측 데이터로 정리 주기 결정.
5. (중간) LabManager HTTPS 적용 및 내부 CA 배포 — 관리자 토큰과 대시보드 트래픽 보호.
6. (중간) 시크릿 로테이션 런북 — 내장 토큰/외부 토큰/대시보드 변경 절차와 검증 순서 문서화.
7. (낮음) MSI와 Inno의 바로가기·방화벽 동작 패리티 — 두 배포 경로의 사용자 경험 차이 축소.
8. (낮음) 50대 기준 체크인/감사/SSE 레이트 리밋 튜닝 — 상한 값의 근거를 부하 테스트로 보강.

---

## 2026-11-24 — 교체 선택 시 릴리스 내장 토큰 사용 (v0.1.33)

v0.1.32 파일럿에서 **기존 토큰을 삭제하고 새 토큰 기록**을 선택하면 `/LabManagerTokenFile=` 또는
`/AgentTokenFile=`을 요구해 설치가 중단됐습니다. 질문 화면에서는 파일을 묻지 않으면서 실제로는
명령줄 인자가 필요한 UX 불일치가 원인입니다. 선택한 방식대로 교체 시 릴리스 내장 토큰을 사용하도록
바꿨습니다.

- LabManager: `LoadBundledLabManagerTokens`로 내장 두 줄을 공통 검증하고, 첫 설치와 교체 선택
  업데이트가 같은 함수를 사용합니다. `/LabManagerTokenFile=`을 주면 외부 파일이 우선합니다.
- Agent: 교체 선택 시 내장 `agent-token.txt`를 사용합니다. 새 URL/토큰 파일이 없으면 기존
  `agent.json`의 `LabManagerUrl`을 유지해 토큰만 교체합니다.
- 교체용 토큰이 비어 있거나 샘플/기본 값이면 여전히 설치 전에 fail-closed로 중단합니다.
- 재사용 선택과 무인 설치는 기존 동작(내장 토큰 미사용)을 유지합니다.
- 대시보드에서 토큰을 변경했다면 교체 선택 시 릴리스 빌드 시점 값으로 되돌아가므로 주의가 필요합니다.
- 버전은 4개 버전 파일을 `0.1.33`으로 동기화했습니다.

### 검증

- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: **195개 통과**.
- `.\scripts\publish.ps1`, `.\scripts\build-inno.ps1 -NoPublish`: Inno Setup 6 컴파일 성공.
- 로컬 산출물은 검증 후 삭제했습니다. 실제 선택 화면은 파일럿 환경에서 재확인 필요.

### 게시 결과

수동 실행 `45343905348`이 성공했고, 태그 `v0.1.33`은 커밋 `3a1bfbe`를 가리킵니다.
빌드 로그에서 첫 설치 토큰 내장과 `containsSecrets` 검증을 확인했습니다.

| 파일 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.33-x64.exe` | `7050ced82c5270e4157c2f446d86b95d3441f6c501ef4c345ec55342b254087a` |
| `UpdateAgent.LabManager-Setup-0.1.33-x64.exe` | `db3c4748e86056b3a0d4f5bcd6e92f9f161a003953193f1804976e75286bc333` |
| `UpdateAgent.Agent-0.1.33-x64.msi` | `323f341d1583faa5c86a55409b695c4094823f892392a7f49be1cc8fba1fdcd0` |

- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.33
- 성공 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45343905348

---

## 2026-11-24 — 업데이트 설치 시 기존 토큰 처리 선택 (v0.1.32)

기존 설치가 있는 PC에서 인스톨러를 다시 실행하면 **기존 토큰 처리** 화면이 표시됩니다.
기본값은 `기존 토큰을 백업해 재사용 (권장)`이고, `기존 토큰을 삭제하고 새 토큰 기록`을
선택하면 새 토큰 파일을 반드시 지정해야 합니다.

| 제품 | 화면 표시 조건 | 교체 시 필요한 입력 |
|---|---|---|
| Agent | 유효한 기존 `agent.json`이 있을 때 | `/AgentTokenFile=<파일>` 또는 `agent-install.ini`의 `AgentTokenFile` |
| LabManager | 이전 설치 흔적이 있을 때 | `/LabManagerTokenFile=<파일>`(1행 AdminToken, 2행 AgentToken) |

- 무인 설치(`/VERYSILENT`)는 화면을 건너뛰고 재사용 기본값을 유지합니다.
- 첫 설치도 화면을 건너뛰고 기존 규칙(첫 설치 전용 내장 토큰)을 사용합니다.
- 교체를 선택했지만 토큰 파일이 없거나 비었거나 샘플/기본 값이면, 기존 설치를 제거하거나
  파일을 교체하기 **전에** 설치를 중단합니다.
- 재사용 선택 시에는 기존 설정을 백업·복원한 뒤 URL/경로만 갱신합니다. 교체 선택 시에는
  백업에서 복원된 `appsettings.json`의 두 토큰만 새 값으로 바꾸고, 남아 있는 런타임
  관리자 토큰 재정의 파일을 제거해 새 토큰이 즉시 적용되도록 합니다.
- 버전은 `Directory.Build.props`, Inno `.iss` 2개, WiX `.wixproj`를 `0.1.32`로 동기화했습니다.

### 검증

- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: **195개 통과**.
- `.\scripts\publish.ps1`, `.\scripts\build-inno.ps1 -NoPublish`: Inno Setup 6 컴파일 성공.
- 비밀값이 없는 로컬 산출물은 검증 후 삭제했습니다. 실제 설치 화면은 파일럿 환경에서 확인 필요.

### 게시 결과

수동 실행 `45339435193`이 성공했고, 태그 `v0.1.32`는 커밋 `c2edea8`을 가리킵니다.
빌드 로그에서 첫 설치 토큰 내장과 `containsSecrets` 검증을 확인했습니다.

| 파일 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.32-x64.exe` | `51e43ce999187109f1d950f07b57a91bdbb6442daf51e13832a24d4a13830f8d` |
| `UpdateAgent.LabManager-Setup-0.1.32-x64.exe` | `424adfa0a3dd6958af92eb529d94c82e4e927f8e811cd0daa3b0433df67a993c` |
| `UpdateAgent.Agent-0.1.32-x64.msi` | `7cb3638b98947e4f18eb64d7fbef50ee73a74d89b7f6eaaccd8946f4c87d8c34` |

- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.32
- 성공 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45339435193

---

## 2026-11-23~24 — 자아성찰 20회 반복 심층 감사 및 결함 수정 (v0.1.31)

### 배경

v0.1.30 릴리스와 파일럿 1차 문제 대응 후 설치 관리자, 스크립트/CI, 에이전트 런타임,
LabManager 런타임, 문서/UI 다섯 영역을 **4회씩 순회해 총 20회** 자아성찰을 수행했습니다.
발견된 결함은 모두 코드·테스트·문서에 반영하고 `v0.1.31`로 게시했습니다.

### 수정 내역 (20회)

| 회차 | 영역 | 확인한 결함과 조치 |
|---:|---|---|
| 1 | 설치 관리자 | 기존 `agent.json`이 있어도 URL/토큰이 비어 있거나 샘플이면 업그레이드를 허용하던 문제 → 저장된 설정도 동일하게 검증 |
| 2 | 설치 관리자 | 토큰 파일 없이 URL만 바꾼 업그레이드에서 내장 토큰이 새 설정을 덮을 수 있던 문제 → `ReadExistingAgentToken`으로 기존 토큰 보존, 요청 URL만 반영 |
| 3 | 설치 관리자 | BOM이 있는 `agent-install.ini`가 명령줄 인자 때문에 조용히 무시되던 문제 → 명령줄 키가 있어도 BOM/형식 오류면 중단 |
| 4 | 설치 관리자 | 학생 PC에 인바운드 방화벽 규칙을 만들고 MSI uninstall `3010/1641`을 실패로 처리하던 문제 → 인바운드 규칙 제거, 재시작 요청은 성공으로 처리하고 설치 계속 |
| 5 | 스크립트/CI | 오래된 환경 변수 토큰이 명시적 `-AgentTokenFile`보다 우선하던 문제 → 명시적 파일 우선 |
| 6 | 스크립트/CI | 임시 설정 파일에 토큰을 쓴 뒤 ACL을 걸어 최종 경로에 노출 구간이 있던 문제 → 이동 전 ACL 적용, `icacls` 실패는 치명 오류 |
| 7 | 스크립트/CI | `install-service.ps1`이 서비스 중지·파일 삭제 후에야 인자를 검증하던 문제 → 모든 명시적 입력 검증을 파괴 작업 앞으로 이동, 설정 파일 원자적 교체 |
| 8 | 스크립트/CI | `rev-parse` 실패 코드가 남아 CI 단계가 뜻하지 않게 실패하고, 출력이 없을 때 `.Trim()`이 null 오류를 내던 문제, 고정 릴리스 노트가 다음 버전에서 거짓이 되는 문제, 수동 실행 태그 push 중복 → null-safe 조회, 상태 초기화, 커밋 제목 기반 노트, `--target` 사용 |
| 9 | 에이전트 런타임 | `SanitizeFor`만으로는 Windows 11에서 기능 업데이트가 남아 원격 StartJob이 우회되던 문제 → 실행 지점 공통 `ForExecution` 적용 |
| 10 | 에이전트 런타임 | OS 감지 실패/`unknown`에서 기능 업데이트·오버레이를 추정하던 문제 → `SupportsFeatureUpdates`/`SupportsOverlay` fail-closed |
| 11 | 에이전트 런타임 | 원격 관리가 켜졌는데 기본/샘플 토큰으로 서비스가 시작되던 문제 → `AgentOptionsValidator`로 시작 시 차단 |
| 12 | 에이전트 런타임 | 서버 정책 DB 오류 시 마지막 정상 정책에 기능 업데이트 값이 남을 수 있던 문제 → 폴백 경로에서도 기능 업데이트 제거 |
| 13 | LabManager 런타임 | 관리자 토큰 override 파일 ACL에서 UAC 승격 전 현재 사용자 SID가 빠져 재시작 후 읽지 못하던 문제 → 현재 SID 명시 부여 |
| 14 | LabManager 런타임 | 위조·중복·만료된 명령 결과가 감사 로그에 성공으로 남던 문제 → 소유자/상태/만료 검사 후 수락된 ID만 반영, 나머지는 거부 기록 |
| 15 | LabManager 런타임 | 공유 토큰으로 임의 에이전트 ID와 check-in gate를 무한 생성하던 문제 → ID 형식 길이 제한, gate 상한 200, 초과 시 429 |
| 16 | LabManager 런타임 | 실패한 GitHub 확인이 10분간 캐시되거나 다른 제품 설치 파일이 제안되던 문제, API 직접 호출로 Maestro 확인을 우회하던 문제 → 성공 결과만 캐시, 제품 접두사 자산만 사용, 서버가 Maestro 게이트 강제 |
| 17 | 문서/UI | 버전 단일 소스 설명이 4개 파일 갱신 규칙과 어긋나던 문제 → `Directory.Build.props` + Inno 2개 + WiX 1개 표로 정리 |
| 18 | 문서/UI | `0.1.27`, `165개` 등 오래된 예제/테스트 수 → `0.1.31`, `195개`로 갱신 |
| 19 | 문서/UI | 시크릿 3개 짝·동일 값 규칙과 `containsSecrets` 체크리스트가 부정확하던 문제 → 시크릿 유무별 기대값과 로컬 전용 릴리스 스크립트 설명 보강 |
| 20 | 문서/UI | v0.1.30 무설정 첫 설치 기본 URL, 업그레이드 토큰 우선순위, LabManager 자동 시작 표현이 실제 동작과 다르던 문제 → `INSTALLER.md`/`PILOT.md`/`MSI.md`/`RELEASE.md` 정정 |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0 / 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: **195개 통과**.
- PowerShell 파서: 저장소 내 모든 `.ps1` 구문 오류 없음.
- 로컬 Inno/MSI 사전 빌드 통과(검증 후 로컬 산출물 삭제), 게시 자산 해시는 아래 표 참고.
- `.iss` 2개는 UTF-8 BOM 유지, `agent-install.sample.ini`는 BOM 없음.
- `git diff --check`: 공백/충돌 표시 없음.
- 실제 PC 설치, DNS/방화벽 변경, 대시보드 UI 확인은 파일럿 환경에서 별도 검증 필요.

### 게시 결과

첫 수동 실행(`45313411142`)은 태그가 없을 때 `git rev-parse` 출력이 null이어서 `.Trim()`이 실패한 CI 결함으로 중단됐습니다.
null-safe 조회로 수정해 커밋 `a0aad4b`를 push한 뒤 다시 실행한 `45313687780`이 성공했습니다.
태그는 `a0aad4b`를 가리키고, 워크플로가 태그를 push하지 않아 태그 이벤트 중복 실행은 없습니다.
빌드 로그에서 첫 설치 토큰 내장 메시지와 `containsSecrets` 검증을 확인했습니다.

| 파일 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.31-x64.exe` | `6bfe27e8fdf223207798c963831a8fd790c1433bb34d1079646883a97cb64801` |
| `UpdateAgent.LabManager-Setup-0.1.31-x64.exe` | `b093a4d9357a36bfdc3c50a7e85c7b56819e72a41dd80d0a01ee972b05aeb58c` |
| `UpdateAgent.Agent-0.1.31-x64.msi` | `38bf3ecd1138a55f9c2a08515cbd3d1f5192631fcbf397ef0a9480b8b3e08c3f` |

- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.31
- 성공 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45313687780
- 실패 워크플로(원인 기록): https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45313411142

---

## 2026-11-23 — 파일럿 1차 설치 문제 대응 (v0.1.30)

### 1. 관리자 토큰 오류

교사 PC 첫 설치 후 대시보드에서 `관리자 토큰이 올바르지 않습니다.`가 표시됐습니다.
서버에 설치된 `appsettings.json`의 `LabManager:AdminToken`으로 `/api/admin/token`을 호출하면
`200`이 반환되고, `LabManager:AgentToken`으로 호출하면 `401`이 반환됐습니다.
즉 설치·토큰 반영은 정상이고 대시보드에 **에이전트 토큰**을 입력한 것이 원인입니다.
내장 토큰 파일은 1행이 AdminToken, 2행이 AgentToken이며 서버에도 같은 순서로 반영됩니다.
코드 변경 없이 `LabManager:AdminToken` 값을 입력하면 해결됩니다.

### 2. Agent 설치 시 LabManagerUrl 누락

학생 PC 설치 exe를 아무 인자 없이 실행하면 아래 오류로 중단됐습니다.

```text
LabManagerUrl이 없습니다. agent-install.ini 또는 /LabManagerUrl=http://labmanager:5080 을 지정하세요.
```

 v0.1.30부터 **첫 설치**에서 설정 파일·명령줄이 모두 없으면 `http://labmanager:5080`을 기본값으로
사용합니다. 외부 INI/명령줄 값은 항상 우선하고, BOM이 깨진 INI가 있으면 기본값으로 덮지 않고
기존 오류를 유지합니다. 업그레이드는 여전히 기존 `agent.json`을 유지합니다.
`docs/INSTALLER.md`, `docs/PILOT.md`에 기본값과 우선순위를 반영했습니다.

### 검증 및 산출물

- 로컬 Inno 컴파일 성공, 테스트 183개 통과, `.iss` UTF-8 BOM 유지.
- CI run `45164346126` 성공, 첫 설치 토큰 내장 메시지와 `containsSecrets` 검증 확인.

| 파일 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.30-x64.exe` | `41f3192fa4d4e00ffde9653c37ea41f0be5f9b2228f57274a5a8671393aa8bda` |
| `UpdateAgent.LabManager-Setup-0.1.30-x64.exe` | `19c6cec3aa84fb7f978d3d79b20243e6fd3d97326dd09c7d72eaca91cf14ecf9` |
| `UpdateAgent.Agent-0.1.30-x64.msi` | `7bc4b38f33cf14d0d7bfb49bad427dddb7d5fe3bda13da771acbe90637d25d0e` |

- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.30
- 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45164346126

---

## 2026-11-23 — LabManager 설치 관리자 초기화 오류 수정 (v0.1.29)

### 증상

v0.1.28 LabManager 설치 파일을 관리자 권한으로 실행해도 시작 즉시 종료됩니다.

```text
Runtime error:
내부 오류: An attempt was made to expand the "app" constant before it was initialized.
```

### 원인과 조치

Inno Setup의 `InitializeSetup` 이벤트에서 `{app}`을 확장했습니다. 이 이벤트는 설치 경로가 정해지기 전이라 `{app}`이 초기화되지 않습니다.

| 항목 | 변경 |
|---|---|
| `InitializeSetup` | `OldInnoUninstall` 조회만 수행, `FirstInstall := True`로 둠 |
| `PrepareToInstall` | `{app}` 사용 가능 시점에 기존 `appsettings.json` 유무로 `FirstInstall` 재판정 |
| Pascal 주석 | 주석 안의 `{app}` 표기는 중괄호 주석을 닫으므로 `app 상수`로 변경 |

Agent 설치 관리자는 `{commonappdata}`를 사용하므로 같은 문제가 없습니다.

### 검증

- 로컬 Inno 컴파일 성공.
- CI run `45159320812` 전체 성공, 첫 설치 토큰 내장 메시지 확인.
- v0.1.28 설치 파일은 이 오류가 있으므로 사용하지 않습니다.

| 파일 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.29-x64.exe` | `c747b85a312b0ece77935a83141b0f2cd7d6ca55c8eea93606af0cbdacc7ee66` |
| `UpdateAgent.LabManager-Setup-0.1.29-x64.exe` | `8966e523f7a56c00bd3f85d6455af58ada7fc537412e977104802a1c22b0e049` |
| `UpdateAgent.Agent-0.1.29-x64.msi` | `475191a6be4d8645384d57f1d7bb6dca767cd654b9bc3439b7b6604d949c2f5e` |

- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.29
- 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45159320812

---

## 2026-11-23 — 파일럿 토큰 secret 적용 릴리스 (v0.1.28)

### 배경

v0.1.27까지 공개 자산에는 실제 토큰이 내장되지 않아 첫 설치에서 외부 토큰 파일이 필요했습니다.
저장소 Actions secret 3개를 등록해 설치 exe에 **첫 설치 전용 토큰**을 내장했습니다.

| Secret | 설정 값 |
|---|---|
| `UPDATEAGENT_AGENT_TOKEN` | 학생 PC용 에이전트 토큰 |
| `UPDATEAGENT_LABMANAGER_AGENT_TOKEN` | 위와 동일한 값 |
| `UPDATEAGENT_LABMANAGER_ADMIN_TOKEN` | 교사용 관리자 토큰(별도 값) |

`gh secret set`으로 등록하고 `gh secret list`로 이름/갱신 시각을 확인했습니다.
빌드 로그에 `Embedded first-install ...`가 표시되고 `containsSecrets` 검증을 통과했습니다.

### CI 실패와 수정

| Run | 결과 | 원인/조치 |
|---|---|---|
| `45151411468` | 실패 | `.iss` 2개의 fallback `AppVersion`이 `0.1.27`로 남아 있음 → `0.1.28`로 수정(UTF-8 BOM 유지) |
| `45152050353` | 실패 | WiX `.wixproj` fallback `ProductVersion`이 `0.1.27`로 남아 있음 → `0.1.28`로 수정 |
| `45154021676` | 성공 | 로컬 Inno/MSI 사전 빌드 통과 후 전체 단계 성공 |

두 실패 모두 릴리스 자산 업로드 전에 발생해 v0.1.28 자산은 생성되지 않았습니다.
따라서 `v0.1.28` 태그를 수정 커밋 `d2302a2`로 이동(force push)한 뒤 워크플로를 다시 실행했습니다.

### 산출물

| 파일 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.28-x64.exe` | `bd8f93e4fb1fe584f735ae0c72a38aa683965a9599be5beeb7a231f195bdec1b` |
| `UpdateAgent.LabManager-Setup-0.1.28-x64.exe` | `b09694009ed6ceba0c2a62a5d13722fd622ae09fefc659854fd04fff2c291d5d` |
| `UpdateAgent.Agent-0.1.28-x64.msi` | `ee67483b80cceb8d9d9579e2d669ebbc405626a107008deec598af56e0f7e517` |

다운로드한 자산의 해시가 릴리스 노트와 일치함을 확인했습니다.

- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.28
- 성공 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45154021676

### 후속 과제

릴리스 스크립트가 `Directory.Build.props`만 갱신하므로 `.iss`/`.wixproj`의 fallback 버전은 수동으로 맞춰야 합니다.
`docs/RELEASE.md`에 해당 절차를 명시했습니다.

---

## 2026-11-22 — 자아성찰 10회 반복 심층 감사 및 결함 수정 (v0.1.27)

### 배경

v0.1.24~v0.1.26 배포·검증 후 설치 관리자, 배포 스크립트/CI, 에이전트 런타임, LabManager 런타임,
문서/UI의 다섯 영역을 순회하는 심층 감사를 2회 반복해 총 10회를 완료했습니다.
감사에서 확인된 치명(P0)/개선(P1) 결함을 v0.1.27에 일괄 반영했습니다.

| 회차 | 영역 | 주요 확인 내용 |
|---|---|---|
| 1 | 설치 관리자 | Inno Agent — 첫 설치 판단, 토큰 보존, 서비스/방화벽 순서 |
| 2 | 스크립트/CI | 배포·MSI·게시 스크립트, 토큰 secret 전달, 태그 재사용 가드 |
| 3 | 에이전트 런타임 | 서비스 이름, 정책 캐시, 기능 업데이트 승인, 수동 일시정지 |
| 4 | LabManager 런타임 | 명령 결과 소유자, 정책 발급, 체크인 동시성, 토큰 기록 |
| 5 | 문서/UI | 릴리스 노트 구성, 토큰 안내 모순, 방화벽/OS 그룹 설명 |
| 6 | 설치 관리자 재감사 | LabManager fail-closed, 업그레이드 샘플 토큰 치환 제거 |
| 7 | 스크립트/CI 재감사 | BOM/트림 순서, `sc.exe` 반환값, `containsSecrets` 메타데이터 |
| 8 | 에이전트 런타임 재감사 | 오버레이 정책 게이팅, WUA 결과 은폐, 만료 명령 재기록 |
| 9 | LabManager 런타임 재감사 | 로그온 사용자 이름 제거, 온라인 임계값 설정 반영, 고스트 PC 정리 |
| 10 | 문서/UI 재감사 | 비밀번호 필드 제거, 샘플 토큰 자동입력 제거, API 목록 보완 |

### 주요 변경

| 영역 | 변경 |
|---|---|
| 서비스/명령줄 | 서비스 이름을 `UpdateAgentService`로 통일, 명령줄을 구성 공급자에서 제거해 토큰 노출 차단 |
| 기능 업데이트 | 2차 승인 릴리스가 없으면 선택하지 않도록 fail-closed, 서버가 발급하는 정책에서 강제 제거 |
| 명령 보안 | 결과 제출 시 `AgentId` 소유자 검증, 실패 작업 정리도 소유자 확인 |
| 정책 | 교사 정책을 체크인에서 로컬 캐시에 저장, 읽기 실패 시 마지막 정상 정책 유지 |
| 체크인 | PC별 세마포어로 상태 갱신 직렬화, `LoggedOnUsers` 수집/저장 제거 |
| 토큰 | `IsPlaceholderToken`이 모든 `change-me-*`/`sample-*-replace-before-pilot` 거부, LabManager 첫 설치 fail-closed, UI 샘플 자동입력/비밀번호 필드 제거 |
| 설치 관리자 | 설정 파일 기반 첫 설치 판단, `SessionHelperPath` 갱신, 서비스 RUNNING 확인, 방화벽 전에 상태 검증 |
| 스크립트/CI | `-AllowSameVersion` 스테일 태그 가드, MSI 버전 우선 선택, `containsSecrets` 정확 기록, 빌드 정보 버전 검증 |
| 기타 | 수동 일시정지 재시작 유지, WUA 항목 소실을 `Skipped`로 표시, 고스트 PC 삭제 API 추가, `OnlineThresholdSeconds` 반영 |

### 회귀 테스트

`tests/UpdateAgent.Tests/AuditFixTests.cs`를 추가해 토큰 검증, 기능 업데이트 2차 승인,
정책 페일클루즈, 명령 결과 소유자, 로그온 사용자 이름 제거, 온라인 임계값, PC 삭제를 검증합니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 성공(경고 0, 오류 0)
- `dotnet test ... -c Release --no-build`: 성공(183개 통과, 실패 0)
- `scripts\publish.ps1`, `scripts\build-inno.ps1`, `scripts\build-msi.ps1`: 모두 성공(로컬 테스트 토큰 사용)
- PowerShell 스크립트 구문 검사: 전체 통과, `git diff --check`: 오류 없음
- BOM 스캔: `agent-install.sample.ini` 및 스크립트는 UTF-8 BOM 없음, 시크릿 스캔: 통과
- **Inno Setup 스크립트(.iss)는 UTF-8 BOM이 필수**입니다. BOM을 제거하면 `build-inno.ps1`의
  `Assert-InnoScriptBom`이 중단됩니다(첫 CI 실행 실패 원인, BOM 복구 후 재실행 성공).

### GitHub 릴리스 검증

- 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45024570303 (성공)
- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.27
- 공개 자산은 토큰 secret이 설정되지 않은 빌드이므로 `containsSecrets=false`이며,
  첫 설치에는 실제 토큰이 내장된 빌드(또는 에이전트는 외부 토큰 파일)가 필요합니다. 업데이트는 가능합니다.
- 다운로드한 자산의 SHA-256이 릴리스 노트의 값과 일치함을 확인했습니다.

| 자산 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.27-x64.exe` | `ba2ad5a1a6d5cc73d03bbb689e5b0c935e56daaca80578f4aa5f8ae1dc881011` |
| `UpdateAgent.LabManager-Setup-0.1.27-x64.exe` | `4833a3a2d48821b969b5f7c7ec2ccc3176f2ea9014c8060b3c23ca1e23433b91` |
| `UpdateAgent.Agent-0.1.27-x64.msi` | `37c0bb1f95f9accd4cf1889c70c9d84b6d7fe2e685638c7ee5242c73b086cc6b` |

---

## 2026-11-22 — 토큰 secret이 없는 빌드의 첫 설치 실패 수정 (v0.1.26)

### 배경

- v0.1.25에서는 GitHub 토큰 secret이 설정되지 않으면 내장 토큰 파일이 빈 파일로 컴파일되었고,
  LabManager 첫 설치가 "두 줄이 없습니다" 오류로 중단되었습니다. 공개 릴리스 자산에도 토큰이 없어
  교사 PC 설치가 불가능한 회귀(defect)였습니다.

### 변경

| 파일 | 변경 |
|---|---|
| `installer/InnoSetup/UpdateAgent.LabManager.iss` | 빈 내장 토큰 파일을 "내장 토큰 없음"으로 처리해 기존 `appsettings.json` 샘플 토큰 동작 유지. 한 줄만 있거나 한쪽 값만 비면 계속 오류 |
| `installer/InnoSetup/UpdateAgent.Agent.iss` | 빈 내장 토큰 오류 메시지에 secret 설정 또는 `AgentTokenFile` 지정 안내 추가 |
| `Directory.Build.props`, `.iss`, `.wixproj`, 문서 예제 | 버전 0.1.26으로 갱신 |

### 검증

- Release 빌드 경고 0/오류 0, 전체 테스트 165/165 통과, Inno/MSI 빌드 성공.
- 토큰 secret이 없는 상태(내장 파일 빈 값)에서 LabManager 첫 설치가 중단되지 않는 경로를 코드로 보장.

### 릴리스 검증

- 릴리스 워크플로 [`45018448721`](https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45018448721) 성공.
- release [`v0.1.26`](https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.26) 생성 및 자산 3개 다운로드·해시 검증 완료:
  - `UpdateAgent.Agent-Setup-0.1.26-x64.exe` — `66b3cad0ef8e2effedd15c304c17c8d66346f8f56f73c5bfb6b33aba90f78324`
  - `UpdateAgent.LabManager-Setup-0.1.26-x64.exe` — `399b8357290a4f27432860bc025f7f897ed5551cffd61e354bd0c7bf8a63683d`
  - `UpdateAgent.Agent-0.1.26-x64.msi` — `27db0ee0dc687daae9f7560016ead6bcb54c660074fa5c90eaa5bd213ac14637`

---

## 2026-11-22 — 첫 설치 전용 내장 토큰 지원 (v0.1.25)

### 배경

- 첫 설치 때 관리자가 별도 토큰 파일을 준비하지 않아도 되도록, 지정한 토큰을 에이전트/관리자 설치 exe에 미리 넣어 둡니다.
- 업데이트에서는 내장 토큰을 절대 사용하지 않고 기존 설정을 유지해야 합니다.

### 변경

| 파일 | 변경 |
|---|---|
| `scripts/build-inno.ps1`, `.github/workflows/release.yml` | `UPDATEAGENT_AGENT_TOKEN`, `UPDATEAGENT_LABMANAGER_ADMIN_TOKEN`, `UPDATEAGENT_LABMANAGER_AGENT_TOKEN` secret을 스테이징 토큰 파일로 주입. 값이 없으면 빈 파일을 넣어 빌드 결과가 일정하게 유지되고 설치 시 "내장 토큰 없음"으로 처리. 플레이스홀더/한쪽만 설정된 경우 빌드 중단 |
| `installer/InnoSetup/UpdateAgent.Agent.iss` | `agent-token.txt`를 `dontcopy`로 내장. 이전 설치가 감지되면 내장 토큰 무시, 명시적 외부 토큰 파일은 업데이트에서도 우선 사용 |
| `installer/InnoSetup/UpdateAgent.LabManager.iss` | `labmanager-token.txt`(1행 AdminToken, 2행 AgentToken)를 `dontcopy`로 내장. 첫 설치에서만 `appsettings.json`에 반영하고, 이전 설치가 감지되면 기존 설정 유지 |
| `scripts/deploy-agents.ps1` | `-UseEmbeddedToken` 추가. 토큰 파일 없이 주소만 있는 INI와 래퍼를 생성해 내장 토큰 방식으로 배포 가능 |
| `README.md`, `docs/{INSTALLER,DEPLOYMENT,PILOT,RELEASE}.md`, `scripts/agent-install.sample.ini`, 릴리스 노트 | 내장 토큰 동작 표, secret 설정, 보안 주의 사항 반영 |
| `Directory.Build.props`, `.iss`, `.wixproj`, 문서 예제 | 버전 0.1.25로 갱신 |

### 검증

- Release 빌드 경고 0/오류 0, 전체 테스트 165/165 통과.
- 두 Inno 스크립트 BOM 유지, Inno Setup 6 컴파일 성공, MSI 빌드 성공.
- 토큰 주입 빌드 로그에서 `agent-token.txt`/`labmanager-token.txt` 컴파일 확인, 플레이스홀더 토큰 주입 시 빌드 중단 확인.
- `deploy-agents.ps1`의 외부 토큰/내장 토큰 두 모드 패키지 생성 확인.

### 릴리스 검증

- 릴리스 워크플로 [`45016968809`](https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45016968809) 성공.
- release [`v0.1.25`](https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.25) 생성 및 자산 3개 다운로드·해시 검증 완료:
  - `UpdateAgent.Agent-Setup-0.1.25-x64.exe` — `ac956e321a1b554e9f456a53d23c7c50e2d49663d6a0b962f9d814f3a4fe6086`
  - `UpdateAgent.LabManager-Setup-0.1.25-x64.exe` — `8eea1642607b2f36edb5479a8904d30bebbceb693c227cef81db875ccca81212`
  - `UpdateAgent.Agent-0.1.25-x64.msi` — `4c332aaac4e08cbcf18f1dce96dcf0658c65d5c69599aa26520917dded2c2b51`

---

## 2026-11-22 — 자아성찰 심층 감사와 설치/배포 오류 수정 (v0.1.24)

### 배경

- v0.1.23의 `agent-install.ini` 자동 읽기를 독립 감사 2회(인스톨러 로직, 배포 스크립트·문서 정합성)로 재검토했습니다.
- 설정 경로·업그레이드 판정·토큰 ACL·방화벽 규칙·문서 버전 등 실제 배포를 막을 수 있는 결함을 한 번의 패치로 수정했습니다.

### 변경

| 파일 | 변경 |
|---|---|
| `installer/InnoSetup/UpdateAgent.Agent.iss` | INI 경로를 `{src}` 기준으로 수정, 키별 우선순위/ 인라인 주석/BOM 오류 처리, URL·샘플 토큰 검증, 기존 agent.json 병합, 토큰 기록 전 ACL 제한, 검증을 제거 전으로 이동, PowerShell 기반 그룹 방화벽 규칙 등록 |
| `installer/InnoSetup/UpdateAgent.LabManager.iss` | `netsh`가 지원하지 않는 `group=` 제거 후 PowerShell `New-NetFirewallRule`로 TCP 5080 Domain/Private 규칙 등록, 실패 시 중단 |
| `scripts/deploy-agents.ps1` | 토큰 첫 줄 검증·플레이스홀더 패턴 확대, 생성 토큰 ACL 실패 시 중단, 설치 래퍼의 ACL/삭제 실패 확인과 `/Upgrade` 옵션, 패키지 폴더 이름 충돌 검사, 버전순 인스톨러 선택 |
| `scripts/build-inno.ps1`, `scripts/build-msi.ps1` | `.iss`/`.wixproj` 폴백 버전이 props와 다르면 빌드 중단 |
| `scripts/{configure-agent,configure-labmanager,install-service,install-agent-msi}.ps1` | 토큰 값 명령줄 매개변수 제거, 파일/환경 변수 경로만 허용 |
| `README.md`, `docs/{INSTALLER,DEPLOYMENT,PILOT,MSI,RELEASE}.md`, `scripts/publish.ps1`, `.github/workflows/release.yml` | 같은 폴더 INI 권장 안내, 실패 모드·업그레이드 방법, 최신 버전 예제(0.1.24) 반영 |

### 검증

- Release 빌드 경고 0/오류 0, 전체 테스트 165/165 통과.
- 두 Inno 스크립트 모두 UTF-8 BOM(`EF BB BF`) 유지, Inno Setup 6 컴파일 성공.
- PowerShell 스크립트 구문 검사, `deploy-agents.ps1` 패키지 생성/토큰 ACL/충돌·플레이스홀더 거부 확인.
- 비밀값·개인정보 검사와 `-Bump patch -DryRun` 통과.

### 릴리스 검증

- 릴리스 워크플로 [`45012380690`](https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45012380690) 성공.
- release [`v0.1.24`](https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.24) 생성 및 자산 3개 다운로드·해시 검증 완료:
  - `UpdateAgent.Agent-Setup-0.1.24-x64.exe` — `005fd6cc65ea88c42a47b1118b279bb5c846cf314314968a742d3ac5d686cf13`
  - `UpdateAgent.LabManager-Setup-0.1.24-x64.exe` — `b70c918e5c00655af9c66a1f5d88e67621e0968ed76b778ebcfcf5f5a33eb6f0`
  - `UpdateAgent.Agent-0.1.24-x64.msi` — `db925c4adb6439883e13b56fdc2f24ce11e749974beb926308089083cdcda5a7`

---

## 2026-11-22 — 설치 파일과 같은 폴더의 설정 파일로 학생 에이전트 설치 (v0.1.23)

### 배경

- 학생 PC 50대에 배포할 때마다 `/LabManagerUrl`, `/AgentTokenFile` 명령줄 인자를 반복해서 관리해야 했습니다.
- 설치 exe와 같은 폴더에 설정 파일을 두고 인스톨러가 자동으로 읽도록 해 배포 패키지를 단순화했습니다.

### 변경

| 파일 | 변경 |
|---|---|
| `installer/InnoSetup/UpdateAgent.Agent.iss` | 설치 exe와 같은 폴더의 `agent-install.ini`(`[Agent]` 섹션) 자동 읽기. 상대 토큰 경로는 설치 폴더 기준, 명령줄 값 우선, 토큰 파일이 삭제된 업그레이드는 기존 `agent.json` 유지 |
| `scripts/deploy-agents.ps1` | PC별 패키지에 `agent-install.ini` 생성, `install-agent.cmd`는 명령줄 인자 없이 조용히 설치 |
| `docs/INSTALLER.md`, `docs/DEPLOYMENT.md` | 설정 파일 형식·우선순위·상대 경로 규칙과 패키지 구성 갱신 |

### 검증

- Inno Setup 6으로 에이전트 설치 프로그램 컴파일 성공.
- `deploy-agents.ps1`로 생성한 패키지에 `agent-install.ini`가 들어가고 설치 명령에 설정 인자가 없음을 확인.
- 설정 파일에는 토큰 값이 없이 파일 경로만 기록되며, 토큰 값은 별도 파일 첫 줄에서만 읽습니다.
- 릴리스 워크플로 `45007862553` 성공, release `v0.1.23` 생성 및 자산 3개 다운로드·해시 검증 완료:
  - `UpdateAgent.Agent-Setup-0.1.23-x64.exe` — `0146786e5f037e9fde6855210439c747a12b00743a4fcc9dfac7563ef2c51aa1`
  - `UpdateAgent.LabManager-Setup-0.1.23-x64.exe` — `1556ab22f4c7e7f5de38c2d72f4af640d28be88e5db3b39cef77d8e8e85a828a`
  - `UpdateAgent.Agent-0.1.23-x64.msi` — `c492ea0fa6bde2a9876e079533684c39122edd690b267fb373745458725ed3aa`

---

## 2026-11-22 — 자아성찰 3회 심층 감사와 오류 수정 (v0.1.22)

### 배경

- `v0.1.21`까지 배포된 학생용 수동 업데이트 옵션과 로컬 제어 파이프를 대상으로 자아성찰 3회를 수행했습니다.
- 회귀, 파이프 수명 주기, 요구사항 준수, 문서·버전 정합성 관점의 독립 감사를 통해 실제 사용 흐름을 망가뜨릴 수 있는 결함을 찾아 한 번의 패치로 수정했습니다.

### 발견 및 수정

| 라운드 | 심각도 | 발견 | 수정 |
|---|---|---|---|
| 1 | 높음 | 같은 버튼을 연속 클릭하면 옵션 창이 중복 표시되고 시작 요청이 겹침 | `_startRequestInFlight` 재진입 잠금을 옵션 창 표시 전에 설정 |
| 1 | 높음 | 교사 정책으로 모든 범위가 꺼져 있어도 파이프 요청으로 우회해 작업 시작 | `UpdatePolicy.HasAnyUpdateCategory`를 서비스 `LocalUpdateTrigger`에서 강제 검사 |
| 1 | 중간 | 클라이언트 시간 초과(95초)와 서버 핸들러 제한(90초) 메시지가 달라 원인이 불명확 | 공용 `ResponseTimeoutMessage` 사용 |
| 1 | 중간 | 상태 새로고침이 겹치면 오래된 응답이 최신 화면을 덮어씀 | 세대(generation) 기반 마지막 요청만 반영 |
| 1 | 낮음 | 프리셋 선택 후 이전 검증 오류가 남고, 성공 메시지가 실제 동작과 달랐음 | 안내 초기화 및 문구 정정, `AgentStatusReader`의 `agentId` 폴백 보완 |
| 2 | 높음 | 창을 닫을 때 최대 95초간 응답 없이 대기하고 취소 경로가 없음 | `OnClosing`에서 `_startCts` 취소, `_closing` 동안 결과 창/갱신 생략 |
| 2 | 높음 | 강제 새로고침이 기존 중복 제거를 무력화 | 세대 기반 마지막 기록자 우선으로 재설계 |
| 2 | 중간 | 서버가 취소를 존중해 파이프를 닫으면 시간 초과 메시지가 전달되지 않음 | 핸들러 시간 초과 시 서버가 시간 초과 응답을 먼저 전송 |
| 2 | 중간 | 응답 쓰기가 취소되면 `RequestSucceeded`가 누락돼 즉시 체크인이 발생하지 않음 | 이벤트를 응답 쓰기 전으로 이동 |
| 3 | 높음 | 시작 요청이 사전 점검/저장 중일 때 들어온 중단 요청의 플래그가 `StartRunLoop`에서 초기화돼 작업이 계속 실행 | 취소 플래그 설정과 `_runCts.Cancel()`을 시작과 같은 `_control` 임계구역으로 이동 |
| 3 | 중간 | 실제 시작 경로가 `OperationCanceledException`을 일반 실패로 바꿔 시간 초과 메시지가 도달하지 않음 | 핸들러 토큰 취소 시 rethrow해 파이프 시간 초과 응답 사용 |
| 3 | 중간 | 취소 직후 진행률이 늦게 도착해 숨겨진 오버레이가 다시 표시됨 | `HideAsync`가 작업 ID를 받아 `_gate` 하에서 억제 플래그 설정 |
| 3 | 중간 | 이미 취소된 토큰을 `Task.Run`에 넘기면 연결 핸들이 누수 | 취소 판단을 핸들러의 linked token으로 이관 |
| 3 | 낮음 | 체크인 즉시 요청 신호가 좁은 경쟁 구간에서 손실되고 CTS가 휘발성이 아님 | `Interlocked`/`Volatile` 사용 |
| 3 | 낮음 | 긴급 중단도 시작과 같은 95초를 대기하고, 새로고침 실패 시 시작 버튼이 잠김 | 중단 전용 10초 시간 초과, 실패 시 버튼 복원 |
| 문서 | 중간 | 소스 버전은 `0.1.21`인데 설치 스크립트/문서 예제가 `0.1.22`로 앞서고 잘못된 패치 예시가 남음 | `Directory.Build.props`를 단일 소스로 유지하며 예제·테스트 수(165개) 정리 |

### 검증

- Release 빌드 경고 0/오류 0, 테스트 **165개 통과**.
- `node --check` 2개 통과, `.iss` BOM `EF BB BF` 유지, 시크릿 스캔 정상.
- 회귀 테스트: 파이프 시간 초과 응답/순서 불변식, 성공 시에만 체크인 통지, 빈 정책 거부, 핸들러 취소 rethrow, 오버레이 숨김 시 작업 ID 전달 추가.

### 릴리스 검증

- 릴리스 커밋: `9fe27cd`
- GitHub Actions: [workflow 45004629842](https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45004629842) 성공
- GitHub Releases: [v0.1.22](https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.22)
- 공개 자산을 다시 내려받아 SHA-256을 확인했습니다.

| 자산 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.22-x64.exe` | `c0f8d1460b4e39ebe62b1227c981d01376e2ac163f743d483f388c3ce23eddb9` |
| `UpdateAgent.LabManager-Setup-0.1.22-x64.exe` | `f594764f13d9bc5a16b28488aefecf15d97a06097e620e5a833a5906a5d0c2cc` |
| `UpdateAgent.Agent-0.1.22-x64.msi` | `c0dfd1efa9031e2e43b284b2836d56851f08e5cfbff2f4a69de29228fa4bac11` |

---

## 2026-11-22 — 학생용 앱 메인 화면에 수동 업데이트 옵션 항목 추가 (v0.1.21)

### 배경

- `v0.1.20`까지 수동 업데이트 옵션은 **업데이트 시작** 버튼을 눌러야 열리는 창이었고, 메인 화면에 별도 항목이 없었습니다.
- 학생 PC에서 옵션 항목을 바로 찾을 수 있도록 메인 화면에 전용 버튼을 추가했습니다.

### 변경

| 파일 | 변경 |
|---|---|
| `src/UpdateAgent.Agent.Desktop/MainWindow.xaml` | **수동 업데이트 옵션** 버튼 추가 |
| `src/UpdateAgent.Agent.Desktop/MainWindow.xaml.cs` | 새 버튼과 기존 **업데이트 시작** 버튼이 같은 옵션 창을 열도록 연결. 작업 진행 중에는 두 버튼 모두 비활성화 |
| `README.md`, `docs/PILOT.md`, `docs/DEPLOYMENT.md` | 두 진입점과 정책 상한 규칙 반영 |

### 검증

- Release 빌드 경고 0/오류 0, 테스트 **157개 통과**, 시크릿 스캔 정상.
- 릴리스 커밋: `352b939`
- GitHub Actions: [workflow 45000721362](https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/45000721362) 성공
- GitHub Releases: [v0.1.21](https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.21)
- 공개 자산을 다시 내려받아 SHA-256을 확인했습니다.

| 자산 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.21-x64.exe` | `87d10b76d9fa4d2ad7220b8ca856ec7ed24576271689074216c36f12d2e99ac5` |
| `UpdateAgent.LabManager-Setup-0.1.21-x64.exe` | `25c4d711ebd0cdef0272ae97ea7770806d52617b3e7008b5e4b33833b0757062` |
| `UpdateAgent.Agent-0.1.21-x64.msi` | `7db988c4e20e1147b4df01ff6a8fca57242df3574703cb337c29625fbccc061d` |

---

## 2026-11-22 — 자아성찰과 심층 감사: 옵션 창/파이프 오류 수정 (v0.1.20)

### 배경

- `v0.1.19`로 학생용 수동 업데이트 옵션을 배포한 뒤, 구현 흐름과 문서·릴리스 일관성에 대해 두 차례의 독립 감사를 수행했습니다.
- 사용자 흐름을 망가뜨리는 결함, 정책 상한 누락, 방어적 오류 처리 누락, 문서 정합성 문제를 확인했습니다.

### 발견 및 수정

| 심각도 | 발견 | 수정 |
|---|---|---|
| 높음 | 프리셋을 선택하면 체크박스 값 변경 이벤트가 다시 `DetailChanged`를 호출해 선택이 즉시 “사용자 설정”으로 되돌아감 | `ManualUpdateOptionsWindow.PresetCombo_SelectionChanged`에서 값 적용 동안 `_applyingPreset` 잠금 |
| 높음 | 학생 옵션이 캐시된 교사 정책을 그대로 덮어써 교사의 `RebootPolicy.Never`·항목 제외·오버레이 비활성화를 다시 켤 수 있음 | `ManualUpdateOptions.LimitTo`/`ApplyTo`에 교사 정책 상한 적용. 학생은 줄이기만 가능 |
| 중간 | 업데이트 범위를 모두 해제한 뒤에도 작업을 시작할 수 있고, UI 검증만 있어 파이프 요청으로 우회 가능 | `HasAnyUpdateCategory`를 서비스 `LocalUpdateTrigger`에서도 검사 |
| 중간 | 옵션이 있는 요청에서 `MaestroConfirmed=false` 차단 경로에 회귀 테스트가 없음 | `LocalUpdateTrigger_RequiresMaestroConfirmationEvenWithOptions` 추가 |
| 중간 | `LocalUpdateTrigger`의 정책/OS 해석이 `try` 밖에 있어 예외 시 파이프 응답 없이 연결이 끊김 | 정책 해석 전체를 `try/catch`로 감싸 실패 응답 반환 |
| 낮음 | 중단할 작업이 없어도 오버레이를 숨기며 “중지했습니다” 안내를 보냄 | `summary is not null`일 때만 오버레이 숨김 |
| 낮음 | 옵션을 수정해도 이전 검증 오류 메시지가 남고, 시작 버튼이 최신 상태 갱신 전에 활성화됨 | `DetailChanged`에서 안내 초기화, `RefreshAsync`가 시작 버튼 상태를 결정 |
| 낮음 | `build-inno.ps1`이 `iscc /?`의 stderr를 버려 `build-info.json.innoVersion`이 비어질 수 있음 | `2>$null`을 `2>&1`로 변경 |
| 문서 | 현재 테스트 수(89개), 설치 예제의 `0.1.10`, RELEASE.md의 잘못된 패치 예시와 자산 2개 체크리스트가 최신 상태와 불일치 | 157개/`0.1.20`/3개 자산으로 갱신, `<버전>` placeholders 정리. 패치 예시는 v0.1.22 감사에서 `0.1.21 -> 0.1.22`로 최종 정정 |

### 검증

- Release 빌드 경고 0/오류 0, 테스트 **157개 통과**.
- `node --check` 2개 통과, 시크릿 스캔 정상, `.iss` BOM `EF BB BF` 유지.
- 회귀 테스트: 범위 검증, 교사 정책 상한, 옵션 있는 Maestro 차단, 정책 해석 실패, 빈 작업 중단 시 오버레이 유지 추가.
- `README.md`, `docs/PILOT.md`, `docs/DEPLOYMENT.md`, `docs/RELEASE.md`, `docs/MSI.md`, `docs/INSTALLER.md`와
  WiX/Inno/MSI 빌드 스크립트의 기본 버전 예시를 정리했습니다.

### 검토 후 유지

- `v0.1.18`의 남은 레지스트리 항목은 새 설치가 동일 AppId로 덮어써 정리되므로 이번 패치에서 추가 삭제하지 않습니다.
- `WORKLOG.md`의 오래된 릴리스 해시(prefix만 기록된 항목)는 과거 기록이며 기능 영향이 없어 변경하지 않습니다.

### 릴리스 검증

- 릴리스 커밋: `2094fa3`
- GitHub Actions: [workflow 44998615980](https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/44998615980) 성공
- GitHub Releases: [v0.1.20](https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.20)
- 공개 자산을 다시 내려받아 SHA-256을 확인했습니다.

| 자산 | SHA-256 |
|---|---|
| `UpdateAgent.Agent-Setup-0.1.20-x64.exe` | `710f7d62e86a55fc7862e906557b1b020cfa713527553ac0984677930f1087ed` |
| `UpdateAgent.LabManager-Setup-0.1.20-x64.exe` | `f178a61127de7909bb16024f1070c81181f2cdc7a7e223ea16663d735fa52923` |
| `UpdateAgent.Agent-0.1.20-x64.msi` | `cdb388189aab91224ac704c61fe7ad86dea6f8315a3c3cb955392efe8657a002` |

---

## 2026-11-22 — 학생용 앱에서 수동 업데이트 옵션 선택 (v0.1.19)

### 배경

- 학생 PC의 `UpdateAgent 상태 확인` 앱은 **업데이트 시작** 버튼만 제공하고, 누르면 곧바로 서비스에 요청을 보냈습니다.
- 학생이 해당 PC에서 설치할 업데이트 범위나 재부팅/오버레이 동작을 고를 수 없어 교사 대시보드를 열어야 했습니다.

### 변경

| 파일 | 변경 |
|---|---|
| `src/UpdateAgent.Shared/Models/ManualUpdateOptions.cs` | 학생이 고르는 프리셋/세부 옵션 모델 추가. 프리셋 변환, OS 안전 처리, 교사 정책 병합 로직 포함 |
| `src/UpdateAgent.Shared/Models/LocalControlModels.cs` | `start-update` 요청에 `options` 필드 추가 (없으면 기존 정책 사용) |
| `src/UpdateAgent.Service/Comms/LocalUpdateTrigger.cs` | 전달된 옵션을 캐시된 교사 정책에 병합. 기능 업데이트·Maestro 요구·로그온 일시중지 등 보호 항목은 유지 |
| `src/UpdateAgent.Agent.Desktop/ManualUpdateOptionsWindow.xaml(.cs)` | 프리셋 + 세부 옵션 선택 창 추가 |
| `src/UpdateAgent.Agent.Desktop/MainWindow.xaml.cs`, `Services/LocalUpdateClient.cs` | 시작 버튼이 옵션 창을 열고 선택 값을 파이프로 전달 |
| `tests/UpdateAgent.Tests/LocalControlTests.cs` | 옵션 직렬화, 프리셋/OS 안전 처리, 정책 병합, 트리거 반영 테스트 추가 |
| `README.md`, `docs/PILOT.md`, `docs/INSTALLER.md` | 학생용 옵션 선택 흐름 반영 |

### 설계 메모

- 학생이 바꿀 수 있는 항목: 보안/중요/권장/선택/드라이버/정의 업데이트, 오버레이, 자동 재부팅 여부, 최대 재부팅 횟수(0~10).
- 학생이 바꿀 수 없는 항목: 기능 업데이트(2차 승인 전용), Maestro 확인 요구, `PauseOnUserLogon`, 완료 후 종료 등 교사 정책의 나머지 값.
- 확인 주체는 기존처럼 서버에서 `student`로 고정되며, 토큰은 여전히 학생 앱에 저장하지 않습니다.

### 검증

- `node --check` 2개 통과, Release 빌드 경고 0/오류 0, 테스트 **151개 통과**, 시크릿 스캔 165개 파일 정상.

### 릴리스 검증

- 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/44996535976 (성공)
- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.19
- 자산 3개 확인, 릴리스 노트 해시와 API `digest` 일치:
  - `UpdateAgent.Agent-Setup-0.1.19-x64.exe`: `6f072d2140f65f73a4f318f20423ee840061a2f1374e6bb91533df22ea70814e`
  - `UpdateAgent.LabManager-Setup-0.1.19-x64.exe`: `4672e5782ec350a3ecd2b7762fcf79f4ae598eb8dd0b58807168a36b928ada9d`
  - `UpdateAgent.Agent-0.1.19-x64.msi`: `8c85fb6bae50c10312ca9b2ee2f22228fe1269e8543b1d39b0ef4090fefebf0e`

---

## 2026-11-22 — 기존 설치를 찾을 수 없어도 설치 계속 (v0.1.18)

### 배경

- 교사 PC에서 LabManager Setup을 실행하면 레지스트리에 이전 설치 정보만 남고 실제 제거 프로그램 파일이 없는 경우,
  `기존 UpdateAgent LabManager 제거 프로그램을 찾을 수 없어 설치를 중단합니다.` 오류로 설치가 멈췄습니다.
- 이미 제거된 설치와 실제 제거 실패를 같은 오류로 처리한 것이 원인입니다.

### 변경

| 파일 | 변경 |
|---|---|
| `installer/InnoSetup/UpdateAgent.LabManager.iss` | 제거 프로그램 경로가 없거나 파일이 없으면 로그를 남기고 설치 계속. 실제 언인스톨 실행/완료 실패만 중단 |
| `installer/InnoSetup/UpdateAgent.Agent.iss` | 동일하게 처리하고, MSI `1605`(이미 설치되지 않은 제품)도 경고 후 계속 |
| `scripts/install-agent-msi.ps1` | Inno 제거 프로그램이 없으면 경고 후 건너뛰고 설치 계속 |
| `scripts/build-inno.ps1` | 로컬 Windows PowerShell 5.1에서 `ISCC /?`의 stderr 출력 때문에 빌드가 중단되던 문제 수정 |
| `docs/INSTALLER.md`, `docs/MSI.md` | 새 동작 반영 |

### 검증

- Inno Setup 6로 Agent/LabManager 설치 프로그램 컴파일 성공, `.iss` BOM `EF BB BF` 유지.
- `node --check` 2개 통과, Release 빌드 경고 0/오류 0, 테스트 **146개 통과**, 시크릿 스캔 162개 파일 정상.

### 릴리스 검증

- 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/44995229665 (성공)
- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.18
- 자산 3개 확인, 릴리스 노트 해시와 API `digest` 일치:
  - `UpdateAgent.Agent-Setup-0.1.18-x64.exe`: `ea8e866d33412f176f1324c3edb694ae11ff33368fbeeede9b37032eb494e07f`
  - `UpdateAgent.LabManager-Setup-0.1.18-x64.exe`: `37f201216f5053dbcc1c849ad45665757c24a4c6fab59dd6291c594ec9f07def`
  - `UpdateAgent.Agent-0.1.18-x64.msi`: `64e2c1e844000cc88d6363679c0342d08cd3031a972b752a829164221c112288`

---

## 2026-11-21 — 5회 연속 자아성찰과 오류 수정 (v0.1.17)

### 배경

- `v0.1.16` 이후 OS 구분/프리셋/PC별 옵션 기능을 요구사항과 실제 코드 흐름에 대해
  **5회 연속 자아성찰**을 수행하고, 확인된 결함을 순차적으로 수정했습니다.

### 5회 자아성찰 결과

| 회차 | 관점 | 확인 결과 |
|---|---|---|
| 1회 | 요구사항 대조 | JS·C# 프리셋이 `pauseUser: true`여서 50대 랩의 "로그온 후 교사 재개 불필요" 요구와 충돌 → 프리셋/기본값 `false`로 변경 |
| 2회 | 데이터 흐름 | 시작 창이 항상 `policy`를 전송해 저장된 PC별 정책이 재사용되지 않음 → **저장된 개별 옵션 사용** 체크박스 추가(체크 시 `policy: null` 전송) |
| 3회 | UI·OS 안전 | PC별 옵션 창이 capability 적용 후 폼을 써서 비활성 오버레이가 체크될 수 있음 → write→apply 순서로 변경. 혼합 OS 안내 문구도 "일부"로 정확화 |
| 4회 | 프리셋 일관성 | C# `SecurityOnly`에 재부팅 상한 3회 누락 → 추가하고 대시보드 기본값과 일치하는 테스트 작성 |
| 5회 | 저장 해석·배포 | 손상된 override JSON이 "PC별 설정"으로 표시됨 → 파싱 실패 시 기본 정책으로 폴백하고 목록에도 개별 옵션으로 표시하지 않음. 런북/버전 동기화 |

### 변경

| 파일 | 변경 |
|---|---|
| `UpdatePolicy.cs` | `PauseOnUserLogon` 기본값 `false` (50대 랩 기준) |
| `UpdatePolicyPresets.cs` | `SecurityOnly`에 `MaxRebootCount = 3` 추가 |
| `AgentPolicyService.cs` | `Parse` → `TryParse`(실패 시 `null`). `GetEffectiveAsync`/`GetSummariesAsync`가 손상된 설정을 개별 정책으로 세지 않음 |
| `app.js` | 저장된 정책 재사용 토글, 프리셋 `pauseUser: false`, capability 순서 수정, 혼합 OS 안내 정확화 |
| `index.html` | 시작 창에 저장된 옵션 사용 체크박스/안내 추가, 로그온 일시중지 기본 해제 |
| 테스트 | 손상된 설정 폴백 2개 + 프리셋 기본값/재부팅 상한 1개 추가(143 → 146개) |
| `DEPLOYMENT.md` | 8-A/8-C 런북에 새 동작 반영 및 변경 이력 추가 |

### 검증

- `node --check` 통과, Release 빌드 경고 0/오류 0, 테스트 **146개 통과**.

### 릴리스 검증

- 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/44900295626 (성공)
- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.17
- 자산 3개 확인, 릴리스 노트 해시와 API `digest` 일치:
  - `UpdateAgent.Agent-Setup-0.1.17-x64.exe`: `414f02fa8365530c0a323e040cf71be6caac80693bf7fa08b397308abd7bffa5`
  - `UpdateAgent.LabManager-Setup-0.1.17-x64.exe`: `2cfd9d4999c325e564efdced024419e7d8f76746e2aea109b64897661430fdf0`
  - `UpdateAgent.Agent-0.1.17-x64.msi`: `1048d92b3b965f635b714fcb3aa65a557b127a5960742b29989b13680dd9392d`
- 문서 정합성 후속 수정: `PILOT.md`의 "일시중지 기본 체크" 설명을 새 기본값(해제)에 맞게 정정.

---

## 2026-11-21 — 혼합 OS 선택 시 오버레이 옵션 유지 (v0.1.16)

### 배경

- v0.1.15 릴리스 검토 중, Windows 11과 Server Core를 함께 선택하면
  Server Core 때문에 오버레이 체크박스가 **전체 비활성화**되어 Windows 11 PC의 오버레이까지 꺼지는 문제를 발견.
- 서버·에이전트는 이미 PC별 OS로 정책을 정리하므로 UI도 같은 기준을 따라야 합니다.

### 변경

| 파일 | 변경 |
|---|---|
| `app.js` | `capabilitiesFor`가 `supportsOverlayAny`(한 대라도 지원)와 `supportsOverlayAll`(모두 지원)를 분리 반환 |
| `app.js` | 오버레이 체크박스는 `supportsOverlayAny`에서 선택 가능. OS mix/프리셋 안내는 `supportsOverlayAll` 기준으로 "OS별로 자동 조정" 표시 |
| `app.js` | 대상 선택이 없을 때 Server Core 안내가 잘못 표시되지 않도록 처리 |

### 검증

- `node --check` 통과, Release 빌드 경고 0/오류 0, 테스트 **143개 통과**, 비밀정보 스캔 162개 파일 정상.

### 릴리스 검증

- 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/44898936852 (성공)
- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.16
- 자산 3개 확인, 릴리스 노트 해시와 API `digest` 일치:
  - `UpdateAgent.Agent-Setup-0.1.16-x64.exe`: `b4b3b3fdf21e396e3dd8222835489716fa96aab0f4d12cf77d097b3ba53031bf`
  - `UpdateAgent.LabManager-Setup-0.1.16-x64.exe`: `4cb6b4fcf5f8bbd9a623a3fc738e10f7f441c8715b2603c4c7bc0c3cd864adb3`
  - `UpdateAgent.Agent-0.1.16-x64.msi`: `1fce3d26ca6cb14ae83a09b19805e758022bf186318e9fd1f672dae23ea6faeb`

---

## 2026-11-21 — Windows 종류 구분과 업데이트 옵션 선택 (v0.1.15)

### 배경

- 50대 랩에 Windows 11, Windows 10 22H2 ESU, Windows Server 2016~2025(Server Core 포함)가 섞여 있어
  교사가 OS 종류를 한눈에 구분하고, OS에 맞는 업데이트 옵션을 선택해야 하는 요청.
- 기존에는 `OsInfo`에 구분 정보가 있었지만 대시보드에서는 이름/빌드만 표시했고,
  작업 시작 옵션은 모든 PC에 동일한 값만 전달했다.

### 구현

| 영역 | 변경 |
|---|---|
| 공통 모델 | `OsInfo.GroupId/GroupLabel/ReleaseLabel` 추가(서버는 빌드 기준 릴리스 표시), `UpdatePolicy.SanitizeFor/SanitizationNotes`, `UpdatePolicyPresets` 추가 |
| LabManager 저장 | `settings` 키 `agent-policy:{agentId}`에 PC별 정책 저장. `LabStore.DeleteSettingAsync/GetSettingsByPrefixAsync` 추가 |
| LabManager 서비스 | `AgentPolicyService`가 PC별 정책 > 기본 정책 순서로 해석하고 OS 안전 규칙을 적용. 체크인 응답도 해당 PC의 유효 정책 반환 |
| LabManager API | `GET /api/admin/agents/policies`, `GET/PUT/DELETE /api/admin/agents/{id}/policy` 추가. 작업 시작 시 PC별 정책 해석, OS 조정 사유를 `warnings`로 반환, `saveAsAgentPolicy` 지원 |
| 대시보드 | OS 필터 칩/개수, OS 그룹 칩, **개별 옵션** 표기, PC별 옵션 모달, 작업 시작 창의 OS별 프리셋·호환성 안내 추가 |
| 에이전트 | 작업 시작/검색/ApplyPolicy 직전에도 `SanitizeFor`를 호출해 서버 전달 값과 관계없이 OS 안전 규칙 강제 |

### OS 안전 규칙

- 기능 업데이트: Windows 10 / LTSC / Server에서는 옵션과 승인 릴리스를 자동 제거.
- 오버레이: Server Core에서는 자동 비활성화.
- 기능 업데이트는 2차 승인 워크플로 전용이라 모든 프리셋에서 기본 비활성화 유지.
- PC별 정책이 있어도 조회·작성·실행 시마다 OS로 재검증하므로 지원되지 않는 옵션이 남지 않습니다.

### 검증

- 빌드 경고 0/오류 0, 테스트 **143개 통과**(기존 126개 + 신규 17개).
- 신규 테스트: OS 그룹 분류/릴리스 표기, 정책 정리, 프리셋, PC별 정책 저장·삭제·요약.
- `docs/DEPLOYMENT.md`에 **8-C. Windows 종류 구분과 업데이트 옵션 선택** 추가.

### 릴리스 검증

- 워크플로: https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/44898414773 (성공)
- 릴리스: https://github.com/ahbiyout-all/WinAutoUpdate/releases/tag/v0.1.15
- 자산 3개(설치 파일 2개 + MSI 1개) 확인, 릴리스 노트 해시와 API `digest` 일치:
  - `UpdateAgent.Agent-Setup-0.1.15-x64.exe`: `dc5b8fb615975232a973dc92f753db05127e7687f348b355c529ad948f9e48ac`
  - `UpdateAgent.LabManager-Setup-0.1.15-x64.exe`: `68937a2d7bb35a1a4fc7fe2314bdb212c6c871bb836d00fdeae8947b4362510d`
  - `UpdateAgent.Agent-0.1.15-x64.msi`: `16ec1211defdd6dab1114e24042a4f525ff21304e1dd1061e48f3332537d2fe3`

---

## 2026-11-21 — 개별 수동 업데이트 강제 중단 (대시보드 + 오버레이 단축키)

### 배경

- 학생이 시작한 수동 업데이트를 교사가 개별적으로 즉시 중단할 수 있는 기능 요청.
- 중단 주체는 **(1) 교사 대시보드의 개별 작업 강제 중단**과 **(2) 오버레이 긴급 중단 단축키** 두 경로로 확정.

### 구현

| 경로 | 변경 |
|---|---|
| 공통 모델 | `LocalControlActions.CancelUpdate`, `CancelJobCommandPayload { Force }` 추가 |
| 작업 러너 | `CancelAsync(bool force, CancellationToken)` 오버로드 추가. 기존 `CancelAsync(ct)`는 force=false로 유지. `MarkCancelled`로 단계/메시지 통일(`강제 중단됨`), `_forceCancelled` 체크포인트 추가 |
| LabManager | `POST /api/admin/jobs/{jobId}/force-stop` 추가. `CancelJob` 명령에 `Force=true` 본문 전송, 감사 액션 `force-stop` |
| CommandExecutor | `CancelJob`이 payload의 `Force`를 읽어 러너에 전달하고, 강제 중단 시 오버레이에 안내 메시지 전송 |
| 대시보드 | 작업 행에 **강제 중단** 버튼(빨강) 추가. 경고 확인창(재부팅 취소·남은 업데이트 미설치·설치 중 항목 완료 가능) 후 전송 |
| 로컬 제어 | `LocalUpdateTrigger`에 취소 대리자/오버레이 숨김 콜백 추가(기존 생성자 호출 호환). `cancel-update` 요청은 항상 force로 처리 |
| 오버레이 | 저수준 키보드 훅에 `Ctrl+Shift+U` 2회 감지기(`EmergencyStopDetector`, 2초 창, 자동 반복 입력 제외) 추가. 첫 입력 시 안내, 두 번째 입력 시 로컬 파이프로 중단 요청 |
| 오버레이 UI | 안내 Notice 텍스트/표시 속성과 단축키 힌트 추가. 숨김 메시지에 안내가 있으면 4초간 표시 후 닫고, 입력 잠금은 즉시 해제 |

### 안전 경계

- 강제 중단도 **진행 중인 WUA 설치 자체**는 멈추지 않습니다. 설치가 끝나는 시점에 `취소됨`으로 마무리하고
  남은 업데이트는 설치하지 않습니다(시스템 손상 방지). 예약 재부팅은 즉시 취소됩니다.
- `LocalControlPipeServer`는 기존처럼 인증 사용자에게 읽기-쓰기를 허용하므로 학생 세션에서도 단축키 요청이 동작합니다.
- `OverlayJobProgressSink`에 숨김 후 suppression 추가: 강제 중단/입력 해제 뒤 러너가 마지막 `취소됨` 진행률을
  보내도 오버레이가 다시 나타나지 않습니다(새 작업 시작 시 자동 해제).
- 학생 암호 저장/자동 로그온/`runas`/`schtasks /RP`는 여전히 구현하지 않습니다.

### 테스트·문서

- 테스트 추가: 로컬 취소 트리거(force 전달·오버레이 숨김·작업 없음), `CancelJobCommandPayload` 직렬화,
  `IsCombo` 보조키 조합, 2회 입력 감지(창 내/창 초과/리셋).
- `docs/DEPLOYMENT.md`에 **8-B. 개별 수동 업데이트 강제 중단** 추가, `docs/PILOT.md` 체크리스트·제한 사항 갱신.
- 검증: 빌드 경고 0/오류 0, 테스트 **126개 통과**(기존 113개 + 신규 13개).
- 릴리스 `v0.1.14` / workflow [#44895859811](https://github.com/ahbiyout-all/WinAutoUpdate/actions/runs/44895859811)
  성공. 공개된 설치 파일 3개 해시가 릴리스 노트와 일치함을 GitHub REST API로 확인:
  Agent Setup `43966c2b…`, LabManager Setup `74e289f2…`, MSI `2044eab1…`.

---

## 2026-11-21 — 재부팅 후 로그온 암호 대비 안내 보강

### 배경

- 학생 PC가 업데이트 중 자동 재부팅된 뒤 로그온 암호가 요구되는 경우, 작업이 중단되거나
  오버레이가 표시되지 않는 것 아닌지 확인 요청이 있었다.

### 확인 내용

| 항목 | 실제 구현 |
|---|---|
| 재부팅 후 재개 | `UpdateAgentService`(LocalSystem, 자동 시작)가 부팅 직후 `ResumeIfNeededAsync` 실행. 로그온/암호 불필요 |
| 오버레이 | `SessionWatcherService`가 5초마다 WTS 세션을 조회해 로그온된 세션에만 `SessionHelper` 실행. 로그온 화면/secure desktop에는 표시되지 않음 |
| 일시중지 정책 | `PauseOnUserLogon` 기본값 `true`. 학생이 로그온하면 작업이 `사용자 로그온으로 일시중지` 상태가 되어 교사 **재개** 필요 |

### 변경

- `docs/DEPLOYMENT.md`에 **8-A. 재부팅 후 로그온 암호가 있는 경우** 추가: 동작 순서, 상황별 표,
  배포 체크리스트(**사용자 로그온 시 일시중지 해제** 포함), 의도적으로 구현하지 않는 항목.
- 기존 "재로그온 후 작업을 재개" 문구를 "부팅 직후 로그온과 무관하게 재개, 오버레이는 로그온 후"로 정정.

- 제품 코드 변경 없음(버전 `0.1.13` 유지). 암호 저장·자동 로그온·`runas`/`schtasks /RP` 암호 전달은
  기존 결정대로 구현하지 않음.

### 검증

- `Worker.cs`, `UpdateJobRunner.ResumeIfNeededAsync`, `SessionWatcherService`, `UserSessionProbe`,
  `UpdatePolicy.PauseOnUserLogon` 소스를 직접 읽어 동작 확인.
- 문서 변경만 있었으므로 빌드/테스트는 재실행하지 않음(직전 전체 검증 결과 동일).

---

## 2026-11-21 — 50대 랩 연결 배포 스크립트·런북

### 배경

- 교사 PC 1대를 허브로 두고 학생 PC 약 50대가 교사 PC만 바라보는 폴링 토폴로지는 설계되어 있었으나,
  실제 배포에 쓸 교사 PC 구성 스크립트와 학생 PC 일괄 배포 산출물, 운영 런북이 없었다.
- WORKGROUP 환경에서는 원격 실행 수단이 환경마다 다르므로, 특정 방식에 묶이지 않는 패키지 생성 방식을 택했다.

### 변경

| 항목 | 내용 |
|---|---|
| `scripts/setup-labmanager-lab.ps1` (신규) | 교사 PC에서 토큰/수신 URL 설정, TCP 5080 방화벽, 로그온 시 헤드리스 서버 자동 시작 예약 작업, `/api/health` 검증. `-DryRun` 및 단계별 `-Skip*` 지원 |
| `scripts/deploy-agents.ps1` (신규) | 인벤토리 CSV → PC별 자체 완결 패키지(인스톨러 + 토큰 파일 + `install-agent.cmd`) 생성. 토큰은 `/AgentTokenFile`로만 전달되고 성공 시 삭제. `-ExecuteLocal`로 1대 로컬 설치 가능 |
| `scripts/install-agent.cmd` (생성물) | 관리자 확인 → ACL 적용 → `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART` 설치 → 토큰 파일 정리. CRLF/ASCII 유지 |
| `scripts/agents.sample.csv` (신규) | `ComputerName,MAC,IP` 인벤토리 양식 |
| `.gitignore` | `!scripts/*.csv` 추가. 생성되는 `deploy/`는 기본적으로 제외되어 토큰 파일이 커밋되지 않음 |
| `docs/DEPLOYMENT.md` (신규) | 50대 연결 토폴로지, IP/DNS, 토큰, 패키지 생성/실행(PsExec·WinRM·USB), 검증, 운영, 문제 해결, 보안 런북 |
| `README.md` | 새 문서/스크립트 링크와 표 행 추가 |

- 제품 코드와 인스톨러 소스는 변경하지 않았다. 문서·배포 도구 추가이므로
  `Directory.Build.props`의 버전은 `0.1.13`으로 유지하고 새 릴리스/태그를 만들지 않았다.
- 학생 계정 암호는 수집·저장하지 않는다. 헤드리스 서버는 교사 로그온 시 예약 작업으로 시작되며,
  앱 모드 창을 닫아도 서버는 유지된다.

### 검증

- 두 신규 `.ps1` 파일의 PowerShell 파서 구문 검사 통과.
- `deploy-agents.ps1`을 임시 인스톨러/토큰/샘플 CSV로 실제 실행해 3개 패키지 생성 확인.
  생성된 `install-agent.cmd`의 URL·PC명·인스톨러명 치환, CRLF 35개/LF 0개, `manifest.csv` 내용 확인.
- `setup-labmanager-lab.ps1`은 관리자 권한이 필요한 환경이라 실제 실행은 하지 못했다.
  관리자 검사만 우회한 임시 복사본으로 `-DryRun` 경로(설정/방화벽/예약 작업 계획 출력)와
  샘플 토큰 거부 동작을 확인했다.
- `scripts\github-push.ps1 -Bump none -AllowSameVersion -DryRun` 실행 결과:
  빌드 경고 0/오류 0, 테스트 113개 통과, 비밀값·개인정보 검사(158개 텍스트 파일) 이상 없음.
- 실제 50대 설치, 교사 PC 방화벽/예약 작업 변경, PsExec/WinRM 원격 실행은
  대상 PC와 자격 증명이 없어 로컬에서 검증하지 못했다.

---

## 2026-11-21 — 인스톨러 단계 안내 및 자동 진행 (v0.1.13)

### 배경

- 기존 인스톨러는 `종료 → 언인스톨 → 설치` 순서를 코드로 보장했지만, 화면에는 별도 안내 없이 곧바로 다음 단계로 넘어갔다.
- 덮어쓰기 설치 시 실행 중인 앱이 강제 종료되거나 기존 설치가 제거되는 순간을 사용자가 알기 어려웠다.

### 변경

| 항목 | 내용 |
|---|---|
| `installer/InnoSetup/*.iss` | `ShowStepNotice` 추가. 진행 페이지에 단계 안내와 카운트다운을 표시하고 5초 후 자동 진행 |
| 안내 단계 | `기존 앱 종료` → `기존 설치 제거` → `새 버전 설치` (Agent/LabManager 공통) |
| 무인 설치 | `WizardSilent`일 때 안내와 대기를 생략해 기존 자동 배포 지연 없음 |
| 조정 값 | `.iss` 상단 `NoticeDelaySeconds`(기본 5초)로 대기 시간 변경 가능 |

- 기존 종료 실패 시 중단, 설정 백업/복원, 서비스 복구 설정, 방화벽 규칙 로직은 변경하지 않았다.
- `InitializeSetup`에서 하던 프로세스 종료를 `PrepareToInstall`로 옮겨, 안내 화면이 종료 단계보다 먼저 표시되도록 했다.

### 검증

- Inno Setup 6 `ISCC.exe`로 Agent/LabManager 인스톨러 모두 컴파일 성공(경고/오류 없음).
- 두 `.iss` 파일의 UTF-8 BOM(`EF-BB-BF`) 유지 확인.
- 실제 권한 상승 덮어쓰기 설치에서의 안내 화면 표시/자동 전환은 로컬 환경에서 검증하지 못했다.
- 릴리스 워크플로 실행 #44886868753 성공. 업로드 자산은 설치 파일 3개뿐이다.
- 공개된 `v0.1.13` 릴리스의 설치 파일 3개 해시가 릴리스 노트와 일치함을 확인:
  - `UpdateAgent.Agent-Setup-0.1.13-x64.exe` `8a8ac1be39061aa193fcc849633d6a1348dc92db0e9fe2844f3cf9dbf73244c4`
  - `UpdateAgent.LabManager-Setup-0.1.13-x64.exe` `b2ba60e9aa56c0bc55ca6d189faaf1b60f1a0219c8f80c52234f9b8121aaff17`
  - `UpdateAgent.Agent-0.1.13-x64.msi` `1ff6512ff31ae7448a3b5301d622540d8d7050f8594eb084b239d27d73c9df8a`

---

## 2026-11-21 — 별도 창에서 실시간 작업 현황 모니터링 (v0.1.12)

### 배경

- 기존 교사 대시보드는 단일 `--app=` 창에서 5초 폴링으로만 갱신되어, 작업 제어와 전체 현황 관찰을 동시에 하기 어려웠다.
- 여러 PC의 작업 진행을 별도 탭/창에서 실시간으로 보고 싶은 요구가 있었다.
- 실시간 전달은 새 인프라 없이 인메모리 이벤트 버스 + SSE로 구현하고, 기존 대시보드 폴링은 변경하지 않는다.

### 변경

| 항목 | 내용 |
|---|---|
| `LabManager/Live/LiveEventBus.cs` (신규) | 버전과 대기 작업을 공유하는 인메모리 신호 버스. 체크인/작업 변경 시 모든 구독자에 즉시 전달 |
| `LabManager/Live/LiveSnapshot.cs` (신규) | 에이전트/작업 요약과 전체 카운트를 담는 스냅샷 모델 및 빌더 |
| `LabManager/Program.cs` | `/api/admin/live` SSE 추가(초기+변경 시 즉시, 15초 하트비트). 체크인/작업 시작·제어/Maestro 확인에서 신호 발행 |
| `LabManager/wwwroot/monitor.html`, `monitor.js` (신규) | 전용 모니터 페이지. 토큰 배너, 연결 상태, 통계, 진행 중 작업/에이전트 표, 검색 필터, 재연결 |
| `LabManager/wwwroot/index.html`, `app.js`, `styles.css` | 대시보드에 **작업 현황 모니터** 버튼 추가, `/?job=<id>` 상세 딥링크 처리, 모니터 스타일 추가 |
| `LabManager.Desktop/DesktopSettings.cs`, `BrowserLauncher.cs`, `App.xaml.cs` | `MonitorUrl`(`/monitor.html`), `OpenMonitor`, `--monitor` 인자 지원(전용 바로가기) |
| 테스트 | 이벤트 버스·스냅샷 빌더·모니터 URL·앱 모드 인자 6개 추가(전체 113개 통과) |

- SSE는 `EventSource`가 사용자 지정 헤더를 보내지 못하므로 `fetch` 스트림으로 `X-Admin-Token`을 전달한다.
- `localhost`는 `127.0.0.1`로 정규화하고, SPA 폴백이 없으므로 모니터 경로는 `/monitor.html`을 사용한다.
- 두 창은 같은 브라우저 프로필을 공유하므로 토큰을 다시 입력하지 않아도 된다.
- 서버는 창을 닫아도 기존과 같이 백그라운드에 남는다.

### 검증

- 빌드 경고 0/오류 0, 테스트 113개 통과, 정적 검사 통과.
- 로컬 헤드리스 서버에서 `/monitor.html`, `/monitor.js`, `/styles.css` 200 응답과
  `/api/admin/live`의 `text/event-stream` 스냅샷 프레임을 확인.
- 체크인 직후 약 1ms 내 새 스냅샷이 재전송되고 신규 에이전트가 반영됨을 확인.
- `.iss` 파일 2개의 UTF-8 BOM(`EF-BB-BF`)이 릴리스 전후 모두 유지됨을 확인.
- `dotnet publish` 산출물의 `wwwroot`에 `monitor.html`/`monitor.js`가 포함됨을 확인.
- 릴리스 워크플로 실행 #44882964603 성공. 업로드 자산은 설치 파일 3개뿐이다.
- 공개된 `v0.1.12` 릴리스의 설치 파일 3개 해시가 릴리스 노트와 일치함을 확인:
  - `UpdateAgent.Agent-Setup-0.1.12-x64.exe` `b6bcbb69dfc059e6b0d68afc00d3f470c2ad68132008148b303c46860cb37aed`
  - `UpdateAgent.LabManager-Setup-0.1.12-x64.exe` `0e686499ba37ca711717939e9b60126195cafcdac63330fbda6c3f8e173f9195`
  - `UpdateAgent.Agent-0.1.12-x64.msi` `01003c2ec39203cb5019b9ba29fbf765f80deb162306de973a5dfef37e0f60db`
- 실제 권한 상승 설치, 2창 동시 모니터링, 오버레이/재부팅 시나리오는 로컬 환경에서 검증하지 못했다.

---

## 2026-11-21 — 학생용 앱에서 수동 업데이트 시작 (v0.1.11)

### 배경

- 학생용 상태 앱(`UpdateAgent.Agent.Desktop`)은 상태 조회만 가능한 읽기 전용 앱이었다.
- 실제 작업은 관리자 PowerShell에서 `UpdateAgent.Cli run --confirm-maestro`로 시작할 수 있었지만,
  이 작업은 로컬 저장소에만 기록되어 교사 대시보드에 나타나지 않았다.
- 학생이 상태 앱에서 직접 작업을 시작하면서도 실행 중인 서비스를 통해 대시보드에 보고되도록 할 필요가 있었다.

### 변경

| 항목 | 내용 |
|---|---|
| `Shared/UpdateAgentConstants.cs` | 로컬 제어 파이프 이름 `UpdateAgent.LocalControl.v1` 추가 |
| `Shared/Models/LocalControlModels.cs` (신규) | `start-update` 요청/응답 DTO. 요청은 작업 종류와 Maestro 확인 여부만 포함 |
| `Core/Comms/LocalControlPipe.cs` (신규) | 요청 1줄/응답 1줄 파이프 서버·클라이언트. 최대 요청 크기 제한, 응답 시간 제한, 오버레이와 동일한 ACL(인증 사용자 읽기-쓰기) |
| `Service/Configuration/ServerPolicyProvider.cs` (신규) | 캐시된 서버 정책 로더. `CommandExecutor`도 함께 사용하도록 정리 |
| `Service/Comms/LocalUpdateTrigger.cs` (신규) | 알 수 없는 작업 거부, Maestro 미확인 차단, 확인 주체를 서버에서 `student`로 고정 |
| `Service/Worker.cs`, `Program.cs` | 파이프 서버 시작/종료, 성공 요청 시 즉시 체크인으로 대시보드 반영 |
| `LabManager/Program.cs` | 체크인으로 처음 발견된 Maestro 필요 작업에 대해 학생 확인 체크리스트를 자동 생성 |
| `Agent.Desktop/MainWindow.xaml(.cs)`, `Services/LocalUpdateClient.cs` | **업데이트 시작** 버튼, Maestro/재부팅 확인 창, 결과 표시 및 상태 새로고침 |
| 테스트 | 직렬화·정책 로더·트리거 검증·파이프 왕복 등 9개 추가(전체 107개 통과) |

- 토큰은 여전히 학생 앱에 저장하지 않는다.
- 진행 중인 작업이 있으면 시작 버튼을 비활성화하고, 재개/일시중지/취소는 대시보드에서 처리한다.
- CLI `run`은 로컬 전용 경로로 남으며, 대시보드 보고가 필요한 경우 학생 앱이나 대시보드를 사용한다.

### 검증

- 빌드 경고 0/오류 0, 테스트 107개 통과, 정적 검사 통과.
- 파이프 서버/클라이언트 왕복, Maestro 미확인 차단, 확인자 고정(`student`), 정책 로딩 테스트 통과.
- 릴리스 워크플로 실행 #44880708788 성공. 업로드 자산은 설치 파일 3개뿐이다.
- 공개된 `v0.1.11` 릴리스의 설치 파일 3개 해시가 릴리스 노트와 일치함을 확인:
  - `UpdateAgent.Agent-Setup-0.1.11-x64.exe` `6884818922ae9b60479f595196a7aa9fb27670eaf2c975745b5e7f0502e9146e`
  - `UpdateAgent.LabManager-Setup-0.1.11-x64.exe` `a52e8b53f434a52cfd85cb789ee7f08a62bb840f0b18fee8d67b7d4a6a085d2d`
  - `UpdateAgent.Agent-0.1.11-x64.msi` `2bafa00505a12e7d716fa7bed0383f86258ea92e0875cbaafc7263ffdf0535f0`
- 실제 권한 상승 설치/오버레이/재부팅 시나리오는 로컬 환경에서 검증하지 못했다.

---

## 2026-11-21 — 대시보드에서 관리자 기본 토큰 표시 및 서버 토큰 변경 (v0.1.10)

### 배경

- LabManager 대시보드는 설치 시 기본값인 샘플 관리자 토큰(`sample-*-token-replace-before-pilot`)을 화면에 표시하지 않아 첫 실행 시 어떤 값을 입력해야 하는지 알기 어려웠다.
- 기존 **토큰** 창은 브라우저 localStorage 값만 바꿀 수 있어, 서버의 `AdminToken`을 변경하려면 쓰기 권한이 필요한 Program Files의 `appsettings.json`을 직접 수정해야 했다.

### 변경

| 항목 | 내용 |
|---|---|
| `wwwroot/index.html`, `app.js`, `styles.css` | 토큰 창에 샘플 관리자 토큰 표시 + **이 값 사용** 버튼, 서버 토큰 변경 입력/확인/버튼, 상태 배지 추가 |
| `Auth/AdminTokenStore.cs` (신규) | 변경된 토큰을 `%LOCALAPPDATA%\UpdateAgent\LabManager\runtime-admin-token.json`에 원자적으로 저장. 8자 이상, 기본/샘플 토큰 거부 |
| `Auth/TokenAuthMiddleware.cs` | `/api/admin` 인증을 `AdminTokenStore.CurrentToken`으로 수행 → 변경 즉시 반영 |
| `Program.cs` | `GET/POST /api/admin/token` 추가(인증 필수). GET은 상태만, POST는 변경 및 감사 로그 `token-change` 기록 |
| `UpdateAgent.Shared/UpdateAgentConstants.cs` | `SampleAdminToken`, `SampleAgentToken`, `IsPlaceholderToken` 추가 |
| 테스트 | 즉시 반영, override 저장/재시작/검증 등 9개 추가(전체 98개 통과) |

- 서버 토큰을 바꾸면 브라우저 localStorage도 새 값으로 갱신되어 다음 요청부터 새 토큰이 사용된다.
- `appsettings.json`의 `AdminToken`은 그대로 두고 런타임 override가 우선하므로 Program Files 쓰기 권한이 필요 없다.
- 에이전트 토큰(`AgentToken`)은 이번 범위 밖이며 기존 `configure-labmanager.ps1`로 별도 교체한다.
- 공개된 샘플 값은 화면에만 표시하고, 실제 현재 토큰 값은 API 응답에 포함하지 않는다.

### 검증

- 빌드 경고 0/오류 0, 테스트 98개 통과, 정적 검사 통과.
- 실제 LabManager 프로세스에서 `/api/admin/token` 흐름 확인: 미인증 401 → 샘플 토큰 200 → 변경 200 → 기존 토큰 401 → 새 토큰 200, override 파일 생성 확인.
- 로컬 Inno Setup 및 MSI 빌드 성공.
- 공개된 `v0.1.10` 릴리스의 설치 파일 3개 해시가 릴리스 노트와 일치함을 확인:
  - `UpdateAgent.Agent-Setup-0.1.10-x64.exe` `740852cc228c23a509025acd5ed48a1bce3f03b165bd956cff4bda021c659aff`
  - `UpdateAgent.LabManager-Setup-0.1.10-x64.exe` `853db7a5b1a3768d327bcd832d1965861bf08abe8510fab9088c223e16ddb7d6`
  - `UpdateAgent.Agent-0.1.10-x64.msi` `06411ee9478a0d1fc4d79e219e957ca52d96c2ba36ed5f043d0d7b542003ae7d`
- 릴리스 워크플로 실행 #44877569180 성공. 업로드 자산은 설치 파일 3개뿐이다.
- 최초 실행 #44876909662은 `.iss` 파일의 UTF-8 BOM 누락으로 실패했고, BOM 복구 커밋(`a96fae2`)으로 태그를 갱신한 뒤 재실행해 성공했다.

---

## 2026-11-20 — 업그레이드 시 기본 토큰 자동 교체 (v0.1.9)

### 발견한 오류

- v0.1.8은 설치 파일에 샘플 토큰을 넣었지만, **기존 설치를 덮어쓰는 업그레이드 경로**에서는 `appsettings.json`을 백업→복원하므로 예전의 `change-me-*` 값이 그대로 돌아왔다.
- 결과적으로 v0.1.8로 업그레이드해도 서버가 시작되지 않고 대시보드 실행이 건너뛰어졌다.

### 수정

| 항목 | 내용 |
|---|---|
| `installer\InnoSetup\UpdateAgent.LabManager.iss` | 복원된 `appsettings.json`에 `change-me-*`가 남아 있으면 샘플 토큰(`sample-*-token-replace-before-pilot`)으로 자동 교체 |
| 교체 범위 | `change-me-admin-token`, `change-me-agent-token`만 치환 → 사용자가 이미 설정한 토큰은 유지 |
| 실패 처리 | 교체 실패 시 설치 중단(기존 백업/복원 실패 처리와 동일) |

- 신규 설치는 기존과 같이 페이로드의 샘플 토큰을 그대로 사용한다.
- `HasDefaultLabManagerToken`이 복원 후 파일을 검사하므로 대시보드 자동 실행도 정상 동작한다.

### 검증

- Inno Setup 컴파일 성공, 빌드 경고 0/오류 0, 테스트 89개 통과, 정적 검사 통과.
- `change-me-*` 설정을 샘플 토큰으로 치환하는 로직을 시뮬레이션해 유효한 JSON과 잔여 `change-me-` 0개를 확인.
- 로컬 빌드 SHA-256(CI 재빌드 시 달라질 수 있음):
  - `UpdateAgent.Agent-Setup-0.1.9-x64.exe` `3cff19be4a8a3ed5717c6b3e508b3d225f1a6d6e6362276c7c0a3fb1aedf80a4`
  - `UpdateAgent.LabManager-Setup-0.1.9-x64.exe` `83e7e96c6433bc998774c4c8d216664ebabc35179949a7aa703ea43854b48c18`
  - `UpdateAgent.Agent-0.1.9-x64.msi` `d7e1d59d492ede6a281f8bf8225ab08a8680e7888d9ba42b079f3f0e973c5f21`
- 공개된 `v0.1.9` 릴리스의 설치 파일 3개 해시가 릴리스 노트와 일치함을 확인:
  - `UpdateAgent.Agent-Setup-0.1.9-x64.exe` `16bc148ab8d870db4c04ef02a46c0dd138f4d0d77a575247c262c02859e35647`
  - `UpdateAgent.LabManager-Setup-0.1.9-x64.exe` `60b77623ccfefd8e882135aeaa43ca29f27ca7e1cfa4df4fb42e34ab710ed13b`
  - `UpdateAgent.Agent-0.1.9-x64.msi` `95805fd6bf10528132302e1c56349fc42d7439e7404c5c7e42b819cd754da457`
- 릴리스 워크플로 실행 #10 성공. GitHub 자동 생성 소스 코드 2개를 제외한 업로드 자산은 설치 파일 3개뿐이며 기존 릴리스와 동일한 형태다.
- 기존 `v0.1.8` 이하 릴리스는 변경하지 않음.

### 보안 주의

- 샘플 토큰은 공개된 값이므로 실제 배포/파일럿 전 반드시 `configure-labmanager.ps1`로 교체해야 한다.

---

## 2026-11-20 — LabManager 샘플 토큰 기본값 제공 (v0.1.8)

### 배경

- 교사용 LabManager 설치 후 `appsettings.json`에 `change-me-*`가 남아 있으면 서버가 즉시 종료되어 대시보드 런처가 오류를 표시했다.
- 사용자가 설치 직후 바로 실행할 수 있도록 기본값에 샘플 토큰을 넣어 달라고 요청했다.

### 변경

| 항목 | 내용 |
|---|---|
| `src\UpdateAgent.LabManager\appsettings.json` | `AdminToken`/`AgentToken`을 `sample-*-token-replace-before-pilot`으로 변경 |
| `configure-labmanager.ps1` | 실제 토큰으로 교체할 때 샘플 값도 거부하도록 검사 확장 |
| `Program.cs` | 기존대로 `change-me-*`만 거부 → 샘플 값으로 서버가 정상 시작 |
| `docs\PILOT.md` | 샘플 값도 파일럿에서 그대로 쓰지 말고 반드시 교체한다는 경고 추가 |

- 값 자체에 `replace-before-pilot`이 들어 있어 설정 파일을 열면 교체 필요성을 알 수 있다.

### 검증

- 샘플 토큰으로 `--headless` 서버 기동 후 `/api/health`가 `200` 반환 확인.
- 빌드 경고 0/오류 0, 테스트 89개 통과.
- 로컬 빌드 SHA-256(CI 재빌드 시 달라질 수 있음):
  - `UpdateAgent.Agent-Setup-0.1.8-x64.exe` `1dde1047334eb6d9b3e25d83b205fcc2b896441f711f29b08ce3fb6802d52009`
  - `UpdateAgent.LabManager-Setup-0.1.8-x64.exe` `db96f87cb75d75bd3d5c630c827ae043b87d4b0a0079353a7ec5c7860abc3f45`
  - `UpdateAgent.Agent-0.1.8-x64.msi` `3a7fba24e25cfc02379ad6bff98bed97a50fa9f1fe188d17000add12b17a647b`
- 공개된 `v0.1.8` 릴리스의 설치 파일 3개 해시가 릴리스 노트와 일치함을 확인:
  - `UpdateAgent.Agent-Setup-0.1.8-x64.exe` `fce2ff097c4e644cc8924d0dcb1c8e994f71313f79cc25da41342b77cf336b9e`
  - `UpdateAgent.LabManager-Setup-0.1.8-x64.exe` `09fe89e8fbe27e3098ddac89d8289201d9394f1c0498567651ee75832c79323b`
  - `UpdateAgent.Agent-0.1.8-x64.msi` `faba1673c3fdd738ee6ceadae77669e23c1f13d20865c8c322305cf8cbb8adc4`
- 릴리스 워크플로 실행 #9 성공. GitHub 자동 생성 소스 코드 2개를 제외한 업로드 자산은 설치 파일 3개뿐이며 기존 릴리스와 동일한 형태다.
- 기존 `v0.1.7` 이하 릴리스는 변경하지 않음.

### 보안 주의

- 샘플 토큰은 공개된 값이므로 실제 배포/파일럿 전 반드시 `configure-labmanager.ps1`로 교체해야 한다.

---

## 2026-11-20 — 학생 데스크톱 앱 창이 표시되지 않는 결함 수정 (v0.1.7)

### 발견한 오류

- 학생용 `UpdateAgent.Agent.Desktop.exe`가 실행되면 프로세스는 살아 있지만 창이 전혀 나타나지 않았다.
- `src\UpdateAgent.Agent.Desktop\App.xaml`에 `StartupUri="MainWindow.xaml"`이 누락되어 WPF가 `MainWindow`를 생성하지 않았다.
- `App.xaml.cs`가 비어 있어 대체 시작 코드도 없었다. (SessionHelper는 코드에서 창을 만들고, LabManager Desktop은 의도적으로 창이 없다.)
- 이전 검증은 `tasklist`로 프로세스 존재만 확인하고 `MainWindowHandle`을 확인하지 않아 놓쳤다.

### 수정

| 항목 | 내용 |
|---|---|
| 변경 | `App.xaml`에 `StartupUri="MainWindow.xaml"` 추가 |
| 검증 | 재빌드 후 프로세스 실행 시 `MainWindowHandle` ≠ 0, 창 제목 `UpdateAgent 상태` 확인 |

### 영향

- `v0.1.6` 이하에서 학생용 상태 앱을 실행해도 창이 보이지 않는다. `v0.1.7` 사용을 권장한다.

### 검증

- `dotnet build -c Release`: 경고 0/오류 0, 테스트 89개 통과, 정적 검사 통과.
- Inno Setup 6.7.1 재컴파일 성공, MSI 재빌드 성공, UTF-8 BOM 유지.
- 로컬 빌드 SHA-256(CI 재빌드 시 달라질 수 있음):
  - `UpdateAgent.Agent-Setup-0.1.7-x64.exe` `756543b52f556c8b29df0a0fb416f9ff182800ecd2949ff1bae924da0c987cdb`
  - `UpdateAgent.LabManager-Setup-0.1.7-x64.exe` `e95901327a40b6dbc39a719db5ebc117de2daed94bfa7eb342d96d32e5988a35`
  - `UpdateAgent.Agent-0.1.7-x64.msi` `65dfee01b2b9cdbebabc6bb6fef6fd18d4ab5c0bdce655b7041ea0882e7b4a77`
- 공개된 `v0.1.7` 릴리스의 설치 파일 3개 해시가 릴리스 노트와 일치함을 확인:
  - `UpdateAgent.Agent-Setup-0.1.7-x64.exe` `5880448dc1f2e81035a7e4628ffcf6f163c4ea0f2a0f047a4023ae700007863f`
  - `UpdateAgent.LabManager-Setup-0.1.7-x64.exe` `2c4ad498c612b94be6a5628a76ea2f950a3bfb6c7e264431350a481e0265d2ff`
  - `UpdateAgent.Agent-0.1.7-x64.msi` `d4177455d5ec64ec19026d73269b8c558afea91e363a1aab1a01032d626af0e5`
- 릴리스 워크플로 실행 #8 성공. GitHub 자동 생성 소스 코드 2개를 제외한 업로드 자산은 설치 파일 3개뿐이며 기존 릴리스와 동일한 형태다.
- 기존 `v0.1.6` 이하 릴리스는 변경하지 않음.

---

## 2026-11-19 — 프로세스 종료 감지 결함 수정 (v0.1.6)

### 자아성찰 — 발견한 오류

- v0.1.4/v0.1.5의 `IsProcessRunning`은 `tasklist /NH` 기본 표 출력에서 이미지명을 찾았다.
- 실제 Windows `tasklist`는 이미지명을 25자로 잘라 표시한다. 예: `UpdateAgent.Agent.Desktop.exe` → `UpdateAgent.Agent.Desktop`, `UpdateAgent.LabManager.exe` → `UpdateAgent.LabManager`.
- 따라서 **학생 GUI, 세션 도우미, 교사 런처/서버가 실행 중이어도 감지하지 못해 종료하지 않는다.** `종료 → 언인스톨 → 설치` 순서를 보장한다고 주장했지만 실제로는 보장되지 않았다.
- 원인은 컴파일 성공과 단위 테스트만으로 설치 시나리오를 검증하지 않고, 프로세스 감지 로직을 실제 실행 중인 프로세스로 확인하지 않은 데 있다.

### 수정

| 항목 | 내용 |
|---|---|
| 감지 방식 | `tasklist ... /NH /FO CSV`로 전체 이미지명을 얻고 `"IMAGENAME"` 문자열로 비교 |
| 임시 파일 | 제품별 파일명(`UpdateAgent.Agent.process.check.txt`, `UpdateAgent.LabManager.process.check.txt`)으로 분리 |
| 정리 | 리팩터링 후 사용되지 않는 `KillProcess` 함수 제거 |
| 검증 | 학생 GUI를 실제 실행한 상태에서 감지 `True`, 강제 종료 후 감지 `False` 확인 |

### 영향

- `v0.1.4`, `v0.1.5` 설치 프로그램으로 덮어쓰기 설치 시 위 프로세스가 남아 있으면 파일 잠금으로 실패할 수 있다. `v0.1.6` 사용을 권장한다.

### 검증

- `dotnet build -c Release`: 경고 0/오류 0, 테스트 89개 통과.
- PowerShell/YAML 파싱, PII 스캔, 버전 동기화 검사 통과.
- Inno Setup 6.7.1 컴파일 성공, UTF-8 BOM 유지.
- 로컬 빌드 SHA-256(CI 재빌드 시 달라질 수 있음):
  - `UpdateAgent.Agent-Setup-0.1.6-x64.exe` `df3e1b5667d1c3ee5ec0eaa03ac1086a5a3378927f875e691c2e8f3a45034a76`
  - `UpdateAgent.LabManager-Setup-0.1.6-x64.exe` `89dc454dfbced1583c5f1e8df74ec5dccd4deadaf549c25ef35b4c096d61a64e`
  - `UpdateAgent.Agent-0.1.6-x64.msi` `8479da3cc7a0c49d065a4293086bc5dab96350f55c180206245d5ae066849b60`
- 공개된 `v0.1.6` 릴리스 에셋 3개의 다운로드 해시가 릴리스 노트와 일치함을 GitHub REST API로 확인:
  - `UpdateAgent.Agent-Setup-0.1.6-x64.exe` `8de997701cebb6b539f6ac120031d1b8cc719116c475d435708f66aff9632ba9`
  - `UpdateAgent.LabManager-Setup-0.1.6-x64.exe` `24e23689a5c07765494f7a8885a7a688af4defd5cbe35bb35a9a58c1c5d3b1e1`
  - `UpdateAgent.Agent-0.1.6-x64.msi` `14cb13ecfa898ea53b9944850c977674c90b56db800375f70d57b6057a57caab`
- 기존 `v0.1.5` 이하 릴리스는 변경하지 않음.

---

## 2026-11-19 — 앱별 아이콘 추가 (v0.1.5)

### 내용

| 대상 | 아이콘 | 적용 위치 |
|---|---|---|
| 학생용(`UpdateAgent.Agent.Desktop`) | 모니터 + 초록색 상태 체크(파랑~청록 배경) | WPF `ApplicationIcon`, 바로가기, Agent 인스톨러, MSI `ARPPRODUCTICON` |
| 교사용(`UpdateAgent.LabManager.Desktop`) | 중앙 대시보드 + 관리 대상 PC 연결(남보라~보라 배경) | WPF `ApplicationIcon`, 바로가기, LabManager 인스톨러 |

- 이미지 생성 서비스 인증 오류로 로컬(Pillow)에서 벡터 스타일로 직접 생성했다.
- `assets/icons/`에 16~256px 다중 해상도 ICO로 저장했고, 16px에서도 실루엣이 유지됨을 확인했다.
- Agent 인스톨러의 `UninstallDisplayIcon`도 학생용 GUI exe로 바꿔 추가/제거 항목 아이콘을 통일했다.

### 검증

- `dotnet build -c Release`: 경고 0/오류 0, 테스트 89개 통과.
- PowerShell/YAML 파싱, PII 스캔, 버전 동기화 검사 통과.
- exe 및 설치 프로그램에서 추출한 아이콘이 원본 ICO와 일치(렌더링 차이만 존재).
- Inno Setup 6.7.1 컴파일 성공, MSI `Icon` 테이블과 `ARPPRODUCTICON=AgentIcon` 확인.
- 로컬 빌드 SHA-256(CI 재빌드 시 달라질 수 있음):
  - `UpdateAgent.Agent-Setup-0.1.5-x64.exe` `d6e7e343c01afb74911e673687933fa88ea1a99a0bcf34d64c9682a81ac40302`
  - `UpdateAgent.LabManager-Setup-0.1.5-x64.exe` `d1145a87dc8d8ec89bcb55f5a13dbae9f3fab95848a54adc1912da02d82bfd4e`
  - `UpdateAgent.Agent-0.1.5-x64.msi` `6772c6e7be0bc3fff635eda82ec156644810b527b984755cb5644c76838b2af7`
- 공개된 `v0.1.5` 릴리스 에셋 3개의 다운로드 해시가 릴리스 노트와 일치함을 GitHub REST API로 확인:
  - `UpdateAgent.Agent-Setup-0.1.5-x64.exe` `4af569f5d84a4370c6dfcc7c3d26e8280eac53091a0ec2cb97460a34d6e583a6`
  - `UpdateAgent.LabManager-Setup-0.1.5-x64.exe` `7c2e5a0058a3571c72236f54ea63e96921596b15153f02d7ae6765a51ee79ec3`
  - `UpdateAgent.Agent-0.1.5-x64.msi` `1edcc290c4bbc33f5bc8b4c64666f39c3977c9f437064169c9d6ae2d28d3ef3d`
- 기존 `v0.1.4`, `v0.1.3` 릴리스는 변경하지 않음.

---

## 2026-11-19 — Inno Setup 덮어쓰기 설치 시 앱 종료 순서 보장 (v0.1.4)

### 문제

- Agent 인스톨러는 세션 도우미/CLI/서비스만 종료하고 새 학생용 GUI(`UpdateAgent.Agent.Desktop.exe`)는 종료하지 않았다. 창이 열린 상태에서 덮어쓰기 설치하면 파일이 잠겨 언인스톨/설치가 실패할 수 있었다.
- `taskkill`이 반환되는 것만 기다리고 프로세스가 실제로 사라졌는지는 확인하지 않아, 종료 전에 언인스톨이 시작될 수 있었다.

### 수정

| 영역 | 내용 |
|---|---|
| 종료 대상 | Agent: `UpdateAgent.SessionHelper.exe`, `UpdateAgent.Agent.Desktop.exe`, `UpdateAgent.Cli.exe`, `UpdateAgent.Service.exe` / LabManager: `UpdateAgent.LabManager.Desktop.exe`, `UpdateAgent.LabManager.exe` |
| 종료 확인 | `tasklist /FI "IMAGENAME eq ..." /NH` 결과를 임시 파일로 읽어 프로세스가 사라질 때까지 최대 5초 폴링 |
| 순서 강제 | `InitializeSetup`(사전 정리) → `PrepareToInstall`(언인스톨 전 종료, 실패 시 중단) → `ssInstall`(파일 교체 전 재확인, 실패 시 중단) → 실제 설치 |
| 서비스 | `sc stop` 후 강제 종료, SCM 자동 재시작은 설치 중 비활성화하고 `EnsureService`에서 복원 |
| 독립 제거 | `CurUninstallStepChanged(usUninstall)`에서도 동일한 종료 절차 사용 |
| 문서 | `docs/INSTALLER.md`에 종료 → 언인스톨 → 설치 순서와 종료 대상 기록 |

### 검증

- `dotnet build -c Release`: 경고 0/오류 0, 테스트 89개 통과.
- PowerShell 10개 파일 파싱, YAML 파싱, PII/email 스캔, 버전 동기화 검사 통과.
- Inno Setup 6.7.1로 두 설치 파일 모두 컴파일 성공, UTF-8 BOM 유지. MSI 빌드 및 COM 검증에서 `DesktopDir`와 `UpdateAgent.Agent.Desktop.exe` 포함 확인(파일 1264개).
- 로컬 빌드 SHA-256(CI가 소스에서 다시 빌드하므로 공개 에셋과 다를 수 있음):
  - `UpdateAgent.Agent-Setup-0.1.4-x64.exe` `26a736cda9007fb204aafa1ef34e97ad9e4fa8a00cbf3e23b09984aff912d484`
  - `UpdateAgent.LabManager-Setup-0.1.4-x64.exe` `a7a94f2a78bc1be190ef998accd6c5d4c0e1e95fa8e61157c855fbb1bcd2615f`
  - `UpdateAgent.Agent-0.1.4-x64.msi` `b049ac9974186dc49552e97f31c3879d7433a030ba9ea10bfb97fb4675e620b1`
- 공개된 `v0.1.4` 릴리스 에셋 3개의 다운로드 해시가 릴리스 노트와 일치함을 GitHub REST API로 확인:
  - `UpdateAgent.Agent-Setup-0.1.4-x64.exe` `1de677d4952e84eb184722337f2f97757063b34f3cf216c392630114cf70b2ef`
  - `UpdateAgent.LabManager-Setup-0.1.4-x64.exe` `098235330938183cbd490db66cb6ed6b975e6c110c489274a0cca4b5c085d052`
  - `UpdateAgent.Agent-0.1.4-x64.msi` `eac6a19f7ed126fd253286a11fce08a3630a95acb3a9d64779f31e7a1268537e`
- 이미 공개된 `v0.1.3` 릴리스(에셋 3개, 해시 동일)는 변경하지 않음.

---

## 2026-11-18 — 학생/교사 설치 오류 수정 및 학생용 데스크톱 앱 추가 (v0.1.3)

### 원인

- 학생 PC: 기존 설치를 덮어쓰면 `[InstallDelete]`가 설치 폴더 전체를 지우고 `[Files]`가 기본 `appsettings.json`을 다시 만든다. 복원 단계가 `CopyFile(..., True)`(`FailIfExists`)를 사용해 이미 생성된 기본 파일 위에 기존 설정을 덮어쓰지 못하고 설치를 중단했다. Agent와 LabManager 인스톨러에 동일한 결함이 있었다.
- 교사 PC: 설치 마지막 단계에서 런처를 자동 실행하지만, `appsettings.json`에 기본 토큰(`change-me-*`)이 남아 있으면 헤드리스 서버가 보안상 즉시 종료된다. 런처는 원인과 무관하게 일반적인 `LabManager 서버에 연결할 수 없습니다` 메시지를 표시했다.

### 수정

| 영역 | 내용 |
|---|---|
| Agent 인스톨러 | 백업/복원 경로를 로그에 기록하고, 복원 시 기본 설정 파일을 덮어쓰도록 `FailIfExists`를 `False`로 변경 |
| LabManager 인스톨러 | 동일한 복원 결함 수정 |
| LabManager 자동 실행 | 기본 토큰이 남아 있으면 설치 후 런처 자동 실행을 건너뛰고 토큰 변경 안내 표시 |
| LabManager 런처 | 로컬 서버가 시작 직후 종료된 경우 기본 토큰/로그 경로를 포함한 구체적인 안내 표시 |
| 학생용 GUI | `UpdateAgent.Agent.Desktop`(WPF) 추가. 서비스 상태, 에이전트 ID, 컴퓨터명, LabManager URL, 진행 중/최근 작업을 읽기 전용으로 표시하고 새로고침 제공. 토큰은 읽지 않음 |
| 학생 바로가기 | Agent 인스톨러의 시작 메뉴/바탕화면/설치 완료 실행을 `cmd /k Cli.exe status`에서 `{app}\Desktop\UpdateAgent.Agent.Desktop.exe`로 교체 |
| 패키징 | `publish.ps1`, `build-inno.ps1`, `build-msi.ps1`, `Package.wxs`에 `agent\desktop` → `Desktop` 폴더 포함. MSI는 `DesktopFiles`를 `AgentFeature`(Level 1)에 포함 |
| 버전·문서 | 단일 소스 버전을 `0.1.3`으로 올리고 현재 명령 예시 동기화 |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: 89개 통과.
- `scripts\*.ps1` 11개 구문 분석 통과, `.iss` 두 파일 UTF-8 BOM 유지, 워크플로 YAML 파싱 통과.
- `scripts\publish.ps1` → `scripts\build-inno.ps1` → `scripts\build-msi.ps1`: Inno 2개와 MSI 1개가 `0.1.3`으로 빌드됨.
- 로컬 빌드 해시: Agent Setup `01125de46f1fa6491fa138402a9c8dd6ee9eec15466fe0d01a7b888afc29bb4f`, LabManager Setup `a828aaab1c51f2d6ad94732e90c90d494ddb351cd550672d4681fb3850843834`, MSI `54f3324f420bcfc4bd32686a132c1b65ef7d8088a4d565ed002e20dbb5c9af81`.
- Windows Installer COM으로 MSI에 `DesktopDir`과 `UpdateAgent.Agent.Desktop.exe`가 포함됐음을 확인.
- 실제 관리자 권한 PC/VM에서 업그레이드 보존/자동 실행 분기 재현은 환경 제약으로 미실시.

---

## 2026-11-18 — 2차 심층 자아성찰 감사 및 오류 수정 (v0.1.2)

### 목적

- `v0.1.1` 릴리스 기준으로 워크플로·인스톨러·런타임·문서를 독립 재감사하고 잔여 결함을 수정.
- 교사 대시보드가 학생용 설치 파일을 선택할 수 있던 문제와 무인 설치 경로의 경쟁 조건을 제거.

### 주요 수정

| 영역 | 내용 |
|---|---|
| 자동 업데이트 | `UpdateProduct`를 도입해 LabManager/Agent 자산을 제품 접두사로 구분 선택하고 제품별 현재 버전으로 비교 |
| 작업 상태 | `JobStateGuard`로 에이전트 ID·종료 상태·수신 시각·상세 요약 일치를 서버에서 검증하고 수신 시각으로 정규화 |
| 오버레이 | Ctrl+Shift+Esc 차단, 파이프 재연결 시 진행 상태 재동기화, 설정된 helper 실행 파일명으로 프로세스 감지 |
| 인스톨러 | Inno/MSI 제거 완료 대기, 무인 설정 실패 시 설치 중단, 서비스 복구 설정 임시 비활성화/복원, LabManager 기존 파일 정리 |
| 방화벽 | LabManager 규칙을 TCP 5080 포트 기반 Domain/Private로 통일, MSI 규칙에 그룹 지정 |
| 릴리스 | 기존 릴리스의 불필요한 자산 삭제 후 업로드, 릴리스 노트에 실제 파일명과 전체 무인 설치 명령 포함 |
| 버전·문서 | 단일 소스 버전을 `0.1.2`로 올리고 현재 명령 예시와 테스트 수(89개)를 동기화 |
| 최종 회검토 | 에이전트 시계 왜곡에도 상태 순서 검증이 동작하도록 `ReportedAt` 분리, LabManager 인스톨러가 설정된 포트로 방화벽 규칙 생성, 제품 자산 폴백 보강 |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: 89개 통과.
- `scripts\*.ps1` 11개 구문 분석 통과, `.iss` 두 파일 UTF-8 BOM 유지, 워크플로 YAML 파싱 통과.

---

## 2026-11-17 — 심층 자아성찰 감사 및 오류 수정 (v0.1.1)

### 목적

- `v0.1.0` 릴리스 이후 발견된 자동 업데이트 URL 오류와 릴리스/인스톨러/런타임 결함 수정.
- 재발 방지를 위한 회귀 테스트와 빌드 가드 추가.

### 주요 수정

| 영역 | 내용 |
|---|---|
| 자동 업데이트 | 저장소 상수를 `ahbiyout-all/WinAutoUpdate`로 고정하고 정확한 최신 릴리스 API URL을 테스트 |
| 버전 | `Directory.Build.props`를 `0.1.1`로 올려 잘못된 URL이 포함된 `v0.1.0`을 대체 |
| 인증 | 기본 토큰이면 LabManager 시작을 중단하고, `AllowDefaultTokens`는 로컬 개발 전용 옵션으로 추가 |
| 작업 상태 | LabManager가 에이전트 체크인의 소유자/종료 상태/시간 순서를 검증 |
| 오버레이 | 파이프 DACL 명시, 세션 helper 중복 실행 방지, 파이프 연결 끊김 시 오버레이 즉시 숨김 |
| 인스톨러 | `appsettings.json` 복원을 `InstallDelete`/`[Files]` 이후로 이동, MSI 재부팅 코드/서비스 실패 전파 처리 |
| 릴리스 | 수동 버전 입력 제거, `env` 기반 값 전달, 태그 커밋/자산 개수/ISCC 6/gh 검증, 단일 concurrency 적용 |
| 스크립트 | UTF-8 BOM 검증, 공유 게시 폴더 정리, 방화벽 기본/버전 규칙 통일, 닷넷 도구 매니페스트를 `.config/`로 이동 |
| 테스트 | 66개 xUnit 테스트로 URL, 토큰, 캐시, 브라우저 인자, Unicode STARTUPINFO 회귀 검증 |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: 66개 통과.
- `.iss` 두 파일 모두 UTF-8 BOM 유지.

---

## 2026-11-17 — 독립 Tauri 데스크톱 앱 스캐폴드 추가

### 목적

- 기존 UpdateAgent .NET 솔루션과 연결하지 않는 별도 Tauri 2 데스크톱 앱 기본 템플릿 제공.
- 교사 대시보드의 `--app=` 모드를 대체하지 않으며, WebView2 사용 결정도 변경하지 않음.

### 변경

| 파일 | 내용 |
|---|---|
| `desktop/tauri/` | Vite + Tauri 2 기본 템플릿(`index.html`, `src/`, `vite.config.js`, `package.json`) |
| `desktop/tauri/src-tauri/` | `Cargo.toml`, `build.rs`, `tauri.conf.json`, capabilities, placeholder 아이콘, Rust 진입점 |
| `.gitignore` | 허용 목록에 `desktop/tauri` 추가, `node_modules`/`dist`/`target`은 제외 |

### 검증

- `npm install`, `npm run build` 성공.
- `cargo check` 성공(Tauri 2.12, Windows WebView2).
- `UpdateAgent.sln`, 인스톨러, 릴리스 산출물에는 영향 없음.

> 이 항목은 2026-11-17 당시 이력입니다. 해당 스캐폴드는 개선 9(2026-11-28)에서
> 제거되었으므로 위 명령은 현재 빌드·실행 절차가 아닙니다. 실제 절차는 `README.md`와
> `docs/DEPLOYMENT.md`의 시스템 Edge/Chrome `--app=` 안내를 따르세요.

---

## 2026-11-17 — SessionHelper 오버레이 실행 실패 수정 / 설치 시 선(先)제거

### 목적

- 학생 PC에서 서비스가 `SessionHelper 실행` 로그를 1분마다 남기지만 실제 오버레이 프로세스가 남지 않는 문제 수정.
- 설치 프로그램을 실행하면 기존 설치를 묻지 않고 먼저 제거한 뒤 설치하도록 변경.

### 오버레이 원인

- `SessionLauncher`는 `CreateProcessAsUserW`(`CharSet.Unicode`)를 호출하면서 `STARTUPINFO` 구조체에는
  `CharSet`을 지정하지 않아 `lpDesktop`이 ANSI로 마셜링됨.
- 그 결과 `winsta0\default`가 깨진 문자열로 전달되어 프로세스는 생성 직후 종료.
- 서비스는 성공 로그만 남기고 `IsHelperAlive()`가 프로세스를 찾지 못해 60초 간격으로 재시도.
- 같은 exe를 사용자 세션에서 수동 실행하면 정상적으로 유지되는 것으로 확인.

### 변경

| 파일 | 내용 |
|---|---|
| `src/UpdateAgent.Core/Sessions/SessionLauncher.cs` | `StartupInfo`에 `CharSet.Unicode` 지정, 불필요한 `CREATE_NEW_CONSOLE` 제거 |
| `installer/InnoSetup/UpdateAgent.Agent.iss` | Inno/MSI 기존 설치를 무인 제거, 실패 시 설치 중단, `appsettings.json` 백업/복원 |
| `installer/InnoSetup/UpdateAgent.LabManager.iss` | Inno 기존 설치를 무인 제거, 실패 시 설치 중단, `appsettings.json` 백업/복원 |
| `docs/INSTALLER.md`, `docs/AI-WORK-INSTRUCTIONS.md` | 선제거 흐름과 실패 정책 반영 |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0개, 오류 0개.
- 동일 exe 수동 실행(`--session 1`): 프로세스 유지 확인.
- 설치된 서비스 재시작 및 로그 확인은 관리자 권한이 있는 PC/VM에서 재설치 후 수행 필요.

---

## 2026-11-17 — 브라우저 앱 모드 대시보드로 전환 (최종)

### 목적

- 네이티브 WPF 콘솔 대신 시스템에 설치된 Edge/Chrome의 `--app=` 단독 창을 교사용 대시보드로 사용.
- 주소창/툴바가 없는 별도 창을 제공하되 WebView2/내장 브라우저 프레임은 사용하지 않음.
- 앱 창을 닫아도 로컬 API 서버는 계속 실행해 학생 PC 체크인을 유지.

### 변경

| 파일 | 내용 |
|---|---|
| `src/UpdateAgent.LabManager/wwwroot/` | `3997a4d`의 웹 대시보드(`index.html`, `app.js`, `styles.css`) 복원 |
| `src/UpdateAgent.LabManager/Program.cs` | `UseDefaultFiles`/`UseStaticFiles` 복원, `--headless`/`--no-window` 필터 유지 |
| `src/UpdateAgent.LabManager.Desktop/` | WPF UI 제거, 창 없는 런처로 변경 |
| `src/UpdateAgent.LabManager.Desktop/Services/BrowserLauncher.cs` | Edge 우선 감지, Chrome 폴백, `--app=`/전용 프로필 실행 |
| `src/UpdateAgent.LabManager.Desktop/Services/DesktopSettings.cs` | DPAPI 토큰 로직 제거, 대시보드 URL/창 크기 설정만 유지 |
| `scripts/publish.ps1` | LabManager 게시에 `wwwroot` 포함 |
| `scripts/build-inno.ps1` | `.br`/`.gz` 차단, `wwwroot\index.html` 필수 확인 |
| `installer/InnoSetup/UpdateAgent.LabManager.iss` | 런처 바로가기 유지, `wwwroot` InstallDelete 제거 |
| `README.md`, `docs/INSTALLER.md`, `docs/RELEASE.md` | 앱 모드, localStorage 토큰, 서버 유지 정책 반영 |

### 주요 동작

- 런처는 창 없이 로컬 서버 health를 확인하고, 없으면 `UpdateAgent.LabManager.exe --headless`를 시작한다.
- Edge를 우선, 없으면 Chrome을 찾아 `--app=http://127.0.0.1:5080/` 창을 연다.
- 전용 프로필(`%LOCALAPPDATA%\UpdateAgent\LabManager\browser-profile`)을 사용하며 관리자 토큰은 localStorage에 저장한다.
- 외부 링크는 `target="_blank"`로 기본 브라우저에서 연다.
- 앱 모드 창을 닫아도 서버는 의도적으로 종료하지 않는다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0개, 오류 0개.
- `scripts\publish.ps1`: `publish\labmanager\wwwroot`에 `index.html`, `app.js`, `styles.css` 생성 확인.
- 스모크 테스트: 런처가 Edge 앱 모드 창을 열고 종료해도 서버가 계속 수신 중임을 확인.
- HTTP 확인: `/`(10406 bytes), `/app.js`(30045 bytes), `/styles.css`(12982 bytes), `/api/health` 모두 200.

---

## 2026-11-17 — 브라우저 대시보드 제거 및 네이티브 WPF 관리 콘솔 도입 (이후 철회)

### 목적

- 교사용 화면을 WebView2/브라우저 프레임 없이 네이티브 WPF 앱으로 제공.
- LabManager는 헤드리스 HTTP API만 담당하고, 상태는 서버가 계속 원본으로 유지.
- 창 닫기 = 앱 종료, 외부 링크는 OS 기본 브라우저로만 열기.

### 변경

| 파일 | 내용 |
|---|---|
| `src/UpdateAgent.LabManager.Desktop/` | 신규 WPF 프로젝트. 메인 창/다이얼로그/API 클라이언트/DPAPI 설정/서버 자동 시작 |
| `src/UpdateAgent.LabManager/Program.cs` | `--headless`/`--no-window` 플래그 필터, `UseDefaultFiles`/`UseStaticFiles` 제거 |
| `src/UpdateAgent.LabManager/wwwroot/` | 브라우저 대시보드(`index.html`, `app.js`, `styles.css`) 완전 삭제 |
| `scripts/publish.ps1` | Desktop 프로젝트를 `publish\labmanager`에 함께 게시, `-AgentOnly`에서 제외 |
| `scripts/build-inno.ps1` | Desktop exe 필수 파일 검사, 빈 정적 자산 매니페스트 차단 |
| `installer/InnoSetup/UpdateAgent.LabManager.iss` | 바로가기/[Run]/아이콘을 Desktop exe로 변경, 두 LabManager 프로세스 종료, 레거시 `wwwroot` 삭제 |
| `README.md`, `docs/INSTALLER.md`, `docs/RELEASE.md` | 네이티브 콘솔, DPAPI 토큰, 헤드리스 서버, 기본 브라우저 링크 반영 |

### 주요 동작

- 데스크톱 앱이 로컬 API 서버를 준비한다. 없으면 같은 폴더의 `UpdateAgent.LabManager.exe --headless`를 실행하고,
  종료 시 자신이 시작한 프로세스만 정리한다.
- 관리자 토큰은 `X-Admin-Token` 헤더로 전달하고, DPAPI로 암호화해
  `%LOCALAPPDATA%\UpdateAgent\LabManager\admin-token.bin`에 저장한다.
- 5초 폴링으로 요약 카드/에이전트/작업/감사 로그를 갱신하고, 30분 간격으로 GitHub Releases를 확인한다.
- 작업 시작/상세/Maestro 확인/토큰/업데이트 다이얼로그와 토스트를 네이티브 창으로 구현했다.

### 런타임 스모크 테스트에서 발견한 문제와 수정

| 증상 | 원인 | 수정 |
|---|---|---|
| 앱 시작 직후 "LabManager 서버에 연결할 수 없습니다" 표시 | 일부 환경에서 `localhost` DNS 해석이 약 2.1초 걸려 2초 헬스체크 타임아웃 초과 (`127.0.0.1`은 2ms) | 헬스체크 타임아웃을 6초로 늘리고 로컬 주소는 `127.0.0.1`로 확인. API 클라이언트도 HTTP `localhost`를 `127.0.0.1`로 정규화 |
| 메인 창이 뜨자마자 앱이 크래시 (`InvalidOperationException: TwoWay … 읽기 전용 속성 'JobProgress'`) | `ProgressBar.Value`가 기본 TwoWay 바인딩인데 `JobProgress`/`Progress`가 읽기 전용 | 두 ProgressBar 바인딩에 `Mode=OneWay` 명시 |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0개, 오류 0개.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release --no-build`: 56개 통과.
- `scripts\publish.ps1`: LabManager 폴더에 두 exe 생성, `wwwroot` 없음 확인 (이후 앱 모드 전환으로 철회).
- `scripts\build-inno.ps1`: Agent/LabManager 설치 파일 2개 빌드 성공.
- `.iss` 두 파일 모두 UTF-8 BOM 유지 확인.
- 데스크톱 앱 실행: 제목 `UpdateAgent · 교사 관리 콘솔`, v0.1.0 배지, 통계 카드/에이전트/작업/감사 탭 렌더링, 연결 오류 없음.
- 서버가 없을 때 자동 시작, 창 닫기 시 앱과 자동 시작 서버 종료 확인.
- 서버가 이미 실행 중이면 재사용하고 창을 닫아도 서버를 유지함을 확인.
- 헤드리스 API 스모크 테스트: `/api/health`, `/api/admin/overview|agents|jobs|audit|update` 응답 확인.

---

## 2026-11-16 — build.bat 및 에이전트 전용 빌드 경로

### 목적

- Windows에서 더블클릭 한 번으로 에이전트를 빌드하고, 버전이 붙은 설치 파일을 버전별 폴더에 모아 바로 확인.
- 실행 파일 이름에 버전을 붙여 버전을 관리하되, .NET apphost를 직접 rename하지 않는 안전한 방식 사용.

### 변경

| 파일 | 내용 |
|---|---|
| `build.bat` | 신규. `Directory.Build.props` 버전 읽기 → `publish.ps1 -AgentOnly` → `build-inno.ps1 -AgentOnly` → `build\agent\<버전>\` 조립 → 탐색기 열기 |
| `scripts/publish.ps1` | `-AgentOnly` 추가. LabManager 게시를 생략하고 안내 문구도 에이전트 전용으로 변경 |
| `scripts/build-inno.ps1` | `-AgentOnly` 추가. LabManager 스테이징/검증/컴파일 생략, `build-info.json`에 `target` 필드 추가 |
| `.gitignore` | `build.bat` 허용, `build/` 무시 추가 |
| `README.md`, `docs/INSTALLER.md` | `build.bat` 사용법과 버전 표기 원칙 추가 |

### 검증

- `cmd /c build.bat` 실행: 게시 → Inno 컴파일 성공(76.9초), 완료 후 탐색기 자동 열림.
- 산출물: `build\agent\0.1.0\UpdateAgent.Agent-Setup-0.1.0-x64.exe`(96.5 MB), `.sha256`, `build-info.json`.
- `build-info.json`: `target=agent`, `productVersion=0.1.0`, `containsSecrets=false`.
- LabManager 산출물이 섞이지 않았고, 성공 후 `build\.staging`이 삭제된 것을 확인.
- `.NET` apphost 파일 이름을 직접 바꾸면 내부 DLL을 찾지 못해 실행 실패하는 것을 재확인.
  따라서 버전은 Inno Setup 설치 파일 이름으로만 관리.

### 버전 판정

- 빌드 스크립트와 출력 폴더 구조만 추가되었고 응용 프로그램 동작은 바뀌지 않음.
  SemVer **버전 변경 없음**(0.1.0).

### 남은 작업

- 관리자 권한이 있는 VM/실 PC에서 설치 → 업그레이드 → 제거 검증.

---

## 2026-11-16 — 범용 AI 작업 지시서 문서화

### 목적

- 누적된 요청 텍스트를 특정 프로젝트/기술에 묶이지 않은 **재사용 가능한 AI 작업 SOP**로 정리.
- "실현 가능성 판정 → 로드맵 → 구현 → 자아성찰 → 오류 수정 → 문서/버전 동기화" 흐름을 고정.

### 변경

| 파일 | 내용 |
|---|---|
| `docs/AI-WORK-INSTRUCTIONS.md` | 신규. 7개 절대 원칙, 10단계 표준 파이프라인, 정밀 오류 검증 체크리스트, SemVer 판정 규칙, 완료 정의, 요청 템플릿 수록 |
| `README.md` | 문서 색인에 AI 작업 지시서 링크 추가 |
| `docs/WORKLOG.md` | 이 작업 로그 추가 |

### 검증

- 원본 요청 목록의 항목 유형을 지시서의 7개 버킷(기능/UI/빌드/보안/문서/버전/품질)으로 분류해 누락 없이 매핑.
- 모순되는 요구(고정 창 크기 vs 반응형, 모바일 패키징 vs 제거 등)는 "실현 가능성 판정" 예시로 일반화.
- 작성 후 파일을 재독해하여 잘못 섞인 문자(한자 혼용) 1건을 발견·수정.

### 버전 판정

- 기능/동작/빌드 산출물 변경 없음(문서 추가만). SemVer **버전 변경 없음**으로 판정.

### 남은 작업

- 이 지시서를 실제 후속 작업에 적용할 때는 매 단계 자아성찰 게이트 결과를 작업 로그에 남긴다.

---

## 2026-11-16 — GitHub 자동 업데이트 기반 구성

### 목적

- GitHub 저장소(`ahbiyout-all/WinAutoUpdate`) 공개를 전제로 한 실시간 업데이트 확인.
- 대시보드에서 새 버전을 자동 감지해 알림 팝업 표시.
- 버전 정보를 코드/빌드/릴리스/UI에서 일관되게 유지.

### 변경

| 영역 | 내용 |
|---|---|
| 공통 상수 | 개발자 `AhBiYout`, 계정 `ahbiyout-all`, 저장소 `WinAutoUpdate`, 블로그 URL, Releases API, 확인 주기(30분) 추가 |
| 빌드 메타데이터 | `Directory.Build.props`의 `Authors/Company/Copyright/RepositoryUrl`을 AhBiYout 기준으로 변경 |
| 업데이트 모델 | `UpdateAgent.Shared/Updates/AppUpdateInfo.cs` 추가 |
| GitHub 조회 | `GitHubReleaseChecker` 추가: 최신 릴리스 조회, `v` 접두사 제거, 숫자 버전 비교, 설치 파일 자산 선택 |
| LabManager | `UpdateCheckService`(10분 캐시), `GET /api/admin/update?force=true` 추가 |
| 대시보드 | 버전 배지, 새 버전 점, 업데이트 팝업(버전/노트/자산/GitHub·블로그 링크/업데이트 버튼), 30분 재확인, 버전별 닫기 |
| 바닥글 | GitHub 저장소/릴리스/공식 블로그 링크 추가 |
| 테스트 | `GitHubReleaseCheckerTests` 추가(버전 비교, 정규화, MSI/Setup 자산 선택, 오류 처리) |

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test`: 56개 전부 통과.
- 업데이트 팝업은 첫 대시보드 로드 후 백그라운드에서 GitHub API를 호출합니다.
- 저장소가 비공개이면 API 조회가 실패하며, 대시보드는 "확인 실패"만 표시하고 설치는 막지 않습니다.

### 비고

- 버전의 단일 소스는 `Directory.Build.props`의 `<Version>`입니다.
- 릴리스 자산은 설치 파일만 올리는 원칙을 유지합니다.

---

## 2026-11-16 — WiX MSI 설치 프로그램 보강

### 변경

- 방화벽 확장(`WixToolset.Firewall.wixext` 5.0.2) 추가.
  - `UpdateAgent Agent`, `UpdateAgent Agent <버전>` 규칙을 설치 시 조용히 등록.
- 기존 설치 감지 대화상자(`Dialogs.wxs`) 추가.
  - `WIX_UPGRADE_DETECTED`일 때 라이선스 화면 다음에 표시.
  - "덮어쓰기 설치 / 취소" 제공, `/qn`에서는 자동 업그레이드.
- `install-agent-msi.ps1` 보강.
  - 기존 MSI 감지 시 `덮어쓰기 / 제거 후 설치 / 취소` 프롬프트.
  - `-Force`(무프롬프트 업그레이드), `-Quiet`(무인) 지원.
- 스테이징 정리 강화.
  - 문서/심볼/압축/포터블/바로가기 파일 제거.
  - 서비스 `appsettings.json`은 비밀값 없는 템플릿으로 교체.
- 한국어 방화벽 진행 문자열을 `ko-KR.wxl`에 추가.

### 문제와 해결

| 문제 | 원인 | 해결 |
|---|---|---|
| `Dialogs.wxs`가 MSI에 포함되지 않음 | 이름 없는 `UI`의 다이얼로그가 링크 단계에서 제외됨 | `UI Id` 부여 + `Package.wxs`에서 `UIRef` 참조 |
| 대화상자는 포함되지만 UI 순서에 없음 | `InstallUISequence`를 `Fragment` 바로 아래에 둠 | `InstallUISequence`를 `UI` 요소 내부로 이동 |
| 방화벽 지역화 변수 누락(WIX0102) | Firewall 확장 문자열 미정의 | `ko-KR.wxl`에 Firewall 문자열 8개 추가 |
| ICE03 형식 문자열 오류 | Control Text의 `[설치]`가 MSI 속성 참조로 해석됨 | `&quot;설치&quot;`로 변경 |

### 검증

- `dotnet wix msi decompile`로 MSI 테이블 확인:
  - `ExistingVersionDlg` 존재 및 `InstallUISequence`에 배치.
  - 방화벽 규칙 2개(기본/버전) 확인.
- `dotnet wix msi validate -sice ICE60`: 통과.
- MSI: `artifacts\msi\UpdateAgent.Agent-0.1.0-x64.msi`, 약 82.4 MB.

---

## 2026-11-16 — Inno Setup 설치 프로그램 추가

### 목적

- 개별 파일(Unpacked Multi-File) 설치를 기본으로 하는 Windows 설치 환경 제공.
- 기존 앱 강제 종료 → 삭제/덮어쓰기 확인 → 라이선스 → 설치 → 바로가기 선택 → 실행.
- 프로그램 추가/제거 정식 등록, 무인 설치, 방화벽 사전 등록.

### 추가 파일

| 파일 | 설명 |
|---|---|
| `installer/InnoSetup/UpdateAgent.Agent.iss` | 학생 PC용 설치 스크립트(AppID `{6F0C2E8A-...}`) |
| `installer/InnoSetup/UpdateAgent.LabManager.iss` | 교사 PC용 설치 스크립트(AppID `{A4D7F1C3-...}`) |
| `scripts/build-inno.ps1` | 스테이징/정리/검증/컴파일/해시 파이프라인 |
| `docs/INSTALLER.md` | 설치 프로그램 공식 문서 |
| `docs/WORKLOG.md` | 이 작업 로그 |

### 구현 내용

- 두 제품에 서로 다른 고유 AppID와 설치 폴더를 사용.
- Inno `[Files]`로 폴더 트리를 그대로 설치(개별 파일).
- 설치 전 `taskkill`/`sc stop`으로 기존 프로세스 강제 종료.
- Inno 설치 키와 MSI 등록 정보를 함께 감지해 삭제/덮어쓰기/취소를 질문.
- 무인 설치는 항상 제거 후 설치, `/LabManagerUrl` + `/AgentTokenFile`로 초기 설정 가능.
- `netsh advfirewall`로 기본 이름/버전 이름 규칙을 그룹 단위로 등록·정리.
- 설치/제거 시 서비스 등록·해제, 실패 시 자동 재시작 설정 적용.
- 바탕화면 바로가기 작업(기본 체크)과 설치 후 실행 옵션 제공.
- 프로그램 추가/제거에 `UpdateAgent Agent <버전>`, `UpdateAgent LabManager <버전>`으로 등록.

### 포함 파일 점검

- 스테이징에서 문서/심볼/압축/포터블/`web.config` 등 12개 제거.
- 검증 단계에서 금지 패턴이 남아 있으면 빌드 실패.
- 최종 포함: Agent 853개(304.9 MB), LabManager 361개(108.3 MB).

### 검증 결과

| 항목 | 결과 |
|---|---|
| Inno Setup 6 컴파일 | 성공 |
| Agent 설치 파일 | `artifacts\inno\UpdateAgent.Agent-Setup-0.1.0-x64.exe` (96.6 MB) |
| LabManager 설치 파일 | `artifacts\inno\UpdateAgent.LabManager-Setup-0.1.0-x64.exe` (약 35.6 MB) |
| SHA-256 | `4e6454f8d421d249b84d256bb3ec836468b0095208a6053b4915dd94d6a7ced0` (Agent) |
| SHA-256 | `b1ae1842871226e87721a66f1aaa85c7868b729c2b1b1d5eaa7b1dd189d41194` (LabManager) |
| 파일 버전 정보 | `AhBiYout`, `UpdateAgent Agent/LabManager Installer`, 0.1.0 확인 |
| 실제 설치/제거 | **미실행** — 현재 세션이 비관리자 권한 |

### 문제와 해결

| 문제 | 원인 | 해결 |
|---|---|---|
| Inno 컴파일 오류(390행) | `LoadStringFromFile` 미지원 | `LoadStringsFromFile`로 토큰 파일 첫 줄 읽기 |
| 한국어 문자열 깨짐 위험 | `.iss`가 UTF-8 BOM 없이 저장됨 | 두 `.iss`를 UTF-8 BOM으로 저장하고 빌드 전 검증 |
| 불필요한 `web.config` 포함 | ASP.NET Core 게시물에 IIS용 파일 포함 | 스테이징 금지 목록에 파일 이름 추가 |

### 남은 작업

- 관리자 권한이 있는 실제 PC/VM에서 설치·업그레이드·제거 테스트.
- 코드 서명 인증서 적용(파일럿 이후).
- GitHub Actions 릴리스 워크플로와 자동 푸시 스크립트 연결.

---

## 2026-11-16 — GitHub 릴리스/자동 업데이트 파이프라인

### 목적

- 버전을 코드/빌드/태그/릴리스/대시보드에서 한 곳(`Directory.Build.props`)으로 동기화.
- 태그 push만으로 설치 파일이 빌드되어 GitHub Release에 첨부되는 파이프라인 구성.
- 로컬 릴리스 스크립트가 비밀값/개인정보를 검사하고, 스크립트 자체는 저장소에 올리지 않음.

### 추가/변경 파일

| 파일 | 설명 |
|---|---|
| `.github/workflows/release.yml` | `v*` 태그 및 수동 실행 → 빌드/테스트 → Inno+MSI → 릴리스 |
| `scripts/github-push.ps1` | 버전 올림, 빌드/테스트, 비밀값 검사, 커밋/태그/push (**로컬 전용**) |
| `scripts/github-push.bat` | PowerShell 래퍼 (**로컬 전용**) |
| `docs/RELEASE.md` | 버전/릴리스/자동 업데이트/문제 해결 공식 문서 |
| `.gitignore` | 허용 목록(allowlist) 방식으로 전면 교체 |
| `README.md` | Inno 권장, 릴리스 섹션, 문서 링크, 테스트 56개 반영 |
| `docs/MSI.md` | Inno 권장 안내 및 상호 링크 |
| `docs/PILOT.md` | 4-A Inno 권장, 4-B MSI 대안, 4-C 레거시로 재구성 |
| `scripts/publish.ps1` | 다음 단계 안내에 Inno/릴리스 문서 반영 |

### 릴리스 동작

- 릴리스 자산은 Inno Setup 설치 파일 2개와 선택적 MSI만 업로드.
- `.sha256`, `build-info.json`, 로그는 자산이 아니라 릴리스 노트에만 기록.
- 자동 업데이트는 `*Setup*.exe` → `.msi` → 첫 자산 순서로 선택.
- Actions는 Chocolatey로 Inno Setup을 설치하고 `ISCC.exe` 경로를 동적으로 찾음.
- `workflow_dispatch`에서는 입력 버전(없으면 `Directory.Build.props`)으로 태그/릴리스 생성.
- 태그 push 시 태그와 `Directory.Build.props` 버전이 다르면 빌드 실패.

### `.gitignore` 허용 목록

- `*`로 모두 무시한 뒤 `!*/`로 디렉터리만 통과시키고 필요한 파일만 재포함.
- `bin/`, `obj/`, `publish/`, `artifacts/`, `.vs/`는 트리 안에서도 최종 차단.
- `scripts/github-push.ps1`, `scripts/github-push.bat`은 명시적으로 제외.
- 검증: `git check-ignore`로 두 스크립트가 무시됨을 확인, 허용 목록 외 빌드 산출물이 보이지 않음.

### 검증 결과

| 항목 | 결과 |
|---|---|
| `dotnet build` / `dotnet test` | 경고 0/오류 0, 56개 통과 |
| 워크플로 YAML | Python `yaml.safe_load` 파싱 성공 (12 steps) |
| `github-push.ps1 -DryRun` | 비밀값/개인정보 검사 통과 (105개 텍스트 파일) |
| Inno `.iss` BOM | 두 파일 모두 UTF-8 BOM 유지 |
| 실제 태그 push/Actions 실행 | **미실행** — GitHub 인증/원격 push 필요 |
| 실제 설치/제거 | **미실행** — 관리자 권한 VM/실 PC 필요 |

### 남은 작업

- `gh auth login` 후 첫 릴리스(`v0.1.0` 또는 다음 패치 버전) push.
- GitHub 저장소 Settings → Actions → Workflow permissions를 `Read and write`로 설정.
- 관리자 권한 VM/실 PC에서 Inno 설치·업그레이드·제거 체크리스트 실행.

---

## 템플릿

새 작업을 기록할 때 아래 형식을 사용합니다.

```markdown
## YYYY-MM-DD — 제목

### 목적
### 변경
### 검증
### 문제와 해결
### 남은 작업
```
## 2026-12-25 v0.1.136 — 선택적 관리자 인증과 HTTPS

- `/api/admin/*` 관리자 API에 선택적 토큰 인증을 추가했습니다. `LabManager:AdminAuth:Token`이 비어 있거나 공백이면 기존처럼 무인증으로 동작하고, 값이 있으면 `X-Admin-Token` 또는 `Authorization: Bearer <token>` 헤더가 일치할 때만 통과합니다. 쿼리 문자열/쿠키 토큰은 받지 않고, 비교는 SHA-256 해시의 상수 시간 비교로 수행합니다.
- 인증 실패는 `401` JSON(`{"error":"관리자 인증이 필요합니다."}`)으로 응답하며, 토큰/비밀번호 값은 로그에 남기지 않습니다. `/api/health`에는 `adminAuthRequired`가 추가됐고, 로그인 확인용 `GET /api/admin/auth/check`(보호 경로)를 제공합니다. `/api/agent/*` 체크인·명령 결과·진단 업로드와 `/api/health`, 정적 대시보드 파일은 기존 공개 동작을 유지합니다.
- 선택적 HTTPS 바인딩을 추가했습니다. `LabManager:Https:Enabled=true`이면 PFX 인증서(`CertificatePath`, 선택 `CertificatePassword`)로 Kestrel HTTPS를 바인딩합니다. 포트는 `Https.Port` → `Urls` 첫 포트 → `5080` 순으로 결정하고, 상대 인증서 경로는 앱 기준 디렉터리로 해석합니다. 인증서가 없거나 설정이 잘못되면 시작 시 명확한 오류로 실패합니다. 기본값은 HTTP 유지입니다.
- 대시보드/모니터에 관리자 로그인 게이트를 추가했습니다. 인증이 켜진 경우에만 토큰 입력을 요구하고, 토큰은 브라우저 세션 저장소(`sessionStorage`의 `updateagent.admin.token`)에만 보관합니다. 인증 실패 시 상태 갱신/재연결 잡음을 억제하고, CSV/진단 ZIP 다운로드도 인증 헤더를 붙여 blob으로 저장합니다.
- `scripts/configure-labmanager.ps1`는 기존 `AdminAuth`/`Https` 설정을 보존하면서 레거시 토큰 키만 제거합니다. `scripts/setup-labmanager-lab.ps1`는 HTTPS가 켜진 설정을 감지해 헬스체크/표시 URL을 `https://`로 맞추고, 로컬 자체 서명 인증서 헬스 프로브를 허용합니다.
- 회귀 테스트 `AdminAuthHttpsTests`를 추가하고, 릴리스 노트/문서의 “앱 토큰 인증 없음” 문구를 “기본 비활성/선택적 관리자 인증”으로 정리했습니다.

## 2026-12-28 v0.1.137 — 유지보수 창 종료 시 자동 일시정지

- 유지보수 창이 설정된 작업이 창 종료 후에도 진행되지 않도록 서버가 `PauseJob` 명령을 자동으로 발급합니다. `LabStore.AutoPauseJobsOutsideMaintenanceWindowAsync`가 작업 행의 `maintenance_paused_at`을 트랜잭션으로 원자적 확보해 중복 틱·서버 재시작에서도 한 번만 발급하며, 대상은 종료·실패·취소·일시정지·미발송 예약 배치·창 없는 작업을 제외합니다.
- 작업 시작 시 적용한 정책을 `jobs.policy_json`에 저장하고, 이전 작업은 `detail_json` 또는 예약 `StartJob` payload의 정책으로 보완합니다. 손상된 정책 JSON은 다음 출처로 넘어가며, 정책을 확인할 수 없으면 일시정지하지 않습니다.
- `PauseReason.MaintenanceWindow = 7`과 `PauseJobCommandPayload`(`reason`, `correlationId`)를 추가했습니다. 서버는 본문 `{"reason":"maintenanceWindow"}`를 `issued_by="system"`, 12시간 유효로 발급하고 감사 로그 `job-maintenance-pause`와 타임라인 `maintenance-window-pause`를 남깁니다.
- 에이전트는 `PauseJob` 본문에서 `maintenanceWindow`만 특별 처리하고 빈 본문(`{}`)·수동·알 수 없는 사유는 수동 일시정지로 해석하며, 잘못된 JSON은 기존처럼 명령 실패로 처리합니다. 자동 일시정지는 `PauseUntil` 없이 교사가 재개할 때까지 유지되며 최대 일시정지 시간 자동 재개와 재부팅 예약에서 제외·차단되고, 서비스 종료 시에도 사유를 보존합니다.
- 백그라운드 서비스 `MaintenanceWindowPauseService`를 5초 주기로 등록하고, 대시보드 정체 원인 진단에 `유지보수 시간 종료` 사유를 추가했습니다. 회귀 테스트 `Improvement05MaintenanceAutoPauseTests` 9개와 문서·버전(0.1.137)을 갱신했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 1041개 통과(신규 `Improvement05MaintenanceAutoPauseTests` 9개 포함).
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 구문 오류 없음.
- 문서 확인: `docs/DEPLOYMENT.md` 8-D 자동 일시정지 절, 두 Inno `.iss` UTF-8 BOM/CRLF 유지, 버전 동기화(0.1.137).

## 2026-12-29 v0.1.138 — 야간 예약 시작

- 작업 시작 요청에 `ScheduledStartAt`(오프셋 포함 ISO 8601)과 대시보드 **예약 시작 시각** 입력을 추가했습니다. 지정하면 현재 시각이 유지보수 창 밖이어도 예약 시각의 로컬 `HH:mm`이 창 안이면 작업을 등록하고, 첫 배치부터 `job_rollout`에 `DueAt`을 예약 시각으로 저장해 기존 1초 디스패처가 `system` 발급으로 시작하게 했습니다.
- 예약 시각은 미래여야 하며, 과거·현재와 같은 시각 또는 유지보수 창 밖 시각은 작업·명령·감사 생성 전에 400으로 거부합니다. 유지보수 창이 없는 정책은 미래 시각이면 예약할 수 있고, 기존 즉시 시작 요청은 `scheduledStartAt`이 없으면 그대로 동작합니다.
- 예약 작업은 `Pending`·`예약 시작 대기` 상태와 `예약 시작 시각 ... 등록` 타임라인(`start-scheduled`)으로 표시되며, 응답에 `scheduledStartAt`과 예약 배치 수를 포함합니다. 배치 간격은 예약 시각부터 계산하고, 취소·서버 재시작·유지보수 창 밖 발급 지연은 기존 `dispatched_at`/`cancelled_at`과 창 검사를 그대로 따릅니다.
- 대시보드 작업 시작 창에 `datetime-local` 예약 입력을 추가하고, 앱 시작 시 비우면 기존처럼 즉시 시작하며 서버 응답의 예약 시각을 토스트로 안내합니다. 문서 `docs/DEPLOYMENT.md` 8-D에 야간 예약 시작 절을 추가했습니다.
- 회귀 테스트 `Improvement06ScheduledStartTests` 5개와 문서·버전(0.1.138)을 갱신했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 1046개 통과(신규 `Improvement06ScheduledStartTests` 5개 포함).
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 구문 오류 없음.
- 문서 확인: `docs/DEPLOYMENT.md` 8-D 야간 예약 시작 절, 두 Inno `.iss` UTF-8 BOM/CRLF 유지, 버전 동기화(0.1.138).

## 2026-12-30 v0.1.139 — 기능 점검 후속 오류 수정

- **긴급 유지보수 자동 일시정지 순서 보장**: 바쁜 에이전트의 긴급 명령 레인에서 `PauseJob(reason=maintenanceWindow)`가 아직 배달되지 않은 `StartJob`보다 먼저 실행되면 활성 작업이 없어 no-op으로 사라지고 서버의 `maintenance_paused_at` 때문에 재발급도 막히던 문제를 수정했습니다. `UpdateJobRunner`가 유지보수 자동 일시정지 의도를 다음 시작 루프까지 보존하고, `CommandExecutor`는 활성 작업이 없을 때도 창 밖 유지 상태를 명확히 응답합니다. 수동 일시정지의 기존 no-op 동작은 유지했습니다.
- **대시보드 시작 시 서버 기본 정책 승계**: 시작 모달에서 정책을 전송할 때 요청 정책에 롤아웃/유지보수 창 필드가 없어 `PUT /api/admin/policy`로 설정한 값이 0/null로 덮어써지던 문제를 수정했습니다. 제출 직전 `/api/admin/policy`의 기본 정책에서 `rolloutBatchSize`·`rolloutIntervalSeconds`·`maintenanceWindowStart`·`maintenanceWindowEnd`·`maxPauseHours`를 병합합니다.
- **예약 시작 로컬 시각 보정**: 서버 로컬 시간대라면 `(예약 UTC - 현재 UTC)`를 더하는 대신 예약 시점의 오프셋으로 변환해 DST 전환 시 유지보수 창 판정이 디스패처와 어긋나지 않게 했습니다. 임의 오프셋을 쓰는 테스트 경로는 기존 계산을 유지합니다.
- **발급 보상 집계 정리**: 배치별 발급/예약 상태를 집합으로 추적해 감사·정책 저장 실패 후 보상 시 이미 저장된 배치 수가 응답에서 누락되지 않게 했습니다.
- **자동 일시정지 후보 조회 보정**: 미발송 `job_rollout` 행이 취소된 경우에도 활성 작업이 창 밖 자동 일시정지 대상에서 빠지지 않도록 `cancelled_at IS NULL` 조건을 추가했습니다.
- 회귀 테스트 4개를 추가하고 문서·버전(0.1.139)을 갱신했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 1050개 통과(신규 회귀 테스트 4개 포함).
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 구문 오류 없음.
- 문서 확인: 두 Inno `.iss` UTF-8 BOM/CRLF 유지, 버전 동기화(0.1.139).

## 2027-01-01 v0.1.140 — 에이전트 등록 관리 창

- 대시보드 상단에 **에이전트 등록 관리** 버튼과 모달 창을 추가했습니다. 등록된 PC 수(온라인/오프라인), PC 이름·에이전트 ID·IP·OS·에이전트 버전·온라인 상태·마지막 체크인·이탈 표시를 보여 주고 PC 이름/에이전트 ID/IP로 검색할 수 있으며, 5초 자동 새로고침 중에도 목록을 갱신합니다.
- 각 PC의 **등록 해제** 버튼은 확인 창을 거쳐 기존 `DELETE /api/admin/agents/{agentId}` API를 호출합니다. 등록 해제 시 개별 업데이트 옵션·무결성 기준선·설치 업데이트 목록·미전달 명령·예약된 단계적 롤아웃이 정리되고 완료된 작업 이력은 보존됩니다. 학생 PC의 에이전트 서비스는 제거되지 않으며 서비스가 계속 실행 중이면 다음 체크인에 다시 등록됨을 창과 확인 창에 명시했습니다.
- `DELETE /api/admin/agents/{agentId}` 감사 로그에 `agent-delete`(행위자 `teacher`, 대상 `<PC 이름>/<에이전트 ID>`, 상세 `PC 등록 해제`)를 기록하도록 추가했습니다.
- 회귀 테스트 `AgentRegistrationManagementTests` 2개를 추가하고 `README.md`, `docs/DEPLOYMENT.md` 8-J, 버전 문서(0.1.140)를 갱신했습니다.

### 검증

- `dotnet build UpdateAgent.sln -c Release`: 경고 0, 오류 0.
- `dotnet test tests/UpdateAgent.Tests/UpdateAgent.Tests.csproj -c Release`: 전체 1052개 통과(신규 회귀 테스트 2개 포함).
- `node --check src/UpdateAgent.LabManager/wwwroot/app.js`: 구문 오류 없음.
- 문서 확인: `docs/DEPLOYMENT.md` 8-J 에이전트 등록 관리 창, 두 Inno `.iss` UTF-8 BOM/CRLF 유지, 버전 동기화(0.1.140).
