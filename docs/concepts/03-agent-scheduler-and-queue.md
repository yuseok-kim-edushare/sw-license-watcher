# 03. 수집 주기, 로컬 큐, 전달 보장

Worker는 크론처럼 정각에 맞추지 않습니다. 한 프로세스 안의 `while` 루프가 수집이 끝난 뒤 `PollInterval + jitter`만큼 잠듭니다. 기본 `PollInterval`은 15분, `MaxJitter`는 5분입니다. 회사 PC가 같은 설치 시각에 한꺼번에 서버를 치지 않게 하려는 간격입니다.

Watchdog의 업데이트 확인은 별도 루프입니다. 기본 `CheckInterval` 4시간, `MaxJitter` 60분입니다.

지연 계산은 `JitterDelayCalculator.NextDelay`입니다.

---

## 1. 한 주기에 일어나는 순서

`Worker.ExecuteAsync`는 예외가 나도 프로세스를 죽이지 않고 로그한 뒤 다음 지연으로 갑니다. 취소 토큰이 오면 return합니다.

1. `LocalSnapshotQueue.FlushAsync` — 디스크에 쌓인 스냅샷을 오래된 것부터 전송합니다. 하나라도 재시도 실패면 큐가 비지 않은 것으로 봅니다.
2. Uninstall 레지스트리의 DisplayVersion을 현재 설치 버전으로 맞춥니다.
3. 레지스트리를 읽어 새 스냅샷을 만듭니다.
4. `worker-health.json`을 임시 파일에 쓰고 `File.Move`로 바꿉니다. Watchdog가 읽는 신호입니다.
5. 설치 폴더의 `watchdog-update/`가 있으면 Watchdog 교체를 **프로세스당 한 번** 시도합니다.
6. 큐가 비었으면 새 스냅샷을 POST합니다. 재시도 가능한 실패면 그 스냅샷을 큐에 넣습니다.
7. 큐가 비지 않았으면 새 스냅샷은 전송하지 않고 큐에만 넣습니다.
8. heartbeat를 POST합니다. 상태 문자열은 6·7의 결과로 정합니다.
9. 스냅샷 또는 heartbeat 응답의 자산코드·사용자 메시지·원격 제거를 적용합니다. 제거를 수행하면 루프를 끝냅니다.
10. `RunOnceForDiagnostics`이면 여기서 프로세스를 멈춥니다.

진단 스위치는 `--Agent:RunOnceForDiagnostics=true`입니다. Watchdog는 `--Watchdog:RunOnceForDiagnostics=true`입니다. 설치된 Watchdog 진단은 Worker 서비스를 제어하므로 관리자 콘솔에서 실행합니다.

---

## 2. 큐가 최신 스냅샷을 막는 이유

스냅샷은 차이분이 아니라 전체 목록입니다. 서버는 받은 목록으로 그 PC의 설치 행을 바꿉니다. 네트워크가 끊긴 동안 모은 목록을 최신 목록보다 **나중에** 적용하면, 이미 제거된 소프트웨어가 되살아납니다.

그래서 전송 순서는 FIFO이고, 큐에 항목이 남아 있는 주기에는 방금 수집한 목록을 POST하지 않습니다. 그 목록도 큐의 맨 뒤에 붙습니다. 오래된 전체 상태가 먼저 적용되고, 이어서 최신이 다시 덮습니다.

이 보장은 프로세스 하나와 디렉터리 하나를 전제로 합니다. 같은 `QueueDirectory`를 두 Worker가 쓰면 파일 이름 경합은 설계 밖입니다. 서비스는 PC당 Worker 하나입니다.

---

## 3. 큐 파일

| 항목 | 기본 |
|---|---|
| 디렉터리 | `C:\ProgramData\SwLicenseWatcher\state\queue` |
| 보호 | DPAPI. `LocalState:DpapiScope` 기본 `LocalMachine`. 엔트로피에 `InstanceName`(기본 `SwLicenseWatcher`) |
| 개수 | `MaxQueuedSnapshots` 48. 넘치면 가장 오래된 파일부터 삭제 |
| 바이트 | `MaxQueueBytes` 64 MiB. 같은 방식의 퇴거 |
| 쓰기 | 임시 파일 후 교체 |

`LocalMachine` DPAPI는 그 PC의 다른 로컬 사용자가 암호문을 복호화할 수 있는 범위입니다. 설치 스크립트는 `C:\ProgramData\SwLicenseWatcher`의 ACL을 좁히지 않습니다. 큐에 남는 것은 설치 소프트웨어 목록입니다. 기기 개인키는 다른 파일이고 ACL을 따로 겁니다. [06](./06-device-crypto-and-trust.md).

