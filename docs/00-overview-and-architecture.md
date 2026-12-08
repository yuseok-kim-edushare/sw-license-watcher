# 00. 인벤토리 감시의 문제와 전체 아키텍처

이 문서는 sw-license-watcher의 출발점입니다. 회사 PC에 무엇이 설치되어 있는지를 서버 한곳에 모으고, 정책에 맞지 않는 소프트웨어를 표시하며, 에이전트 자신을 안전하게 갈아끼우기 위해 프로세스를 어떻게 나눴는지를 설명합니다.

---

## 1. 문제 정의

IT가 알고 싶은 것은 대개 다음입니다.

- 어느 PC에 어떤 이름·버전의 소프트웨어가 설치되어 있는가
- 그 소프트웨어가 허용(`white`), 관리 대상(`managed`), 금지(`black`) 중 어디인가
- `managed`라면 회사 라이선스인지 개인 소유(BYO)인지
- 에이전트가 살아 있는가, 마지막 수집은 언제인가
- 금지 소프트웨어가 새로 보이거나 PC가 오래 잠잠하면 운영자에게 알릴 수 있는가
- 직원 PC의 에이전트를 원격으로 제거하거나, 바이너리를 서명 검증 후 교체할 수 있는가

여기서 말하는 라이선스는 FlexNet이나 벤더 라이선스 서버의 시트 수가 아닙니다. 서버가 가진 것은 **설치 사실**과 **회사가 붙인 분류·할당**입니다. 외부 라이선스 서버를 폴링하는 코드는 없습니다.

---

## 2. 왜 이 수집 방식인가

| 방식 | 한계 |
|---|---|
| 벤더 라이선스 서버 API | 제품마다 다르고, 미설치·비인가 소프트웨어는 보이지 않음 |
| `Win32_Product` / WMI | 조회만으로 MSI 복구가 돌 수 있어 Worker가 의도적으로 쓰지 않음 (`Worker` 로그와 `DesignEndpoints`) |
| SCCM·Intune 인벤토리만 신뢰 | 이 제품의 목적 중 하나가 그 도구 없이 레지스트리 기준으로 같은 사실을 모으는 것 |
| 사용자가 자기 목록을 입력 | 금지 소프트웨어를 빠뜨릴 수 있음 |

Worker는 Windows Uninstall 레지스트리만 순회합니다. `HKLM` 64비트, `HKLM` 32비트, `HKCU`, 로드된 `HKEY_USERS\<SID>`입니다. 접근이 거부된 키는 그 키만 건너뜁니다. OS 설명은 `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion`에서 제품명, 기능 업데이트, 빌드, 아키텍처를 조합합니다. ProductName이 Windows 10으로 나와도 빌드 22000 이상이면 Windows 11로 보정합니다.

PC가 서버에 닿지 못하는 동안의 스냅샷은 그 PC의 디스크 큐에 남습니다. 메시지 브로커는 없습니다.

---

## 3. 설계 선택

### 수집 프로세스와 교체 프로세스를 나눈다

Worker는 레지스트리를 읽고 API에 POST합니다. Watchdog는 Worker 서비스의 바이너리를 멈추고 바꿉니다. 교체 주체를 Worker 자신으로 두면, 파일을 덮는 중에 그 프로세스가 죽습니다. Watchdog가 Worker를 교체하고 health 파일을 확인한 뒤, 새 Worker가 같은 ZIP 안의 `watchdog-update/`로 Watchdog를 교체합니다. 두 서비스의 기본 로그온은 LocalSystem이고, 설치·제거는 관리자 권한이 필요합니다.

### API는 DB에 쓰고, 관리 화면은 API만 부른다

Blazor WebAssembly 관리 화면은 API가 `wwwroot/admin`으로 같이 제공합니다. 브라우저는 DB에 붙지 않습니다. `/admin` 정적 파일은 인증 없이 내려가고, 인벤토리·정책 API는 `AdminToken` 또는 설정된 JWT가 있어야 합니다. 토큰은 `sessionStorage`에만 있습니다.

