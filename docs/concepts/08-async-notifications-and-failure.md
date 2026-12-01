# 08. 알림, 비동기, 부분 실패

수집 API가 SMTP와 webhook이 끝날 때까지 응답을 미루면, 메일 서버가 느릴 때마다 PC의 스냅샷 저장이 실패하거나 타임아웃됩니다. 저장과 알림은 그래서 한 트랜잭션이 아닙니다. 저장이 커밋된 뒤에 메모리 채널에 메시지를 넣고, 다른 루프가 보냅니다.

이 서버는 PC들, DB, 알림 수신처, 그리고 관리자 브라우저가 서로 따로 실패할 수 있는 구성입니다. 브로커가 없어서 단순한 것과, 실패를 한 덩어리로 원자 처리하지 않는 것은 같이 갑니다.

---

## 1. 채널

`NotificationPublisher`는 `Channel.CreateUnbounded`이고 `SingleReader = true`, `SingleWriter = false`입니다. 요청 스레드 여러 개가 넣고, `NotificationDispatchService` 하나만 꺼냅니다.

넣는 쪽은 예외를 잡아 warning 로그만 남깁니다. 채널이 꽉 차서 기다리지 않습니다. unbounded라 메모리까지는 늘어납니다. 프로세스가 재시작되면 아직 꺼내지 않은 메시지는 없습니다. DB에 알림 outbox 테이블은 없습니다.

수신은 `INotificationSender` 두 개입니다. webhook과 SMTP를 각각 싱글톤으로 등록합니다. 둘 다 꺼져 있으면 `HasEnabledChannel`이 false이고 enqueue 함수는 바로 return합니다. 한쪽만 켜면 그쪽만 시도합니다. 보낸 쪽의 예외는 다른 쪽을 막지 않고, 수집 트랜잭션과도 무관합니다.

webhook 본문은 `{ "text": "..." }`입니다. URL은 절대 http 또는 https인지만 봅니다. 사설망·링크 로컬을 따로 거절하지 않습니다. 잘못된 URL을 넣으면 API 프로세스가 그 주소로 PC 이름과 소프트웨어 이름을 POST합니다.

SMTP는 Native AOT 때문에 `System.Net.Mail.SmtpClient`입니다. `EnableSsl`일 때 시스템 검증이 실패해도 `AllowedCertificateThumbprints`의 SHA-1 또는 SHA-256과 같으면 그 인증서만 허용합니다. 지문 비교는 공백·콜론·하이픈을 무시합니다. 목록이 비어 있으면 체인 오류가 없는 인증서만 받습니다. 비밀번호가 비어 있으면 익명 또는 기본 자격 증명입니다.

---

## 2. 어떤 사건이 채널에 들어가는가

| 이벤트 키 | 조건 | 다시 보내지 않는 방법 |
|---|---|---|
| `NewSoftware` | 이번 스냅샷에, 직전 설치 목록에 없던 이름이 있음 | 다음 스냅샷의 "직전 목록"이 이미 그 이름을 포함. 프로세스가 enqueue 전에 죽으면 그 한 번은 유실 |
| `BlacklistViolation` | `SnapshotSaveResult.NewViolations`가 비어 있지 않음 | 위반 행이 이미 있으면 새 위반이 아님 |
| `StaleHeartbeat` | 마지막 heartbeat가 `StaleHeartbeatThreshold`(기본 24시간)보다 오래됨 | `stale_heartbeat_notification`에 PC당 한 행. claim한 프로세스만 보냄. heartbeat가 돌아오면 행 삭제 |
| `UnsignedPackage` | `SignClientPackages` 또는 `SignServerPackages`가 켜진 채 서명이 실패 | 플래그가 꺼져 있으면 enqueue하지 않음 |

새 소프트웨어 목록은 알림 본문에 최대 50개만 적습니다. 나머지는 잘립니다. 저장은 전부 합니다.

두절 검사 주기는 `StaleHeartbeatCheckInterval`(기본 15분)입니다. 채널이 꺼져 있거나 이벤트 플래그가 false이면 claim하지 않습니다. claim은 DB에 행을 넣는 일이므로, 플래그를 나중에 켜도 이미 넣어 둔 두절 행이 있으면 그 두절은 다시 알리지 않습니다. 복구 heartbeat가 행을 지운 뒤의 두절만 새 알림입니다.

---

## 3. 동기와 비동기라는 말

여기서 비동기는 두 층입니다.

