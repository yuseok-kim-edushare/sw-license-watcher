# 05. 설정, 비밀, 운영 절차

설정은 ASP.NET Core 기본 순서입니다. `appsettings.json`, 환경별 JSON, 환경 변수(`Section__Key`), 명령줄(`--Section:Key=value`)입니다. User secrets ID는 프로젝트에 없습니다. 운영 비밀은 환경 변수, 서비스 환경, 또는 배포 스크립트가 쓰는 파일로 넣습니다.

예시는 `deploy/examples/`입니다. `REPLACE_ME`와 빈 토큰은 자리표시자입니다. 런타임이 예시 파일을 자동으로 읽지는 않습니다.

명령과 화면 절차는 이 문서가 복제하지 않습니다. 서버·PC 설치는 [company-deployment.md](../company-deployment.md), 패치는 [patch-management.ko.md](../patch-management.ko.md), 서명은 [artifact-signing.ko.md](../artifact-signing.ko.md), 설치 관리자는 [packager-setup.ko.md](../packager-setup.ko.md), 집 PC 재현은 [hands-on-practice.ko.md](../hands-on-practice.ko.md)입니다.

---

## 1. 기동을 막는 검증

검증에 실패하면 프로세스가 요청을 받기 전에 끝납니다.

| 조건 | 적용 |
|---|---|
| `Security:Token`이 비어 있지 않음 | API. 예전 공용 토큰은 거부 |
| `AgentToken` 또는 `AdminToken`이 32자 미만, 또는 둘을 안 넣음 | API |
| 두 토큰이 같음 | API |
| JWT `Authority`가 있는데 Audience가 없거나, scope와 role이 둘 다 비었거나, Authority·MetadataAddress가 https가 아님 | API |
| 활성 `Storage:*:ConnectionString`이 비음 | API |
| `Notifications:Webhook:Enabled`인데 URL이 절대 URI가 아님 | API |
| `Notifications:Smtp:Enabled`인데 Host, From, 수신자가 없음 | API |
| `Signing:Artifact`의 Enabled 또는 Sign* 플래그가 켜졌는데 Endpoint가 https가 아니거나 SignTool·dlib 경로가 없거나 Windows가 아님 | API |
| Worker `ServerBaseUrl`이 비루프백 http, `ApiToken`이 비음, `HealthFilePath`가 비음 | Worker |
| Watchdog staging, backup, install 디렉터리가 서로 포함 | Watchdog |
| `Updates:GitHub`의 Owner와 Repository는 둘 다 있거나 둘 다 없어야 함 | API |

`Updates:Worker:PackageUrl`은 기동 검증에서 비어 있으면 안 되고, 절대 URI여야 합니다. https인지는 이 단계에서 보지 않습니다. 핀을 저장하거나 Watchdog가 받을 때는 `UpdatePackageUri`가 절대 https, 또는 루프백 http만 허용합니다. 예시 값 `https://updates.example.local/...`는 자리표시자이므로 그 호스트로 다운로드하면 실패합니다. DB에 저장된 핀이 있으면 Watchdog는 그 핀을 따릅니다.

---

## 2. 코드 기본값 — 에이전트

`WorkerAgentOptions` (`Agent` 섹션):

| 키 | 기본 | 설명 |
|---|---|---|
| `DeviceCode` | `Environment.MachineName` | 현장 자산코드의 초기값. 서버가 나중에 부여한 값이 있으면 로컬 할당 저장소가 그 값을 씀 |
| `ServerBaseUrl` | `http://localhost:5080` | 원격은 https만 허용 |
| `SnapshotPath` | `/api/inventory/snapshots` | |
| `HeartbeatPath` | `/api/agents/heartbeats` | |
| `EventsPath` | `/api/agents/events` | |
| `DomainName` | `WORKGROUP` | |
| `PollInterval` | 15분 | |
| `MaxJitter` | 5분 | |
| `RunOnceForDiagnostics` | false | |
| `ApiToken` | 빈 문자열 | 서버 `Security:AgentToken`과 같은 값. 32자 이상 |
| `HealthFilePath` | `C:\ProgramData\SwLicenseWatcher\state\worker-health.json` | Watchdog와 같은 경로 |

`WatchdogOptions`:

