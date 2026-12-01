# 09. 테스트, Git, GitHub Actions

이 저장소의 본류 브랜치 이름은 `main`입니다. 기능을 바로 `main`에 커밋하기보다 브랜치를 나누고 풀 리퀘스트로 올립니다. GitHub Actions가 그 커밋을 빌드하고 테스트합니다. 그것이 CI입니다. 테스트가 통과한 뒤 `main`에서 릴리스 ZIP을 만드는 워크플로가 따로 있습니다. 그것이 CD이고, 이 저장소에는 **있습니다.**

문서만 고친 커밋은 CI를 돌리지 않습니다. `ci.yaml`의 `paths-ignore`에 `**/*.md`와 `.github/prompts/**`가 있습니다. README만 바꾼 PR은 빌드 잡이 생기지 않을 수 있습니다. 코드와 문서를 한 PR에 넣으면 코드 경로 때문에 CI가 돕니다.

---

## 1. 로컬에서

명령은 저장소 루트입니다.

```powershell
dotnet build SwLicenseWatcher.slnx
dotnet test SwLicenseWatcher.slnx -c Release
dotnet run --project src/SwLicenseWatcher.Api
```

`global.json`이 SDK를 고정합니다. CI는 `11.0.x` 채널의 GA를 설치합니다.

솔루션은 `SwLicenseWatcher.slnx`입니다. 제품 프로젝트는 `src/`, 테스트는 `tests/SwLicenseWatcher.*.Tests`입니다. 계층은 Core, Crypto, Application, Infrastructure, API, Admin, Worker, Watchdog, Setup입니다.

Windows가 아니면 레지스트리·서비스·Authenticode 테스트는 `Assert.SkipUnless(OperatingSystem.IsWindows())`로 건너뜁니다. signtool이 없으면 서명 테스트도 건너뜁니다.

---

## 2. 통합 테스트가 DB를 찾는 방법

| 변수 | 없으면 |
|---|---|
| `SWLW_SQLSERVER_CONNECTION` | SQL Server 통합 skip. CI `build-test`는 LocalDB를 띄운 뒤 이 변수를 넣고, LocalDB를 못 찾으면 그 잡은 실패 |
| `SWLW_MYSQL_CONNECTION` | MySQL 통합 skip |
| `SWLW_MARIADB_CONNECTION` | MariaDB 통합 skip |
| `SWLW_POSTGRES_CONNECTION` | PostgreSQL 통합 skip |

로컬에 LocalDB와 `sqlcmd`가 없어도 `dotnet test` 자체는 끝날 수 있습니다. 해당 테스트가 skip되기 때문입니다. CI의 `build-test`는 skip으로 넘어가지 않게 LocalDB 기동을 실패로 취급합니다.

관계형 통합은 필터 `Category=RelationalIntegration`입니다. 회사 스키마 매핑으로 스냅샷, 정책, 위반, heartbeat를 봅니다. Docker를 테스트 코드가 직접 띄우지는 않고, CI 잡이 서비스 컨테이너를 제공합니다.

---

## 3. CI 잡

워크플로는 `.github/workflows/ci.yaml`입니다. `main` push, `main`으로의 pull request, `workflow_dispatch`입니다.

| 잡 | 러너 | 하는 일 |
|---|---|---|
| `build-test` | `windows-latest` | restore, Release 빌드(`-m:1`), IIS용 API는 `PublishAot=false`로 한 번 더 빌드, LocalDB 통합 테스트 |
| `aot-publish` | `windows-latest` | Worker, Watchdog, API Native AOT와 IIS 비-AOT publish. 자체 코드의 IL trim/AOT 경고는 실패. `Microsoft.Data.SqlClient` 등 서드파티 경고는 요약만. native 실행 파일 smoke |
| `relational-db` | `ubuntu-latest` | MySQL 8.4, MariaDB 11.8, PostgreSQL 16으로 같은 통합 시나리오 |
| `linux-api` | `ubuntu-latest` | API만 `linux-x64` AOT publish. DB 없이 `/health`가 503인지 확인 |
| `trigger-auto-merge` | `ubuntu-latest` | Dependabot PR이고 위 잡이 통과하면 `auto-merge.yaml`을 호출 |

