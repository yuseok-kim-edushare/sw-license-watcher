# 02. 런타임과 프로세스 모델

웹 요청이 올 때만 깨어나는 서버와, PC에서 며칠씩 떠 있는 Windows Service는 수명과 실패의 의미가 다릅니다. 이 제품은 그 둘을 한 프로세스에 섞지 않습니다. 관리 화면은 세 번째 종류의 프로그램으로, 서버 프로세스 안에서 돌지 않고 브라우저로 내려갑니다.

---

## 1. 프로세스

| 프로세스 | 어디서 | 수명 | 멈추면 |
|---|---|---|---|
| `SwLicenseWatcher.Agent.Watchdog` | 각 Windows PC, SCM | 서비스가 켜져 있는 동안 | Worker 바이너리 교체가 멈춤. 수집은 Worker가 계속할 수 있음 |
| `SwLicenseWatcher.Agent.Worker` | 각 Windows PC, SCM | 동일 | 수집·heartbeat·Toast 전달이 멈춤. 큐 파일은 디스크에 남음 |
| `SwLicenseWatcher.Agent.Toast.exe` | 로그온 사용자 세션 | 알림 한 번 표시 후 종료 | 그 알림만 실패. 서비스는 Session 0에 남음 |
| `SwLicenseWatcher.Agent.SoftwareRemoval.exe` | 로그온 사용자 세션 하나 | 동의 화면과 제거 프로그램이 끝난 뒤 종료 | 그 제거 요청만 실패. 서비스는 Session 0에 남음 |
| `SwLicenseWatcher.Api` | 서버 | Kestrel Windows Service, Linux systemd, 또는 IIS 워커 프로세스 | 수집 접수와 `/admin`이 멈춤. PC 큐는 다음 성공까지 보관 |
| 브라우저의 `/admin` | 관리자 PC | 탭을 연 동안 | 조회만 끊김. 서버의 수집·알림은 계속 |
| `Packager.exe` / `SwLicenseWatcher.Setup.exe` | IT·직원 PC, 설치할 때만 | 창을 닫으면 끝 | 이미 등록된 서비스와 무관 |

Toast는 LocalSystem으로 사용자 데스크톱에 붙지 않습니다. Worker가 기기 개인키로 서명한 페이로드를 만들고, 사용자 토큰으로 `toast/SwLicenseWatcher.Agent.Toast.exe`를 실행합니다. 헬퍼는 서명과 유효 시간(`UserToastProofs.MaxAge` 2분, 시계 오차 30초)을 본 뒤에만 OS Toast를 띄웁니다. Toast는 활성 세션마다 뜹니다.

지정 설치 항목 제거는 같은 세션 기동으로 `removal/SwLicenseWatcher.Agent.SoftwareRemoval.exe`만 띄웁니다. 서버는 제품 식별자만 내리고 명령줄은 내리지 않습니다. 헬퍼가 로컬 레지스트리를 다시 읽은 뒤 `ShellExecuteEx`로 제거 프로그램을 띄웁니다. 제거 프로세스 핸들을 받지 못하면 성공으로 끝내지 않고, 결과는 실패로 남습니다. PC 전체 설치는 `runas`라서 그 화면에 권한 상승 동의가 먼저 뜨고, 사용자 범위는 창을 먼저 띄운 다음 권한 부족(740)일 때만 `runas`로 한 번 더 호출합니다. 로그인된 세션이 없으면 요청은 대기 상태로 남습니다.

Setup 런처(`SwLicenseWatcher.Setup.Launcher`)는 Native AOT입니다. 실행 파일 뒤에 붙은 ZIP을 풀어 WinForms 설치 UI를 띄웁니다. 설치 UI와 Packager는 AOT가 아닙니다.

---

## 2. 왜 Worker 안에 HTTP 서버를 넣지 않는가

