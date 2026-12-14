# 07. 패치, 서명, 릴리스

바이너리를 바꾸는 경로는 두 개입니다. PC의 Watchdog가 Worker를 바꾸고, 서버의 도우미 프로세스가 API를 바꿉니다. API 프로세스가 자기 실행 파일을 덮지 않습니다. 관리 화면이 서버 패치를 누르면 `202`로 접수하고, 교체는 미리 설치해 둔 스크립트가 합니다.

절차의 명령은 [patch-management.ko.md](../patch-management.ko.md), Azure 서명 설정은 [artifact-signing.ko.md](../artifact-signing.ko.md)입니다. 이 문서는 그 절차가 왜 이렇게 갈라져 있는지를 설명합니다.

---

## 1. 릴리스에 무엇이 들어 있는가

`cd.yaml`은 `main`에서 CI가 성공하면 버전을 정하고 publish합니다. 최신 `x.y.z` 태그의 patch를 1 올립니다. 커밋 메시지 `Update Version To x.y.z`(대소문자·공백 무시, 선택적 `v`) 또는 `workflow_dispatch`의 `version` 입력이 있으면 그 값을 씁니다.

| 자산 | 내용 |
|---|---|
| `SwLicenseWatcher-{version}.zip` | API(win/linux/iis), 에이전트, Packager, Setup |
| `SwLicenseWatcher.Agent.Worker-{version}.zip` | Worker 파일과 `watchdog-update/`. Watchdog가 받는 단위 |
| `SwLicenseWatcher.Packager-{version}.zip` | API 없이 IT용 |
| `SwLicenseWatcher.Api.win-x64-{version}.zip` | Windows Kestrel과 `update-helper/` |
| `SwLicenseWatcher.Api.iis-win-x64-{version}.zip` | IIS. 도우미 스크립트 없음 |
| `SwLicenseWatcher.Api.linux-x64-{version}.zip` | Linux Kestrel, systemd 유닛, 도우미 |
| `SHA256SUMS.txt` | 위 ZIP의 SHA-256 |

시크릿 `SIGNING_CERTIFICATE_PFX_BASE64`와 `SIGNING_CERTIFICATE_PASSWORD`가 있으면 CD가 EXE/DLL에 Authenticode를 합니다. 시크릿이 없으면 서명 없는 바이너리로 릴리스됩니다. 그건 워크플로의 선택 사항입니다. 받는 서버가 `Signing:Artifact`로 다시 서명할 수도 있습니다. 기본 서명 플래그는 꺼져 있습니다.

에이전트와 API 폴더에는 `.version` 파일이 있습니다. 두 서비스 모두 설치 폴더의 `appsettings.json`은 교체 때 유지합니다.

---

## 2. PC 쪽: manifest는 인증, ZIP GET은 익명

Watchdog는 `GET /api/updates/worker/manifest`에 `AgentToken`을 붙입니다. 다운로드 URL의 호스트·스킴·포트가 서버와 같을 때만 그 토큰을 붙입니다. 다른 호스트로 토큰이 나가지 않습니다.

`GET /api/updates/worker/package/{version}`은 토큰이 없습니다. 0.1.x 클라이언트가 이 주소로 파일을 받게 한 계약입니다. 버전을 아는 내부 사용자는 ZIP을 받을 수 있습니다. ZIP은 에이전트 바이너리이고 토큰은 들어 있지 않습니다.

적용 순서 (`WorkerUpdateManager`):

1. 패키지 크기가 `MaxPackageBytes`(기본 512 MiB)를 넘으면 중단합니다.
2. SHA-256이 manifest와 같은지 봅니다.
3. `RequireAuthenticode`이면 ZIP 안 EXE/DLL에 `WinVerifyTrust`를 합니다.
4. 압축 해제 합이 `MaxExtractedBytes`(기본 1 GiB)를 넘지 않는지, 항목 경로가 대상 디렉터리 밖(`..`)으로 나가지 않는지 봅니다.
5. Worker 서비스를 멈추고 파일을 바꾼 뒤 시작합니다.
6. `RollbackAfterMinutes`(핀 기본 10분) 안에 health 파일의 버전이 새 버전이고 시각이 갱신됐는지 봅니다. 아니면 백업 디렉터리로 되돌립니다.