| 키 | 기본 |
|---|---|
| `ServerBaseUrl` | `http://localhost:5080` |
| `ManifestPath` | `/api/updates/worker/manifest` |
| `WorkerServiceName` | `SwLicenseWatcher.Agent.Worker` |
| `StagingDirectory` | `C:\ProgramData\SwLicenseWatcher\staging` |
| `BackupDirectory` | `C:\ProgramData\SwLicenseWatcher\backup` |
| `WorkerInstallDirectory` | `C:\Program Files\SwLicenseWatcher\Agent.Worker` |
| `WorkerHealthFilePath` | Worker health와 동일해야 함 |
| `CheckInterval` | 4시간 |
| `MaxJitter` | 60분 |
| `MaxPackageBytes` | 512 MiB |
| `MaxExtractedBytes` | 1 GiB |

`LocalState`:

| 키 | 기본 |
|---|---|
| `InstanceName` | `SwLicenseWatcher` |
| `QueueDirectory` | `C:\ProgramData\SwLicenseWatcher\state\queue` |
| `DpapiScope` | `LocalMachine` |
| `MaxQueuedSnapshots` | 48 |
| `MaxQueueBytes` | 64 MiB |

기기 개인키 파일 이름은 `device-identity.bin`이고, health 파일이 있는 디렉터리(또는 그 기본 규칙)에 둡니다. 공개키 내보내기 파일은 `device-public-key`입니다. 설정 키가 아닙니다.

---

## 3. 코드 기본값 — 서버

| 키 | 기본 |
|---|---|
| `Security:RequireHttps` | true |
| `Security:Jwt:ClockSkew` | 5분 |
| `Security:Jwt:RoleClaimType` | `roles` |
| `Storage:Provider` | `SqlServer` |
| `Database:ApplySchemaOnStartup` | false |
| `Database:ApplySchemaInBackground` | true |
| `Database:SchemaReconcileRetry` | 30초 |
| `DeviceEnrollment:CaKeyPath` | `device-ca.mldsa87.json` |
| `Updates:Worker:RequireAuthenticode` | true (옵션 초기값. DB에 저장된 핀이 있으면 핀이 우선) |
| `Updates:Worker:RollbackAfterMinutes` | 10 |
| `Updates:GitHub:MaxPackageBytes` | 512 MiB |
| `Updates:GitHub:Timeout` | 2분 |
| `Updates:GitHub:ReleaseListLimit` | 15 (1–100) |
| `Updates:GitHub:PackageDirectory` | `update-packages` |
| `Signing:Artifact:Enabled` | false |
| `Signing:Artifact:SignClientPackages` | false |
| `Signing:Artifact:SignServerPackages` | false |
| `Signing:Artifact:TimestampUrl` | `http://timestamp.acs.microsoft.com` |
| `Signing:Artifact:Timeout` | 10분 |
| `Notifications:Webhook:Timeout` | 10초 |
| `Notifications:Events:NewSoftware` | true |
| `Notifications:Events:StaleHeartbeat` | true |
| `Notifications:Events:BlacklistViolation` | true |
| `Notifications:Events:UnsignedPackage` | true |
| `Notifications:StaleHeartbeatThreshold` | 24시간 |
| `Notifications:StaleHeartbeatCheckInterval` | 15분 |

Kestrel 예시 바인딩은 `http://127.0.0.1:5080`입니다. 회사 예시는 `deploy/examples/appsettings.api.company.json`과 IIS용 `appsettings.api.iis.company.json`입니다. 원격 수신은 https입니다. `UseKestrelHttpsConfiguration`이 AOT slim 호스트에도 `Kestrel:Endpoints:Https`를 적용합니다.

`Updates:Server:HelperConfigPath`가 비면 `ServerUpdateLayout.DefaultConfigPath`를 씁니다. 교체와 재시작은 API 프로세스가 자기 파일을 덮지 않고, 따로 설치한 Windows PowerShell 또는 Linux 셸 도우미가 합니다.

---

## 4. 커밋하지 않는 값

| 값 | 키 또는 파일 |
|---|---|
| 에이전트·관리자 토큰 | `Security:AgentToken`, `Security:AdminToken`, `Agent:ApiToken`, `Watchdog:ApiToken` |
| DB 비밀번호 | `Storage:*:ConnectionString` |
| SMTP 비밀번호 | `Notifications:Smtp:Password` |
| GitHub 토큰 | `Updates:GitHub:Token` |
| 서버 CA 개인키 | 콘텐츠 루트의 `device-ca.mldsa87.json`과 DB `device_ca` 행. 관리 API로 내려받지 않음 |
| 기기 개인키 | PC의 `device-identity.bin` |
| Authenticode PFX | GitHub Actions 시크릿 `SIGNING_CERTIFICATE_PFX_BASE64`, `SIGNING_CERTIFICATE_PASSWORD` |