PC의 Worker는 밖으로 포트를 열지 않습니다. 회사가 여는 포트는 서버 API 쪽입니다. 에이전트는 클라이언트로만 HTTPS를 호출합니다. 그래서 직원 PC의 방화벽 인바운드 예외는 이 제품의 기본 설치에 없습니다.

서버 API는 반대로, 요청과 무관한 반복 작업을 호스트 안에 `BackgroundService`로 둡니다. 스키마 맞춤, 하트비트 두절 검사, 알림 발송이 거기 있습니다. 수집 POST는 저장이 끝나면 곧 응답하고, SMTP가 느려도 그 요청을 잡지 않습니다. GitHub에서 클라이언트 패키지를 가져오는 일은 그와 다릅니다. 받기, 서명, 캐시, Worker 핀과 설치 관리자 핀 저장은 `GitHubWorkerUpdateImporter` 안에서 한 절차로 끝나고, 그 다음에 응답합니다. 관리자 브라우저가 끊겨도 이 절차는 취소되지 않습니다. 호스트가 멈출 때만 멈춥니다.

`HostOptions.ShutdownTimeout`은 2초입니다. 서비스 중지 신호가 오면 루프는 `CancellationToken`으로 빠지고, 진행 중이던 DB 트랜잭션은 그 토큰이 취소되면 롤백되는 쪽에 가깝습니다. 2초 안에 끝나지 않으면 호스트가 프로세스를 놓습니다.

---

## 3. API가 올리는 백그라운드 서비스

`AddApiServices`가 등록합니다.

| 서비스 | 하는 일 | 끝나면 |
|---|---|---|
| `SchemaReconcileService` | `Database:ApplySchemaInBackground`(기본 true)일 때 DDL 적용. 실패하면 `SchemaReconcileRetry`(기본 30초) | 성공하면 그 프로세스에서는 `ExecuteAsync`가 return. 기동 시 적용이 이미 끝났어도 삭제된 PC 정리가 실패하면 재시도 |
| `StaleHeartbeatMonitor` | `StaleHeartbeatCheckInterval`(기본 15분)마다 두절 PC를 claim | 호스트가 멈출 때까지 |
| `NotificationDispatchService` | `NotificationPublisher` 채널의 단일 소비자. webhook과 SMTP | 호스트가 멈출 때까지. 채널에 남은 메시지는 프로세스와 함께 사라짐 |

`InventoryMemoryStore`는 호스팅 서비스가 아닙니다. `/api/design`에 보여 주는 수집·heartbeat 카운터만 메모리에 둡니다. 재시작되면 0입니다. 대시보드의 PC 수는 DB 조회입니다.

---

## 4. 의존성 주입과 프로젝트가 나뉜 이유

| 프로젝트 | 아는 것 | 모르는 것 |
|---|---|---|
| `Core` | 계약, 옵션, 정책 매칭, 수집 순수 로직, DDL 문자열 빌더 | HTTP, DB 드라이버 |
| `Application` | persistence port, 저장 기술과 무관한 결정 | SQL 문법 |
| `Infrastructure` | `RelationalDataContext`와 repository | URL, 토큰 |
| `Api` | 미들웨어, 엔드포인트, 위 구현의 조립 | 레지스트리 |
| `Agent.Worker` | 레지스트리, 큐, DPAPI, API 클라이언트 | 정책 테이블의 SQL |
| `Admin` | WASM에서 API 호출 | DB |

포트를 둔 이유는 테스트가 SQL 없이 분류·매칭을 돌리고, API 테스트가 가짜 저장소를 주입할 수 있게 하기 위해서입니다. 런타임에 저장소 구현은 하나입니다. `AddSwLicenseWatcherInfrastructure`가 엔진과 무관하게 같은 repository 등록을 하고, 연결 문자열만 `Storage:Provider`가 고른 섹션을 봅니다.