health 파일은 Worker가 매 주기에 직접 씁니다. Watchdog는 프로세스 메모리의 "살아 있음"을 보지 않습니다. health를 쓰지 못하는 Worker는 롤백될 수 있습니다.

새 Worker가 뜨면 같은 ZIP에 있던 `watchdog-update/`로 Watchdog를 한 번 교체하고 서비스를 다시 시작합니다. Worker 실행 파일은 설치 폴더에 하나여야 합니다.

staging, backup, install 세 경로가 서로 포함이면 Watchdog 설정 검증이 실패합니다. 포함 관계에서 풀거나 백업하면 설치 디렉터리를 지울 수 있기 때문입니다.

---

## 3. 핀을 누가 쓰는가

Watchdog가 보는 manifest는 DB의 Worker 핀입니다. 관리자는 `PUT /api/updates/worker/manifest`로 직접 넣거나, `POST /api/updates/worker/github` 또는 `POST /api/updates/installer/github`로 Release를 가져옵니다. 두 주소는 같은 작업입니다. 릴리스 조회와 `SHA256SUMS.txt` 다운로드는 한 번씩이고, Worker ZIP과 Packager ZIP을 함께 받습니다. 자산이 하나라도 없거나 설치 관리자 핀을 저장할 DB가 없으면 캐시와 두 핀을 쓰지 않습니다. 가져오기는 관리자 토큰이 필요합니다.

직원 PC 주소가 저장되어 있지 않거나 `Security:AgentToken`을 쓸 수 없으면 가져오기는 GitHub를 호출하지 않습니다. `GitHubWorkerUpdateImporter`가 핀을 저장할 때 `RequireAuthenticode`는 서명기가 클라이언트 패키지를 서명하는 경우에만 true입니다 (`ShouldSignClient`). `SignClientPackages`가 꺼져 있거나 서명 구성이 없으면 false로 저장되고, Watchdog는 SHA-256과 HTTPS만 봅니다. 서명이 필요하면 서명 구성을 켠 뒤 가져오거나, 핀을 저장한 다음 요구 플래그를 켭니다. `UpdatePin`이 false면 두 ZIP과 회사 Setup.exe는 캐시하고 Worker 핀과 설치 관리자 핀은 모두 건너뜁니다.

`Signing:Artifact`가 클라이언트 서명을 수행하면, 두 ZIP을 받은 뒤 파일을 하나씩 서명합니다. 순서는 두 패키지의 `SwLicenseWatcher.Agent.Worker.exe`, `SwLicenseWatcher.Agent.Watchdog.exe`, `SwLicenseWatcher.Agent.Toast.exe`, `SwLicenseWatcher.Agent.SoftwareRemoval.exe`, Worker ZIP의 남은 EXE/DLL, Packager에서 Setup에 들어가는 실행 파일, 그 다음 회사 주소와 에이전트 키를 넣은 `SwLicenseWatcher-Setup.exe`입니다. 스텁과 `Packager.exe`는 서명하지 않습니다. 서명이 끝나면 Worker ZIP만 다시 만들고, Packager ZIP은 받은 파일 그대로 둡니다. Worker 핀의 해시는 그 ZIP이고, 설치 관리자 핀의 해시는 보관한 Setup.exe입니다. `RequireAuthenticode`는 true입니다. 서명 실패이고 `SignClientPackages`가 켜져 있으면 `UnsignedPackage` 알림을 릴리스당 한 번 큐에 넣습니다. 플래그가 꺼져 있으면 서명하지 않고 그 알림을 만들지 않습니다. 회사 Setup.exe는 그때도 저장된 주소로 만들어 보관합니다.

GitHub 자산 URL은 응답의 절대 주소입니다. 호스트 허용 목록은 없습니다. 가져오기 클라이언트의 기본 헤더에 PAT가 있을 수 있으므로, 응답이 GitHub가 아닌 주소를 주면 API 서버가 그 주소로 PAT를 달고 GET합니다. 가져오기 권한은 관리자입니다.