- **요청과 효과의 분리.** 스냅샷과 heartbeat는 DB 저장이 끝난 뒤 `202 Accepted`를 반환합니다. 스냅샷의 `Location`은 `/api/inventory/devices/{deviceCode}`입니다. 이 202는 저장을 나중으로 미룬 큐 접수가 아닙니다. 알림 발송만 응답 밖에 있습니다. 서버 패치 `POST /api/updates/server/apply`의 202는 다릅니다. 도우미에 넘겼다는 뜻이고, 파일 교체가 끝났다는 뜻이 아닙니다.
- **코드의 `async/await`.** DB와 HTTP는 스레드를 점유하지 않으려고 비동기 I/O입니다. 수집 루프가 PC 한 대 안에서 레지스트리와 POST를 `Parallel`로 쪼개지는 않습니다. 한 주기는 순서대로입니다.

관리자 화면의 새로고침은 브라우저가 API를 다시 호출하는 것입니다. 서버가 브라우저로 push하는 관리 채널은 없습니다. push에 가까운 것은 에이전트 SSE 하나이고, 그것도 사용자 Toast용입니다.

---

## 4. 부분 실패를 어떻게 두었는가

| 먼저 성공 | 이후 실패 | 결과 |
|---|---|---|
| DB 커밋 | 알림 enqueue 또는 SMTP | 대장과 위반은 맞음. 그 알림은 없을 수 있음. 다음 스냅샷이 같은 위반을 재알림하지 않음 |
| API가 스냅샷을 커밋 | 응답이 PC에 도착하지 않음 | 클라이언트는 재시도 가능 실패로 보고 큐에 넣음. 재전송은 같은 전체 목록이라 설치 행은 수렴 |
| heartbeat 행 갱신 | 응답의 제거 코드를 PC가 못 받음 | 코드는 소비 전까지 DB에 남음. 다음 POST가 다시 받음 |
| 제거 코드 소비 | 서비스 삭제가 중간에 실패 | 코드는 소비된 상태. 서버 목록과 PC의 서비스 상태를 사람이 봐야 함 |
| SSE로 Toast 전달 | consume 전 프로세스 종료 | 다음 주기 응답 또는 SSE가 다시 줌. consume은 멱등 |
| 핀 저장 | Watchdog가 아직 안 받음 | 다음 4시간 ± jitter에 받음. 적용 실패는 PC에 이전 바이너리가 남거나 롤백 |

2단계 커밋으로 PC 디스크와 SQL을 묶지 않습니다. 스냅샷의 멱등(전체 교체)과 위반의 "새 행만 알림"이 재전송을 견딜 수 있게 하는 장치입니다.

사용자 메시지 SSE와 알림 채널은 프로세스 메모리를 단일 소유자로 둡니다. API를 수평으로 늘리면 이 두 경로는 요청이 도착한 인스턴스 밖으로 나가지 않습니다. [04](./04-schema-and-storage.md).

---

## 5. 관측

Prometheus, OpenTelemetry, `Meter`, `ActivitySource`는 없습니다.

API 로그는 `Microsoft.Extensions.Logging`이고 기본 레벨은 Information입니다. Windows Service 이름은 `SwLicenseWatcher.Api`입니다. API 코드는 `EventLog.WriteEntry`를 호출하지 않습니다. Worker의 미처리 예외는 `WorkerFatalLog`가 `C:\ProgramData\SwLicenseWatcher\state\worker-fatal.log`에 이어 쓰고, Windows에서는 이벤트 원본 `SwLicenseWatcher.Agent.Worker`에도 남기려 합니다. 원본이 없으면 그 쓰기는 무시합니다.

운영자가 숫자로 보는 곳은 다음입니다.

| 신호 | 의미 | 아닌 것 |
|---|---|---|
| `GET /health` | 활성 DB에 `SELECT 1` | 큐 깊이, 마지막 수집 시각, 디스크 |
| `/api/schema` | 마지막 DDL 적용 성공·오류 | 데이터 정합 |
| 대시보드 heartbeat 시각 | DB에 기록된 마지막 heartbeat | Worker 프로세스의 실시간 CPU |
| heartbeat `Status` | 그 주기의 큐·POST 결과 | 두절 여부. 두절은 시각으로 판단 |
| `/api/design` 카운터 | 이 프로세스 기동 이후 메모리 건수 | 재시작을 넘어 유지되는 통계 |

health가 200이어도 에이전트 토큰이 틀리거나 CA 파일이 어긋나면 수집은 400입니다. 수집 실패는 `/health`에 나타나지 않습니다.