### 기기 이름과 기기 신원을 분리한다

현장 설치 때 자산코드는 임시값이고 기본은 컴퓨터 이름입니다. 관리자가 서버에서 표시 이름과 자산코드를 바꿀 수 있습니다. 기기를 구별하는 값은 서버 CA가 발급하는 ML-DSA-87 인증서와, 그 PC에만 있는 개인키 증명입니다. 같은 `AgentToken`을 전 PC가 공유하는 전제에서, 다른 PC의 대장을 덮어쓰지 못하게 하는 장치가 이 증명입니다. 자세한 잔여 위험은 [06](./concepts/06-device-crypto-and-trust.md)에 있습니다.

### 스키마 이름은 설정이고, 엔진은 하나만이 아니다

기본 예시는 `company_pc` 같은 회사 테이블명입니다. 코드 기본 스키마 이름은 `inventory`입니다. SQL Server, MySQL/MariaDB, PostgreSQL은 같은 HTTP 계약을 쓰고, DDL만 엔진별로 다릅니다. API는 기동을 막지 않는 백그라운드 스키마 맞춤이 기본입니다.

### Native AOT

Worker, Watchdog, API 단독 호스트(Windows Kestrel, Linux Kestrel), Setup 런처는 `PublishAot=true`입니다. IIS in-process API는 `PublishAot=false`입니다. 구성 바인딩과 JSON은 소스 생성기를 탑니다. 리플렉션 기반 MVC 필터 대신, 본문 크기 제한은 미들웨어가 `IHttpMaxRequestBodySizeFeature`로 겁니다.

---

## 4. 전체 구조

```
┌─────────────────────────────────────────────────────────────────┐
│ Windows PC                                                      │
│                                                                 │
│  Watchdog (Windows Service, LocalSystem)                        │
│    4시간 ± jitter · GET manifest (AgentToken)                   │
│    GET package ZIP (인증 없음) · SHA-256 · Authenticode · 롤백  │
│         │ 서비스 중지/교체                                       │
│         ▼                                                       │
│  Worker (Windows Service, LocalSystem)                          │
│    레지스트리 수집 · DPAPI 파일 큐 · device-identity.bin         │
│    POST /api/inventory/snapshots                                │
│    POST /api/agents/heartbeats                                  │
│    GET  /api/agents/events  (SSE, device proof)                 │
│         │ 서명된 payload                                        │
│         ▼                                                       │
│  Toast.exe  (로그온 사용자 세션, OS Toast 후 종료)              │
└────────────────────────────┬────────────────────────────────────┘
                             │ HTTPS (loopback만 HTTP)
┌────────────────────────────▼────────────────────────────────────┐
│ SwLicenseWatcher.Api                                            │
│  Kestrel Windows Service · Linux systemd · IIS in-process      │
│                                                                 │
│  인증 미들웨어 (Bearer AgentToken / AdminToken / 선택 JWT)     │
│  수집·조회·정책·위반·제거·사용자 메시지·업데이트 엔드포인트     │
│  BackgroundService                                              │
│    SchemaReconcile · DeviceCaReconcile · StaleHeartbeat         │
│    NotificationDispatch                                         │
│    PackageSigning (Azure Artifact Signing, 기본 꺼짐)           │
│  wwwroot/admin  (Blazor WASM, 무인증 정적 파일)                 │
│                                                                 │
│  파일: device-ca.mldsa87.json (DB device_ca와 같은 키)          │
│        update-packages/                                         │
└────────────┬───────────────────────────────┬────────────────────┘
             │                               │ 선택
             ▼                               ▼
   SQL Server / MySQL / PostgreSQL     GitHub Releases
             ▲                         Teams·Slack webhook, SMTP
             │ 브라우저, AdminToken 또는 JWT
        /admin (같은 출처)
```