---

## 4. 서버 쪽

| 메서드 | 경로 | 의미 |
|---|---|---|
| GET | `/api/updates/server` | 현재 버전과 가져온 릴리스 |
| POST | `/api/updates/server/github` | 이 호스트용 ZIP만 가져옴. Windows면 win, Linux면 linux |
| POST | `/api/updates/server/apply` | **202.** 도우미가 교체·재시작. DB 작업 완료가 아님 |

IIS 패키지 ZIP에는 도우미가 없습니다. IIS 사이트는 수동으로 바꿉니다.

도우미가 없거나 설정 경로가 잘못되면 apply는 오류 JSON입니다. 실행 중인 API가 자기 디렉터리를 덮는 경로는 없습니다. 파일을 잠근 채 교체하지 않기 위해서입니다.

서버 패키지 서명 플래그는 `SignServerPackages`입니다. 기본 false입니다. Windows에서만 signtool 경로가 기동 검증을 통과합니다.

---

## 5. 설치 관리자와 패치의 차이

Packager는 회사 서버 주소와 `AgentToken`을 Setup 스텁에 넣어 USB·그룹웨어로 뿌리는 **최초 설치** 도구입니다. Watchdog 패치는 이미 설치된 서비스의 바이너리만 바꿉니다. 패치 ZIP에 회사 토큰을 다시 넣지 않습니다. 설정을 바꾸려면 설치 폴더의 `appsettings.json` 또는 환경 변수입니다. 교체 로직은 그 파일을 유지합니다.

설치 관리자의 현재 배포 기준은 Worker 핀과 다른 행입니다. 관리 화면 **업데이트**가 `GET /api/updates/installer/manifest`로 읽고, `PUT`으로 저장합니다. 대상 이름은 `SwLicenseWatcher.Packager`입니다. GitHub에서 가져올 때는 Worker ZIP과 Packager ZIP을 같이 받습니다. `POST /api/updates/installer/github`도 `POST /api/updates/worker/github`와 같은 작업이라 설치 관리자만 따로 가져오지 않습니다. 직원 PC 주소가 없으면 그 요청은 GitHub로 나가지 않습니다. 캐시된 ZIP은 `GET /api/updates/installer/package/{version}`이며 관리자 토큰이 있어야 합니다. 그 ZIP은 다시 만들지 않습니다. 직원 PC가 접속할 주소는 `GET`/`PUT /api/updates/installer/company-base-url`에 저장하고, 가져오기가 그 주소와 `Security:AgentToken`을 ZIP에 넣어 회사 Setup.exe를 만들어 보관합니다. 핀의 URL과 SHA-256은 그 exe입니다. `GET /api/updates/installer/setup/{version}`은 같은 주소의 보관 파일을 줍니다. 주소가 바뀌었을 때만 캐시된 ZIP을 풀어 다시 만들고, 서명이 켜져 있으면 그 exe를 서명합니다. GitHub에 다시 요청하지 않습니다. 설치본에는 제3자 라이선스 고지와, GitHub owner/repository가 안전하면 그 저장소 주소가 들어갑니다. Watchdog는 이 주소를 호출하지 않고, 직원 PC에 자동으로 깔리지도 않습니다.

인플레이스 업그레이드 인가는 `POST /api/agents/upgrade-authorizations`입니다. 기기 증명이 있어야 합니다. 현장 Setup이 서버에 물어 보고 진행하는 경로이며, Watchdog의 ZIP 교체와는 다른 문입니다.

원격 제거는 패치가 아닙니다. 관리자 `POST /api/uninstall-requests`는 승인된 지시(7일)를 만들고, 다음 heartbeat에서 Worker가 서비스를 지웁니다. 현장 Setup의 제거는 승인 전 코드를 받지 않습니다. 승인 코드의 유효 시간은 15분입니다. 대시보드는 코드를 보여 주지 않습니다.