AOT 스모크가 `/health` 503을 기대하는 이유는 DB 없이 띄우기 때문입니다. 503은 프로세스가 떠서 헬스 체크가 DB 실패를 반환했다는 신호입니다. 연결이 되는 운영에서 503은 장애입니다.

`aot-publish`와 `linux-api`는 컴파일 산출물이 기동되는지를 봅니다. 회사 배포 스크립트의 방화벽·서비스 등록 전체를 대신하지 않습니다.

---

## 4. CD

`.github/workflows/cd.yaml`은 `main`에서 CI가 성공하면 다음 버전을 계산하고, Windows에서 에이전트·API·Setup·Packager를, Ubuntu에서 Linux API를 publish합니다. 선택적 Authenticode 시크릿이 있으면 EXE/DLL에 서명합니다. 자산은 GitHub Release입니다. 파일 이름은 루트 README의 ZIP 구조와 [07](./07-patch-signing-and-releases.md)에 있습니다.

CD는 회사 서버에 원격 배포하지 않습니다. Release 자산을 만들고, 운영자가 `Install-ApiServer.ps1`이나 업데이트 도우미로 놓습니다. 태그 계산과 실제 서비스 재시작은 다른 단계입니다.

---

## 5. Dependabot

`.github/dependabot.yaml`이 NuGet과 GitHub Actions를 확인합니다. Dependabot이 연 PR은 봇 계정으로 만들어지고, `build-test`, `aot-publish`, `relational-db`, `linux-api`가 통과하면 `auto-merge.yaml`이 스쿼시 머지합니다. 그 다음 CD가 돌 수 있습니다.

Dependabot이라는 서비스가 PR을 만드는 기능과, 그 PR을 검사하는 GitHub 호스티드 러너 시간은 다릅니다. 비공개 저장소에서 `windows-latest`와 `ubuntu-latest`로 도는 CI 시간은 과금될 수 있습니다. 자동 머지는 이 저장소가 테스트 통과를 배포 가능한 `main`으로 받아들인다는 운영 선택입니다. 서명 인증서가 없으면 그 머지로 나온 릴리스 바이너리는 서명되지 않습니다. [security-review-261007.md](../security-review-261007.md)는 이 조합을 결함이 아닌 전제로 적었습니다.

---

## 6. 테스트를 읽을 때

보안 회귀에 자주 대응되는 테스트 클래스는 다음과 같습니다.

| 테스트 | 고정하는 동작 |
|---|---|
| `ApiSecurityOptionsValidatorTests` | 토큰 길이, 역할 분리, 레거시 토큰 거부, JWT에 scope 또는 role |
| `BearerTokenAuthenticatorTests` | 경로별 Agent와 Admin |
| `PublicPathsTests` | `/health`, `/admin`, Worker 패키지만 익명. `/healthz` 같은 비슷한 경로는 아님 |
| `EndpointPoliciesTests` | 본문 8 MiB / 64 KiB, manifest PUT는 관리자 |
| `JwtAccessTokenAuthenticatorTests` | 발급자, audience, 수명, scope 또는 role |
| `DeviceEnrollmentServiceTests` | 빈 증명 거절, 저장된 키와 불일치 거절 |
| `MldsaDeviceCryptoTests` | 발급·검증, 페이로드가 기기 코드에 묶임 |
| `UserToastAccessTests` | 서명 없는 Toast 거절, 헬퍼는 사용자 토큰 |
| `SmtpCertificatePinningTests` | 지문이 있을 때만 사설 인증서 |

테스트가 없다는 이유만으로 동작이 없다고 보지 않습니다. 반대로, 2026-10-07 심의에 "거절 테스트가 없다"고 적힌 수집 경로는 그 뒤 `DeviceEnrollmentService`와 테스트가 빈 증명을 거절하도록 바뀌었습니다. 심의 문장과 테스트 이름이 어긋나면 코드를 기준으로 합니다. [06](./06-device-crypto-and-trust.md).