런타임 타입은 `RelationalDataContext`입니다. 구현 파일 이름은 `SqlServerDataContext.*.cs`이고 repository 클래스 이름도 `SqlServer*`로 남아 있습니다. 접속 dialect는 `Storage:Provider`를 따릅니다.

---

## 5. 호스트가 설정을 읽는 위치

Native AOT API(`NATIVE_AOT` 심볼)는 `WebApplication.CreateSlimBuilder`이고 `ContentRootPath`가 `AppContext.BaseDirectory`입니다. Windows Service로 올려도 콘텐츠 루트는 실행 파일이 있는 폴더입니다. `appsettings.json`, `device-ca.mldsa87.json`, `update-packages/`의 상대 경로는 그 폴더입니다. 현재 작업 디렉터리에 파일을 두어도 서비스는 읽지 않습니다.

Worker와 Watchdog도 콘텐츠 루트가 실행 파일 폴더입니다. `dotnet run -- --Agent:RunOnceForDiagnostics=true`는 cwd와 무관하게 프로젝트 출력의 `appsettings.json`을 읽습니다.

IIS in-process 빌드는 AOT가 아니고 `CreateBuilder` 경로입니다. 사이트 바인딩의 HTTPS를 따릅니다. 이 ZIP에는 업데이트 도우미 스크립트가 없습니다.

Linux 유닛 이름은 `sw-license-watcher-api.service`입니다. Kestrel만 띄웁니다. Windows에서만 `AddWindowsService`가 SCM 서비스 이름을 `SwLicenseWatcher.Api`로 넣습니다.

---

## 6. 관리 화면은 회로가 없다

`SwLicenseWatcher.Admin`은 Blazor WebAssembly입니다. Interactive Server 회로도, Auto 모드도 없습니다. API가 publish 결과를 `wwwroot/admin`에 복사하므로 브라우저의 API 호출은 같은 출처입니다. 외부 CDN과 npm 런타임은 쓰지 않습니다. CSP는 `script-src 'self' 'wasm-unsafe-eval'`이고 인라인 스크립트는 없습니다. `Cache-Control: no-store`입니다.

페이지가 공개여도 데이터 API는 공개가 아닙니다. 화면은 OIDC 로그인 리다이렉트를 하지 않습니다. 운영자가 `AdminToken` 또는 IdP에서 받은 access token을 붙여 넣습니다. BFF와 직원 포털은 [oidc-auth-design.ko.md](../oidc-auth-design.ko.md)의 미구현 설계입니다.

---

## 7. 요청이 지나가는 파이프라인

`Program.cs`는 옵션 검증, `UseApiPipeline`, `MapApiEndpoints`, `InitializeApiAsync`, `Run` 순서입니다.

`InitializeApiAsync`에서 `Database:ApplySchemaOnStartup=true`이면 요청을 받기 전에 DDL을 적용하고, 실패하면 프로세스가 뜨지 않습니다. 기본값 false이면 이 단계는 기동을 막지 않고, `SchemaReconcileService`가 나중에 적용합니다.

파이프라인이 거절하는 대표 상태는 다음과 같습니다.

| HTTP | 조건 |
|---|---|
| 400 | 비루프백 HTTP (`RequireHttps` 기본 true). `X-Forwarded-Proto`로 HTTPS를 가장하지 않음 |
| 401 | Bearer 없음·불일치. `WWW-Authenticate: Bearer` |
| 413 | 스냅샷 8 MiB, heartbeat 64 KiB 초과 |
| 500 | 처리되지 않은 예외. 본문은 `An unexpected error occurred.` |
| 503 | `GET /health`가 DB `SELECT 1`에 실패. 본문은 `Database is unavailable.` |

인증 역할의 경로 분류는 `EndpointPolicies`입니다. manifest는 GET만 에이전트, PUT은 관리자입니다. `GET /api/updates/worker/package/{version}`은 `PublicPaths`에서 익명입니다. 서버 업데이트 경로는 에이전트 엔드포인트가 아닙니다.