의존성 방향은 `Core ← Application ← Infrastructure`입니다. API가 Infrastructure 구현을 주입합니다. Admin, Worker, Watchdog는 Core 계약을 참조하고 DB 드라이버를 직접 쓰지 않습니다. Setup UI는 `Setup.Core`를 호출합니다.

DI 등록의 중심은 `AddApiOptions`와 `AddApiServices`입니다. 워커 루프는 `SwLicenseWatcher.Agent.Worker.Worker` 하나입니다. 수집, HTTP, 큐, 신원, Toast, 원격 제거는 그 루프가 순서대로 호출하는 협력 객체입니다.

---

## 5. 신뢰 경계

| 호출자 | 증명 | 할 수 있는 일 |
|---|---|---|
| 없음 | 없음 | `GET /health`, `/admin` 정적 파일, `GET /api/updates/worker/package/{version}` |
| `AgentToken` | 등록 기기는 저장된 공개키의 proof 필수 | 자기 기기 스냅샷·하트비트, SSE, 제거·메시지 소비, manifest GET, 업그레이드 인가 |
| `AdminToken` 또는 JWT | JWT는 scope **또는** role이 있어야 기동 | 조회, 정책, 스키마, 제거 승인·지시, 핀, GitHub 가져오기 |
| 서버 프로세스 | CA 개인키 파일 | 기기 인증서 발급. 파일 ACL은 코드가 좁히지 않음 |
| GitHub | 관리자만 가져오기 | Release ZIP을 `update-packages`에 캐시 |

공유 `AgentToken`은 설계입니다. 토큰만으로 다른 PC의 등록 키를 증명할 수는 없고, 아직 등록되지 않은 기기 코드를 먼저 등록하는 호출은 그 요청의 공개키 증명을 통과해야 합니다. 토큰이 PC의 `appsettings.json`과 회사 Setup에 들어가는 점은 [06](./concepts/06-device-crypto-and-trust.md)의 잔여 전제입니다.

---

## 6. 데이터 한 바퀴

1. Worker가 jitter가 섞인 주기마다 큐를 먼저 비우려 합니다.
2. 레지스트리에서 설치 목록과 OS 설명을 만듭니다.
3. health 파일을 원자적으로 바꿉니다. Watchdog가 롤백 판단에 이 파일을 봅니다.
4. 큐가 비었으면 스냅샷을 POST합니다. 실패하면 큐에 넣고, 다음 주기에는 그 큐가 비기 전에 새 스냅샷을 올리지 않습니다.
5. API는 기기 증명을 본 뒤, PC UPSERT와 설치 소프트웨어 전량 교체, 정책 분류, 블랙리스트 위반 갱신을 한 `Serializable` 트랜잭션에서 합니다.
6. 새로 생긴 소프트웨어와 새 위반은 메모리 채널에 알림을 넣고, 요청은 그 발송을 기다리지 않습니다.
7. 이어서 heartbeat를 POST합니다. 상태 문자열은 큐와 스냅샷 결과로 정합니다.
8. 응답에 자산코드 부여, 사용자 메시지, 원격 제거 그랜트가 있으면 Worker가 적용합니다. 제거 그랜트를 소비하면 서비스 제거 후 루프를 끝냅니다.

관리자가 `/admin`에서 정책을 만들거나 고치거나 지우면, 그 정책이 걸리거나 빠지는 설치 행의 분류와 블랙리스트 위반을 그 요청 안에서 다시 맞춥니다. 소프트웨어 목록의 분류 저장도 그 제품 이름에 대해 같은 일을 합니다. 이 저장은 알림을 보내지 않고, 알림은 스냅샷에서 새로 생긴 위반만 받습니다.

---

## 7. 이 문서 다음에

수집과 정책의 판정은 [01](./concepts/01-inventory-and-policy.md), 프로세스가 몇 개인지와 누가 무엇을 호스트하는지는 [02](./concepts/02-runtime-and-process-model.md)입니다. 빌드 명령과 API 표는 루트 [README](../README.md)에 있습니다.
