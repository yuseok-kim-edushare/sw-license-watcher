# sw-license-watcher 아키텍처 및 개념 가이드 (`docs/`)

이 디렉터리는 **sw-license-watcher**를 처음 접하거나 운영·유지보수하는 엔지니어가, 제품이 무엇을 감시하는지부터 에이전트·API·DB가 왜 이렇게 나뉘어 있는지를 순서대로 읽도록 만든 개념 문서입니다.

루트 [`README.md`](../README.md)는 빌드, 실행, 설정 키, HTTP API, 배포 ZIP의 **빠른 레퍼런스**입니다. 설계 이유와 실패 모델은 여기로 내려옵니다.

---

## 권장 읽기 순서

### 1단계: 큰 그림 (필독)

- **[00. 인벤토리 감시의 문제와 전체 아키텍처](./00-overview-and-architecture.md)**
  - 회사 PC의 설치 소프트웨어를 왜 라이선스 서버 API나 `Win32_Product`가 아니라 레지스트리로 보는가
  - Watchdog와 Worker를 나눈 이유, API와 Blazor 관리 화면의 관계
  - PC → API → DB, 그리고 패치·알림이 그 옆에 어떻게 붙는가

### 2단계: 메커니즘 (`concepts/`)

1. **[01. 수집, 정책 매칭, 라이선스 할당](./concepts/01-inventory-and-policy.md)**
   - Uninstall 레지스트리만 보는 범위, 스냅샷이 설치 행을 통째로 갈아끼우는 이유
   - `black > managed > white`, 특이도, `company` / `byo`
2. **[02. 런타임과 프로세스 모델](./concepts/02-runtime-and-process-model.md)**
   - Windows Service 두 개, Toast 헬퍼, API의 Kestrel / IIS / systemd
   - `BackgroundService` 목록, DI 방향, Native AOT의 콘텐츠 루트
3. **[03. 수집 주기, 로컬 큐, 전달 보장](./concepts/03-agent-scheduler-and-queue.md)**
   - 15분 ± jitter, 큐가 비기 전에는 새 스냅샷을 올리지 않는 이유
   - heartbeat `Healthy` / `Degraded` / `Rejected`, SSE는 보조 채널
4. **[04. 스키마와 저장소](./concepts/04-schema-and-storage.md)**
   - SQL Server, MySQL/MariaDB, PostgreSQL이 같은 API를 쓰는 방식
   - 식별자 커스터마이즈, idempotent DDL, `Serializable` 스냅샷
5. **[05. 설정, 비밀, 운영 절차](./concepts/05-configuration-and-ops.md)**
   - 코드 기본값, 기동 검증, 환경 변수, 커밋하면 안 되는 값
   - 설치 스크립트와 기존 운영 문서로의 링크
6. **[06. 기기 암호와 신뢰 경계](./concepts/06-device-crypto-and-trust.md)**
   - ML-DSA-87, 서버 CA 파일, 증명 페이로드 `v1|{deviceId}|{deviceCode}`
   - 2026-10-07 심의 이후 닫힌 항목과 아직 남은 항목
7. **[07. 패치, 서명, 릴리스](./concepts/07-patch-signing-and-releases.md)**
   - Worker ZIP과 API ZIP이 다른 경로인 이유
   - 매니페스트 인증과 패키지 GET의 익명, Authenticode, 서버 업데이트 도우미
8. **[08. 알림, 비동기, 부분 실패](./concepts/08-async-notifications-and-failure.md)**
   - 수집 트랜잭션과 webhook/SMTP를 한 트랜잭션으로 묶지 않는 이유
   - 하트비트 두절은 PC당 한 번, SSE 허브는 프로세스 메모리
9. **[09. 테스트, Git, GitHub Actions](./concepts/09-tests-git-and-github-actions.md)**
   - CI 잡, LocalDB와 관계형 통합의 skip, AOT 게이트
   - CD는 이 저장소에 있다. 문서만 바꾼 커밋은 CI를 타지 않는다

---

## 운영 절차 (개념 문서가 대체하지 않음)

절차와 화면 단위 설명은 아래를 그대로 씁니다. 개념 문서가 이유를 설명하고, 이 파일들이 명령을 줍니다.

| 문서 | 내용 |
|---|---|
| [`company-deployment.md`](./company-deployment.md) | 서버와 회사 PC 배포, IIS/Kestrel, Intune |
| [`patch-management.ko.md`](./patch-management.ko.md) | 에이전트·API 패치 가져오기, 적용, 롤백 |
| [`artifact-signing.ko.md`](./artifact-signing.ko.md) | Azure Artifact Signing. 기본 플래그는 꺼져 있음 |
| [`packager-setup.ko.md`](./packager-setup.ko.md) | IT 패키저와 직원 Setup, 제거 승인 |
| [`hands-on-practice.ko.md`](./hands-on-practice.ko.md) | 집 PC에서 IIS + SQL로 재현 |
| [`oidc-auth-design.ko.md`](./oidc-auth-design.ko.md) | BFF·Portal·직원 SSO **미구현 설계**. 현재 `/admin`은 토큰 입력 |

## 2026-10-07 보안심의

[`security-review-261007.md`](./security-review-261007.md)와 [`advisories/`](./advisories/)는 그날의 정적 검토 기록입니다. 기기 증명 강제, JWT의 scope/role 필수, 기기 개인키 ACL 실패 시 중단은 그 이후 코드에 반영되었습니다. 설치 디렉터리의 API 비밀과 CA 개인키 평문 파일은 그대로입니다. 현재 기준은 [06](./concepts/06-device-crypto-and-trust.md)을 봅니다. 심의 본문을 당시 사실인 것처럼 운영 절차로 옮기지 않습니다.