할당량을 넘긴 퇴거는 가장 오래된 스냅샷을 버립니다. 그 시점의 목록은 서버에 도착하지 않습니다. 다음으로 도착하는 더 새로운 전체 스냅샷이 최종 상태가 됩니다. 중간에 잠깐 설치되었다 지워진 소프트웨어는 어떤 스냅샷에도 안 남을 수 있습니다. 이력 테이블이 없기 때문입니다.

---

## 4. heartbeat 상태

heartbeat 본문에는 설치 목록이 없습니다. 기기 식별, 시각, 에이전트 버전, 상태 문자열이 있습니다. 본문 상한은 64 KiB입니다.

`HeartbeatStatus.Resolve`는 큐 flush와 스냅샷 POST 결과만 봅니다.

| 조건 | 상태 |
|---|---|
| 큐를 비우지 못함 | `Degraded` |
| 큐는 비었고 스냅샷 POST 성공 | `Healthy` |
| 재시도 가능한 POST 실패 (큐에 다시 넣음) | `Degraded` |
| API가 거절 (증명 오류 등, 재시도해도 같은 결과) | `Rejected` |

`Rejected`인 스냅샷은 큐에 다시 넣지 않습니다. 같은 본문을 재전송해도 거절이 반복되기 때문입니다. 다음 주기의 새 수집은 별개입니다.

서버의 두절 알림은 이 문자열이 아니라 **마지막 heartbeat 시각**과 `StaleHeartbeatThreshold`를 봅니다. `Degraded`로 계속 POST가 성공하면 두절이 아닙니다. 수집은 늦고 링크는 살아있는 상태입니다.

---

## 5. SSE는 빠른 경로이고, POST 응답이 느린 경로이다

사용자 Toast와 원격 제거는 heartbeat/스냅샷 **응답**에도 실립니다. 그래서 SSE가 끊겨 있어도 다음 주기(기본 15분에 jitter, 최대 약 20분) 안에 전달됩니다.

`GET /api/agents/events`는 이미 붙어 있는 Worker에게 `user-message`를 바로 밀어 줍니다. 20초 ping이 있습니다. 이벤트 허브는 API 프로세스 메모리입니다. API를 두 대 띄우면, 메시지를 만든 인스턴스에 붙어 있지 않은 SSE 클라이언트는 그 이벤트를 즉시 받지 못하고 다음 POST 응답을 기다립니다. 리더 선출이나 공유 버스는 없습니다.

소비 API(`POST /api/agents/user-messages/{id}/consume`)는 멱등입니다. Toast를 두 경로로 받아도 한 번 소비된 메시지는 다시 표시하라고 주지 않습니다.

---

## 6. 부분 실패를 어디서 받아들이는가

| 구간 | 실패하면 |
|---|---|
| 레지스트리 일부 키 | 그 키를 건너뛰고 나머지는 수집 |
| health 파일 기록 | 로그만. 수집 루프는 계속. Watchdog는 예전 health로 롤백을 판단할 수 있음 |
| 스냅샷 POST 네트워크 | 큐에 보관, heartbeat는 `Degraded`로 시도 |
| 스냅샷 400 (증명·검증) | 큐에 넣지 않음, heartbeat `Rejected` |
| DB 트랜잭션 | API가 5xx 또는 연결 오류. 클라이언트는 재시도 가능 실패로 봄 |
| 알림 채널·SMTP | 서버 로그. 스냅샷 응답은 이미 성공일 수 있음 |
| Watchdog 다운로드·검증·health | 로그 후 다음 jitter 주기. 적용 도중 health 실패면 이전 Worker 디렉터리로 롤백 |

정확히 한 번 전달하는 분산 트랜잭션은 없습니다. 스냅샷은 전체 교체라 같은 본문을 두 번 적용해도 설치 목록은 그 본문과 같아집니다. 위반의 "새로 생김" 판정은 트랜잭션 안의 이전 행과 비교하므로, 재전송이 같은 위반을 두 번 알리지는 않습니다. 알림 채널에 넣은 뒤 프로세스가 죽으면 그 알림은 나가지 않고, 다음 스냅샷은 이미 기록된 위반을 새 위반으로 보지 않습니다. 그 한 건의 운영 알림은 유실됩니다.

원격 제거 코드는 소비 전까지만 유효합니다. 응답을 받은 뒤 소비 전에 프로세스가 죽으면 다음 POST에서 다시 받을 수 있습니다. 소비 후 서비스 삭제가 실패하는 창은 운영자가 서버의 제거 요청 상태로 확인합니다.