`New-ApiToken.ps1`을 두 번 실행해 두 역할을 나눕니다. 운영 SQL Server는 `TrustServerCertificate=False`로 서버 인증서를 검증합니다.

토큰 비교는 헤더 전체의 SHA-256을 `CryptographicOperations.FixedTimeEquals`로 봅니다.

---

## 5. 환경 변수 예

```text
Security__AgentToken=<32자 이상, 에이전트와 다름>
Security__AdminToken=<32자 이상>
Security__Jwt__Authority=https://login.microsoftonline.com/<tenant>/v2.0
Security__Jwt__Audience=api://sw-license-watcher
Security__Jwt__RequiredScope=admin
Storage__SqlServer__ConnectionString=<connection-string>
Agent__ServerBaseUrl=https://license-watcher.contoso.example
Agent__ApiToken=<Security__AgentToken과 동일>
Watchdog__ServerBaseUrl=https://license-watcher.contoso.example
Watchdog__ApiToken=<동일>
Notifications__Webhook__Url=<incoming-webhook>
Notifications__Smtp__Password=<smtp-password>
```

JWT를 비우려면 `Authority`를 넣지 않습니다. 에이전트 경로는 JWT로 열리지 않습니다.

---

## 6. 자주 쓰는 스크립트

| 스크립트 | 역할 |
|---|---|
| `deploy/scripts/New-ApiToken.ps1` | 토큰 생성 |
| `deploy/scripts/Install-ApiServer.ps1` | Kestrel API를 Windows Service `SwLicenseWatcher.Api`로 등록. LocalSystem |
| `deploy/scripts/Uninstall-ApiServer.ps1` | 제거. 파일·방화벽까지는 `-RemoveFiles -RemoveFirewall` |
| `deploy/scripts/Install-Agent.ps1` | Worker·Watchdog |
| `deploy/scripts/Uninstall-Agent.ps1` | 제거 요청 경로. 승인 전 해제 코드를 받지 않음 |
| `deploy/scripts/Apply-DbSchema.ps1` | SQL Server에 로컬 `.sql` 적용 |
| `deploy/scripts/Apply-ApiUpdate.ps1` | 서버 패키지 교체 도우미 |
| `deploy/linux/apply-api-update.sh` | Linux 쪽 도우미 |

`Install-ApiServer.ps1`은 `appsettings.json`에 토큰과 연결 문자열을 쓸 수 있습니다. 스크립트는 그 파일의 ACL을 좁히지 않습니다. API 서버는 관리자만 로그온하는 호스트로 두고, 설치 디렉터리와 CA 키를 SYSTEM·Administrators만 읽게 잠그는 운영 절차가 필요합니다. 코드가 이 ACL을 적용하지는 않습니다.

---

## 7. 장애 때 먼저 볼 곳

| 증상 | 볼 곳 |
|---|---|
| API가 바로 종료 | 이벤트 로그 원본 `SwLicenseWatcher.Api`. 토큰 길이, 연결 문자열, JWT, webhook URL |
| `/health` 503 | 활성 엔진의 연결. 스키마 유무와는 별개로 `SELECT 1` |
| 수집이 401 | PC의 `ApiToken`과 서버 `AgentToken` |
| 수집이 400이고 증명 문구 | `device-identity.bin` 존재, CA 파일이 발급 때와 같은지, 기기 코드 불일치 |
| 대시보드는 열리고 데이터는 401 | `sessionStorage`의 관리자 토큰. 정적 파일은 익명 |
| PC가 설치를 안 보냄 | Worker 서비스 상태, 큐 디렉터리, `Degraded` heartbeat |
| 업데이트 후 Worker가 이전으로 돌아감 | `RollbackAfterMinutes` 안의 health 파일 시각·버전 |
| 알림만 없음 | `Notifications` 채널이 꺼져 있는지, SMTP 인증서 지문, 로그의 enqueue 경고 |

메트릭 엔드포인트는 없습니다. 관측은 로그, `/health`, `/api/schema`, 대시보드의 마지막 heartbeat 시각입니다.
